using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio;

/// <summary>
/// The chunks of a Core Audio Format file that playback needs (Apple, Core Audio Format Specification 1.0): the audio description ('desc', the
/// first chunk), the magic cookie ('kuki'), the packet table ('pakt': packet sizes and frame counts as variable-length integers, and the priming
/// and remainder frames), the channel layout ('chan'), the audio data ('data', whose size may be -1 when it is the last chunk; its edit count
/// only dates other chunks and is skipped) and the information strings ('info', as tags). The marker, region, strings, instrument and MIDI
/// chunks ('mark', 'regn', 'strg', 'inst', 'midi') are kept as they are for <c>Aibell.Audio.Caf</c> to read. Other chunks are skipped. The codec
/// readers (<c>Aibell.Audio.Alac</c>, <c>Aibell.Audio.Caf</c>) turn the packets into audio.
/// </summary>
internal sealed class CafFile
{
    private const int MaxCookieBytes = 1 << 20;
    private const int MaxInfoBytes = 1 << 20;
    private const int MaxLayoutBytes = 1 << 16;
    private const int MaxMetadataBytes = 4 << 20;
    private const int MaxTableBytes = 256 << 20;
    private const int MaxPacketBytes = 16 << 20;
    private const int MaxPacketFrames = 1 << 20;

    /// <summary>The frames per second of the decoded audio.</summary>
    public double SampleRate { get; private init; }

    /// <summary>The format's four-character code, such as 'lpcm' or 'alac'.</summary>
    public uint FormatId { get; private init; }

    /// <summary>The format flags: for 'lpcm', bit 0 is floating point and bit 1 little-endian; for 'aac ', the MPEG-4 audio object type.</summary>
    public uint FormatFlags { get; private init; }

    /// <summary>The bytes of every packet, or 0 when they vary (and the packet table gives them).</summary>
    public int BytesPerPacket { get; private init; }

    /// <summary>The frames of every packet, or 0 when they vary (and the packet table gives them).</summary>
    public int FramesPerPacket { get; private init; }

    /// <summary>The channels of a frame.</summary>
    public int Channels { get; private init; }

    /// <summary>The bits of a sample, for uncompressed formats; 0 for compressed ones.</summary>
    public int BitsPerChannel { get; private init; }

    /// <summary>The magic cookie, or null.</summary>
    public byte[]? Cookie { get; private init; }

    /// <summary>The contents of the channel layout chunk, or null.</summary>
    public byte[]? ChannelLayout { get; private init; }

    /// <summary>True when the file has a packet table.</summary>
    public bool HasPacketTable { get; private init; }

    /// <summary>The packet table's frame count, after the priming and before the remainder frames; -1 without a table.</summary>
    public long ValidFrames { get; private init; } = -1;

    /// <summary>The frames to drop at the start (the codec's priming).</summary>
    public int PrimingFrames { get; private init; }

    /// <summary>The frames to drop at the end of the last packet.</summary>
    public int RemainderFrames { get; private init; }

    /// <summary>The offset of the first byte of audio.</summary>
    public long DataStart { get; private init; }

    /// <summary>The offset after the last byte of audio (the end of the file when the data chunk is cut off).</summary>
    public long DataEnd { get; private init; }

    /// <summary>The tags of the information chunk; <see cref="AudioTags.Empty"/> without one.</summary>
    public AudioTags Tags { get; private init; } = AudioTags.Empty;

    /// <summary>The contents of the marker chunk ('mark'), or null.</summary>
    public byte[]? MarkerChunk { get; private init; }

    /// <summary>The contents of the region chunk ('regn'), or null.</summary>
    public byte[]? RegionChunk { get; private init; }

    /// <summary>The contents of the strings chunk ('strg'), or null.</summary>
    public byte[]? StringsChunk { get; private init; }

    /// <summary>The contents of each instrument chunk ('inst'), in file order.</summary>
    public IReadOnlyList<byte[]> InstrumentChunks { get; private init; } = [];

