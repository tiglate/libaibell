using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Aibell.Audio.Cdda;

/// <summary>Audio extraction on Windows with <c>IOCTL_CDROM_RAW_READ</c> (CDDA track mode) on the drive's volume handle.</summary>
internal sealed unsafe partial class WindowsCdAudioReader : ICdAudioReader
{
    // CTL_CODE(IOCTL_CDROM_BASE = 2, 0x000F, METHOD_OUT_DIRECT = 2, FILE_READ_ACCESS = 1)
    internal const uint IoctlCdromRawRead = (2u << 16) | (1u << 14) | (0x000Fu << 2) | 2u;
    // CTL_CODE(IOCTL_CDROM_BASE = 2, 0x0015, METHOD_BUFFERED = 0, FILE_READ_ACCESS = 1)
    internal const uint IoctlCdromReadTocEx = (2u << 16) | (1u << 14) | (0x0015u << 2);
    // CDROM_READ_TOC_EX: Format 0 (CDROM_READ_TOC_EX_FORMAT_TOC) in the low four bits, Msf in the top bit (MSF addresses); SessionTrack 1.
    private static ReadOnlySpan<byte> TocRequest => [0x80, 1, 0, 0];
    // sizeof(CDROM_TOC): the length, first and last track, then 100 TRACK_DATA of 8 bytes.
    internal const int TocBytes = 4 + 100 * 8;
    private const int LeadOutTrack = 0xAA;
    private const int TrackModeCdda = 2;
    private const int ProvidedSectorBytes = 2048;
    private const uint GenericRead = 0x80000000;
    private const uint ShareReadWrite = 0x3;
    private const uint OpenExisting = 3;
    private const int ErrorNotReady = 21;
    private const int ErrorNoMediaInDrive = 1112;

    private readonly SafeFileHandle handle;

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
