using System.Text;

namespace Aibell.Archive.Rar;

/// <summary>One file or directory of a RAR archive.</summary>
public sealed class RarEntry
{
    internal RarEntry()
    {
    }

    /// <summary>Path inside the archive, with <c>/</c> separators.</summary>
    public string Name { get; internal set; } = "";

    /// <summary>Unpacked size in bytes.</summary>
    public long Size { get; internal set; }

    /// <summary>Size of the compressed data in bytes (of all its parts, for a file split over volumes).</summary>
    public long PackedSize { get; internal set; }

    /// <summary>True for a directory entry, which has no data to extract.</summary>
    public bool IsDirectory { get; internal set; }

    /// <summary>The modification time stored in the archive (RAR 4.x DOS times are local time); null when it stores none.</summary>
    public DateTime? Modified { get; internal set; }

    /// <summary>The CRC-32 of the unpacked data, when the archive stores one.</summary>
    public uint? Crc32 { get; internal set; }

    internal int Index { get; set; }

    internal int DataOffset { get; set; }

    internal bool IsStored { get; set; }

    /// <summary>True for a file that continues the dictionary of the files before it (solid archives).</summary>
    internal bool ContinuesSolid { get; set; }

    internal bool IsRar5 { get; set; }

    internal int UnpackVersion { get; set; }

    /// <summary>True for a RAR 5 file compressed with algorithm version 1, whose code tables have 80 distance slots instead of 64.</summary>
    internal bool HasLargeDistanceTable { get; set; }

    /// <summary>True for a file whose data is encrypted: extracting it needs a password (see <see cref="RarArchive.Extract(RarEntry, string?)"/>).</summary>
    public bool IsEncrypted { get; internal set; }

    /// <summary>True for a file of a RAR 1.3/1.4 archive, whose checksum is <see cref="Checksum16"/> and whose cipher is the RAR 1.3 one.</summary>
    internal bool IsRar13 { get; set; }

    /// <summary>The 16-bit checksum of the unpacked data of a RAR 1.3/1.4 file (these archives store no CRC-32).</summary>
    internal ushort? Checksum16 { get; set; }

    /// <summary>True while the file's data goes on in a volume that has not been read (a missing volume).</summary>
    internal bool IsSplit { get; set; }

    /// <summary>The bytes <see cref="DataOffset"/> points into: the file's volume, or the parts of a split file joined.</summary>
    internal byte[] Data { get; set; } = [];

    // The parts of a file split over volumes, while its later parts are read.
    internal List<byte[]>? Parts { get; set; }

    internal long DictionarySize { get; set; }
}

/// <summary>
/// Reads RAR archives (the 1.3/1.4 format, the 1.5-4.x format and RAR 5.0) in memory: stored files and files compressed with the RAR 1.3-1.5,
/// 2.x (including its audio mode), 3.x/4.x and 5.0 algorithms (and RAR 7.0's version 1), including solid archives and multi-volume sets (a file split over volumes is joined
/// back; see <see cref="VolumeName"/>). An instance is not thread-safe (it keeps the decoder state of the solid chain). Files encrypted with the
/// RAR 1.3/1.4 cipher are extracted with a password; other encrypted entries and encrypted headers are refused with
/// <see cref="NotSupportedException"/>. Damaged data raises <see cref="InvalidDataException"/>.
/// </summary>
/// <example>
/// <code language="csharp">
/// using FileStream file = File.OpenRead("set.part1.rar");
/// RarArchive archive = RarArchive.Open(file);
/// foreach (RarEntry entry in archive.Entries)
/// {
///     if (!entry.IsDirectory) File.WriteAllBytes(Path.GetFileName(entry.Name), archive.Extract(entry));
/// }
/// </code>
/// </example>
public sealed class RarArchive
{
    /// <summary>The largest archive read (into memory), all volumes together; a larger one is an <see cref="InvalidDataException"/>.</summary>
    public const long MaxArchiveBytes = 1L << 30;

    /// <summary>The largest file unpacked (into memory).</summary>
    public const long MaxEntryBytes = 1L << 29;

