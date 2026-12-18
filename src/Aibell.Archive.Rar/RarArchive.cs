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

    /// <summary>What the entry stands for when it is a link or a copy rather than an ordinary file or directory.</summary>
    public RarLinkKind LinkKind { get; internal set; }

    /// <summary>
    /// The target of a link or copy as the archive stores it, with <c>/</c> separators: a path relative to the link for a symbolic link, the
    /// name of an earlier entry for a hard link or file copy. Null for other entries, and for the symbolic links of archives before RAR 5,
    /// whose target is their data (see <see cref="RarArchive.Extract(RarEntry)"/>).
    /// </summary>
    public string? LinkTarget { get; internal set; }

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

    /// <summary>The BLAKE2sp hash of the unpacked data a RAR 5 header stores instead of a CRC-32 (<c>rar -htb</c>), when it has one.</summary>
    internal byte[]? Blake2 { get; set; }

    /// <summary>The encryption parameters of an encrypted RAR 5 or RAR 3.x/4.x file.</summary>
    internal RarCryptInfo? Crypt { get; set; }

    /// <summary>The type number of a RAR 5 redirection this library does not know (0 when there is none).</summary>
    internal int UnknownLinkType { get; set; }
}

/// <summary>
/// Reads RAR archives (the 1.3/1.4 format, the 1.5-4.x format and RAR 5.0) in memory: stored files and files compressed with the RAR 1.3-1.5,
/// 2.x (including its audio mode), 3.x/4.x and 5.0 algorithms (and RAR 7.0's version 1), including solid archives and multi-volume sets (a
/// file split over volumes is joined back; see <see cref="VolumeName"/>), links and file copies (see <see cref="RarEntry.LinkKind"/>), and
/// every RAR cipher: encrypted files are extracted with <see cref="Extract(RarEntry, string?)"/>, and archives with encrypted headers are
/// opened with <see cref="Open(Stream, Func{int, Stream?}?, string?)"/>. CRC-32 and BLAKE2sp checksums are verified. An instance is not
/// thread-safe (it keeps the decoder state of the solid chain). Damaged data raises <see cref="InvalidDataException"/>.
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

    /// <summary>The largest file <see cref="Extract(RarEntry)"/> unpacks into memory; <see cref="ExtractTo(RarEntry, Stream, string?)"/> has no such limit.</summary>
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
    private Dictionary<string, List<int>>? filesByName;
    private string? archivePassword;
    private readonly Dictionary<(string Password, string Salt, int Exponent), Rar5Keys> rar5Keys = [];
    private readonly Dictionary<(string Password, string Salt), (byte[] Key, byte[] Iv)> rar3Keys = [];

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
    /// <exception cref="RarPasswordException">The headers are encrypted (see <see cref="Open(Stream, Func{int, Stream?}?, string?)"/>).</exception>
    /// <exception cref="NotSupportedException">The archive holds a RAR 5 file of unknown size.</exception>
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
    /// <exception cref="RarPasswordException">The headers are encrypted (see <see cref="Open(Stream, Func{int, Stream?}?, string?)"/>).</exception>
    /// <exception cref="NotSupportedException">The archive holds a RAR 5 file of unknown size.</exception>
    public static RarArchive Open(Stream stream, Func<int, Stream?>? openVolume) => Open(stream, openVolume, null);

    /// <summary>
    /// Reads an archive whose headers may be encrypted (RAR 5 archives made with <c>rar -hp</c>), with the password that decrypts them.
    /// The password is also the default for <see cref="Extract(RarEntry)"/>: the files of such an archive are encrypted with it too.
    /// </summary>
    /// <param name="stream">The first volume. It is read to its end and not disposed.</param>
    /// <param name="openVolume">Opens a later volume by index (see <see cref="Open(Stream, Func{int, Stream?}?)"/>); null to read the first volume only.</param>
    /// <param name="password">The password; null when there is none. It is not needed to list an archive whose headers are not encrypted.</param>
    /// <returns>The archive, with its entries listed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The data is not a RAR archive, is damaged, or is larger than <see cref="MaxArchiveBytes"/>.</exception>
    /// <exception cref="RarPasswordException">The headers are encrypted and <paramref name="password"/> is null or wrong.</exception>
    /// <exception cref="NotSupportedException">The headers use an encryption version this library does not know, or the archive holds a RAR 5 file of unknown size.</exception>
    /// <example>
    /// <code language="csharp">
    /// using FileStream file = File.OpenRead("secret.rar");
    /// RarArchive archive = RarArchive.Open(file, null, "password");
    /// byte[] data = archive.Extract(archive.Entries[0]);
    /// </code>
    /// </example>
    public static RarArchive Open(Stream stream, Func<int, Stream?>? openVolume, string? password)
    {
        ArgumentNullException.ThrowIfNull(stream);
        long total = 0;
        var archive = new RarArchive(ReadAll(stream, ref total)) { archivePassword = password };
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
    /// <exception cref="RarPasswordException">The headers are encrypted (see <see cref="Parse(byte[], string?)"/>).</exception>
    /// <exception cref="NotSupportedException">The archive holds a RAR 5 file of unknown size.</exception>
    public static RarArchive Parse(byte[] bytes) => Parse(bytes, null);

    /// <summary>
    /// Reads a single-volume archive that is already in memory, with the password of its encrypted headers; the array is not changed, and is
    /// copied only when the headers are encrypted. The password is also the default for <see cref="Extract(RarEntry)"/>.
    /// </summary>
    /// <param name="bytes">The whole archive.</param>
    /// <param name="password">The password; null when there is none.</param>
    /// <returns>The archive, with its entries listed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="bytes"/> is null.</exception>
    /// <exception cref="InvalidDataException">The data is not a RAR archive or is damaged.</exception>
    /// <exception cref="RarPasswordException">The headers are encrypted and <paramref name="password"/> is null or wrong.</exception>
    /// <exception cref="NotSupportedException">The headers use an encryption version this library does not know, or the archive holds a RAR 5 file of unknown size.</exception>
    public static RarArchive Parse(byte[] bytes, string? password)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var archive = new RarArchive(bytes) { archivePassword = password };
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
        bool sawMain = false, volumeSet = false, encryptedHeaders = false;
        Span<byte> first = stackalloc byte[16];
        while (position + 7 <= data.Length)
        {
            // With encrypted headers (RAR 3.x/4.x -hp) every header after the archive header is preceded by a salt of its own and stored as
            // whole AES blocks: decrypt it in place (in this volume's own copy) and go on as for a plain header after the padding.
            int padding = 0;
            if (encryptedHeaders)
            {
                const int SaltSize = 8;
                if (position + SaltSize + 16 > data.Length) break;
                (byte[] key, byte[] iv) = Rar3KeysFor(archivePassword!, data.AsSpan(position, SaltSize));
                position += SaltSize;
                data.AsSpan(position, 16).CopyTo(first);
                RarCrypto.DecryptCbc(first, key, iv);
                int logical = first[5] | first[6] << 8;
                int physical = (logical + 15) & ~15;
                if (logical < 7 || position + physical > data.Length) throw WrongHeaderPassword();
                RarCrypto.DecryptCbc(data.AsSpan(position, physical), key, iv);
                padding = physical - logical;
            }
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
            {
                if (encryptedHeaders) throw WrongHeaderPassword();
                throw new InvalidDataException("A RAR header checksum is wrong.");
            }

            switch (type)
            {
                case 0x73:
                    if ((flags & 0x80) != 0)
                    {
                        if (archivePassword is null) throw new RarPasswordException("The RAR archive's headers are encrypted: opening it needs a password.");
                        encryptedHeaders = true;
                        data = data.ToArray();
                    }
                    sawMain = true;
                    volumeSet = (flags & 0x01) != 0;
                    break;
                case 0x74:
                    if (!sawMain) throw new InvalidDataException("A RAR file header precedes the archive header.");
                    position += headerSize + padding + (int)Math.Min(ReadFileHeader4(position, flags, headerSize, padding), int.MaxValue / 2);
                    continue;
                case 0x7B:
                    // The end of the volume: flag 1 says another volume follows.
                    return (flags & 0x01) != 0;
            }
            position += headerSize + padding + (int)Math.Min(addSize, int.MaxValue / 2);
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
    private long ReadFileHeader4(int position, int flags, int headerSize, int padding)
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
        // An encrypted file of RAR 3.x on can have an 8-byte salt after its name.
        RarCryptInfo? crypt = null;
        if ((flags & 0x04) != 0)
        {
            int saltAt = p + nameSize;
            if ((flags & 0x400) != 0 && saltAt + 8 > position + headerSize) throw new InvalidDataException("A RAR file header is damaged.");
            crypt = new RarCryptInfo { Salt = (flags & 0x400) != 0 ? data.AsSpan(saltAt, 8).ToArray() : [] };
        }
        const int UnixHost = 3, FileTypeMask = 0xF000, SymbolicLink = 0xA000;
        bool symbolicLink = hostOs == UnixHost && (U32(position + 7 + 21) & FileTypeMask) == SymbolicLink;

        var entry = new RarEntry
        {
            Index = entries.Count,
            Name = name.Replace('\\', '/'),
            Size = unpSize,
            PackedSize = packSize,
            IsDirectory = (flags & 0xE0) == 0xE0,
            Modified = DosTime(dosTime),
            Crc32 = fileCrc,
            DataOffset = position + headerSize + padding,
            IsStored = method == 0x30,
            ContinuesSolid = (flags & 0x10) != 0,
            UnpackVersion = version,
            IsEncrypted = (flags & 0x04) != 0,
            DictionarySize = (flags & 0xE0) == 0xE0 ? 0 : 0x10000L << (flags >> 5 & 7),
            LinkKind = symbolicLink ? RarLinkKind.UnixSymbolicLink : RarLinkKind.None,
            Crypt = crypt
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
            pending.Blake2 = entry.Blake2;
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
            entry.Blake2 = null;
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
        Rar5Keys? headerKeys = null;
        bool headerCheck = false;
        Span<byte> first = stackalloc byte[16];
        while (position + 7 <= data.Length)
        {
            // With encrypted headers each header is preceded by its IV and stored as whole AES blocks: decrypt it in place (in this
            // volume's own copy) and go on as for a plain header, then skip the padding to the end of the last block.
            int physicalEnd = 0;
            if (headerKeys is not null)
            {
                if (position + 32 > data.Length) throw new InvalidDataException("A RAR header is damaged or truncated.");
                byte[] iv = data.AsSpan(position, 16).ToArray();
                position += 16;
                data.AsSpan(position, 16).CopyTo(first);
                RarCrypto.DecryptCbc(first, headerKeys.Key, iv);
                int q = 4;
                int logical = ReadVintFrom(first, ref q);
                long length = ((4L + (q - 4) + logical + 15) & ~15L);
                if (logical < 2 || position + length > data.Length)
                    throw headerCheck ? new InvalidDataException("A RAR header is damaged or truncated.") : WrongHeaderPassword();
                RarCrypto.DecryptCbc(data.AsSpan(position, (int)length), headerKeys.Key, iv);
                physicalEnd = position + (int)length;
            }
            uint crc = U32(position);
            int p = position + 4;
            int sizeStart = p;
            int size = ReadVint(ref p, data.Length);
            int bodyStart = p;
            long headerEnd = (long)bodyStart + size;
            if (size < 2 || headerEnd > data.Length) throw new InvalidDataException("A RAR header is damaged or truncated.");
            if (RarCrc32.Compute(data.AsSpan(sizeStart, (int)(headerEnd - sizeStart))) != crc)
            {
                if (headerKeys is not null && !headerCheck) throw WrongHeaderPassword();
                throw new InvalidDataException("A RAR header checksum is wrong.");
            }
            int end = (int)headerEnd;
            int type = ReadVint(ref p, end);
            int flags = ReadVint(ref p, end);
            int extraSize = (flags & 1) != 0 ? ReadVint(ref p, end) : 0;
            long dataSize = (flags & 2) != 0 ? ReadVint64(ref p, end) : 0;

            switch (type)
            {
                case 4:
                    if (headerKeys is not null) throw new InvalidDataException("A RAR volume has two encryption headers.");
                    if (archivePassword is null) throw new RarPasswordException("The RAR archive's headers are encrypted: opening it needs a password.");
                    RarCryptInfo crypt = ReadCryptRecord5(p, end, hasIv: false);
                    headerKeys = Rar5KeysFor(archivePassword, crypt);
                    if (RarCrypto.CheckRejects(crypt.Check, headerKeys)) throw WrongHeaderPassword();
                    headerCheck = crypt.Check is not null;
                    // The headers are decrypted where they are, so this volume needs a copy of its own (Parse must not change its array).
                    data = data.ToArray();
                    break;
                case 5:
                    // The end of the volume: flag 1 says another volume follows.
                    return (ReadVint(ref p, end) & 0x01) != 0;
                case 2:
                    ReadFileHeader5(p, end - extraSize, end, flags, dataSize, Math.Max(end, physicalEnd));
                    break;
            }
            long next = Math.Max(headerEnd, physicalEnd) + dataSize;
            if (next > data.Length) throw new InvalidDataException("A RAR file is truncated.");
            position = (int)next;
        }
        return false;
    }

    private static RarPasswordException WrongHeaderPassword() => new("The password of the RAR archive's headers is wrong, or they are damaged.");

    private static int ReadVintFrom(ReadOnlySpan<byte> bytes, ref int p)
    {
        long value = 0;
        for (int shift = 0; shift < 35 && p < bytes.Length; shift += 7)
        {
            byte b = bytes[p++];
            value |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value <= int.MaxValue ? (int)value : -1;
        }
        return -1;
    }

    private void ReadFileHeader5(int p, int end, int headerEnd, int headerFlags, long dataSize, int dataStart)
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
        ReadExtra5(entry, end, headerEnd);
        AddPart(entry, (headerFlags & 0x08) != 0, (headerFlags & 0x10) != 0);
    }

    // Reads the extra records of a RAR 5 file header (from extraStart to end) that matter here: encryption (1) and redirection (5).
    private void ReadExtra5(RarEntry entry, int extraStart, int end)
    {
        int p = extraStart;
        while (p < end)
        {
            int size = ReadVint(ref p, end);
            int recordEnd = p + size;
            if (size < 1 || recordEnd > end) return;
            int type = ReadVint(ref p, recordEnd);
            if (type == 0x01)
            {
                entry.IsEncrypted = true;
                entry.Crypt = ReadCryptRecord5(p, recordEnd, hasIv: true);
            }
            else if (type == 0x02)
            {
                // A file hash: type 0 is BLAKE2sp, 32 bytes.
                if (ReadVint(ref p, recordEnd) == 0 && p + Blake2sp.Size <= recordEnd) entry.Blake2 = data.AsSpan(p, Blake2sp.Size).ToArray();
            }
            else if (type == 0x05)
            {
                int kind = ReadVint(ref p, recordEnd);
                ReadVint(ref p, recordEnd); // flags: 1 when the target is a directory
                int length = ReadVint(ref p, recordEnd);
                if (length > recordEnd - p) throw new InvalidDataException("A RAR link target is damaged.");
                entry.LinkKind = kind switch
                {
                    1 => RarLinkKind.UnixSymbolicLink,
                    2 => RarLinkKind.WindowsSymbolicLink,
                    3 => RarLinkKind.Junction,
                    4 => RarLinkKind.HardLink,
                    5 => RarLinkKind.FileCopy,
                    _ => RarLinkKind.None
                };
                entry.UnknownLinkType = entry.LinkKind == RarLinkKind.None ? kind : 0;
                entry.LinkTarget = Encoding.UTF8.GetString(data, p, length).Replace('\\', '/');
            }
            p = recordEnd;
        }
    }

    // A RAR 5 encryption record (in a file header) or archive encryption header: version 0, flags (1: a password check follows, 2: keyed
    // checksums), the key derivation exponent, the 16-byte salt, the 16-byte IV of a file, then the 12-byte check. Encryption that cannot
    // be decrypted is refused here for the headers, and when the file is extracted for a file.
    private RarCryptInfo ReadCryptRecord5(int p, int end, bool hasIv)
    {
        int version = ReadVint(ref p, end);
        if (version != 0) return Unsupported($"This RAR 5 encryption version ({version}) is not supported.");
        int flags = ReadVint(ref p, end);
        int size = 1 + 16 + (hasIv ? 16 : 0) + ((flags & 1) != 0 ? 12 : 0);
        if (p + size > end) throw new InvalidDataException("A RAR encryption record is damaged.");
        int exponent = data[p];
        if (exponent > RarCrypto.MaxRar5Exponent) return Unsupported("The RAR 5 key derivation count is too large.");
        p++;
        byte[] salt = data.AsSpan(p, 16).ToArray();
        p += 16;
        byte[]? iv = null;
        if (hasIv)
        {
            iv = data.AsSpan(p, 16).ToArray();
            p += 16;
        }
        return new RarCryptInfo
        {
            Exponent = exponent,
            Salt = salt,
            Iv = iv,
            Check = (flags & 1) != 0 ? data.AsSpan(p, 12).ToArray() : null,
            KeyedChecksums = (flags & 2) != 0
        };

        RarCryptInfo Unsupported(string reason) => hasIv ? new RarCryptInfo { Unsupported = reason } : throw new NotSupportedException(reason);
    }

    private (byte[] Key, byte[] Iv) Rar3KeysFor(string password, ReadOnlySpan<byte> salt)
    {
        var id = (password, Convert.ToHexString(salt));
        if (!rar3Keys.TryGetValue(id, out (byte[] Key, byte[] Iv) keys)) rar3Keys[id] = keys = RarCrypto.DeriveRar3(password, salt);
        return keys;
    }

    private Rar5Keys Rar5KeysFor(string password, RarCryptInfo crypt)
    {
        var id = (password, Convert.ToHexString(crypt.Salt!), crypt.Exponent);
        if (!rar5Keys.TryGetValue(id, out Rar5Keys? keys)) rar5Keys[id] = keys = RarCrypto.DeriveRar5(password, crypt.Salt, crypt.Exponent);
        return keys;
    }

    // --- Extraction -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Unpacks one entry. Files of a solid archive are decoded from the first file of their chain unless the previous file was just decoded.
    /// A RAR 5 hard link or file copy gives the data of the file it names, a Unix symbolic link its target as UTF-8 bytes, and a Windows
    /// symbolic link or junction no bytes (see <see cref="RarEntry.LinkKind"/>); nothing is written to disk.
    /// </summary>
    /// <param name="entry">An entry of this archive's <see cref="Entries"/>.</param>
    /// <returns>The unpacked bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <exception cref="ArgumentException">The entry belongs to another archive.</exception>
    /// <exception cref="RarPasswordException">The entry is encrypted and the archive was opened without its password (see <see cref="Extract(RarEntry, string?)"/>).</exception>
    /// <exception cref="NotSupportedException">The entry uses an encryption or compression version this library does not decode, or is larger than <see cref="MaxEntryBytes"/>.</exception>
    /// <exception cref="InvalidDataException">The data is damaged, its checksum does not match, or it goes on in a volume that is missing.</exception>
    public byte[] Extract(RarEntry entry) => Extract(entry, null);

    /// <summary>
    /// Unpacks one entry, decrypting it with <paramref name="password"/> when it is encrypted: AES-256 in RAR 5 (the password as UTF-8), AES-128 in
    /// RAR 2.9-4.x (the password as UTF-16), and the older ciphers of RAR 1.3, 1.5 and 2.x (the password one byte per character,
    /// Latin-1). A RAR 5 file usually stores a password check, so a wrong password is caught before decoding; the others show it only as data
    /// that fails its checksum. The files of a solid chain decoded before this one use the same password. With a null password, the one given
    /// to <see cref="Open(Stream, Func{int, Stream?}?, string?)"/> is used.
    /// </summary>
    /// <param name="entry">An entry of this archive's <see cref="Entries"/>.</param>
    /// <param name="password">The password; null when there is none. It is ignored for entries that are not encrypted.</param>
    /// <returns>The unpacked bytes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> is null.</exception>
    /// <exception cref="ArgumentException">The entry belongs to another archive.</exception>
    /// <exception cref="RarPasswordException">The entry is encrypted and <paramref name="password"/> is null, or the password is wrong (or the data damaged).</exception>
    /// <exception cref="NotSupportedException">The entry uses an encryption or compression version this library does not decode, or is larger than <see cref="MaxEntryBytes"/>.</exception>
    /// <exception cref="InvalidDataException">The data is damaged, its checksum does not match, or it goes on in a volume that is missing.</exception>
    /// <example>
    /// <code language="csharp">
    /// RarArchive archive = RarArchive.Open(File.OpenRead("secret.rar"));
    /// RarEntry entry = archive.Entries[0];
    /// byte[] data = entry.IsEncrypted ? archive.Extract(entry, "password") : archive.Extract(entry);
    /// </code>
    /// </example>
    public byte[] Extract(RarEntry entry, string? password) => ExtractCore(entry, password, null);

    /// <summary>
    /// Unpacks one entry into <paramref name="destination"/> as it is decoded, so a file of any size takes a bounded amount of memory (the
    /// packed archive is still held in memory, up to <see cref="MaxArchiveBytes"/>; <see cref="MaxEntryBytes"/> does not apply). The
    /// password, the solid chain and the links work as in <see cref="Extract(RarEntry, string?)"/>. The checksum is verified once the
    /// last byte is written, so a damaged file or a wrong password (other than in RAR 5, which checks it first) is reported after its
    /// bytes were already written: discard the destination then.
    /// </summary>
    /// <param name="entry">An entry of this archive's <see cref="Entries"/>.</param>
    /// <param name="destination">Where the unpacked bytes go; it is written to and neither flushed nor closed.</param>
    /// <param name="password">The password; null for the one given to <see cref="Open(Stream, Func{int, Stream?}?, string?)"/>, or none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="entry"/> or <paramref name="destination"/> is null.</exception>
    /// <exception cref="ArgumentException">The entry belongs to another archive, or <paramref name="destination"/> cannot be written to.</exception>
    /// <exception cref="RarPasswordException">The entry is encrypted and <paramref name="password"/> is null, or the password is wrong (or the data damaged).</exception>
    /// <exception cref="NotSupportedException">The entry uses an encryption or compression version this library does not decode.</exception>
    /// <exception cref="InvalidDataException">The data is damaged, its checksum does not match, or it goes on in a volume that is missing.</exception>
    /// <example>
    /// <code language="csharp">
    /// RarArchive archive = RarArchive.Open(File.OpenRead("big.rar"));
    /// using FileStream output = File.Create("big.bin");
    /// archive.ExtractTo(archive.Entries[0], output);
    /// </code>
    /// </example>
    public void ExtractTo(RarEntry entry, Stream destination, string? password = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite) throw new ArgumentException("The destination cannot be written to.", nameof(destination));
        ExtractCore(entry, password, destination);
    }

    // With a destination the bytes go there and the result is empty; without one the result is the file.
    private byte[] ExtractCore(RarEntry entry, string? password, Stream? destination)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.Index >= entries.Count || !ReferenceEquals(entries[entry.Index], entry)) throw new ArgumentException("The entry belongs to another archive.", nameof(entry));
        if (entry.IsDirectory) return [];
        password ??= archivePassword;
        if (entry.IsRar5 && entry.LinkKind != RarLinkKind.None || entry.UnknownLinkType != 0) return ExtractLink(entry, password, destination);
        CheckPassword(entry, password);
        if (entry.IsSplit) throw new InvalidDataException($"The rest of '{entry.Name}' is in a volume of the RAR set that is missing.");
        if (destination is null && entry.Size > MaxEntryBytes) throw new NotSupportedException("The RAR file is too large to unpack in memory.");

        var checker = new RarChecksumWriter(destination, entry.Crc32 is not null, entry.Checksum16 is not null, entry.Blake2 is not null);
        byte[] result = [];
        try
        {
            if (entry.IsStored)
            {
                // Block ciphers pad the stored data to whole blocks; the file is the start of it.
                bool padded = entry.IsEncrypted && CipherOf(entry) is RarCipher.Aes or RarCipher.Rar20;
                if (padded ? entry.PackedSize < entry.Size || entry.PackedSize - entry.Size >= 16 : entry.PackedSize != entry.Size)
                    throw new InvalidDataException("A stored RAR file has two different sizes.");
                (byte[] bytes, int offset) = Payload(entry, password);
                if (destination is null) result = bytes.AsSpan(offset, (int)entry.Size).ToArray();
                else checker.Write(bytes.AsSpan(offset, (int)entry.Size));
            }
            else result = Unpack(entry, password, destination is null ? null : checker);
        }
        catch (InvalidDataException e) when (entry.IsEncrypted)
        {
            throw new RarPasswordException($"The password of '{entry.Name}' is wrong, or its data is damaged.", e);
        }

        if (destination is null) checker.Write(result);
        bool matches = entry.Crc32 is not { } crc || ExpectedCrc(entry, checker.Crc, password) == crc;
        matches &= entry.Checksum16 is not { } sum || checker.Sum16 == sum;
        matches &= entry.Blake2 is not { } hash || ExpectedBlake2(entry, checker.Digest(), password).SequenceEqual(hash);
        if (!matches)
        {
            if (entry.IsEncrypted) throw new RarPasswordException($"The password of '{entry.Name}' is wrong, or its data is damaged.");
            throw new InvalidDataException($"The data of '{entry.Name}' fails its checksum.");
        }
        return result;
    }

    // A RAR 5 link or copy has no data of its own: a symbolic link's data is its target, and a hard link or copy has the data of the earlier
    // entry it names.
    private byte[] ExtractLink(RarEntry entry, string? password, Stream? destination)
    {
        byte[] result;
        long size;
        switch (entry.LinkKind)
        {
            case RarLinkKind.UnixSymbolicLink:
                result = Encoding.UTF8.GetBytes(entry.LinkTarget!);
                break;
            case RarLinkKind.WindowsSymbolicLink or RarLinkKind.Junction:
                result = [];
                break;
            case RarLinkKind.HardLink or RarLinkKind.FileCopy:
                // Follow a chain of copies in a loop (each step goes to an earlier entry, so it ends) to the file that holds the data.
                RarEntry source = entry;
                while (source.IsRar5 && source.LinkKind is RarLinkKind.HardLink or RarLinkKind.FileCopy)
                {
                    source = FindEarlierFile(source) ?? throw new InvalidDataException(
                        $"'{source.Name}' refers to '{source.LinkTarget}', which is not an earlier file of the archive.");
                }
                result = ExtractCore(source, password, destination);
                size = destination is null ? result.Length : source.Size;
                goto Checked;
            default:
                throw new NotSupportedException($"'{entry.Name}' is a RAR link of an unknown type ({entry.UnknownLinkType}).");
        }
        destination?.Write(result);
        return destination is null ? result : [];

    Checked:
        // The entry's CRC is that of the data it stores, which is none. A copy's size is that of the file it stands for; a link's size is
        // not checked, since RAR does not rely on it.
        if (size != entry.Size)
            throw new InvalidDataException($"The size of '{entry.Name}' does not match what it refers to.");
        return result;
    }

    // The latest file before a hard link or copy whose name is its target. Names are indexed on first use, so long chains stay linear.
    private RarEntry? FindEarlierFile(RarEntry link)
    {
        if (filesByName is null)
        {
            filesByName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            foreach (RarEntry e in entries)
            {
                if (e.IsDirectory) continue;
                if (!filesByName.TryGetValue(e.Name, out List<int>? indices)) filesByName[e.Name] = indices = [];
                indices.Add(e.Index);
            }
        }
        if (link.LinkTarget is null || !filesByName.TryGetValue(link.LinkTarget, out List<int>? candidates)) return null;
        for (int i = candidates.Count - 1; i >= 0; i--)
        {
            if (candidates[i] < link.Index) return entries[candidates[i]];
        }
        return null;
    }

    private enum RarCipher
    {
        Rar13,
        Rar15,
        Rar20,
        Aes,
    }

    // Which cipher encrypts a file: RAR 5 uses AES-256; in the older containers the unpack version chooses, RAR 1.3 (and every file of a
    // RAR 1.3/1.4 archive) the first byte cipher, 1.5 the second, 2.x the block cipher and 2.9 on AES-128.
    private static RarCipher CipherOf(RarEntry entry) => entry switch
    {
        { IsRar5: true } => RarCipher.Aes,
        { IsRar13: true } or { UnpackVersion: 13 } => RarCipher.Rar13,
        { UnpackVersion: 15 } => RarCipher.Rar15,
        { UnpackVersion: 20 or 26 } => RarCipher.Rar20,
        _ => RarCipher.Aes,
    };

    private void CheckPassword(RarEntry entry, string? password)
    {
        if (!entry.IsEncrypted) return;
        if (password is null) throw new RarPasswordException($"'{entry.Name}' is encrypted: extracting it needs a password.");
        if (entry.Crypt?.Unsupported is { } reason) throw new NotSupportedException(reason);
        if (entry.IsRar5)
        {
            if (entry.Crypt is null) throw new InvalidDataException($"The encryption record of '{entry.Name}' is missing.");
            if (RarCrypto.CheckRejects(entry.Crypt.Check, Rar5KeysFor(password, entry.Crypt)))
                throw new RarPasswordException($"The password of '{entry.Name}' is wrong.");
        }
    }

    // The CRC-32 the header stores for data whose CRC-32 is crc: RAR 5 can key it with the password.
    private uint ExpectedCrc(RarEntry entry, uint crc, string? password) =>
        entry is { IsEncrypted: true, Crypt: { KeyedChecksums: true } crypt } && password is not null
            ? RarCrypto.KeyedCrc(crc, Rar5KeysFor(password, crypt).HashKey)
            : crc;

    // The BLAKE2sp hash the header stores for the data: RAR 5 keys it with the password (HMAC-SHA256 of the hash) when it keys the CRC.
    private byte[] ExpectedBlake2(RarEntry entry, byte[] digest, string? password)
    {
        if (entry is { IsEncrypted: true, Crypt: { KeyedChecksums: true } crypt } && password is not null)
            return System.Security.Cryptography.HMACSHA256.HashData(Rar5KeysFor(password, crypt).HashKey, digest);
        return digest;
    }

    // The packed bytes of an entry, decrypted into a copy when it is encrypted.
    private (byte[] Bytes, int Offset) Payload(RarEntry entry, string? password)
    {
        if (!entry.IsEncrypted) return (entry.Data, entry.DataOffset);
        CheckPassword(entry, password);
        byte[] copy = entry.Data.AsSpan(entry.DataOffset, (int)entry.PackedSize).ToArray();
        switch (CipherOf(entry))
        {
            case RarCipher.Rar13:
                Rar13Decrypt(copy, password!);
                break;
            case RarCipher.Rar15:
                RarCrypto.DecryptRar15(copy, password!);
                break;
            case RarCipher.Rar20:
                new Rar20Cipher(password!).Decrypt(copy);
                break;
            case RarCipher.Aes when entry.IsRar5:
                RarCrypto.DecryptCbc(copy, Rar5KeysFor(password!, entry.Crypt!).Key, entry.Crypt!.Iv);
                break;
            default:
                (byte[] key, byte[] iv) = Rar3KeysFor(password!, entry.Crypt?.Salt ?? []);
                RarCrypto.DecryptCbc(copy, key, iv);
                break;
        }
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

    private byte[] Unpack(RarEntry entry, string? password, Stream? sink)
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
                    DecodeOne(earlier, password, new RarOutput(earlier.Size, Stream.Null)).Finish();
                }
            }
            else ResetDecoders();
        }
        return DecodeOne(entry, password, new RarOutput(entry.Size, sink)).Finish();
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

    private RarOutput DecodeOne(RarEntry entry, string? password, RarOutput output)
    {
        (byte[] bytes, int offset) = Payload(entry, password);
        int length = (int)entry.PackedSize;
        if (entry.IsRar5)
        {
            bool solid = entry.ContinuesSolid && decoder5 is not null;
            decoder5 ??= new Rar5Decoder(windowSize);
            decoder5.Unpack(bytes, offset, length, output, solid, entry.HasLargeDistanceTable);
        }
        else if (entry.UnpackVersion is 13 or 15)
        {
            bool solid = entry.ContinuesSolid && decoder15 is not null;
            decoder15 ??= new Rar15Decoder();
            decoder15.Unpack(bytes, offset, length, output, solid);
        }
        else if (entry.UnpackVersion is 20 or 26)
        {
            bool solid = entry.ContinuesSolid && decoder20 is not null;
            decoder20 ??= new Rar20Decoder(Math.Min(windowSize, 1 << 22));
            decoder20.Unpack(bytes, offset, length, output, solid);
        }
        else
        {
            bool solid = entry.ContinuesSolid && decoder3 is not null;
            decoder3 ??= new Rar3Decoder(Math.Min(windowSize, 1 << 22));
            decoder3.Unpack(bytes, offset, length, output, solid);
        }
        decoderNext = NextCompressed(entry.Index);
        return output;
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
