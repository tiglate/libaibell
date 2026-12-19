namespace Aibell.Audio.Aac;

/// <summary>
/// Decodes a raw AAC file in ADTS framing (<c>.aac</c>, ISO/IEC 14496-3 subclause 1.A.2): AAC-LC, AAC Main, AAC LTP and HE-AAC (SBR, with
/// parametric stereo for HE-AAC v2). Opening reads the whole file once to index its frames, skipping ID3 tags and bytes that belong to no frame,
/// so <see cref="TotalFrames"/> is exact and <see cref="Seek"/> is sample-exact. Playback then works as for an MP4 track (<see cref="Mp4AacDecoder"/>):
/// the configuration comes from the first frame, channel configuration 0 takes its layout from the program config element that opens the first
/// frame, implicit HE-AAC is detected on the first frames, and with HE-AAC the SBR delay (962 output samples) is not played. ADTS carries no
/// gapless information, so the encoder delay and padding are played. A frame that holds several raw data blocks (subclause 1.A.2.2,
/// number_of_raw_data_blocks_in_frame) plays as that many frames: with a CRC its header gives where each block starts (raw_data_block_position);
/// without one, opening parses the blocks to find their ends, which costs about as much as decoding them. A damaged frame becomes silence of the
/// same length; sixteen in a row end the stream with an <see cref="InvalidDataException"/>. Decoding allocates nothing once the file is open.
/// </summary>
/// <remarks>For a live or forward-only stream, cut the bytes into frames with <see cref="AdtsFrameReader"/> and decode them with <see cref="AacDecoder"/>.</remarks>
public sealed class AdtsAacDecoder : IAudioDecoder, IAudioTagSource
{
    /// <summary>
    /// The most raw data blocks (1024-sample frames) a file may hold: 2^22, more than 24 hours at 48 kHz (twice that with HE-AAC). The index costs
    /// 12 bytes a block.
    /// </summary>
    public const int MaxFrames = 1 << 22;

    private const int ProgramConfigElement = 5;

    private readonly Mp4AacDecoder inner;

    private AdtsAacDecoder(Mp4AacDecoder inner) => this.inner = inner;

    internal static AudioTags ReadTags(Stream stream, long origin)
    {
        Span<byte> head = stackalloc byte[10];
        stream.Position = origin;
        AudioTags leading = AudioTags.Empty;
        if (stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length && Id3.TagLength(head) is int length and > 0 and <= Id3Tags.MaxTagBytes)
        {
            byte[] tag = new byte[length];
            stream.Position = origin;
            leading = Id3Tags.ReadV2(tag.AsSpan(0, stream.ReadAtLeast(tag, length, throwOnEndOfStream: false)));
        }
        return leading.MergeWith(Id3Tags.ReadFileEnd(stream));
    }

    /// <inheritdoc />
    public int SampleRate => inner.SampleRate;

    /// <inheritdoc />
    public int Channels => inner.Channels;

    /// <summary>The speakers of the output channels (see <see cref="IAudioDecoder.ChannelMask"/>): those of the channel configuration or the PCE in force.</summary>
    public int ChannelMask => inner.ChannelMask;

    /// <inheritdoc />
    public long TotalFrames => inner.TotalFrames;

    /// <summary>The decoder's counters (concealed blocks, SBR and PS events and the like).</summary>
    public AacStatistics Statistics => inner.Statistics;

    /// <summary>The file's tags: a leading ID3v2 tag, with gaps filled from the tags at the end of the file (<see cref="Id3Tags.ReadFileEnd"/>: an appended ID3v2.4 tag, APEv2, Lyrics3 and ID3v1).</summary>
    public AudioTags Tags { get; private init; } = AudioTags.Empty;