    private static readonly byte[] Signature13 = [0x52, 0x45, 0x7E, 0x5E];
    private static readonly byte[] Signature4 = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00];
    private static readonly byte[] Signature5 = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00];
    private const int MaxSfxScan = 1 << 20;
    private const int MaxWindow = 1 << 28;
    private const int MaxVolumes = 10000;
    private const int Rar13FileHeader = 21;

    // The volume whose headers are being read; entries keep their own (RarEntry.Data).
    private byte[] data;
    private readonly List<RarEntry> entries = [];
    private RarEntry? pending;
    private int volume;
    private Rar3Decoder? decoder3;
    private Rar5Decoder? decoder5;
    private Rar15Decoder? decoder15;
    private Rar20Decoder? decoder20;
    private int decoderNext = -1;
    private int windowSize;

    private RarArchive(byte[] data) => this.data = data;

    /// <summary>The files and directories of the archive, in archive order.</summary>
    public IReadOnlyList<RarEntry> Entries => entries;

    /// <summary>True when the stream starts a RAR archive (after an optional self-extractor stub).</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) =>
        head.StartsWith(Signature4) || head.StartsWith(Signature5) || head.Length >= 7 && head.StartsWith(Signature13) && (head[4] | head[5] << 8) >= 7;

    /// <summary>
    /// Reads an archive. The later volumes of a set are opened next to a local file (a <see cref="FileStream"/>) by <see cref="VolumeName"/>;
    /// from another stream only the first volume is read.
    /// </summary>
    /// <param name="stream">The first volume. It is read to its end and not disposed.</param>
    /// <returns>The archive, with its entries listed.</returns>
    /// <exception cref="InvalidDataException">The data is not a RAR archive, is damaged, or is larger than <see cref="MaxArchiveBytes"/>.</exception>
    /// <exception cref="NotSupportedException">The headers are encrypted.</exception>
    public static RarArchive Open(Stream stream) =>
        Open(stream, stream is FileStream { Name: { } name } && Path.IsPathRooted(name) ? index => OpenVolumeFile(name, index) : null);

    /// <summary>
    /// Reads an archive whose later volumes <paramref name="openVolume"/> opens by index (1 for the second volume), returning null for a volume
    /// that is not there: the files that go on in it are listed but cannot be extracted. The streams it returns are disposed here.
    /// </summary>
    /// <param name="stream">The first volume. It is read to its end and not disposed.</param>
    /// <param name="openVolume">Opens a later volume by index, or returns null when it is missing; null to read the first volume only.</param>
    /// <returns>The archive, with its entries listed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The data is not a RAR archive, is damaged, or is larger than <see cref="MaxArchiveBytes"/>.</exception>
    /// <exception cref="NotSupportedException">The headers are encrypted.</exception>
    public static RarArchive Open(Stream stream, Func<int, Stream?>? openVolume)
    {
        ArgumentNullException.ThrowIfNull(stream);
        long total = 0;
        var archive = new RarArchive(ReadAll(stream, ref total));
        archive.ReadHeaders(index =>
        {
            using Stream? next = openVolume?.Invoke(index);
            return next is null ? null : ReadAll(next, ref total);
        });
        return archive;
    }

    /// <summary>Reads a single-volume archive that is already in memory; the array is used as it is, not copied.</summary>
    /// <param name="bytes">The whole archive.</param>
    /// <returns>The archive, with its entries listed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bytes"/> is null.</exception>
    /// <exception cref="InvalidDataException">The data is not a RAR archive or is damaged.</exception>
    /// <exception cref="NotSupportedException">The headers are encrypted.</exception>
    public static RarArchive Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var archive = new RarArchive(bytes);
        archive.ReadHeaders(_ => null);
        return archive;
    }

    /// <summary>
    /// The file name of volume <paramref name="index"/> (0 for the first) of the set that <paramref name="firstVolume"/> starts: the RAR 3.0 and
    /// later naming, <c>name.part1.rar</c>, <c>name.part2.rar</c> (as many digits as the first has), or else the older one, <c>name.rar</c>,
    /// <c>name.r00</c> to <c>name.r99</c>, then <c>name.s00</c> on. The extension needs not be <c>.rar</c> (RSN sets are <c>.rsn</c>).
    /// </summary>
    public static string VolumeName(string firstVolume, int index)
    {
        ArgumentException.ThrowIfNullOrEmpty(firstVolume);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if (index == 0) return firstVolume;
        string extension = Path.GetExtension(firstVolume);
        string stem = firstVolume[..^extension.Length];
        int dot = stem.LastIndexOf('.');
        if (dot >= 0 && dot > stem.LastIndexOfAny(['/', '\\']) && stem.Length - dot > 5 && stem.AsSpan(dot + 1, 4).Equals("part", StringComparison.OrdinalIgnoreCase)
            && stem.AsSpan(dot + 5).IndexOfAnyExceptInRange('0', '9') < 0 && int.TryParse(stem.AsSpan(dot + 5), out int first))
        {
            int digits = stem.Length - dot - 5;
            return stem[..(dot + 5)] + (first + index).ToString(new string('0', digits), System.Globalization.CultureInfo.InvariantCulture) + extension;
        }
        int number = index - 1;
        bool upper = extension.Length > 1 && char.IsUpper(extension[1]);
        char letter = (char)((upper ? 'R' : 'r') + number / 100);
        return stem + "." + letter + (number % 100).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static FileStream? OpenVolumeFile(string first, int index)
    {
        string path = VolumeName(first, index);
        return File.Exists(path) ? File.OpenRead(path) : null;
    }

    private static byte[] ReadAll(Stream stream, ref long total)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            total += read;
            if (total > MaxArchiveBytes) throw new InvalidDataException("The RAR archive is too large.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    // --- Headers --------------------------------------------------------------------------------------------------------------

    private void ReadHeaders(Func<int, byte[]?> nextVolume)
    {
        Format first = Format.Rar4;
        for (volume = 0; ; volume++)
        {
            int start = FindSignature(out Format format);
            if (volume == 0) first = format;
            else if (format != first) throw new InvalidDataException("A volume of the RAR set has another format.");
            bool more = format switch
            {
                Format.Rar5 => ReadRar5(start + Signature5.Length),
                Format.Rar13 => ReadRar13(start),
                _ => ReadRar4(start + Signature4.Length),
            };
            if (!more || volume >= MaxVolumes || nextVolume(volume + 1) is not { } next) break;
            data = next;
        }

        long total = 0;
        foreach (RarEntry entry in entries)
        {
            if (!entry.IsStored && !entry.IsDirectory) total += entry.Size;
        }
        long dictionary = entries.Where(e => !e.IsStored && !e.IsDirectory).Select(e => e.DictionarySize).DefaultIfEmpty(1 << 16).Max();
        long wanted = Math.Min(total, dictionary);
        int size = 1 << 16;
        while (size < wanted && size < MaxWindow) size <<= 1;
        windowSize = size;
    }

    private enum Format
    {
        Rar13,
        Rar4,
        Rar5,
    }

    private int FindSignature(out Format format)
    {
        int limit = Math.Min(data.Length, MaxSfxScan + Signature5.Length);
        for (int i = 0; i + Signature4.Length <= limit; i++)
        {
            if (data[i] != 0x52) continue;
            if (data.AsSpan(i).StartsWith(Signature13) && IsRar13Start(i))
            {
                format = Format.Rar13;
                return i;
            }
            if (!data.AsSpan(i).StartsWith(Signature4.AsSpan(0, 6))) continue;
            if (i + 8 <= data.Length && data.AsSpan(i).StartsWith(Signature5))
            {
                format = Format.Rar5;
                return i;
            }
            if (data[i + 6] == 0)
            {
                format = Format.Rar4;
                return i;
            }
        }
        throw new InvalidDataException("This is not a RAR archive.");
    }

    // The four signature bytes could occur by chance in a self-extractor stub: the archive header must fit, and so must the first file
    // header, if there is one, with a known method.
    private bool IsRar13Start(int start)
    {
        if (start + 7 > data.Length) return false;
        int headerLength = U16(start + 4);
        if (headerLength < 7 || start + headerLength > data.Length) return false;
        int file = start + headerLength;
        if (file == data.Length) return true;
        if (file + Rar13FileHeader > data.Length) return false;
        int headerSize = U16(file + 10), nameSize = data[file + 19], method = data[file + 20];
        return headerSize >= Rar13FileHeader + nameSize && file + headerSize <= data.Length && method <= 5;
    }

    // Reads one volume of a RAR 1.3/1.4 archive: the archive header (signature, its own length, flags), then file headers each followed by
    // the file's data, up to the end of the data; true when the archive goes on in another volume.
    private bool ReadRar13(int start)
    {
        int headerLength = U16(start + 4);
        int archiveFlags = data[start + 6];
        bool volumeSet = (archiveFlags & 0x01) != 0, solid = (archiveFlags & 0x08) != 0;
        int position = start + headerLength;
        while (position + Rar13FileHeader <= data.Length)
        {
            long packSize = U32(position);
            long unpSize = U32(position + 4);
            ushort checksum = U16(position + 8);
            int headerSize = U16(position + 10);
            uint dosTime = U32(position + 12);
            int attributes = data[position + 16];
            int fileFlags = data[position + 17];
            int version = data[position + 18];
            int nameSize = data[position + 19];
            int method = data[position + 20];
            if (headerSize < Rar13FileHeader + nameSize || position + headerSize > data.Length) throw new InvalidDataException("A RAR header is damaged or truncated.");
            bool directory = (attributes & 0x10) != 0;

            var entry = new RarEntry
            {
                Index = entries.Count,
                Name = Encoding.Latin1.GetString(data, position + Rar13FileHeader, nameSize).Replace('\\', '/'),
                Size = unpSize,
                PackedSize = packSize,
                IsDirectory = directory,
                Modified = DosTime(dosTime),
                Checksum16 = checksum,
                DataOffset = position + headerSize,
                IsStored = method == 0,
                ContinuesSolid = solid,
                IsRar13 = true,
                // Version byte 2 is the RAR 1.3 algorithm; other values mark one this reader does not know.
                UnpackVersion = version == 2 ? 13 : 10,
                IsEncrypted = (fileFlags & 0x04) != 0,
                DictionarySize = directory ? 0 : 0x10000,
            };
            if (entry.DataOffset + packSize > data.Length) throw new InvalidDataException("A RAR file is truncated.");
            AddPart(entry, (fileFlags & 0x01) != 0, (fileFlags & 0x02) != 0);
            position = entry.DataOffset + (int)packSize;
        }
        return volumeSet && pending is not null;
    }

    private ushort U16(int offset) => (ushort)(data[offset] | data[offset + 1] << 8);

    private uint U32(int offset) => BitConverter.ToUInt32(data, offset);

    // Reads the headers of one volume; true when the archive goes on in another.
    private bool ReadRar4(int position)
    {
        bool sawMain = false, volumeSet = false;
        while (position + 7 <= data.Length)
        {
            int crc = U16(position);
            int type = data[position + 2];
            int flags = U16(position + 3);
            int headerSize = U16(position + 5);
            if (headerSize < 7 || position + headerSize > data.Length) throw new InvalidDataException("A RAR header is damaged or truncated.");
            long addSize = 0;
            if ((flags & 0x8000) != 0)
            {
                if (headerSize < 11) throw new InvalidDataException("A RAR header is damaged.");
                addSize = U32(position + 7);
            }
            if ((RarCrc32.Compute(data.AsSpan(position + 2, CheckedLength4(position, type, flags, headerSize, addSize) - 2)) & 0xFFFF) != crc)
                throw new InvalidDataException("A RAR header checksum is wrong.");

            switch (type)
            {
                case 0x73:
                    if ((flags & 0x80) != 0) throw new NotSupportedException("RAR archives with encrypted headers are not supported.");
                    sawMain = true;
                    volumeSet = (flags & 0x01) != 0;
                    break;
                case 0x74:
                    if (!sawMain) throw new InvalidDataException("A RAR file header precedes the archive header.");
                    position += headerSize + (int)Math.Min(ReadFileHeader4(position, flags, headerSize), int.MaxValue / 2);
                    continue;
                case 0x7B:
                    // The end of the volume: flag 1 says another volume follows.
                    return (flags & 0x01) != 0;
            }
            position += headerSize + (int)Math.Min(addSize, int.MaxValue / 2);
        }
        // An old volume without an end header goes on while its last file does.
        return volumeSet && pending is not null;
    }

    // How many bytes of a block, from its start, its header checksum covers. Archives before RAR 2.9 embed comments in headers and leave them
    // out of the checksum: the main header's comment follows its 13 fixed bytes, a file comment follows the name. An old service block (0x77,
    // such as a Unix owner) is checked together with its data.
    private int CheckedLength4(int position, int type, int flags, int headerSize, long addSize)
    {
        const int MainFixed = 13, FileFixed = 32;
        switch (type)
        {
            case 0x73 when (flags & 0x02) != 0:
                return Math.Min(headerSize, MainFixed);
            case 0x74 when (flags & 0x08) != 0 && headerSize >= FileFixed:
                int nameEnd = FileFixed + ((flags & 0x100) != 0 ? 8 : 0) + U16(position + 26);
                return Math.Min(headerSize, nameEnd);
            case 0x77 when position + headerSize + addSize <= data.Length:
                return headerSize + (int)addSize;
            default:
                return headerSize;
        }
    }

    // Reads a file header; the size of the data after it.
    private long ReadFileHeader4(int position, int flags, int headerSize)
    {
        int p = position + 7;
        if (headerSize < 32) throw new InvalidDataException("A RAR file header is too short.");
        long packSize = U32(p);
        long unpSize = U32(p + 4);
        int hostOs = data[p + 8];
        uint fileCrc = U32(p + 9);
        uint dosTime = U32(p + 13);
        int version = data[p + 17];
        int method = data[p + 18];
        int nameSize = U16(p + 19);
        p += 25;
        if ((flags & 0x100) != 0)
        {
            if (p + 8 > position + headerSize) throw new InvalidDataException("A RAR file header is damaged.");
            packSize |= (long)U32(p) << 32;
            unpSize |= (long)U32(p + 4) << 32;
            p += 8;
        }
        if (p + nameSize > position + headerSize) throw new InvalidDataException("A RAR file name is damaged.");
        string name = DecodeName(data.AsSpan(p, nameSize), (flags & 0x200) != 0);
        _ = hostOs;

        var entry = new RarEntry
        {
            Index = entries.Count,
            Name = name.Replace('\\', '/'),
            Size = unpSize,
            PackedSize = packSize,
            IsDirectory = (flags & 0xE0) == 0xE0,
            Modified = DosTime(dosTime),
            Crc32 = fileCrc,
            DataOffset = position + headerSize,
            IsStored = method == 0x30,
            ContinuesSolid = (flags & 0x10) != 0,
            UnpackVersion = version,
            IsEncrypted = (flags & 0x04) != 0,
            DictionarySize = (flags & 0xE0) == 0xE0 ? 0 : 0x10000L << (flags >> 5 & 7)
        };
        if (packSize < 0 || unpSize < 0 || entry.DataOffset + packSize > data.Length) throw new InvalidDataException("A RAR file is truncated.");
        AddPart(entry, (flags & 0x01) != 0, (flags & 0x02) != 0);
        return packSize;
    }

    // Adds a file header to the entries: a whole file, the first part of a split file, or a later part, whose data is joined to the earlier
    // parts. Every part's header repeats the file's sizes; the CRC of a part that is not the last covers that part's packed data only, so the
    // file's CRC is the last part's.
    private void AddPart(RarEntry entry, bool splitBefore, bool splitAfter)
    {
        byte[] part = splitBefore || splitAfter ? data.AsSpan(entry.DataOffset, (int)entry.PackedSize).ToArray() : [];
        if (splitBefore)
        {
            if (pending is null)
            {
                if (volume == 0) throw new InvalidDataException("This is not the first volume of the RAR set.");
                throw new InvalidDataException($"The RAR volumes are out of order: '{entry.Name}' goes on from a volume before.");
            }
            if (!pending.Name.Equals(entry.Name, StringComparison.Ordinal))
                throw new InvalidDataException($"The RAR volumes are out of order: '{pending.Name}' goes on with '{entry.Name}'.");
            pending.Parts!.Add(part);
            if (splitAfter) return;
            pending.Crc32 = entry.Crc32;
            pending.Checksum16 = entry.Checksum16;
            pending.IsEncrypted |= entry.IsEncrypted;
            byte[] joined = new byte[pending.Parts.Sum(p => (long)p.Length) is var length and <= int.MaxValue ? (int)length
                : throw new NotSupportedException("The RAR file is too large to unpack in memory.")];
            int offset = 0;
            foreach (byte[] piece in pending.Parts)
            {
                piece.CopyTo(joined, offset);
                offset += piece.Length;
            }
            pending.Data = joined;
            pending.DataOffset = 0;
            pending.PackedSize = joined.Length;
            pending.Parts = null;
            pending.IsSplit = false;
            pending = null;
            return;
        }
        if (pending is not null) throw new InvalidDataException($"The RAR volumes are out of order: '{pending.Name}' does not go on.");
        entry.Data = data;
        if (splitAfter)
        {
            entry.Parts = [part];
            entry.IsSplit = true;
            entry.Crc32 = null;
            entry.Checksum16 = null;
            pending = entry;
        }
        entries.Add(entry);
    }

    private static string DecodeName(ReadOnlySpan<byte> raw, bool unicode)
    {
        int zero = raw.IndexOf((byte)0);
        if (!unicode) return Encoding.Latin1.GetString(zero >= 0 ? raw[..zero] : raw);
        if (zero < 0) return Encoding.UTF8.GetString(raw);

        // "OEM name", a zero byte, then the Unicode form coded against the OEM bytes.
        ReadOnlySpan<byte> oem = raw[..zero];
        int offset = zero + 1;
        int end = raw.Length;
        int high = offset >= end ? 0 : raw[offset++];
        int flagBits = 0, flagByte = 0;
        var result = new StringBuilder();
        while (offset < end)
        {
            if (flagBits == 0)
            {
                flagByte = raw[offset++];
                flagBits = 8;
            }
            flagBits -= 2;
            switch (flagByte >> flagBits & 3)
            {
                case 0:
                    if (offset >= end) continue;
                    result.Append((char)raw[offset++]);
                    break;
                case 1:
                    if (offset >= end) continue;
                    result.Append((char)(high << 8 | raw[offset++]));
                    break;
                case 2:
                    if (offset + 1 >= end)
                    {
                        offset = end;
                        continue;
                    }
                    result.Append((char)(raw[offset + 1] << 8 | raw[offset]));
                    offset += 2;
                    break;
                default:
                    {
                        if (offset >= end) continue;
                        int length = raw[offset++];
                        int extra = 0, highByte = 0;
                        if ((length & 0x80) != 0)
                        {
                            if (offset >= end) continue;
                            extra = raw[offset++];
                            highByte = high;
                        }
                        length = (length & 0x7F) + 2;
                        while (length-- > 0)
                        {
                            int index = result.Length;
                            int oemByte = index < oem.Length ? oem[index] : 0;
                            result.Append((char)(highByte << 8 | oemByte + extra & 0xFF));
                        }
                        break;
                    }
            }
        }
        return result.ToString();
    }

    private static DateTime? DosTime(uint value)
    {
        try
        {
            int seconds = 2 * (int)(value & 0x1F), minutes = (int)(value >> 5 & 0x3F), hours = (int)(value >> 11 & 0x1F);
            int day = (int)(value >> 16 & 0x1F), month = (int)(value >> 21 & 0x0F), year = (int)(value >> 25 & 0x7F) + 1980;
            return new DateTime(year, month, day, hours, minutes, seconds, DateTimeKind.Local);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private int ReadVint(ref int position, int end)
    {
        long value = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            if (position >= end) throw new InvalidDataException("A RAR header is truncated.");
            byte b = data[position++];
            value |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return (int)Math.Min(value, int.MaxValue);
        }
        throw new InvalidDataException("A RAR number is too long.");
    }

    private long ReadVint64(ref int position, int end)
    {
        long value = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            if (position >= end) throw new InvalidDataException("A RAR header is truncated.");
            byte b = data[position++];
            if (shift < 63) value |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }
        throw new InvalidDataException("A RAR number is too long.");
    }

    // Reads the headers of one volume; true when the archive goes on in another.
    private bool ReadRar5(int position)
    {
        while (position + 7 <= data.Length)
        {
            uint crc = U32(position);
            int p = position + 4;
            int sizeStart = p;
            int size = ReadVint(ref p, data.Length);
            int bodyStart = p;
            long headerEnd = (long)bodyStart + size;
            if (size < 2 || headerEnd > data.Length) throw new InvalidDataException("A RAR header is damaged or truncated.");
            if (RarCrc32.Compute(data.AsSpan(sizeStart, (int)(headerEnd - sizeStart))) != crc) throw new InvalidDataException("A RAR header checksum is wrong.");
            int end = (int)headerEnd;
            int type = ReadVint(ref p, end);
            int flags = ReadVint(ref p, end);
            int extraSize = (flags & 1) != 0 ? ReadVint(ref p, end) : 0;
            long dataSize = (flags & 2) != 0 ? ReadVint64(ref p, end) : 0;

            switch (type)
            {
                case 4:
                    throw new NotSupportedException("RAR archives with encrypted headers are not supported.");
                case 5:
                    // The end of the volume: flag 1 says another volume follows.
                    return (ReadVint(ref p, end) & 0x01) != 0;
                case 2:
                    ReadFileHeader5(p, end - extraSize, flags, dataSize, end);
                    break;
            }
            long next = headerEnd + dataSize;
            if (next > data.Length) throw new InvalidDataException("A RAR file is truncated.");
            position = (int)next;
        }
        return false;
    }

    private void ReadFileHeader5(int p, int end, int headerFlags, long dataSize, int dataStart)
    {
        int fileFlags = ReadVint(ref p, end);
        long unpackedSize = ReadVint64(ref p, end);
        ReadVint64(ref p, end);
        DateTime? modified = null;
        if ((fileFlags & 0x02) != 0)
        {
            if (p + 4 > end) throw new InvalidDataException("A RAR header is truncated.");
            modified = DateTimeOffset.FromUnixTimeSeconds(U32(p)).UtcDateTime;
            p += 4;
        }
        uint? crc = null;
        if ((fileFlags & 0x04) != 0)
        {
            if (p + 4 > end) throw new InvalidDataException("A RAR header is truncated.");
            crc = U32(p);
            p += 4;
        }
        int info = ReadVint(ref p, end);
        ReadVint(ref p, end);
        int nameLength = ReadVint(ref p, end);
        if (nameLength == 0 || p + nameLength > end) throw new InvalidDataException("A RAR file name is damaged.");
        string name = Encoding.UTF8.GetString(data, p, nameLength);

        // Compression information: algorithm version (bits 0-5), solid (6), method (7-9), dictionary exponent (10-14). Version 1 adds a
        // dictionary fraction (15-19) and, with bit 20, keeps the version 0 algorithm while using the version 1 dictionary size.
        int version = info & 0x3F;
        int method = info >> 7 & 7;
        int dictionaryShift = info >> 10 & 31;
        int dictionaryFraction = version == 1 ? info >> 15 & 31 : 0;
        bool versionZeroAlgorithm = (info & 0x100000) != 0;
        long dictionaryBase = 0x20000L << dictionaryShift;
        bool directory = (fileFlags & 1) != 0;
        var entry = new RarEntry
        {
            Index = entries.Count,
            Name = name.Replace('\\', '/'),
            Size = unpackedSize,
            PackedSize = dataSize,
            IsDirectory = directory,
            Modified = modified,
            Crc32 = crc,
            DataOffset = dataStart,
            IsStored = method == 0,
            ContinuesSolid = (info & 0x40) != 0,
            IsRar5 = true,
            UnpackVersion = version,
            HasLargeDistanceTable = version == 1 && !versionZeroAlgorithm,
            DictionarySize = directory ? 0 : dictionaryBase + dictionaryBase * dictionaryFraction / 32
        };
        if ((fileFlags & 0x08) != 0) throw new NotSupportedException("RAR files of unknown size are not supported.");
        if (dataSize < 0 || (long)dataStart + dataSize > data.Length) throw new InvalidDataException("A RAR file is truncated.");
        entry.IsEncrypted = HasRecord5(end, dataStart, 0x01);
        AddPart(entry, (headerFlags & 0x08) != 0, (headerFlags & 0x10) != 0);
    }

    // Whether the extra area of a RAR 5 header (from extraStart to end) holds a record of the type (1: the file is encrypted).
    private bool HasRecord5(int extraStart, int end, int wanted)
    {
        int p = extraStart;
        while (p < end)
        {
            int size = ReadVint(ref p, end);
            int recordEnd = p + size;
            if (size < 1 || recordEnd > end) return false;
            if (ReadVint(ref p, recordEnd) == wanted) return true;
            p = recordEnd;
        }
        return false;
    }

    // --- Extraction -----------------------------------------------------------------------------------------------------------

    /// <summary>Unpacks one entry. Files of a solid archive are decoded from the first file of their chain unless the previous file was just decoded.</summary>
    /// <param name="entry">An entry of this archive's <see cref="Entries"/>.</param>
    /// <returns>The unpacked bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <exception cref="ArgumentException">The entry belongs to another archive.</exception>
    /// <exception cref="RarPasswordException">The entry is encrypted with the RAR 1.3/1.4 cipher (see <see cref="Extract(RarEntry, string?)"/>).</exception>
    /// <exception cref="NotSupportedException">The entry is encrypted with another cipher, uses a compression version this library does not decode, or is larger than <see cref="MaxEntryBytes"/>.</exception>
    /// <exception cref="InvalidDataException">The data is damaged, its checksum does not match, or it goes on in a volume that is missing.</exception>
    public byte[] Extract(RarEntry entry) => Extract(entry, null);

    /// <summary>
    /// Unpacks one entry, decrypting it with <paramref name="password"/> when it is encrypted. Only the RAR 1.3/1.4 cipher is supported; its
    /// password is taken one byte per character (Latin-1), and it has no check value, so a wrong password shows only as data that fails its
    /// checksum. The files of a solid chain decoded before this one use the same password.
    /// </summary>
    /// <param name="entry">An entry of this archive's <see cref="Entries"/>.</param>
    /// <param name="password">The password; null when there is none. It is ignored for entries that are not encrypted.</param>
    /// <returns>The unpacked bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <exception cref="ArgumentException">The entry belongs to another archive.</exception>
    /// <exception cref="RarPasswordException">The entry is encrypted and <paramref name="password"/> is null, or the password is wrong (or the data damaged).</exception>
    /// <exception cref="NotSupportedException">The entry is encrypted with another cipher than RAR 1.3/1.4's, uses a compression version this library does not decode, or is larger than <see cref="MaxEntryBytes"/>.</exception>
    /// <exception cref="InvalidDataException">The data is damaged, its checksum does not match, or it goes on in a volume that is missing.</exception>
    /// <example>
    /// <code language="csharp">
    /// RarArchive archive = RarArchive.Open(File.OpenRead("OLD.RAR"));
    /// RarEntry entry = archive.Entries[0];
    /// byte[] data = entry.IsEncrypted ? archive.Extract(entry, "password") : archive.Extract(entry);
    /// </code>
    /// </example>
    public byte[] Extract(RarEntry entry, string? password)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Index >= entries.Count || !ReferenceEquals(entries[entry.Index], entry)) throw new ArgumentException("The entry belongs to another archive.", nameof(entry));
        if (entry.IsDirectory) return [];
        CheckPassword(entry, password);
        if (entry.IsSplit) throw new InvalidDataException($"The rest of '{entry.Name}' is in a volume of the RAR set that is missing.");
        if (entry.Size > MaxEntryBytes) throw new NotSupportedException("The RAR file is too large to unpack in memory.");

        byte[] result;
        try
        {
            if (entry.IsStored)
            {
                if (entry.PackedSize != entry.Size) throw new InvalidDataException("A stored RAR file has two different sizes.");
                (byte[] bytes, int offset) = Payload(entry, password);
                result = bytes.AsSpan(offset, (int)entry.Size).ToArray();
            }
            else result = Unpack(entry, password);
        }
        catch (InvalidDataException e) when (entry.IsEncrypted)
        {
            throw new RarPasswordException($"The password of '{entry.Name}' is wrong, or its data is damaged.", e);
        }

        bool matches = entry.Crc32 is not { } crc || RarCrc32.Compute(result) == crc;
        matches &= entry.Checksum16 is not { } sum || Checksum16(result) == sum;
        if (!matches)
        {
            if (entry.IsEncrypted) throw new RarPasswordException($"The password of '{entry.Name}' is wrong, or its data is damaged.");
            throw new InvalidDataException($"The data of '{entry.Name}' fails its checksum.");
        }
        return result;
    }

    private static void CheckPassword(RarEntry entry, string? password)
    {
        if (!entry.IsEncrypted) return;
        if (!UsesRar13Cipher(entry)) throw new NotSupportedException("Encrypted RAR entries are supported only with the RAR 1.3/1.4 cipher.");
        if (password is null) throw new RarPasswordException($"'{entry.Name}' is encrypted: extracting it needs a password.");
    }

    // The RAR 1.3/1.4 container, and files of the later container marked with the RAR 1.3 algorithm, use the first RAR cipher.
    private static bool UsesRar13Cipher(RarEntry entry) => entry.IsRar13 || !entry.IsRar5 && entry.UnpackVersion == 13;

    // The packed bytes of an entry, decrypted into a copy when it is encrypted.
    private static (byte[] Bytes, int Offset) Payload(RarEntry entry, string? password)
    {
        if (!entry.IsEncrypted) return (entry.Data, entry.DataOffset);
        CheckPassword(entry, password);
        byte[] copy = entry.Data.AsSpan(entry.DataOffset, (int)entry.PackedSize).ToArray();
        Rar13Decrypt(copy, password!);
        return (copy, 0);
    }

    // The RAR 1.3 cipher: three byte registers set from the password, stepped once per byte and subtracted from it.
    private static void Rar13Decrypt(Span<byte> data, string password)
    {
        byte a = 0, b = 0, c = 0;
        foreach (byte p in Encoding.Latin1.GetBytes(password))
        {
            a += p;
            b ^= p;
            c = byte.RotateLeft((byte)(c + p), 1);
        }
        for (int i = 0; i < data.Length; i++)
        {
            b += c;
            a += b;
            data[i] -= a;
        }
    }

    // The RAR 1.3/1.4 data checksum: add each byte, then rotate the 16-bit sum left by one.
    private static ushort Checksum16(ReadOnlySpan<byte> data)
    {
        ushort sum = 0;
        foreach (byte value in data) sum = ushort.RotateLeft((ushort)(sum + value), 1);
        return sum;
    }

    private byte[] Unpack(RarEntry entry, string? password)
    {
        if (entry.IsRar5)
        {
            if (entry.UnpackVersion > 1) throw new NotSupportedException("This RAR 5 compression version is not supported.");
        }
        else if (entry.UnpackVersion is 13 or 15 or 20 or 26) { }
        else if (entry.UnpackVersion == 10) throw new NotSupportedException("This RAR 1.3 compression variant is not supported.");
        else if (entry.UnpackVersion < 29 || entry.UnpackVersion > 39)
            throw new NotSupportedException($"RAR compression version {entry.UnpackVersion} is not supported.");

        // A solid file needs the dictionary left by the compressed files before it; start the chain over unless it was just decoded.
        int previous = PreviousCompressed(entry.Index);
        if (!entry.ContinuesSolid || decoderNext != entry.Index || previous < 0)
        {
            if (entry.ContinuesSolid)
            {
                int first = FirstOfChain(entry.Index);
                ResetDecoders();
                for (int i = first; i < entry.Index; i++)
                {
                    RarEntry earlier = entries[i];
                    if (earlier.IsStored || earlier.IsDirectory) continue;
                    if (earlier.IsSplit) throw new InvalidDataException($"The rest of '{earlier.Name}' is in a volume of the RAR set that is missing.");
                    CheckPassword(earlier, password);
                    DecodeOne(earlier, password);
                }
            }
            else ResetDecoders();
        }
        return DecodeOne(entry, password);
    }

    private int PreviousCompressed(int index)
    {
        for (int i = index - 1; i >= 0; i--)
        {
            if (!entries[i].IsStored && !entries[i].IsDirectory) return i;
        }
        return -1;
    }

    private int FirstOfChain(int index)
    {
        int first = index;
        for (int i = index; i >= 0; i--)
        {
            RarEntry e = entries[i];
            if (e.IsStored || e.IsDirectory) continue;
            first = i;
            if (!e.ContinuesSolid) break;
        }
        return first;
    }

    private void ResetDecoders()
    {
        decoder3 = null;
        decoder5 = null;
        decoder15 = null;
        decoder20 = null;
    }

    private byte[] DecodeOne(RarEntry entry, string? password)
    {
        (byte[] bytes, int offset) = Payload(entry, password);
        int length = (int)entry.PackedSize;
        byte[] result;
        if (entry.IsRar5)
        {
            bool solid = entry.ContinuesSolid && decoder5 is not null;
            decoder5 ??= new Rar5Decoder(windowSize);
            result = decoder5.Unpack(bytes, offset, length, entry.Size, solid, entry.HasLargeDistanceTable);
        }
        else if (entry.UnpackVersion is 13 or 15)
        {
            bool solid = entry.ContinuesSolid && decoder15 is not null;
            decoder15 ??= new Rar15Decoder();
            result = decoder15.Unpack(bytes, offset, length, entry.Size, solid);
        }
        else if (entry.UnpackVersion is 20 or 26)
        {
            bool solid = entry.ContinuesSolid && decoder20 is not null;
            decoder20 ??= new Rar20Decoder(Math.Min(windowSize, 1 << 22));
            result = decoder20.Unpack(bytes, offset, length, entry.Size, solid);
        }
        else
        {
            bool solid = entry.ContinuesSolid && decoder3 is not null;
            decoder3 ??= new Rar3Decoder(Math.Min(windowSize, 1 << 22));
            result = decoder3.Unpack(bytes, offset, length, entry.Size, solid);
        }
        decoderNext = NextCompressed(entry.Index);
        return result;
    }

    private int NextCompressed(int index)
    {
        for (int i = index + 1; i < entries.Count; i++)
        {
            if (!entries[i].IsStored && !entries[i].IsDirectory) return i;
        }
        return -1;
    }
}
