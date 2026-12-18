using System.Buffers.Binary;

namespace Aibell.Audio;

/// <summary>An entry of an MP4 edit list: segment_duration in movie ticks, media_time in media ticks (−1 for an empty edit), and the media rate.</summary>
/// <param name="SegmentDuration">The edit's duration in movie ticks.</param>
/// <param name="MediaTime">Where the edit starts in the media, in media ticks; -1 for an empty edit (silence).</param>
/// <param name="RateInteger">The integer part of the media rate (1 for normal play).</param>
/// <param name="RateFraction">The fractional part of the media rate.</param>
public readonly record struct Mp4EditListEntry(long SegmentDuration, long MediaTime, int RateInteger, int RateFraction);

/// <summary>
/// The sample table of the first audio track of an MP4 file whose sample entry a caller accepts (ISO/IEC 14496-12): the sample entry, the time
/// scales, where each sample is, how big and how long, and the edit list. Written from the specification. In a fragmented file (ISO/IEC 14496-12
/// 8.8) the samples of the movie fragments follow those of the sample table (<see cref="Mp4Fragments"/>). An encrypted sample entry (<c>enca</c>,
/// ISO/IEC 23001-7) counts as its original format; <see cref="CreateDecryptor"/> then decrypts its samples with the caller's keys.
/// </summary>
public sealed class Mp4AudioTrack
{
    private const int MaxMovieBytes = 256 << 20;
    private const int MaxSampleBytes = 1 << 20;

    private readonly Mp4TrackEncryption? encryption;
    private readonly int[] descriptions;

    private Mp4AudioTrack(uint entryType, byte[] entry, uint mediaTimescale, uint movieTimescale, long[] offsets, int[] sizes, long[] durations, Mp4EditListEntry[] edits,
        Mp4TrackEncryption? encryption, int[] descriptions)
    {
        this.encryption = encryption;
        this.descriptions = descriptions;
        EntryType = entryType;
        Entry = entry;
        MediaTimescale = mediaTimescale;
        MovieTimescale = movieTimescale;
        Offsets = offsets;
        Sizes = sizes;
        Durations = durations;
        Edits = edits;
    }

    /// <summary>The four-character type of the sample entry, big-endian; for an encrypted entry, the type of its original format.</summary>
    public uint EntryType { get; }

    /// <summary>The sample entry's content after its box header: the audio sample entry fields, then its child boxes.</summary>
    public byte[] Entry { get; }

    /// <summary>The ticks per second of the track's media (mdhd), the unit of <see cref="Durations"/> and of the edits' media time.</summary>
    public uint MediaTimescale { get; }

    /// <summary>The ticks per second of the movie (mvhd), the unit of the edits' segment duration.</summary>
    public uint MovieTimescale { get; }

    /// <summary>The file offset of each sample.</summary>
    public long[] Offsets { get; }

    /// <summary>The size of each sample in bytes.</summary>
    public int[] Sizes { get; }

    /// <summary>The duration of each sample in media ticks.</summary>
    public long[] Durations { get; }

    /// <summary>The track's edit list (elst), empty when it has none.</summary>
    public Mp4EditListEntry[] Edits { get; }

    /// <summary>The file's iTunes-style tags (<see cref="Mp4Metadata"/>); <see cref="AudioTags.Empty"/> when it has none.</summary>
    public AudioTags Tags { get; private set; } = AudioTags.Empty;

    /// <summary>True when samples of the track use an encrypted sample entry.</summary>
    public bool IsEncrypted => encryption is not null && descriptions.Any(d => d >= 1 && d <= encryption.Protections.Count && encryption.Protections[d - 1] is { IsProtected: true });

    /// <summary>
    /// A decryptor for the track's samples (sample i is packet i of <see cref="Offsets"/>), or null when the track is not encrypted. Throws
    /// <see cref="AudioKeyException"/> when <paramref name="keys"/> lacks a key the samples need.
    /// </summary>
    /// <param name="keys">The keys the caller holds, or null.</param>
    /// <returns>The decryptor (dispose it with the decoder), or null.</returns>
    /// <exception cref="AudioKeyException">The track is encrypted and a key it needs is missing.</exception>
    public Mp4SampleDecryptor? CreateDecryptor(AudioDecryptionKeys? keys) => encryption?.CreateDecryptor(descriptions, keys);

