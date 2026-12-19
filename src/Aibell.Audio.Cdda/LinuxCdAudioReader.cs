using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Aibell.Audio.Cdda;

/// <summary>
/// Audio extraction on Linux from the drive's device node (the user must be in the <c>cdrom</c> group). Audio is read with the READ CD command
/// of SCSI MMC sent through <c>SG_IO</c> (scsi/sg.h), which the kernel allows on a device opened for reading only, rather than with the
/// <c>CDROMREADAUDIO</c> ioctl: after one failed read, that ioctl falls back to reading one frame per command until the drive is reconnected,
/// which makes every later read many times slower. The table of contents comes from <c>CDROMREADTOCHDR</c> / <c>CDROMREADTOCENTRY</c>
/// (linux/cdrom.h). The media catalog number, ISRCs and CD-Text are read with READ SUB-CHANNEL and READ TOC/PMA/ATIP: <c>CDROM_GET_MCN</c> copies
/// the digits without looking at the MCVAL bit, so it reports thirteen zeros whenever the drive has not yet found the number in the Q sub-channel.
/// C2 error pointers and the raw P–W sub-channel come with the audio, from the same READ CD command.
/// </summary>
internal sealed unsafe partial class LinuxCdAudioReader : ICdAudioReader
{
    private const uint CdromSelectSpeed = 0x5322;
    private const uint CdromReadTocHeader = 0x5305;
    private const uint CdromReadTocEntry = 0x5306;
    private const byte CdromLeadOut = 0xAA;
    private const byte CdromLba = 0x01;
    private const uint SgIo = 0x2285;
    private const int SgDxferFromDev = -3;
    private const byte ReadSubChannel = 0x42, ReadTocPmaAtip = 0x43, ReadCdOpcode = 0xBE, ModeSense10 = 0x5A;
    // The sectors one READ CD asks for: about 61 KB, within what USB and SATA bridges transfer in one command (64 KiB).
    internal const int MaxSectorsPerCommand = 26;
    // With the 294 bytes of C2 error pointers (2,646 bytes a sector) and with the 96 of raw sub-channel (2,448), fewer fit in 64 KiB.
    internal const int MaxErrorPointerSectorsPerCommand = 24;
    internal const int MaxSubChannelSectorsPerCommand = 26;
    // READ CD byte 9: user data (0x10), with the C2 error bits (0x02, error field 01b: 294 bytes). Byte 10: raw P–W sub-channel (001b).
    internal const byte UserData = 0x10, UserDataAndC2 = 0x12, RawSubChannel = 0x01;
    private const uint ReadTimeoutMs = 30_000;
    private const int SubChannelBytes = 24;
    // 8 blocks of 256 packs of 18 bytes, after the 4-byte header.
    private const int MaxCdTextBytes = 4 + 8 * 256 * 18;
    private const uint CommandTimeoutMs = 10_000;
    private const int NoMedium = 123;
    // A drive left at full speed is loud and no more accurate; playback needs 1x, so a few times that leaves room for re-reads.
    private const int PlaybackSpeed = 4;

    private const int OpenReadOnlyNonBlocking = 0x800;

    private readonly SafeFileHandle handle;
    private (int Track, string? Isrc) lastIsrc;
    private bool? errorPointers;
    // Reads with C2 error pointers or sub-channel, before they are split: one command's worth, at most 64 KiB.
    private byte[]? extraBuffer;

    public LinuxCdAudioReader(string device)
    {
        handle = OpenDevice(device);
        _ = SelectSpeed(handle, CdromSelectSpeed, PlaybackSpeed);
    }

