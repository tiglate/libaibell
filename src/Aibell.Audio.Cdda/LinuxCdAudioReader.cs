using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Aibell.Audio.Cdda;

/// <summary>
/// Audio extraction on Linux with the kernel's <c>CDROMREADAUDIO</c> ioctl on the drive's device node (the user must be in the <c>cdrom</c> group).
/// The table of contents comes from <c>CDROMREADTOCHDR</c> / <c>CDROMREADTOCENTRY</c> and the media catalog number from <c>CDROM_GET_MCN</c>
/// (linux/cdrom.h). ISRCs and CD-Text have no ioctl of their own: they are read with SCSI commands (READ SUB-CHANNEL and READ TOC/PMA/ATIP of
/// SCSI MMC) sent through <c>SG_IO</c> (scsi/sg.h), which the kernel allows on a device opened for reading only.
/// </summary>
internal sealed unsafe partial class LinuxCdAudioReader : ICdAudioReader
{
    private const uint CdromReadAudio = 0x530E;
    private const uint CdromSelectSpeed = 0x5322;
    private const uint CdromReadTocHeader = 0x5305;
    private const uint CdromReadTocEntry = 0x5306;
    private const byte CdromLeadOut = 0xAA;
    private const byte CdromLba = 0x01;
    private const uint CdromGetMcn = 0x5311;
    private const uint SgIo = 0x2285;
    private const int SgDxferFromDev = -3;
    private const byte ReadSubChannel = 0x42, ReadTocPmaAtip = 0x43;
    private const int SubChannelBytes = 24;
    // 8 blocks of 256 packs of 18 bytes, after the 4-byte header.
    private const int MaxCdTextBytes = 4 + 8 * 256 * 18;
    private const uint CommandTimeoutMs = 10_000;
    private const int NoMedium = 123;
    // A drive left at full speed is loud and no more accurate; playback needs 1x, so a few times that leaves room for re-reads.
    private const int PlaybackSpeed = 4;

    private readonly SafeFileHandle handle;

