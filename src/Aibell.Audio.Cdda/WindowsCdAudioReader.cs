using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Aibell.Audio.Cdda;

/// <summary>
/// Audio extraction on Windows with <c>IOCTL_CDROM_RAW_READ</c> (CDDA track mode) on the drive's volume handle; the table of contents and CD-Text
/// come from <c>IOCTL_CDROM_READ_TOC_EX</c> and the media catalog number and ISRCs from <c>IOCTL_CDROM_READ_Q_CHANNEL</c> (ntddcdrm.h). The raw
/// sub-channel is read with the same raw read in <c>RawWithSubCode</c> mode, which returns each sector's audio followed by its 96 bytes of
/// P–W sub-channel. C2 error pointers are not read: the layout of the <c>RawWithC2</c> modes is not documented.
/// </summary>
internal sealed unsafe partial class WindowsCdAudioReader : ICdAudioReader
{
    // CTL_CODE(IOCTL_CDROM_BASE = 2, 0x000F, METHOD_OUT_DIRECT = 2, FILE_READ_ACCESS = 1)
    internal const uint IoctlCdromRawRead = (2u << 16) | (1u << 14) | (0x000Fu << 2) | 2u;
    // CTL_CODE(IOCTL_CDROM_BASE = 2, 0x0015, METHOD_BUFFERED = 0, FILE_READ_ACCESS = 1)
    internal const uint IoctlCdromReadTocEx = (2u << 16) | (1u << 14) | (0x0015u << 2);
    // CTL_CODE(IOCTL_CDROM_BASE = 2, 0x000B, METHOD_BUFFERED = 0, FILE_READ_ACCESS = 1)
    internal const uint IoctlCdromReadQChannel = (2u << 16) | (1u << 14) | (0x000Bu << 2);
    // CDROM_SUB_Q_DATA_FORMAT.Format: IOCTL_CDROM_MEDIA_CATALOG and IOCTL_CDROM_TRACK_ISRC.
    private const byte MediaCatalog = 0x02, TrackIsrc = 0x03;
    // sizeof(SUB_Q_CHANNEL_DATA): its largest members, SUB_Q_MEDIA_CATALOG_NUMBER and SUB_Q_TRACK_ISRC, are 24 bytes.
    private const int SubQBytes = 24;
    // CDROM_READ_TOC_EX: Format 5 (CDROM_READ_TOC_EX_FORMAT_CDTEXT), no MSF, session/track 0. The output is CDROM_TOC_CD_TEXT_DATA: the length,
    // two reserved bytes and 18-byte CDROM_TOC_CD_TEXT_DATA_BLOCKs, at most 8 blocks of 256 packs.
    private static ReadOnlySpan<byte> CdTextRequest => [0x05, 0, 0, 0];
    private const int MaxCdTextBytes = 4 + 8 * 256 * 18;
    // CDROM_READ_TOC_EX: Format 0 (CDROM_READ_TOC_EX_FORMAT_TOC) in the low four bits, Msf in the top bit (MSF addresses); SessionTrack 1.
    private static ReadOnlySpan<byte> TocRequest => [0x80, 1, 0, 0];
    // sizeof(CDROM_TOC): the length, first and last track, then 100 TRACK_DATA of 8 bytes.
    internal const int TocBytes = 4 + 100 * 8;
    private const int LeadOutTrack = 0xAA;
    private const int TrackModeCdda = 2;
    // TRACK_MODE_TYPE.RawWithSubCode: CD_RAW_SECTOR_WITH_SUBCODE_SIZE (2,448) bytes a sector.
    internal const int TrackModeRawWithSubCode = 5;
    private const int MaxSubChannelSectorsPerRead = 26;
    private const int ProvidedSectorBytes = 2048;
    private const uint GenericRead = 0x80000000;
    private const uint ShareReadWrite = 0x3;
    private const uint OpenExisting = 3;
    private const int ErrorNotReady = 21;
    private const int ErrorNoMediaInDrive = 1112;

    private readonly SafeFileHandle handle;
    private (int Track, string? Isrc) lastIsrc;