    /// <summary>The contents of the MIDI chunk ('midi'), or null.</summary>
    public byte[]? MidiChunk { get; private init; }

    private long packetCount = -1;
    private byte[]? table;

    /// <summary>True when the bytes start a CAF file.</summary>
    public static bool Sniff(ReadOnlySpan<byte> head) => head.Length >= 8 && head[..4].SequenceEqual("caff"u8);

    /// <summary>Reads the chunks of the CAF file at the stream's position (seekable). Throws <see cref="InvalidDataException"/> or <see cref="NotSupportedException"/>.</summary>
    public static CafFile Read(Stream stream)
    {
        long origin = stream.Position;
        long length = stream.Length;
        Span<byte> header = stackalloc byte[12];
        Span<byte> desc = stackalloc byte[32];
        if (length - origin < 8) throw new InvalidDataException("This is not a CAF file.");
        stream.ReadExactly(header[..8]);
        if (!Sniff(header)) throw new InvalidDataException("This is not a CAF file.");
        if (BinaryPrimitives.ReadUInt16BigEndian(header[4..]) != 1) throw new NotSupportedException("Only CAF version 1 is supported.");

        bool first = true;
        double rate = 0;
        uint format = 0, flags = 0;
        int bytesPerPacket = 0, framesPerPacket = 0, channels = 0, bits = 0;
        byte[]? cookie = null, table = null, layout = null;
        long packetCount = -1, validFrames = -1;
        int priming = 0, remainder = 0;
        long audioStart = -1, audioEnd = -1;
        AudioTags tags = AudioTags.Empty;
        byte[]? markers = null, regions = null, strings = null, midi = null;
        List<byte[]> instruments = [];
        long position = origin + 8;
        while (position + 12 <= length)
        {
            stream.Position = position;
            stream.ReadExactly(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header);
            long size = BinaryPrimitives.ReadInt64BigEndian(header[4..]);
            long start = position + 12;
            bool isData = type == Code("data");
            // Only the audio data may have an unknown size (-1), and then it runs to the end of the file.
            if (size == -1 && isData) size = length - start;
            if (size < 0) throw new InvalidDataException("A CAF chunk has a negative size.");
            // Compared against what is left, so that a size near Int64.MaxValue cannot overflow.
            bool cut = size > length - start;
            long end = cut ? length : start + size;

            if (first && type != Code("desc")) throw new InvalidDataException("The CAF file does not start with its audio description.");
            if (type == Code("desc"))
            {
                if (size < 32 || end - start < 32) throw new InvalidDataException("The CAF audio description is too short.");
                stream.ReadExactly(desc);
                rate = BinaryPrimitives.ReadDoubleBigEndian(desc);
                format = BinaryPrimitives.ReadUInt32BigEndian(desc[8..]);
                flags = BinaryPrimitives.ReadUInt32BigEndian(desc[12..]);
                bytesPerPacket = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(desc[16..]), int.MaxValue);
                framesPerPacket = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(desc[20..]), int.MaxValue);
                channels = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(desc[24..]), int.MaxValue);
                bits = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(desc[28..]), int.MaxValue);
                if (format == 0 || channels == 0 || !(rate > 0) || double.IsInfinity(rate)) throw new InvalidDataException("The CAF audio description is invalid.");
            }
            else if (type == Code("kuki"))
            {
                if (size > MaxCookieBytes) throw new InvalidDataException("The CAF magic cookie is too large.");
                cookie = ReadBytes(stream, (int)(end - start));
            }
            else if (type == Code("chan") && size <= MaxLayoutBytes)
            {
                layout = ReadBytes(stream, (int)(end - start));
            }
            else if (type == Code("pakt"))
            {
                if (size < 24) throw new InvalidDataException("The CAF packet table is too short.");
                if (size > MaxTableBytes) throw new NotSupportedException("The CAF packet table is too large.");
                byte[] pakt = ReadBytes(stream, (int)(end - start));
                if (pakt.Length < 24) throw new InvalidDataException("The CAF packet table is cut off.");
                packetCount = BinaryPrimitives.ReadInt64BigEndian(pakt);
                validFrames = BinaryPrimitives.ReadInt64BigEndian(pakt.AsSpan(8));
                priming = BinaryPrimitives.ReadInt32BigEndian(pakt.AsSpan(16));
                remainder = BinaryPrimitives.ReadInt32BigEndian(pakt.AsSpan(20));
                table = pakt[24..];
            }
            else if (type == Code("info") && size <= MaxInfoBytes)
            {
                tags = ReadInfo(ReadBytes(stream, (int)(end - start)));
            }
            else if (size <= MaxMetadataBytes && (type == Code("mark") || type == Code("regn") || type == Code("strg") || type == Code("inst") || type == Code("midi")))
            {
                byte[] contents = ReadBytes(stream, (int)(end - start));
                if (type == Code("mark")) markers ??= contents;
                else if (type == Code("regn")) regions ??= contents;
                else if (type == Code("strg")) strings ??= contents;
                else if (type == Code("midi")) midi ??= contents;
                else if (instruments.Count < 256) instruments.Add(contents);
            }
            else if (isData)
            {
                if (size < 4) throw new InvalidDataException("The CAF audio data chunk is too short.");
                audioStart = start + 4; // after mEditCount
                audioEnd = end;
            }
            first = false;
            if (cut || isData && end >= length) break;
            position = end;
        }

        if (first) throw new InvalidDataException("The CAF file has no audio description.");
        if (audioStart < 0) throw new InvalidDataException("The CAF file has no audio data.");
        return new CafFile
        {
            SampleRate = rate,
            FormatId = format,
            FormatFlags = flags,
            BytesPerPacket = bytesPerPacket,
            FramesPerPacket = framesPerPacket,
            Channels = channels,
            BitsPerChannel = bits,
            Cookie = cookie,
            ChannelLayout = layout,
            HasPacketTable = table is not null,
            ValidFrames = table is null ? -1 : validFrames,
            PrimingFrames = table is null ? 0 : priming,
            RemainderFrames = table is null ? 0 : remainder,
            DataStart = audioStart,
            DataEnd = audioEnd,
            Tags = tags,
            MarkerChunk = markers,
            RegionChunk = regions,
            StringsChunk = strings,
            InstrumentChunks = instruments,
            MidiChunk = midi,
            packetCount = packetCount,
            table = table,
        };
    }

    /// <summary>
    /// The packets: from the packet table, or, without one (or with an empty one), from the constant packet size and <paramref name="framesPerPacket"/>
    /// (the description's when it gives one). Packets are cut at the end of the audio data. <c>starts</c> has one more entry than the packets.
    /// </summary>
    public (long[] Offsets, int[] Sizes, long[] Starts) Packets(int framesPerPacket)
    {
        List<long> offsets = [];
        List<int> sizes = [];
        List<long> starts = [0];
        long offset = DataStart, frame = 0;
        if (table is null || packetCount <= 0 && BytesPerPacket > 0)
        {
            if (BytesPerPacket <= 0) throw new InvalidDataException("The CAF file has variable-size packets but no packet table.");
            int frames = FramesPerPacket > 0 ? FramesPerPacket : framesPerPacket;
            if (frames <= 0) throw new InvalidDataException("The CAF file has variable-length packets but no packet table.");
            for (; offset + BytesPerPacket <= DataEnd; offset += BytesPerPacket)
            {
                offsets.Add(offset);
                sizes.Add(BytesPerPacket);
                starts.Add(frame += frames);
            }
            return ([.. offsets], [.. sizes], [.. starts]);
        }

        // Each packet: its size unless the format gives one, then its frames unless the format gives them.
        int at = 0;
        for (long p = 0; p < packetCount; p++)
        {
            long size = BytesPerPacket > 0 ? BytesPerPacket : Varint(table, ref at);
            long frames = FramesPerPacket > 0 ? FramesPerPacket : Varint(table, ref at);
            if (size < 0 || frames < 0) break; // the table is cut off
            if (size == 0 || size > MaxPacketBytes || frames == 0 || frames > MaxPacketFrames) throw new InvalidDataException("A CAF packet description is invalid.");
            if (offset + size > DataEnd) break; // the audio is cut off
            offsets.Add(offset);
            sizes.Add((int)size);
            starts.Add(frame += frames);
            offset += size;
        }
        return ([.. offsets], [.. sizes], [.. starts]);
    }

    /// <summary>
    /// The frames that play out of <paramref name="total"/> decoded ones: the priming frames come first and the remainder frames are left out at the
    /// end; the packet table's valid frame count is what remains. Null when the table trims nothing or does not fit the audio.
    /// </summary>
    public (long Start, long Length)? Presentation(long total)
    {
        if (!HasPacketTable || PrimingFrames < 0 || RemainderFrames < 0 || ValidFrames < 0) return null;
        if (PrimingFrames + ValidFrames > total || PrimingFrames == 0 && ValidFrames >= total) return null;
        return (PrimingFrames, ValidFrames);
    }

    // A variable-length integer of the packet table: 7 bits a byte, most significant group first, the high bit set on every byte but the last.
    // -1 when the table ends first; a value of more than 56 bits is refused.
    internal static long Varint(ReadOnlySpan<byte> table, ref int at)
    {
        long value = 0;
        for (int i = 0; i < 8; i++)
        {
            if (at >= table.Length) return -1;
            byte b = table[at++];
            value = value << 7 | (long)(b & 0x7F);
            if ((b & 0x80) == 0) return value;
        }
        throw new InvalidDataException("A CAF packet table entry is too long.");
    }

    // The Information chunk: a count, then that many pairs of null-terminated UTF-8 strings. A damaged chunk gives the pairs before the damage.
    internal static AudioTags ReadInfo(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4) return AudioTags.Empty;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(data);
        data = data[4..];
        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        for (uint i = 0; i < count && data.Length > 0; i++)
        {
            int keyEnd = data.IndexOf((byte)0);
            if (keyEnd < 0) break;
            int valueEnd = data[(keyEnd + 1)..].IndexOf((byte)0);
            if (valueEnd < 0) break;
            string key = Encoding.UTF8.GetString(data[..keyEnd]);
            string value = Encoding.UTF8.GetString(data.Slice(keyEnd + 1, valueEnd)).Trim();
            if (value.Length > 0) fields.TryAdd(key, value);
            data = data[(keyEnd + 1 + valueEnd + 1)..];
        }
        if (fields.Count == 0) return AudioTags.Empty;
        string? Field(string key) => fields.TryGetValue(key, out string? value) ? value : null;
        static IReadOnlyList<string> List(string? value) => value is null ? [] : [value];
        (int track, int trackTotal) = AudioTags.ParseNumberPair(Field("track number"));
        string? year = Field("year");
        return new AudioTags
        {
            Title = Field("title"),
            Artists = List(Field("artist")),
            Album = Field("album"),
            Composer = Field("composer"),
            Genres = List(Field("genre")),
            Comment = Field("comments"),
            Copyright = Field("copyright"),
            TrackNumber = track,
            TrackTotal = trackTotal,
            Date = year,
            Year = AudioTags.ParseYear(year),
        };
    }

    /// <summary>The four-character code of <paramref name="name"/>.</summary>
    public static uint Code(string name) => BinaryPrimitives.ReadUInt32BigEndian(Encoding.ASCII.GetBytes(name));

    /// <summary>The four characters of <paramref name="code"/>, control characters shown as '?'.</summary>
    public static string Name(uint code) =>
        new([.. Encoding.ASCII.GetString(BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(code))).Select(c => char.IsControl(c) ? '?' : c)]);

    private static byte[] ReadBytes(Stream stream, int count)
    {
        byte[] bytes = new byte[count];
        stream.ReadExactly(bytes);
        return bytes;
    }
}