    /// <summary>
    /// True when the bytes start with an ADTS frame header, confirmed by the next header when the frame fits in <paramref name="head"/>. A leading
    /// ID3v2 tag is looked past when <paramref name="head"/> holds all of it; otherwise the answer is false, since MP3 files start with ID3 tags too.
    /// </summary>
    /// <param name="head">The first bytes of the file; a few kilobytes let the second header confirm the first.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head)
    {
        int tag = Id3.TagLength(head);
        if (tag > 0)
        {
            if (tag >= head.Length) return false;
            head = head[tag..];
        }
        if (!AdtsHeader.TryParse(head, out AdtsHeader first)) return false;
        if (head.Length < first.FrameLength + AdtsHeader.MinimumHeaderLength) return true;
        return AdtsHeader.TryParse(head[first.FrameLength..], out AdtsHeader second) && second.SamplingIndex == first.SamplingIndex
            && second.ObjectType == first.ObjectType;
    }

    /// <summary>
    /// Indexes the frames of an ADTS file and prepares to play it. Throws <see cref="InvalidDataException"/> when no frame is found and
    /// <see cref="NotSupportedException"/> for what the decoder does not play.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek; the file uses AAC SSR, or a profile or layout the decoder does not play;
    /// or it holds more than <see cref="MaxFrames"/> raw data blocks.</exception>
    /// <exception cref="InvalidDataException">The file holds no ADTS frame, or its first frame is damaged.</exception>
    /// <example>
    /// <code language="csharp">
    /// using AdtsAacDecoder decoder = AdtsAacDecoder.Open(File.OpenRead("radio.aac"));
    /// float[] buffer = new float[4096 * decoder.Channels];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..(frames * decoder.Channels)].
    /// }
    /// </code>
    /// </example>
    public static AdtsAacDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("ADTS file decoding needs a seekable stream; use AdtsFrameReader with AacDecoder for a live stream.");
        long origin = stream.Position;
        (AdtsHeader first, byte[] firstPayload, long[] offsets, int[] sizes) = Index(stream, origin);
        AudioSpecificConfig config = ConfigOf(first, firstPayload);
        long ticks = (long)offsets.Length * AacDecoder.FrameLength;
        Mp4Timing timing = new((uint)config.SampleRate, (uint)config.SampleRate, ticks, AacDecoder.FrameLength, null, null);
        Mp4AacTrack track = Mp4AacTrack.Create(config, offsets, sizes, timing);
        try
        {
            AudioTags tags = ReadTags(stream, origin);
            return new AdtsAacDecoder(Mp4AacDecoder.Open(stream, track, SbrHandling.Decode)) { Tags = tags };
        }
        catch
        {
            stream.Position = origin;
            throw;
        }
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames) => inner.Read(destination, frames);

    /// <inheritdoc />
    public bool Seek(long frame) => inner.Seek(frame);

    /// <summary>Releases the decoder and disposes the stream it reads.</summary>
    public void Dispose() => inner.Dispose();

    // Every raw data block (offset and size: from its start to the next block's, or to the end of the frame), with the first frame's header
    // and payload.
    private static (AdtsHeader First, byte[] FirstPayload, long[] Offsets, int[] Sizes) Index(Stream stream, long origin)
    {
        AdtsFrameReader reader = new();
        List<long> offsets = [];
        List<int> sizes = [];
        AdtsHeader first = default;
        byte[] firstPayload = [];
        BlockScanner? scanner = null;
        Span<int> starts = stackalloc int[4];
        bool more = true;
        while (true)
        {
            while (reader.TryRead(out AdtsHeader header, out ReadOnlySpan<byte> payload))
            {
                if (offsets.Count == 0)
                {
                    if (header.ObjectType == 3) throw new NotSupportedException("AAC SSR is not supported.");
                    first = header;
                    firstPayload = payload.ToArray();
                }
                if (offsets.Count + header.RawBlocks > MaxFrames) throw new NotSupportedException("The ADTS file holds too many frames.");
                long payloadStart = origin + reader.LastFrameOffset + header.HeaderLength;
                if (header.RawBlocks == 1)
                {
                    offsets.Add(payloadStart);
                    sizes.Add(header.PayloadLength);
                    continue;
                }
                if (!header.HasCrc || !BlockPositions(reader.LastFrame, header, starts))
                {
                    scanner ??= new BlockScanner();
                    scanner.Find(reader.LastFrame, header, starts);
                }
                for (int block = 0; block < header.RawBlocks; block++)
                {
                    // A block whose start could not be found is empty, and plays as silence.
                    int start = starts[block], end = block + 1 < header.RawBlocks ? starts[block + 1] : header.PayloadLength;
                    offsets.Add(payloadStart + start);
                    sizes.Add(Math.Max(0, end - start));
                }
            }
            if (!more) break;
            Span<byte> space = reader.GetWriteBuffer();
            int read = stream.Read(space);
            if (read > 0) reader.Advance(read);
            else
            {
                reader.Complete();
                more = false;
            }
        }
        if (offsets.Count == 0) throw new InvalidDataException("The file holds no ADTS frames.");
        return (first, firstPayload, [.. offsets], [.. sizes]);
    }

    // A protected frame's raw_data_block_position[1..n] (ISO/IEC 13818-7 Table 6): each block's start in bytes from the first block's. False
    // when they do not rise within the frame.
    private static bool BlockPositions(ReadOnlySpan<byte> frame, in AdtsHeader header, Span<int> starts)
    {
        starts[0] = 0;
        for (int block = 1; block < header.RawBlocks; block++)
        {
            int at = AdtsHeader.MinimumHeaderLength + 2 * (block - 1);
            starts[block] = frame[at] << 8 | frame[at + 1];
            if (starts[block] <= starts[block - 1] || starts[block] >= header.PayloadLength) return false;
        }
        return true;
    }

    // Finds where the blocks of an unprotected frame end by parsing them in order (an ADTS header gives no positions without a CRC). Blocks
    // after one that fails to parse start at the end of the frame.
    private sealed class BlockScanner
    {
        private readonly AacDecoder decoder = new();

        public void Find(ReadOnlySpan<byte> frame, in AdtsHeader header, Span<int> starts)
        {
            int offset = header.HeaderLength;
            for (int block = 0; block < header.RawBlocks; block++)
            {
                starts[block] = Math.Min(offset, header.FrameLength) - header.HeaderLength;
                if (offset >= header.FrameLength) continue;
                try
                {
                    decoder.DecodeBlock(frame, header, block, ref offset, out _);
                }
                catch (AacException)
                {
                    offset = header.FrameLength;
                }
            }
        }
    }

    // The AudioSpecificConfig an ADTS header stands for (subclause 1.A.2.2.1): object type, sampling index and channel configuration, with a
    // plain GASpecificConfig. Channel configuration 0 takes the program config element that opens the first raw data block, read in place so
    // its byte alignment is the block's (Table 4.2, note 1).
    private static AudioSpecificConfig ConfigOf(AdtsHeader header, byte[] payload)
    {
        int channels = header.ChannelConfiguration == 0 ? 1 : header.ChannelConfiguration;
        int bits = header.ObjectType << 11 | header.SamplingIndex << 7 | channels << 3;
        AudioSpecificConfig config = AudioSpecificConfig.Parse([(byte)(bits >> 8), (byte)bits]);
        if (header.ChannelConfiguration != 0) return config;
        if (payload.Length == 0 || payload[0] >> 5 != ProgramConfigElement)
            throw new NotSupportedException("The ADTS stream has channel configuration 0 but its first frame does not start with a program config element.");
        BitReader reader = new(payload);
        reader.Skip(3);
        ProgramLayout program = ProgramLayout.Read(ref reader);
        if (reader.Overrun) throw new InvalidDataException("The program config element of the first ADTS frame is damaged.");
        if (program.Problem is { } problem) throw new NotSupportedException("This AAC channel layout is not supported: " + problem);
        return config with { ChannelConfiguration = 0, Program = program };
    }
}
