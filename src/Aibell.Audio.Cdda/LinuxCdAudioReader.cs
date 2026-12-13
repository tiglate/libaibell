using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Aibell.Audio.Cdda;

/// <summary>Audio extraction on Linux with the kernel's <c>CDROMREADAUDIO</c> ioctl on the drive's device node (the user must be in the <c>cdrom</c> group).</summary>
internal sealed unsafe partial class LinuxCdAudioReader : ICdAudioReader
{
    private const uint CdromReadAudio = 0x530E;
    private const uint CdromSelectSpeed = 0x5322;
    private const uint CdromReadTocHeader = 0x5305;
    private const uint CdromReadTocEntry = 0x5306;
    private const byte CdromLeadOut = 0xAA;
    private const byte CdromLba = 0x01;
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
    private static partial int SelectSpeed(SafeFileHandle fd, nuint request, nuint speed);
}
