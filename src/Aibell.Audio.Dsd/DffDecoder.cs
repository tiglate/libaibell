using System.Buffers.Binary;

namespace Aibell.Audio.Dsd;

/// <summary>
/// DSDIFF files (.dff, Philips' DSDIFF 1.5): big-endian "FRM8" form of type "DSD " whose "PROP"/"SND " chunk gives the rate ("FS  "), the
/// channels ("CHNL") and the compression ("CMPR"), followed by the "DSD " sound chunk, one byte per channel in turn, most significant bit first.
/// DST-compressed sound ("DST " sound chunk: an "FRTE" frame count, then one "DSTF" chunk per 1/75 s frame, each optionally followed by a
/// "DSTC" CRC) is decoded frame by frame (<see cref="DstFrameDecoder"/>); a damaged frame plays as silence. Channels are put in WAVE order
/// (left, right, centre, LFE, surround left, surround right). The edited master information ("DIIN", 3.7) gives the markers
/// (<see cref="Markers"/>), the edited master ID (<see cref="EditedMasterId"/>) and, with the comments, the tags.
/// </summary>
public sealed class DffDecoder : DsdDecoder
{
    private const int ReadBlock = 8192;

    private readonly Stream stream;
    private readonly long dataStart;
    private readonly int[] sourceOf;
    private readonly byte[] interleaved;

    // DST: each frame's data position and size, the frame decoder, and the last frame decoded (per file channel).
    private readonly long[]? frameOffsets;
    private readonly int[]? frameSizes;
    private readonly DstFrameDecoder? dst;
    private readonly int frameLength;
    private readonly byte[][]? frame;
    private byte[] frameData = [];
    private long decodedFrame = -1;

    /// <summary>
    /// The markers of the edited master information ('MARK' chunks, DSDIFF 1.5, 3.7.2), in file order: track starts and stops, the program
    /// start and indexes. Empty when the file has none; a damaged marker is left out.
    /// </summary>
    public IReadOnlyList<DffMarker> Markers { get; private set; } = [];

    /// <summary>
    /// The edited master ID ('EMID', 3.7.1): an identifier whose length and contents each application chooses (date, time, machine name,
    /// serial number…), as its bytes; empty when the file has none.
    /// </summary>
    public ReadOnlyMemory<byte> EditedMasterId { get; private set; }

    private DffDecoder(Stream stream, int rate, int[] sourceOf, long sampleCount, long dataStart)
        : base(rate, sourceOf.Length, sampleCount)
    {
        this.stream = stream;
        this.dataStart = dataStart;
        this.sourceOf = sourceOf;
        interleaved = new byte[ReadBlock * sourceOf.Length];
    }

    private DffDecoder(Stream stream, int rate, int[] sourceOf, int frameLength, long[] frameOffsets, int[] frameSizes)
        : base(rate, sourceOf.Length, (long)frameOffsets.Length * frameLength * 8)
    {
        this.stream = stream;
        this.sourceOf = sourceOf;
        interleaved = [];
        this.frameLength = frameLength;
        this.frameOffsets = frameOffsets;
        this.frameSizes = frameSizes;
        dst = new DstFrameDecoder(sourceOf.Length, frameLength);
        frame = new byte[sourceOf.Length][];
        for (int c = 0; c < frame.Length; c++) frame[c] = new byte[frameLength];
    }

    /// <summary>True when the bytes start a DSDIFF file.</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) =>
        head.Length >= 16 && head[..4].SequenceEqual("FRM8"u8) && head.Slice(12, 4).SequenceEqual("DSD "u8);