    // The presentation of a track of `total` frames at `rate` Hz: a single media edit at normal rate trims it, otherwise all of it plays.
    internal (long Start, long Length) Presentation(long total, int rate)
    {
        long start = 0, length = total;
        Mp4EditListEntry[] media = [.. Edits.Where(e => e.MediaTime >= 0)];
        if (Edits.Length == 1 && media.Length == 1 && media[0].RateInteger == 1 && MovieTimescale != 0 && MediaTimescale != 0)
        {
            start = Math.Min(length, media[0].MediaTime * rate / MediaTimescale);
            if (media[0].SegmentDuration > 0) length = Math.Min(length - start, media[0].SegmentDuration * rate / MovieTimescale);
            else length -= start;
        }
        return (start, length);
    }

    /// <summary>A four-character code as a big-endian number.</summary>
    /// <param name="name">Four ASCII characters, such as <c>"mp4a"</c>.</param>
    /// <returns>The code as <see cref="EntryType"/> holds it.</returns>
    public static uint Tag(string name) => BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(name));

    /// <summary>
    /// Reads the first sound track whose first sample entry has a type <paramref name="accept"/> takes. Throws <see cref="NotSupportedException"/>
    /// when there is none (or it holds no samples) and <see cref="InvalidDataException"/> for a damaged file.
    /// </summary>
    /// <param name="stream">The MP4 file, seekable. It is not disposed.</param>
    /// <param name="accept">Tells whether a sample entry type (see <see cref="Tag"/>) is one the caller decodes.</param>
    /// <returns>The track's sample table.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="accept"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file has no accepted track with samples.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    public static Mp4AudioTrack Read(Stream stream, Func<uint, bool> accept) => Read(stream, accept, null);

    /// <summary>
    /// <see cref="Read(Stream, Func{uint, bool})"/> for a codec of constant packets, which QuickTime may count in frames: a sample table whose
    /// samples are all 1 byte and 1 tick long (QuickTime's convention for constant-size compressed sound) counts frames, not packets. Each chunk
    /// then becomes one sample of the whole packets its frames fill, sized from the packet size <paramref name="constantPackets"/> gives for the
    /// sample entry (its type and content). Such a track cannot be encrypted or fragmented.
    /// </summary>
    /// <param name="stream">The MP4 file, seekable. It is not disposed.</param>
    /// <param name="accept">Tells whether a sample entry type (see <see cref="Tag"/>) is one the caller decodes.</param>
    /// <param name="constantPackets">The frames and bytes of one packet for a sample entry, or null when its packets vary; null for none.</param>
    /// <returns>The track's sample table.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="accept"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, the file has no accepted track with samples, or a track counted in frames
    /// is encrypted or fragmented.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    public static Mp4AudioTrack Read(Stream stream, Func<uint, bool> accept, Func<uint, byte[], (int FramesPerPacket, int BytesPerPacket)?>? constantPackets)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(accept);
        if (!stream.CanSeek) throw new NotSupportedException("MP4 decoding needs a seekable stream.");
        byte[] movie = ReadMovieBox(stream);
        long fileLength = stream.Length;
        List<(uint Type, int Start, int End)> top = Children(movie, 0, movie.Length);
        uint movieTimescale = Find(top, "mvhd") is { } mvhd ? ReadTimescale(movie, mvhd) : 0;
        foreach (var trak in top)
        {
            if (trak.Type != Tag("trak")) continue;
            Mp4AudioTrack? track = TryReadTrack(stream, movie, top, trak, movieTimescale, fileLength, accept, constantPackets);
            if (track is null) continue;
            track.Tags = Mp4Metadata.Read(movie);
            return track;
        }
        throw new NotSupportedException("The MP4 file holds no track of this kind.");
    }

    // The movie box, or null when the file has none.
    internal static byte[]? TryReadMovieBox(Stream stream)
    {
        try
        {
            return ReadMovieBox(stream);
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }

    private static byte[] ReadMovieBox(Stream stream)
    {
        long length = stream.Length;
        Span<byte> header = stackalloc byte[16];
        stream.Seek(0, SeekOrigin.Begin);
        while (stream.Position + 8 <= length)
        {
            long start = stream.Position;
            stream.ReadExactly(header[..8]);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            int headerSize = 8;
            if (size == 1)
            {
                stream.ReadExactly(header[8..16]);
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
                headerSize = 16;
            }
            else if (size == 0) size = length - start;
            if (size < headerSize || size > length - start) break;
            if (type == Tag("moov"))
            {
                if (size - headerSize > MaxMovieBytes) throw new InvalidDataException("The MP4 movie box is too large.");
                byte[] movie = new byte[size - headerSize];
                stream.ReadExactly(movie);
                return movie;
            }
            stream.Seek(start + size, SeekOrigin.Begin);
        }
        throw new NotSupportedException("The file has no MP4 movie box.");
    }

    private static List<(uint Type, int Start, int End)> Children(byte[] data, int start, int end)
    {
        List<(uint, int, int)> boxes = [];
        int position = start;
        while (end - position >= 8)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position));
            uint type = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 4));
            int header = 8;
            if (size == 1)
            {
                if (end - position < 16) break;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(position + 8));
                header = 16;
            }
            else if (size == 0) size = end - position;
            if (size < header || size > end - position) break;
            boxes.Add((type, position + header, position + (int)size));
            position += (int)size;
        }
        return boxes;
    }

    private static (uint Type, int Start, int End)? Find(List<(uint Type, int Start, int End)> boxes, string type)
    {
        uint wanted = Tag(type);
        foreach (var box in boxes)
        {
            if (box.Type == wanted) return box;
        }
        return null;
    }

    // mvhd and mdhd: version and flags, then times (4 or 8 bytes each) and the time scale.
    private static uint ReadTimescale(byte[] movie, (uint Type, int Start, int End) header)
    {
        int at = header.Start + (movie[header.Start] == 1 ? 20 : 12);
        if (header.End - at < 4) throw new InvalidDataException("A MP4 header box is damaged.");
        return BinaryPrimitives.ReadUInt32BigEndian(movie.AsSpan(at));
    }

    private static Mp4AudioTrack? TryReadTrack(Stream stream, byte[] movie, List<(uint Type, int Start, int End)> top, (uint Type, int Start, int End) trak,
        uint movieTimescale, long fileLength, Func<uint, bool> accept, Func<uint, byte[], (int FramesPerPacket, int BytesPerPacket)?>? constantPackets)
    {
        var trakChildren = Children(movie, trak.Start, trak.End);
        if (Find(trakChildren, "mdia") is not { } mdia) return null;
        var mdiaChildren = Children(movie, mdia.Start, mdia.End);
        if (Find(mdiaChildren, "hdlr") is not { } hdlr || hdlr.End - hdlr.Start < 12 || BinaryPrimitives.ReadUInt32BigEndian(movie.AsSpan(hdlr.Start + 8)) != Tag("soun")) return null;
        if (Find(mdiaChildren, "minf") is not { } minf || Find(Children(movie, minf.Start, minf.End), "stbl") is not { } stbl) return null;
        var table = Children(movie, stbl.Start, stbl.End);
        if (Find(table, "stsd") is not { } stsd || stsd.End - stsd.Start < 8) return null;
        var entries = Children(movie, stsd.Start + 8, stsd.End);
        uint[] types = [.. entries.Select(e => Mp4Protection.FormatOf(e.Type, movie.AsSpan(e.Start, e.End - e.Start)))];
        if (entries.Count == 0 || !accept(types[0])) return null;
        Mp4TrackEncryption? encryption = Mp4TrackEncryption.For([.. entries.Select(e => Mp4Protection.Read(e.Type, movie.AsSpan(e.Start, e.End - e.Start)))]);
        if (Find(mdiaChildren, "mdhd") is not { } mdhd) throw new InvalidDataException("The audio track has no media header.");
        uint mediaTimescale = ReadTimescale(movie, mdhd);
        if (mediaTimescale == 0) throw new InvalidDataException("The audio track has no time scale.");
        if (Find(table, "stsz") is not { } stsz || Find(table, "stsc") is not { } stsc || Find(table, "stts") is not { } stts) throw new InvalidDataException("The audio track has no sample table.");
        bool wide = Find(table, "stco") is null;
        if ((Find(table, "stco") ?? Find(table, "co64")) is not { } chunks) throw new InvalidDataException("The audio track has no chunk offsets.");

        long[] offsets;
        int[] sizes, descriptions;
        long[] durations;
        if (CountsFrames(movie, stsz, stts) && constantPackets?.Invoke(types[0], movie[entries[0].Start..entries[0].End]) is (int framesPerPacket, int bytesPerPacket)
            && framesPerPacket > 0 && bytesPerPacket > 0)
        {
            if (encryption is not null || Find(top, "mvex") is not null) throw new NotSupportedException("An encrypted or fragmented track counted in frames is not supported.");
            uint frames = BinaryPrimitives.ReadUInt32BigEndian(movie.AsSpan(stsz.Start + 8));
            (offsets, sizes, durations, descriptions) = ReadChunkPackets(movie, stsc, chunks, wide, stts, frames, framesPerPacket, bytesPerPacket, fileLength);
        }
        else
        {
            sizes = ReadSizes(movie, stsz, fileLength);
            offsets = ReadOffsets(movie, stsc, chunks, wide, sizes, fileLength);
            if (offsets.Length < sizes.Length) sizes = sizes[..offsets.Length];
            durations = ReadDurations(movie, stts, offsets.Length);
            descriptions = Mp4SampleDescriptions.FromChunks(movie.AsSpan(stsc.Start, stsc.End - stsc.Start), ChunkCount(movie, chunks), offsets.Length);
        }
        encryption?.ReadSampleTable(stream, movie.AsSpan(stbl.Start, stbl.End - stbl.Start), descriptions, fileLength);
        if (Find(top, "mvex") is { } mvex && Find(trakChildren, "tkhd") is { } tkhd)
        {
            Mp4FragmentSamples fragments = new() { Encryption = encryption };
            Mp4Fragments.Read(stream, movie.AsSpan(mvex.Start, mvex.End - mvex.Start), ReadTrackId(movie, tkhd), fileLength, MaxSampleBytes, fragments);
            offsets = [.. offsets, .. fragments.Offsets];
            sizes = [.. sizes, .. fragments.Sizes];
            durations = [.. durations, .. fragments.Durations];
            descriptions = [.. descriptions, .. fragments.Descriptions];
        }
        if (offsets.Length == 0) throw new NotSupportedException("The audio track holds no samples.");
        // The samples decode with one configuration: every entry they use must be the first one's bytes (entries nothing uses do not matter).
        int first = Math.Min(descriptions[0], entries.Count) - 1;
        var entry = entries[first];
        foreach (int used in Mp4SampleDescriptions.Used(descriptions))
        {
            if (used > entries.Count) throw new InvalidDataException("An MP4 sample names a sample entry the track does not have.");
            var other = entries[used - 1];
            // An encrypted entry and its clear twin (a clear lead) differ only by their type and protection boxes: they decode alike.
            if (used - 1 == first) continue;
            if (types[used - 1] != types[first] || !Comparable(movie, other).SequenceEqual(Comparable(movie, entry)))
                throw new NotSupportedException("The MP4 track switches between different audio configurations.");
        }
        if (!accept(types[first])) return null;
        Mp4EditListEntry[] edits = ReadEdits(movie, trakChildren);
        return new Mp4AudioTrack(types[first], movie[entry.Start..entry.End], mediaTimescale, movieTimescale, offsets, sizes, durations, edits, encryption, descriptions);
    }

    // A sample entry's content without its protection scheme information box, for comparing an encrypted entry with a clear one.
    private static byte[] Comparable(byte[] movie, (uint Type, int Start, int End) entry)
    {
        ReadOnlySpan<byte> content = movie.AsSpan(entry.Start, entry.End - entry.Start);
        if (content.Length < 28) return content.ToArray();
        int version = BinaryPrimitives.ReadUInt16BigEndian(content[8..]);
        int first = Math.Min(content.Length, 28 + version switch { 1 => 16, 2 => 36, _ => 0 });
        List<byte> kept = [.. content[..first]];
        // Child boxes lie back to back: each starts where the previous one ended.
        int boxStart = first;
        foreach ((uint type, int _, int end) in Mp4Protection.Children(content[first..]))
        {
            if (type != Tag("sinf")) kept.AddRange(content[boxStart..(first + end)]);
            boxStart = first + end;
        }
        return [.. kept];
    }

    private static long ChunkCount(byte[] movie, (uint Type, int Start, int End) chunks) =>
        chunks.End - chunks.Start >= 8 ? BinaryPrimitives.ReadUInt32BigEndian(movie.AsSpan(chunks.Start + 4)) : 0;

    // tkhd: version and flags, creation and modification times (4 or 8 bytes each), then track_ID.
    private static uint ReadTrackId(byte[] movie, (uint Type, int Start, int End) tkhd)
    {
        int at = movie[tkhd.Start] == 1 ? 20 : 12;
        if (tkhd.End - tkhd.Start < at + 4) throw new InvalidDataException("The track header is damaged.");
        return BinaryPrimitives.ReadUInt32BigEndian(movie.AsSpan(tkhd.Start + at));
    }

    private static Mp4EditListEntry[] ReadEdits(byte[] movie, List<(uint Type, int Start, int End)> trakChildren)
    {
        if (Find(trakChildren, "edts") is not { } edts || Find(Children(movie, edts.Start, edts.End), "elst") is not { } elst) return [];
        ReadOnlySpan<byte> data = movie.AsSpan(elst.Start, elst.End - elst.Start);
        if (data.Length < 8) return [];
        int version = data[0];
        int entrySize = version == 1 ? 20 : 12;
        long count = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data[4..]), (data.Length - 8) / entrySize);
        Mp4EditListEntry[] edits = new Mp4EditListEntry[count];
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> e = data[(8 + i * entrySize)..];
            long duration = version == 1 ? (long)BinaryPrimitives.ReadUInt64BigEndian(e) : BinaryPrimitives.ReadUInt32BigEndian(e);
            long mediaTime = version == 1 ? BinaryPrimitives.ReadInt64BigEndian(e[8..]) : BinaryPrimitives.ReadInt32BigEndian(e[4..]);
            ReadOnlySpan<byte> rate = e[(version == 1 ? 16 : 8)..];
            edits[i] = new Mp4EditListEntry(duration, mediaTime, BinaryPrimitives.ReadInt16BigEndian(rate), BinaryPrimitives.ReadInt16BigEndian(rate[2..]));
        }
        return edits;
    }

    private static int[] ReadSizes(byte[] movie, (uint Type, int Start, int End) box, long fileLength)
    {
        ReadOnlySpan<byte> data = movie.AsSpan(box.Start, box.End - box.Start);
        if (data.Length < 12) throw new InvalidDataException("The sample size table is damaged.");
        uint fixedSize = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        uint count = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        if (count > fileLength) throw new InvalidDataException("The sample size table is damaged.");
        int[] sizes = new int[count];
        if (fixedSize != 0)
        {
            if (fixedSize > MaxSampleBytes) throw new InvalidDataException("An MP4 sample is implausibly large.");
            Array.Fill(sizes, (int)fixedSize);
            return sizes;
        }
        if (data.Length - 12 < (long)count * 4) throw new InvalidDataException("The sample size table is truncated.");
        for (int i = 0; i < sizes.Length; i++)
        {
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data[(12 + i * 4)..]);
            if (size > MaxSampleBytes) throw new InvalidDataException("An MP4 sample is implausibly large.");
            sizes[i] = (int)size;
        }
        return sizes;
    }

    private static long[] ReadOffsets(byte[] movie, (uint Type, int Start, int End) stsc, (uint Type, int Start, int End) chunkBox, bool wide, int[] sizes, long fileLength)
    {
        ReadOnlySpan<byte> map = movie.AsSpan(stsc.Start, stsc.End - stsc.Start);
        if (map.Length < 8) throw new InvalidDataException("The sample-to-chunk table is damaged.");
        uint runs = BinaryPrimitives.ReadUInt32BigEndian(map[4..]);
        if (map.Length - 8 < (long)runs * 12) throw new InvalidDataException("The sample-to-chunk table is truncated.");
        ReadOnlySpan<byte> chunks = movie.AsSpan(chunkBox.Start, chunkBox.End - chunkBox.Start);
        if (chunks.Length < 8) throw new InvalidDataException("The chunk offset table is damaged.");
        uint chunkCount = BinaryPrimitives.ReadUInt32BigEndian(chunks[4..]);
        int entrySize = wide ? 8 : 4;
        if (chunks.Length - 8 < (long)chunkCount * entrySize) throw new InvalidDataException("The chunk offset table is truncated.");

        List<long> offsets = new(sizes.Length);
        int sample = 0;
        for (int run = 0; run < runs && sample < sizes.Length; run++)
        {
            uint firstChunk = BinaryPrimitives.ReadUInt32BigEndian(map[(8 + run * 12)..]);
            uint perChunk = BinaryPrimitives.ReadUInt32BigEndian(map[(12 + run * 12)..]);
            uint lastChunk = run + 1 < runs ? BinaryPrimitives.ReadUInt32BigEndian(map[(8 + (run + 1) * 12)..]) - 1 : chunkCount;
            if (firstChunk < 1) throw new InvalidDataException("The sample-to-chunk table is damaged.");
            for (uint chunk = firstChunk; chunk <= Math.Min(lastChunk, chunkCount) && sample < sizes.Length; chunk++)
            {
                ReadOnlySpan<byte> entry = chunks[(8 + (int)(chunk - 1) * entrySize)..];
                long position = wide ? (long)BinaryPrimitives.ReadUInt64BigEndian(entry) : BinaryPrimitives.ReadUInt32BigEndian(entry);
                for (uint i = 0; i < perChunk && sample < sizes.Length; i++)
                {
                    // A sample that reaches past the end of the file (a cut-off download) ends the track there.
                    if (position < 0 || position + sizes[sample] > fileLength) return [.. offsets];
                    offsets.Add(position);
                    position += sizes[sample];
                    sample++;
                }
            }
        }
        return [.. offsets];
    }

    // stsz with a fixed size of 1 and stts with a first duration of 1: QuickTime counting the frames of constant-size compressed sound.
    private static bool CountsFrames(byte[] movie, (uint Type, int Start, int End) stsz, (uint Type, int Start, int End) stts) =>
        stsz.End - stsz.Start >= 12 && stts.End - stts.Start >= 16
        && BinaryPrimitives.ReadUInt32BigEndian(movie.AsSpan(stsz.Start + 4)) == 1
        && BinaryPrimitives.ReadUInt32BigEndian(movie.AsSpan(stts.Start + 12)) == 1;

    // A track counted in frames as one sample per chunk: the whole packets of the chunk's frames (a part packet is dropped), its duration the
    // ticks of all its frames, its sample entry the chunk's. A chunk that reaches past the end of the file keeps the packets inside it, and ends the track.
    private static (long[] Offsets, int[] Sizes, long[] Durations, int[] Descriptions) ReadChunkPackets(byte[] movie, (uint Type, int Start, int End) stsc,
        (uint Type, int Start, int End) chunkBox, bool wide, (uint Type, int Start, int End) stts, uint frameCount, int framesPerPacket, int bytesPerPacket, long fileLength)
    {
        ReadOnlySpan<byte> map = movie.AsSpan(stsc.Start, stsc.End - stsc.Start);
        if (map.Length < 8) throw new InvalidDataException("The sample-to-chunk table is damaged.");
        uint runs = BinaryPrimitives.ReadUInt32BigEndian(map[4..]);
        if (map.Length - 8 < (long)runs * 12) throw new InvalidDataException("The sample-to-chunk table is truncated.");
        ReadOnlySpan<byte> chunks = movie.AsSpan(chunkBox.Start, chunkBox.End - chunkBox.Start);
        if (chunks.Length < 8) throw new InvalidDataException("The chunk offset table is damaged.");
        uint chunkCount = BinaryPrimitives.ReadUInt32BigEndian(chunks[4..]);
        int entrySize = wide ? 8 : 4;
        if (chunks.Length - 8 < (long)chunkCount * entrySize) throw new InvalidDataException("The chunk offset table is truncated.");
        ReadOnlySpan<byte> times = movie.AsSpan(stts.Start, stts.End - stts.Start);
        long timeRuns = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(times[4..]), (times.Length - 8) / 8);
        long timeRun = -1, timeLeft = 0, delta = 1;

        List<long> offsets = [];
        List<int> sizes = [];
        List<long> durations = [];
        List<int> descriptions = [];
        long framesLeft = frameCount;
        for (int run = 0; run < runs && framesLeft > 0; run++)
        {
            uint firstChunk = BinaryPrimitives.ReadUInt32BigEndian(map[(8 + run * 12)..]);
            uint perChunk = BinaryPrimitives.ReadUInt32BigEndian(map[(12 + run * 12)..]);
            int description = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(map[(16 + run * 12)..]), int.MaxValue);
            uint lastChunk = run + 1 < runs ? BinaryPrimitives.ReadUInt32BigEndian(map[(8 + (run + 1) * 12)..]) - 1 : chunkCount;
            if (firstChunk < 1) throw new InvalidDataException("The sample-to-chunk table is damaged.");
            for (uint chunk = firstChunk; chunk <= Math.Min(lastChunk, chunkCount) && framesLeft > 0; chunk++)
            {
                ReadOnlySpan<byte> entry = chunks[(8 + (int)(chunk - 1) * entrySize)..];
                long position = wide ? (long)BinaryPrimitives.ReadUInt64BigEndian(entry) : BinaryPrimitives.ReadUInt32BigEndian(entry);
                long frames = Math.Min(perChunk, framesLeft);
                framesLeft -= frames;
                long packets = frames / framesPerPacket;
                bool cut = position < 0 || position + packets * bytesPerPacket > fileLength;
                if (cut) packets = position < 0 ? 0 : Math.Max(0, (fileLength - position) / bytesPerPacket);
                if ((long)packets * bytesPerPacket > MaxSampleBytes) throw new InvalidDataException("An MP4 chunk is implausibly large.");
                long ticks = 0;
                for (long n = frames; n > 0;)
                {
                    if (timeLeft == 0 && timeRun + 1 < timeRuns)
                    {
                        timeRun++;
                        timeLeft = BinaryPrimitives.ReadUInt32BigEndian(times[(int)(8 + timeRun * 8)..]);
                        delta = BinaryPrimitives.ReadUInt32BigEndian(times[(int)(12 + timeRun * 8)..]);
                        continue;
                    }
                    long take = timeLeft == 0 ? n : Math.Min(n, timeLeft);
                    ticks += take * delta;
                    timeLeft = Math.Max(0, timeLeft - take);
                    n -= take;
                }
                if (packets > 0)
                {
                    offsets.Add(position);
                    sizes.Add((int)(packets * bytesPerPacket));
                    durations.Add(ticks);
                    descriptions.Add(description);
                }
                if (cut) return ([.. offsets], [.. sizes], [.. durations], [.. descriptions]);
            }
        }
        return ([.. offsets], [.. sizes], [.. durations], [.. descriptions]);
    }

    // The duration of each of the first `count` samples; samples the table does not cover get the last duration it gives.
    private static long[] ReadDurations(byte[] movie, (uint Type, int Start, int End) stts, int count)
    {
        ReadOnlySpan<byte> data = movie.AsSpan(stts.Start, stts.End - stts.Start);
        if (data.Length < 8) throw new InvalidDataException("The time-to-sample table is damaged.");
        uint runs = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if (data.Length - 8 < (long)runs * 8) throw new InvalidDataException("The time-to-sample table is truncated.");
        long[] durations = new long[count];
        int sample = 0;
        long delta = 0;
        for (int run = 0; run < runs && sample < count; run++)
        {
            uint repeat = BinaryPrimitives.ReadUInt32BigEndian(data[(8 + run * 8)..]);
            delta = BinaryPrimitives.ReadUInt32BigEndian(data[(12 + run * 8)..]);
            for (uint i = 0; i < repeat && sample < count; i++) durations[sample++] = delta;
        }
        for (; sample < count; sample++) durations[sample] = delta;
        return durations;
    }
}