    public WindowsCdAudioReader(string driveLetter)
    {
        handle = CreateFile(@"\\.\" + driveLetter, GenericRead, ShareReadWrite, 0, OpenExisting, 0, 0);
        if (handle.IsInvalid) throw new IOException("The drive cannot be opened.", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
    }

    /// <summary><c>RAW_READ_INFO</c>: the disc offset is always counted in 2048-byte sectors, whatever is read.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct RawReadInfo
    {
        public long DiskOffset;
        public uint SectorCount;
        public int TrackMode;
    }

    public CdTableOfContents ReadTableOfContents()
    {
        byte* toc = stackalloc byte[TocBytes];
        fixed (byte* request = TocRequest)
        {
            if (!DeviceIoControl(handle, IoctlCdromReadTocEx, request, (uint)TocRequest.Length, toc, TocBytes, out uint returned, 0))
            {
                if (Marshal.GetLastPInvokeError() is ErrorNotReady or ErrorNoMediaInDrive) throw new IOException("There is no disc in the drive.");
                throw new IOException("The table of contents cannot be read.", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
            }
            return ParseToc(new ReadOnlySpan<byte>(toc, (int)Math.Min(returned, TocBytes)));
        }
    }

    /// <summary>
    /// Reads a <c>CDROM_TOC</c> (ntddcdrm.h): a two-byte length of what follows it, the first and last track, then one <c>TRACK_DATA</c> per
    /// track and one for the lead-out (track 0xAA): a reserved byte, the control (low nibble) and ADR bit fields, the track number, a reserved
    /// byte and the address. The length (big-endian) and the address (reserved, minute, second, frame) follow the TOC track descriptor of SCSI
    /// MMC, which the driver passes through; MSF 00:02:00 is sector 0.
    /// </summary>
    internal static CdTableOfContents ParseToc(ReadOnlySpan<byte> toc)
    {
        if (toc.Length < 4) throw new InvalidDataException("The table of contents is too short.");
        int length = Math.Min(toc.Length, 2 + (toc[0] << 8 | toc[1]));
        List<(int, int, int)> entries = [];
        int? leadOut = null;
        for (int at = 4; at + 8 <= length; at += 8)
        {
            ReadOnlySpan<byte> track = toc.Slice(at, 8);
            int lba = (track[5] * 60 + track[6]) * 75 + track[7] - 150;
            if (track[2] == LeadOutTrack) leadOut = lba;
            else entries.Add((track[2], track[1] & 0x0F, lba));
        }
        if (leadOut is null) throw new InvalidDataException("The table of contents has no lead-out.");
        return CdTableOfContents.Build(entries, leadOut.Value);
    }

    public string? ReadMediaCatalogNumber() => CdText.ReadAgreed(() => ReadQChannel(MediaCatalog, 0));

    public string? ReadIsrc(int track)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(track, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(track, 99);
        return CdText.ReadIsrc(t => ReadQChannel(TrackIsrc, (byte)t), track, ref lastIsrc);
    }

    // CDROM_SUB_Q_DATA_FORMAT in; SUB_Q_MEDIA_CATALOG_NUMBER or SUB_Q_TRACK_ISRC out, laid out as the READ SUB-CHANNEL response.
    private string? ReadQChannel(byte format, byte track)
    {
        byte* request = stackalloc byte[] { format, track };
        byte* response = stackalloc byte[SubQBytes];
        if (!DeviceIoControl(handle, IoctlCdromReadQChannel, request, 2, response, SubQBytes, out uint returned, 0))
        {
            if (Marshal.GetLastPInvokeError() is ErrorNotReady or ErrorNoMediaInDrive) throw new IOException("There is no disc in the drive.");
            return null;
        }
        return CdText.ParseSubChannel(new ReadOnlySpan<byte>(response, (int)Math.Min(returned, SubQBytes)), isrc: format == TrackIsrc);
    }

    public CdText? ReadCdText()
    {
        byte[] output = new byte[MaxCdTextBytes];
        fixed (byte* request = CdTextRequest)
        fixed (byte* pointer = output)
        {
            if (!DeviceIoControl(handle, IoctlCdromReadTocEx, request, (uint)CdTextRequest.Length, pointer, (uint)output.Length, out uint returned, 0))
            {
                if (Marshal.GetLastPInvokeError() is ErrorNotReady or ErrorNoMediaInDrive) throw new IOException("There is no disc in the drive.");
                // A disc without CD-Text makes the drive refuse the request.
                return null;
            }
            return CdText.Parse(output.AsSpan(0, (int)Math.Min(returned, (uint)output.Length)));
        }
    }

    public bool ReadSectors(int lba, int count, Span<byte> destination)
    {
        uint size = (uint)(count * CddaDecoder.SectorBytes);
        if (destination.Length < size) throw new ArgumentException("The buffer is too small.", nameof(destination));
        RawReadInfo info = new() { DiskOffset = (long)lba * ProvidedSectorBytes, SectorCount = (uint)count, TrackMode = TrackModeCdda };
        fixed (byte* pointer = destination)
        {
            if (DeviceIoControl(handle, IoctlCdromRawRead, &info, (uint)sizeof(RawReadInfo), pointer, size, out uint returned, 0) && returned == size) return true;
        }
        if (Marshal.GetLastPInvokeError() is ErrorNotReady or ErrorNoMediaInDrive) throw new IOException("There is no disc in the drive.");
        return false;
    }

    public bool ReadSectorsWithSubChannel(int lba, int count, Span<byte> destination, Span<byte> subChannel)
    {
        if (destination.Length < count * CddaDecoder.SectorBytes) throw new ArgumentException("The buffer is too small.", nameof(destination));
        if (subChannel.Length < count * CdSector.SubChannelBytes) throw new ArgumentException("The buffer is too small.", nameof(subChannel));
        const int Stride = CddaDecoder.SectorBytes + CdSector.SubChannelBytes;
        byte[] buffer = new byte[MaxSubChannelSectorsPerRead * Stride];
        for (int done = 0; done < count;)
        {
            int n = Math.Min(MaxSubChannelSectorsPerRead, count - done);
            uint size = (uint)(n * Stride);
            RawReadInfo info = new() { DiskOffset = (long)(lba + done) * ProvidedSectorBytes, SectorCount = (uint)n, TrackMode = TrackModeRawWithSubCode };
            fixed (byte* pointer = buffer)
            {
                if (!DeviceIoControl(handle, IoctlCdromRawRead, &info, (uint)sizeof(RawReadInfo), pointer, size, out uint returned, 0) || returned != size)
                {
                    if (Marshal.GetLastPInvokeError() is ErrorNotReady or ErrorNoMediaInDrive) throw new IOException("There is no disc in the drive.");
                    return false;
                }
            }
            CdSector.Split(buffer.AsSpan(0, (int)size), CdSector.SubChannelBytes, destination[(done * CddaDecoder.SectorBytes)..],
                subChannel[(done * CdSector.SubChannelBytes)..]);
            done += n;
        }
        return true;
    }

    public void Dispose() => handle.Dispose();

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string fileName, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, byte* input, uint inputSize, byte* output, uint outputSize, out uint returned, nint overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, RawReadInfo* input, uint inputSize, byte* output, uint outputSize, out uint returned, nint overlapped);
}