    // The CD-ROM driver checks for a readable disc when the device is opened, and .NET has no exception for the ENOMEDIUM it fails with
    // ("Unknown error"). Opened without blocking (O_NONBLOCK), the driver skips that check: when that works and the plain open did not, the
    // node is a drive with no disc it can read.
    private static SafeFileHandle OpenDevice(string device)
    {
        try
        {
            return File.OpenHandle(device, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (IOException exception) when (exception is not (FileNotFoundException or DirectoryNotFoundException))
        {
            int fd = OpenNative(device, OpenReadOnlyNonBlocking);
            if (fd < 0) throw;
            _ = CloseNative(fd);
            throw new IOException("There is no disc in the drive, or the drive cannot read it.", exception);
        }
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
        byte[] response = new byte[SubChannelBytes];
        return CdText.ReadAgreed(() => Scsi(McnCommand(), response) ? CdText.ParseSubChannel(response, isrc: false) : null);
    }

    /// <summary>READ SUB-CHANNEL: SubQ (byte 2, 0x40), format 2 (media catalog number), the allocation length (bytes 7–8).</summary>
    internal static byte[] McnCommand() => [ReadSubChannel, 0, 0x40, 2, 0, 0, 0, 0, SubChannelBytes, 0];

    public string? ReadIsrc(int track)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(track, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(track, 99);
        byte[] response = new byte[SubChannelBytes];
        return CdText.ReadIsrc(t => Scsi(IsrcCommand(t), response) ? CdText.ParseSubChannel(response, isrc: true) : null, track, ref lastIsrc);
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

    /// <summary>
    /// READ CD for audio: expected sector type CD-DA (byte 1, 001 in bits 2–4), the LBA (bytes 2–5) and the sector count (bytes 6–8),
    /// big-endian, and only the 2,352 bytes of user data (byte 9, 0x10), without sub-channel.
    /// </summary>
    internal static byte[] ReadCdCommand(int lba, int count, byte fields = UserData, byte subChannel = 0) =>
        [ReadCdOpcode, 0x04, (byte)(lba >> 24), (byte)(lba >> 16), (byte)(lba >> 8), (byte)lba, (byte)(count >> 16), (byte)(count >> 8), (byte)count, fields, subChannel, 0];

    /// <summary>MODE SENSE (10) of the CD capabilities page (0x2A), current values, the allocation length in bytes 7–8.</summary>
    internal static byte[] CapabilitiesCommand(int length) => [ModeSense10, 0x08, 0x2A, 0, 0, 0, 0, (byte)(length >> 8), (byte)length, 0];

    /// <summary>
    /// Whether a MODE SENSE (10) response of the capabilities page says the drive returns C2 error pointers: after the 8-byte mode parameter
    /// header (whose bytes 6–7 give the length of the block descriptors that follow it), byte 5 of the page, bit 4 ("C2 Pointers are supported").
    /// </summary>
    internal static bool SupportsErrorPointers(ReadOnlySpan<byte> response)
    {
        if (response.Length < 8) return false;
        int page = 8 + (response[6] << 8 | response[7]);
        return response.Length > page + 5 && (response[page] & 0x3F) == 0x2A && (response[page + 5] & 0x10) != 0;
    }

    /// <summary>True when the sense data says the drive has no disc (sense key 2, NOT READY, with additional sense code 0x3A).</summary>
    internal static bool NoDisc(ReadOnlySpan<byte> sense) => sense.Length >= 13 && (sense[2] & 0x0F) == 2 && sense[12] == 0x3A;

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

    // Sends a command that reads data. False when the drive refused it (a disc without CD-Text answers with CHECK CONDITION); a drive with
    // no disc answers with CHECK CONDITION too, and its sense data says so.
    private bool Scsi(ReadOnlySpan<byte> command, Span<byte> response)
    {
        Span<byte> sense = stackalloc byte[32];
        fixed (byte* cdb = command)
        fixed (byte* data = response)
        fixed (byte* senseData = sense)
        {
            SgIoHeader io = Request(cdb, command.Length, data, response.Length, senseData);
            if (SgIoIoctl(handle, SgIo, ref io) != 0) throw Failure("The drive did not take the command.");
            if (NoDisc(sense)) throw new IOException("There is no disc in the drive.");
            return Succeeded(io);
        }
    }

    public bool ReadSectors(int lba, int count, Span<byte> destination)
    {
        if (destination.Length < count * CddaDecoder.SectorBytes) throw new ArgumentException("The buffer is too small.", nameof(destination));
        for (int done = 0; done < count;)
        {
            int n = Math.Min(MaxSectorsPerCommand, count - done);
            if (!ReadCd(lba + done, n, UserData, 0, destination.Slice(done * CddaDecoder.SectorBytes, n * CddaDecoder.SectorBytes))) return false;
            done += n;
        }
        return true;
    }

    public bool ReadSectorsWithErrorPointers(int lba, int count, Span<byte> destination, Span<byte> errorPointers)
    {
        if (destination.Length < count * CddaDecoder.SectorBytes) throw new ArgumentException("The buffer is too small.", nameof(destination));
        if (errorPointers.Length < count * CdSector.ErrorPointerBytes) throw new ArgumentException("The buffer is too small.", nameof(errorPointers));
        this.errorPointers ??= ReadSupportsErrorPointers();
        if (this.errorPointers is null) return false;
        if (this.errorPointers == false) throw new NotSupportedException("The drive does not report C2 error pointers.");
        const int Stride = CddaDecoder.SectorBytes + CdSector.ErrorPointerBytes;
        byte[] buffer = extraBuffer ??= new byte[64 * 1024];
        for (int done = 0; done < count;)
        {
            int n = Math.Min(MaxErrorPointerSectorsPerCommand, count - done);
            if (!ReadCd(lba + done, n, UserDataAndC2, 0, buffer.AsSpan(0, n * Stride))) return false;
            CdSector.Split(buffer.AsSpan(0, n * Stride), CdSector.ErrorPointerBytes, destination[(done * CddaDecoder.SectorBytes)..],
                errorPointers[(done * CdSector.ErrorPointerBytes)..]);
            done += n;
        }
        return true;
    }

    public bool ReadSectorsWithSubChannel(int lba, int count, Span<byte> destination, Span<byte> subChannel)
    {
        if (destination.Length < count * CddaDecoder.SectorBytes) throw new ArgumentException("The buffer is too small.", nameof(destination));
        if (subChannel.Length < count * CdSector.SubChannelBytes) throw new ArgumentException("The buffer is too small.", nameof(subChannel));
        const int Stride = CddaDecoder.SectorBytes + CdSector.SubChannelBytes;
        byte[] buffer = extraBuffer ??= new byte[64 * 1024];
        for (int done = 0; done < count;)
        {
            int n = Math.Min(MaxSubChannelSectorsPerCommand, count - done);
            if (!ReadCd(lba + done, n, UserData, RawSubChannel, buffer.AsSpan(0, n * Stride))) return false;
            CdSector.Split(buffer.AsSpan(0, n * Stride), CdSector.SubChannelBytes, destination[(done * CddaDecoder.SectorBytes)..],
                subChannel[(done * CdSector.SubChannelBytes)..]);
            done += n;
        }
        return true;
    }

    // Whether the drive reports C2 errors, or null when it did not answer (the first command after a disc change can fail with UNIT
    // ATTENTION): asked twice, and asked again at the next read when both fail.
    private bool? ReadSupportsErrorPointers()
    {
        Span<byte> response = stackalloc byte[64];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            response.Clear();
            if (Scsi(CapabilitiesCommand(response.Length), response)) return SupportsErrorPointers(response);
        }
        return null;
    }

    // One READ CD of `count` sectors into `destination`, which holds exactly what the fields asked for give.
    private bool ReadCd(int lba, int count, byte fields, byte subChannel, Span<byte> destination)
    {
        Span<byte> command = stackalloc byte[12];
        Span<byte> sense = stackalloc byte[32];
        ReadCdCommand(lba, count, fields, subChannel).CopyTo(command);
        fixed (byte* cdb = command)
        fixed (byte* data = destination)
        fixed (byte* senseData = sense)
        {
            SgIoHeader io = Request(cdb, command.Length, data, destination.Length, senseData);
            io.Timeout = ReadTimeoutMs;
            if (SgIoIoctl(handle, SgIo, ref io) != 0) throw Failure("The drive did not take the read command.");
            if (NoDisc(sense)) throw new IOException("There is no disc in the drive.");
            return Succeeded(io) && io.Resid == 0;
        }
    }

    public void Dispose() => handle.Dispose();

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int TocHeaderIoctl(SafeFileHandle fd, nuint request, ref TocHeader argument);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int TocEntryIoctl(SafeFileHandle fd, nuint request, ref TocEntry argument);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenNative(string path, int flags);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int CloseNative(int fd);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int SgIoIoctl(SafeFileHandle fd, nuint request, ref SgIoHeader argument);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int SelectSpeed(SafeFileHandle fd, nuint request, nuint speed);
}