    public LinuxCdAudioReader(string device)
    {
        handle = File.OpenHandle(device, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _ = SelectSpeed(handle, CdromSelectSpeed, PlaybackSpeed);
    }

    /// <summary><c>struct cdrom_read_audio</c>: the address union (an LBA here), its format, the frame count and the destination.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ReadAudioRequest
    {
        public int Lba;
        public byte AddressFormat;
        public int Frames;
        public byte* Buffer;
    }

    /// <summary><c>struct cdrom_tochdr</c>: the first and last track numbers.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TocHeader
    {
        public byte FirstTrack;
        public byte LastTrack;
    }

    /// <summary>
    /// <c>struct cdrom_tocentry</c> (12 bytes): the track, the ADR (low nibble) and control (high nibble) bit fields, the address format, the
    /// address union (an LBA here, at offset 4) and the data mode.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TocEntry
    {
        public byte Track;
        public byte AdrControl;
        public byte Format;
        public int Lba;
        public byte DataMode;
    }

    public CdTableOfContents ReadTableOfContents()
    {
        TocHeader header = default;
        if (TocHeaderIoctl(handle, CdromReadTocHeader, ref header) != 0) throw Failure("The table of contents cannot be read.");
        if (header.FirstTrack == 0 || header.LastTrack < header.FirstTrack || header.LastTrack > 99) throw new InvalidDataException("The drive reported no tracks.");
        List<(int, int, int)> entries = [];
        for (int track = header.FirstTrack; track <= header.LastTrack; track++)
        {
            TocEntry entry = ReadEntry((byte)track);
            entries.Add((entry.Track, entry.AdrControl >> 4, entry.Lba));
        }
        return CdTableOfContents.Build(entries, ReadEntry(CdromLeadOut).Lba);
    }

    private TocEntry ReadEntry(byte track)
    {
        TocEntry entry = new() { Track = track, Format = CdromLba };
        if (TocEntryIoctl(handle, CdromReadTocEntry, ref entry) != 0) throw Failure($"Track {track} of the table of contents cannot be read.");
        return entry;
    }

    private static IOException Failure(string message) =>
        Marshal.GetLastPInvokeError() == NoMedium ? new IOException("There is no disc in the drive.") : new IOException(message);

    /// <summary><c>struct sg_io_hdr</c> (88 bytes on 64-bit systems): a SCSI command, its data buffer and the status it ended with.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SgIoHeader
    {
        public int InterfaceId;
        public int DxferDirection;
        public byte CmdLen;
        public byte MxSbLen;
        public ushort IovecCount;
        public uint DxferLen;
        public void* Dxferp;
        public byte* Cmdp;
        public byte* Sbp;
        public uint Timeout;
        public uint Flags;
        public int PackId;
        public void* UsrPtr;
        public byte Status;
        public byte MaskedStatus;
        public byte MsgStatus;
        public byte SbLenWr;
        public ushort HostStatus;
        public ushort DriverStatus;
        public int Resid;
        public uint Duration;
        public uint Info;
    }

    public string? ReadMediaCatalogNumber()
    {
        // struct cdrom_mcn: 13 ASCII digits and a NUL.
        byte* mcn = stackalloc byte[14];
        if (McnIoctl(handle, CdromGetMcn, mcn) != 0)
        {
            if (Marshal.GetLastPInvokeError() == NoMedium) throw new IOException("There is no disc in the drive.");
            return null;
        }
        return CdText.Validate(new ReadOnlySpan<byte>(mcn, 13), isrc: false);
    }

    public string? ReadIsrc(int track)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(track, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(track, 99);
        Span<byte> response = stackalloc byte[SubChannelBytes];
        return Scsi(IsrcCommand(track), response) ? CdText.ParseSubChannel(response, isrc: true) : null;
    }

    /// <summary>READ SUB-CHANNEL: SubQ (byte 2, 0x40), format 3 (ISRC), the track (byte 6), the allocation length (bytes 7–8).</summary>
    internal static byte[] IsrcCommand(int track) => [ReadSubChannel, 0, 0x40, 3, 0, 0, (byte)track, 0, SubChannelBytes, 0];

    /// <summary>READ TOC/PMA/ATIP with format 5 (CD-Text) in byte 2 and the allocation length in bytes 7–8.</summary>
    internal static byte[] CdTextCommand(int length) => [ReadTocPmaAtip, 0, 5, 0, 0, 0, 0, (byte)(length >> 8), (byte)length, 0];

    /// <summary>The bytes of the whole CD-Text response, from its 4-byte header (whose length counts what follows the length); 0 when there are no packs.</summary>
    internal static int CdTextLength(ReadOnlySpan<byte> header)
    {
        int length = Math.Min(MaxCdTextBytes, 2 + (header[0] << 8 | header[1]));
        return length <= 4 ? 0 : length;
    }

    /// <summary>The <c>sg_io_hdr</c> of a command that reads <paramref name="dataLength"/> bytes, with a 32-byte sense buffer.</summary>
    internal static SgIoHeader Request(byte* command, int commandLength, byte* data, int dataLength, byte* sense) => new()
    {
        InterfaceId = 'S',
        DxferDirection = SgDxferFromDev,
        CmdLen = (byte)commandLength,
        MxSbLen = 32,
        DxferLen = (uint)dataLength,
        Dxferp = data,
        Cmdp = command,
        Sbp = sense,
        Timeout = CommandTimeoutMs,
    };

    /// <summary>True when the command completed: a good SCSI status and no host or driver error.</summary>
    internal static bool Succeeded(in SgIoHeader io) => io.Status == 0 && io.HostStatus == 0 && io.DriverStatus == 0;

    public CdText? ReadCdText()
    {
        // READ TOC/PMA/ATIP, format 5 (CD-Text) in byte 2: first the 4-byte header for the length, then all of it.
        Span<byte> header = stackalloc byte[4];
        if (!Scsi(CdTextCommand(4), header)) return null;
        int length = CdTextLength(header);
        if (length == 0) return null;
        byte[] response = new byte[length];
        return Scsi(CdTextCommand(length), response) ? CdText.Parse(response) : null;
    }

    // Sends a command that reads data. False when the drive refused it (a disc without CD-Text answers with CHECK CONDITION).
    private bool Scsi(ReadOnlySpan<byte> command, Span<byte> response)
    {
        byte* sense = stackalloc byte[32];
        fixed (byte* cdb = command)
        fixed (byte* data = response)
        {
            SgIoHeader io = Request(cdb, command.Length, data, response.Length, sense);
            if (SgIoIoctl(handle, SgIo, ref io) != 0) throw Failure("The drive did not take the command.");
            return Succeeded(io);
        }
    }

    public bool ReadSectors(int lba, int count, Span<byte> destination)
    {
        if (destination.Length < count * CddaDecoder.SectorBytes) throw new ArgumentException("The buffer is too small.", nameof(destination));
        fixed (byte* pointer = destination)
        {
            ReadAudioRequest request = new() { Lba = lba, AddressFormat = CdromLba, Frames = count, Buffer = pointer };
            if (Ioctl(handle, CdromReadAudio, ref request) == 0) return true;
        }
        if (Marshal.GetLastPInvokeError() == NoMedium) throw new IOException("There is no disc in the drive.");
        return false;
    }

    public void Dispose() => handle.Dispose();

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int Ioctl(SafeFileHandle fd, nuint request, ref ReadAudioRequest argument);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int TocHeaderIoctl(SafeFileHandle fd, nuint request, ref TocHeader argument);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int TocEntryIoctl(SafeFileHandle fd, nuint request, ref TocEntry argument);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int McnIoctl(SafeFileHandle fd, nuint request, byte* mcn);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int SgIoIoctl(SafeFileHandle fd, nuint request, ref SgIoHeader argument);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int SelectSpeed(SafeFileHandle fd, nuint request, nuint speed);
}