    /// <summary>Reads the headers and prepares the filter; the PCM rate is the DSD rate / 32.</summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The stream is not a DSDIFF file or its headers are damaged.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file uses a rate, channel count or feature the decoder does not implement.</exception>
    /// <example>
    /// <code language="csharp">
    /// using DffDecoder decoder = DffDecoder.Open(File.OpenRead(path));
    /// Console.WriteLine($"DSD{decoder.DsdRate / 44100} → {decoder.SampleRate} Hz PCM");
    /// </code>
    /// </example>
    public static DffDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("DSDIFF decoding needs a seekable stream.");
        Span<byte> head = stackalloc byte[16];
        stream.ReadExactly(head);
        if (!Sniff(head)) throw new InvalidDataException("This is not a DSDIFF file.");
        long formEnd = Math.Min(stream.Length, stream.Position - 4 + BinaryPrimitives.ReadInt64BigEndian(head[4..]));
        AudioTags tags = ReadTags(stream, stream.Position, formEnd, out byte[]? diin);
        int rate = 0;
        long absoluteStart = 0;
        string[]? ids = null;
        string? compression = null;
        long dataStart = -1, dataLength = 0, dstStart = -1, dstEnd = 0;
        Span<byte> chunk = stackalloc byte[12];
        while (stream.Position + 12 <= formEnd)
        {
            stream.ReadExactly(chunk);
            ReadOnlySpan<byte> id = chunk[..4];
            long size = BinaryPrimitives.ReadInt64BigEndian(chunk[4..]);
            if (size < 0) throw new InvalidDataException("A DSDIFF chunk has a negative size.");
            long start = stream.Position;
            if (id.SequenceEqual("PROP"u8)) ReadProperties(stream, start + size, ref rate, ref ids, ref compression, ref absoluteStart);
            else if (id.SequenceEqual("DST "u8))
            {
                dstStart = start;
                dstEnd = Math.Min(start + size, formEnd);
                break;
            }
            else if (id.SequenceEqual("DSD "u8))
            {
                dataStart = start;
                dataLength = Math.Min(size, stream.Length - start);
                break;
            }
            stream.Position = start + size + (size & 1);
        }
        if (rate == 0 || ids is null) throw new InvalidDataException("The DSDIFF properties are missing.");
        bool dst = compression == "DST " || (compression is null && dstStart >= 0);
        if (compression is not null and not "DSD " and not "DST ") throw new NotSupportedException($"DSDIFF compression \"{compression}\" is not supported.");
        int[] order = WaveOrder(ids);
        DffDecoder decoder;
        if (dst)
        {
            if (dstStart < 0) throw new InvalidDataException("The DSDIFF DST sound data is missing.");
            decoder = OpenDst(stream, rate, order, dstStart, dstEnd, tags);
        }
        else
        {
            if (dataStart < 0) throw new InvalidDataException("The DSDIFF sound data is missing.");
            long sampleCount = dataLength / ids.Length * 8;
            decoder = new DffDecoder(stream, rate, order, sampleCount, dataStart) { Tags = tags };
        }
        if (diin is not null) decoder.ReadEditedMasterInfo(diin, rate, absoluteStart, order);
        return decoder;
    }

    // The edited master information (3.7): the ID ('EMID', at most once) and the markers ('MARK', any number). A damaged chunk ends the list.
    private void ReadEditedMasterInfo(ReadOnlySpan<byte> data, int rate, long absoluteStart, int[] order)
    {
        List<DffMarker> markers = [];
        while (data.Length >= 12)
        {
            long size = BinaryPrimitives.ReadInt64BigEndian(data[4..]);
            if (size < 0 || size > data.Length - 12) break;
            ReadOnlySpan<byte> id = data[..4], body = data.Slice(12, (int)size);
            if (id.SequenceEqual("EMID"u8))
            {
                if (EditedMasterId.IsEmpty) EditedMasterId = body.ToArray();
            }
            else if (id.SequenceEqual("MARK"u8) && Marker(body, rate, absoluteStart, TotalFrames * Ratio, order) is { } marker)
            {
                markers.Add(marker);
            }
            data = data[(int)Math.Min(data.Length, 12 + size + (size & 1))..];
        }
        Markers = markers;
    }

    // MarkerChunk (3.7.2): ushort hours, uchar minutes, uchar seconds, ulong samples, long offset, ushort markType, ushort markChannel,
    // ushort TrackFlags, ulong count, then the text. The time is absolute, on a 24-hour axis at the DSD rate, and the sound data starts at
    // the absolute start time. A marker earlier than that start is taken to be past midnight when that puts it within the sound data
    // (DSDIFF 1.5 does not say); otherwise its position is negative.
    private static DffMarker? Marker(ReadOnlySpan<byte> body, int rate, long absoluteStart, long samples, int[] order)
    {
        if (body.Length < 22) return null;
        long offset = BinaryPrimitives.ReadInt32BigEndian(body[8..]);
        long sample = Time(body, rate) - absoluteStart + offset;
        long day = 24L * 3600 * rate;
        if (sample < 0 && sample + day <= samples) sample += day;
        int type = BinaryPrimitives.ReadUInt16BigEndian(body[12..]);
        int channel = BinaryPrimitives.ReadUInt16BigEndian(body[14..]);
        if (channel > order.Length) return null;
        // markChannel counts the channels as the file stores them; order[output] is the stored channel each output channel takes.
        if (channel > 0) channel = Array.IndexOf(order, channel - 1) + 1;
        int flags = BinaryPrimitives.ReadUInt16BigEndian(body[16..]);
        uint count = BinaryPrimitives.ReadUInt32BigEndian(body[18..]);
        string? text = null;
        if (count <= body.Length - 22)
        {
            text = System.Text.Encoding.UTF8.GetString(body.Slice(22, (int)count)).TrimEnd('\0').Trim();
            if (text.Length == 0) text = null;
        }
        return new DffMarker((DffMarkerType)type, sample, Math.DivRem(sample, Ratio, out long rest) - (rest < 0 ? 1 : 0), channel, flags, text);
    }

    // hours, minutes, seconds and samples (ABSS and MARK start alike), in DSD samples.
    private static long Time(ReadOnlySpan<byte> body, int rate) =>
        ((BinaryPrimitives.ReadUInt16BigEndian(body) * 60L + body[2]) * 60 + body[3]) * rate + BinaryPrimitives.ReadUInt32BigEndian(body[4..]);

    // The top-level "ID3 " chunk (not in DSDIFF 1.5 but written by most tools), then "DIIN" (3.7: "DITI" title, 3.7.4, "DIAR" artist,
    // 3.7.3) and the first general comment of "COMT" (3.6). Damaged chunks are skipped; the stream is left where it was. The "DIIN" contents are kept for
    // the markers.
    private static AudioTags ReadTags(Stream stream, long first, long formEnd, out byte[]? diin)
    {
        diin = null;
        AudioTags id3 = AudioTags.Empty;
        string? title = null, artist = null, comment = null;
        Span<byte> chunk = stackalloc byte[12];
        long position = first;
        while (position + 12 <= formEnd)
        {
            stream.Position = position;
            stream.ReadExactly(chunk);
            long size = BinaryPrimitives.ReadInt64BigEndian(chunk[4..]);
            long start = position + 12;
            if (size < 0 || start + size > formEnd) break;
            ReadOnlySpan<byte> id = chunk[..4];
            if (id.SequenceEqual("ID3 "u8) && id3.IsEmpty) id3 = ReadId3v2At(stream, start, start + size);
            else if (id.SequenceEqual("DIIN"u8) && size <= MaxTextChunk && diin is null)
            {
                diin = Read(stream, start, size);
                ReadEditedMaster(diin, ref title, ref artist);
            }
            else if (id.SequenceEqual("COMT"u8) && size <= MaxTextChunk) comment ??= GeneralComment(Read(stream, start, size));
            position = start + size + (size & 1);
        }
        stream.Position = first;
        AudioTags text = new() { Title = title, Artists = artist is null ? [] : [artist], Comment = comment };
        return id3.MergeWith(text.IsEmpty ? AudioTags.Empty : text);
    }

    private const int MaxTextChunk = 1 << 20;

    private static byte[] Read(Stream stream, long start, long size)
    {
        byte[] data = new byte[size];
        stream.Position = start;
        stream.ReadExactly(data);
        return data;
    }

    private static void ReadEditedMaster(ReadOnlySpan<byte> data, ref string? title, ref string? artist)
    {
        while (data.Length >= 12)
        {
            long size = BinaryPrimitives.ReadInt64BigEndian(data[4..]);
            if (size < 0 || size > data.Length - 12) return;
            ReadOnlySpan<byte> id = data[..4], body = data.Slice(12, (int)size);
            if (id.SequenceEqual("DITI"u8)) title ??= CountedText(body);
            else if (id.SequenceEqual("DIAR"u8)) artist ??= CountedText(body);
            data = data[(int)Math.Min(data.Length, 12 + size + (size & 1))..];
        }
    }

    // ulong count, then that many bytes of text.
    private static string? CountedText(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4) return null;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(body);
        if (count > body.Length - 4) return null;
        string text = System.Text.Encoding.UTF8.GetString(body.Slice(4, (int)count)).TrimEnd('\0').Trim();
        return text.Length == 0 ? null : text;
    }

    // numComments, then per comment: a 6-byte time stamp, cmtType, cmtRef, a count and the text (padded to even). Type 0 is a general comment.
    private static string? GeneralComment(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) return null;
        int comments = BinaryPrimitives.ReadUInt16BigEndian(data);
        data = data[2..];
        for (int i = 0; i < comments && data.Length >= 14; i++)
        {
            int type = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
            string? text = CountedText(data[10..]);
            uint count = BinaryPrimitives.ReadUInt32BigEndian(data[10..]);
            if (count > data.Length - 14) return null;
            if (type == 0 && text is not null) return text;
            data = data[(int)Math.Min(data.Length, 14 + count + (count & 1))..];
        }
        return null;
    }

    // The DST sound chunk: "FRTE" first, then the "DSTF" frames in order ("DSTC" CRCs and unknown chunks are skipped).
    private static DffDecoder OpenDst(Stream stream, int rate, int[] order, long start, long end, AudioTags tags)
    {
        // Frame_Length (Table 10.15): DST is defined for 64, 128 and 256 × 44.1 kHz only.
        if (rate is not (64 * 44100 or 128 * 44100 or 256 * 44100)) throw new NotSupportedException($"DST at {rate} Hz is not supported.");
        int frameLength = rate / 75 / 8;
        long maximum = 1 + (long)frameLength * order.Length;
        List<long> offsets = [];
        List<int> sizes = [];
        Span<byte> chunk = stackalloc byte[12];
        stream.Position = start;
        while (stream.Position + 12 <= end)
        {
            stream.ReadExactly(chunk);
            long size = BinaryPrimitives.ReadInt64BigEndian(chunk[4..]);
            if (size < 0) throw new InvalidDataException("A DSDIFF chunk has a negative size.");
            long at = stream.Position;
            if (chunk[..4].SequenceEqual("DSTF"u8))
            {
                if (at + size > end) break;
                offsets.Add(at);
                // A frame can be at most plain DSD plus one byte (10.6.1.3); a longer one is damaged and plays as silence.
                sizes.Add((int)Math.Min(size, maximum + 1));
            }
            stream.Position = at + size + (size & 1);
        }
        if (offsets.Count == 0) throw new InvalidDataException("The DSDIFF DST sound data holds no frames.");
        return new DffDecoder(stream, rate, order, frameLength, [.. offsets], [.. sizes]) { Tags = tags };
    }

    private static void ReadProperties(Stream stream, long end, ref int rate, ref string[]? ids, ref string? compression, ref long absoluteStart)
    {
        Span<byte> type = stackalloc byte[4];
        stream.ReadExactly(type);
        if (!type.SequenceEqual("SND "u8)) return;
        Span<byte> chunk = stackalloc byte[12];
        Span<byte> value = stackalloc byte[4];
        byte[]? absolute = null;
        while (stream.Position + 12 <= end)
        {
            stream.ReadExactly(chunk);
            long size = BinaryPrimitives.ReadInt64BigEndian(chunk[4..]);
            if (size < 0) throw new InvalidDataException("A DSDIFF chunk has a negative size.");
            long start = stream.Position;
            ReadOnlySpan<byte> id = chunk[..4];
            if (id.SequenceEqual("FS  "u8) && size >= 4)
            {
                stream.ReadExactly(value);
                rate = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32BigEndian(value));
            }
            else if (id.SequenceEqual("CHNL"u8) && size >= 2)
            {
                stream.ReadExactly(value[..2]);
                int channels = BinaryPrimitives.ReadUInt16BigEndian(value);
                if (channels == 0 || size < 2 + 4L * channels) throw new InvalidDataException("The DSDIFF channel list is invalid.");
                ids = new string[channels];
                byte[] name = new byte[4];
                for (int c = 0; c < channels; c++)
                {
                    stream.ReadExactly(name);
                    ids[c] = System.Text.Encoding.ASCII.GetString(name);
                }
            }
            else if (id.SequenceEqual("CMPR"u8) && size >= 4)
            {
                stream.ReadExactly(value);
                compression = System.Text.Encoding.ASCII.GetString(value);
            }
            else if (id.SequenceEqual("ABSS"u8) && size >= 8)
            {
                // The absolute start time (3.2.4), at the rate "FS  " gives, which may come later.
                absolute = new byte[8];
                stream.ReadExactly(absolute);
            }
            stream.Position = start + size + (size & 1);
        }
        if (absolute is not null && rate > 0) absoluteStart = Time(absolute, rate);
    }

    // sourceOf[output channel] = channel in the file. Known loudspeaker IDs go to their WAVE position; others keep their order after them.
    private static int[] WaveOrder(string[] ids)
    {
        static int Rank(string id) => id switch
        {
            "SLFT" or "MLFT" => 0,
            "SRGT" or "MRGT" => 1,
            "C   " => 2,
            "LFE " => 3,
            "LS  " => 4,
            "RS  " => 5,
            _ => 6
        };
        return [.. Enumerable.Range(0, ids.Length).OrderBy(c => Rank(ids[c])).ThenBy(c => c)];
    }

    /// <inheritdoc />
    protected override void ReadBytes(long index, int count, byte[][] destination, int offset)
    {
        if (dst is not null)
        {
            ReadDst(index, count, destination, offset);
            return;
        }
        int channels = Channels;
        while (count > 0)
        {
            int run = Math.Min(count, ReadBlock);
            stream.Position = dataStart + index * channels;
            stream.ReadExactly(interleaved, 0, run * channels);
            for (int c = 0; c < channels; c++)
            {
                byte[] target = destination[c];
                int source = sourceOf[c];
                for (int i = 0; i < run; i++) target[offset + i] = interleaved[i * channels + source];
            }
            index += run;
            offset += run;
            count -= run;
        }
    }

    private void ReadDst(long index, int count, byte[][] destination, int offset)
    {
        while (count > 0)
        {
            long number = index / frameLength;
            int within = (int)(index % frameLength);
            Load(number);
            int run = Math.Min(count, frameLength - within);
            for (int c = 0; c < frame!.Length; c++) Array.Copy(frame[sourceOf[c]], within, destination[c], offset, run);
            index += run;
            offset += run;
            count -= run;
        }
    }

    private void Load(long number)
    {
        if (number == decodedFrame) return;
        decodedFrame = number;
        int size = frameSizes![number];
        if (frameData.Length < size) frameData = new byte[size];
        try
        {
            if (size > 1 + (long)frameLength * frame!.Length) throw new InvalidDataException("The DST frame is longer than plain DSD.");
            stream.Position = frameOffsets![number];
            stream.ReadExactly(frameData, 0, size);
            dst!.Decode(frameData.AsSpan(0, size), frame!);
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            // Frames stand alone: a damaged one is silent, and the next decodes as usual.
            foreach (byte[] channel in frame!) Array.Fill(channel, Silence);
        }
    }

    /// <inheritdoc />
    protected override void DisposeStream() => stream.Dispose();
}
