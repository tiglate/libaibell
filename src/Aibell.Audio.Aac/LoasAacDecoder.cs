namespace Aibell.Audio.Aac;

/// <summary>
/// Decodes AAC in LOAS/LATM framing (<c>.latm</c>, <c>.loas</c>; ISO/IEC 14496-3 subclause 1.7), as DVB broadcasts and some MPEG-TS streams
/// carry it: AudioSyncStream() frames (Table 1.36: an 11-bit syncword 0x2B7 and a 13-bit length) around AudioMuxElement()s whose
/// StreamMuxConfig() is sent in band. AAC-LC, AAC Main, AAC LTP and HE-AAC (SBR, with parametric stereo for HE-AAC v2) are played. Opening reads
/// the whole file once to index its access units, skipping bytes that belong to no frame and frames sent before the first configuration, so
/// <see cref="TotalFrames"/> is exact and <see cref="Seek"/> is sample-exact. Playback then works as for an MP4 track
/// (<see cref="Mp4AacDecoder"/>), with HE-AAC's SBR delay (962 output samples) not played; LATM carries no gapless information, so the encoder
/// delay and padding are played. A damaged access unit becomes silence of the same length; a damaged multiplex element is skipped. Decoding
/// allocates nothing once the file is open.
/// </summary>
/// <remarks>
/// <para>
/// A broadcast may change its AudioSpecificConfig part-way, from stereo to 5.1 at a programme change, say. Each stretch of one configuration
/// is decoded on its own, from a fresh decoder. The output format is the first stretch's: a later one of another sample rate or channel count
/// is converted to it, its rate with <see cref="AudioResampler"/> and its channels folded to stereo with <see cref="ChannelMixer"/> and from
/// there to the first stretch's channels (both sides averaged for mono; front left and right, the rest silent, for more than two). A
/// converted stretch lasts as many frames as the resampler gives for it, and one whose rate differs from the first's by more than
/// <see cref="AudioResampler.MaxRatio"/> times ends the stream. <see cref="FollowFormatChanges"/>, called before playback starts, plays every
/// stretch in its own format instead.
/// </para>
/// <para>
/// One program of one layer is read, with all payloads on one time framing (as DVB uses LATM); a stream of several programs or layers, or
/// CELP or HVXC payloads, is refused. The other forms of the synchronization layer (EPAudioSyncStream, AudioPointerStream) and LATM without
/// LOAS (StreamMuxConfig sent out of band) are not read.
/// </para>
/// </remarks>
public sealed class LoasAacDecoder : IAudioDecoder, IAudioTagSource
{
    /// <summary>The most access units a file may hold: 2^22, more than 24 hours at 48 kHz. The index costs 20 bytes an access unit.</summary>
    public const int MaxFrames = 1 << 22;

    /// <summary>The most stretches of one AudioSpecificConfig a file may hold; each keeps a decoder of its own while the file is open.</summary>
    public const int MaxConfigurations = 256;

    private const int HeaderBytes = 3;
    private const int MaxElementBytes = (1 << 13) - 1;
    // Damaged elements skipped in a row before the file is taken for something else.
    private const int MaxBadElements = 64;

    private readonly Stream stream;
    // One decoder for each stretch of one configuration, and what plays it in the first stretch's format.
    private readonly Mp4AacDecoder[] decoders;
    private readonly IAudioDecoder?[] converted;
    // Where each stretch starts in the output, and how many play: a stretch the converter cannot reach ends the stream.
    private readonly long[] starts;
    private int playing;
    private int current;
    private bool follow;
    private bool started;
    private int formatVersion;

    private LoasAacDecoder(Stream stream, Mp4AacDecoder[] decoders)
    {
        this.stream = stream;
        this.decoders = decoders;
        converted = new IAudioDecoder?[decoders.Length];
        starts = new long[decoders.Length + 1];
        Mp4AacDecoder first = decoders[0];
        for (int i = 0; i < decoders.Length; i++)
        {
            Mp4AacDecoder decoder = decoders[i];
            if (decoder.SampleRate == first.SampleRate && decoder.Channels == first.Channels)
            {
                converted[i] = decoder;
                continue;
            }
            if ((long)decoder.SampleRate * AudioResampler.MaxRatio < first.SampleRate || (long)first.SampleRate * AudioResampler.MaxRatio < decoder.SampleRate) break;
            IAudioDecoder folded = decoder.Channels == first.Channels ? decoder : new ChannelConverter(decoder, first.Channels, first.ChannelMask);
            converted[i] = decoder.SampleRate == first.SampleRate ? folded : new AudioResampler(folded, first.SampleRate);
        }
        LayOut();
    }

    // Places the stretches in the output: converted ones as long as the converter makes them, followed ones in their own frames.
    private void LayOut()
    {
        playing = 0;
        for (int i = 0; i < decoders.Length; i++)
        {
            if (!follow && converted[i] is null) break;
            starts[i + 1] = starts[i] + Output(i).TotalFrames;
            playing++;
        }
    }

    private IAudioDecoder Output(int index) => follow ? decoders[index] : converted[index]!;

    /// <summary>The sample rate of the output: the first configuration's, or the one playing when format changes are followed.</summary>
    public int SampleRate => follow ? decoders[current].SampleRate : decoders[0].SampleRate;

    /// <summary>The channel count of the output: the first configuration's, or the one playing when format changes are followed.</summary>
    public int Channels => follow ? decoders[current].Channels : decoders[0].Channels;

    /// <summary>
    /// The speakers of the output channels (see <see cref="IAudioDecoder.ChannelMask"/>): those of the channel configuration or the PCE in force
    /// (the first configuration's when format changes are converted).
    /// </summary>
    public int ChannelMask => follow ? decoders[current].ChannelMask : decoders[0].ChannelMask;

    /// <summary>The length in frames, with converted stretches counted at the output rate (or, when format changes are followed, in their own frames).</summary>
    public long TotalFrames => starts[playing];

    /// <summary>The counters (concealed blocks, SBR and PS events and the like) of the decoder of the configuration playing.</summary>
    public AacStatistics Statistics => decoders[current].Statistics;

    /// <summary>How many stretches of one AudioSpecificConfig the file holds: 1 unless the configuration changes part-way.</summary>
    public int Configurations => decoders.Length;

    /// <summary>
    /// Plays every configuration of the stream in its own sample rate and channel count instead of converting it to the first one's. At a
    /// configuration of another format <see cref="Read"/> returns 0 once, with <see cref="SampleRate"/>, <see cref="Channels"/> and
    /// <see cref="FormatVersion"/> already describing the one that follows. <see cref="TotalFrames"/> and <see cref="Seek"/> then count each
    /// stretch in its own frames, and a stretch whose rate the converter could not reach plays too.
    /// </summary>
    /// <returns>True: LOAS can follow format changes.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Read"/> or <see cref="Seek"/> has already been called.</exception>
    public bool FollowFormatChanges()
    {
        if (follow) return true;
        if (started) throw new InvalidOperationException("Format changes must be followed from the start, before the first Read or Seek.");
        follow = true;
        LayOut();
        return true;
    }

    /// <summary>The number of format changes so far: it grows by one each time <see cref="SampleRate"/>, <see cref="Channels"/> or <see cref="ChannelMask"/> changes.</summary>
    public int FormatVersion => formatVersion;

    /// <summary>A leading ID3v2 tag, with gaps filled from the tags at the end of the file (<see cref="Id3Tags.ReadFileEnd"/>); usually empty.</summary>
    public AudioTags Tags { get; private init; } = AudioTags.Empty;

    /// <summary>The bytes skipped while indexing because they belonged to no LOAS frame, or to a frame that could not be read.</summary>
    public long SkippedBytes { get; private init; }

    /// <summary>
    /// True when the bytes start with a LOAS frame header (syncword 0x2B7), confirmed by the next header when the frame fits in
    /// <paramref name="head"/>. A leading ID3v2 tag is looked past when <paramref name="head"/> holds all of it.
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
        if (!IsSync(head)) return false;
        int next = HeaderBytes + Length(head);
        if (head.Length < next + 2) return head.Length >= HeaderBytes + 1;
        return IsSync(head[next..]);
    }

    /// <summary>
    /// Indexes the access units of a LOAS file and prepares to play it. Throws <see cref="InvalidDataException"/> when no configured frame is
    /// found and <see cref="NotSupportedException"/> for what the decoder does not play.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first access unit.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek; the multiplex or the AAC profile or layout is one the decoder does not play;
    /// the configuration changes part-way; or the file holds more than <see cref="MaxFrames"/> access units.</exception>
    /// <exception cref="InvalidDataException">The file holds no LOAS frame with a configuration, or the configuration is damaged.</exception>
    /// <example>
    /// <code language="csharp">
    /// using LoasAacDecoder decoder = LoasAacDecoder.Open(File.OpenRead("broadcast.latm"));
    /// float[] buffer = new float[4096 * decoder.Channels];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..(frames * decoder.Channels)].
    /// }
    /// </code>
    /// </example>
    public static LoasAacDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("LOAS decoding needs a seekable stream.");
        long origin = stream.Position;
        try
        {
            (List<(AudioSpecificConfig Config, int First, int Count)> runs, long[] bits, int[] sizes, long skipped) = Index(stream, origin);
            Mp4AacDecoder[] decoders = new Mp4AacDecoder[runs.Count];
            for (int i = 0; i < runs.Count; i++)
            {
                (AudioSpecificConfig config, int first, int count) = runs[i];
                int[] runSizes = sizes[first..(first + count)];
                LatmPayloadStream payloads = new(stream, bits[first..(first + count)], runSizes);
                long ticks = (long)count * AacDecoder.FrameLength;
                Mp4Timing timing = new((uint)config.SampleRate, (uint)config.SampleRate, ticks, AacDecoder.FrameLength, null, null);
                Mp4AacTrack track = Mp4AacTrack.Create(config, payloads.Starts[..^1], runSizes, timing);
                decoders[i] = Mp4AacDecoder.Open(payloads, track, SbrHandling.Decode);
            }
            AudioTags tags = AdtsAacDecoder.ReadTags(stream, origin);
            return new LoasAacDecoder(stream, decoders) { Tags = tags, SkippedBytes = skipped };
        }
        catch
        {
            stream.Position = origin;
            throw;
        }
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        started = true;
        int channels = Channels;
        int produced = 0;
        while (produced < frames)
        {
            int got = Output(current).Read(destination[(produced * channels)..], frames - produced);
            if (got > 0)
            {
                produced += got;
                continue;
            }
            // The stretch has ended: the next, already at its first frame, follows; after a call that returns nothing when its format is another.
            if (current + 1 >= playing) break;
            bool changes = follow && OtherFormat(decoders[current + 1]);
            if (changes && produced > 0) break;
            current++;
            if (changes)
            {
                formatVersion++;
                break;
            }
        }
        return produced;
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        started = true;
        if (frame < 0 || frame > TotalFrames) return false;
        int index = Array.BinarySearch(starts, 0, playing + 1, frame);
        index = index < 0 ? ~index - 1 : index;
        index = Math.Min(index, playing - 1);
        if (!Output(index).Seek(frame - starts[index])) return false;
        // The stretches after it are put at their start here, so that Read moves on to them without seeking (which allocates).
        for (int i = index + 1; i < playing; i++) Output(i).Seek(0);
        if (follow && OtherFormat(decoders[index])) formatVersion++;
        current = index;
        return true;
    }

    private bool OtherFormat(Mp4AacDecoder decoder) => decoder.SampleRate != SampleRate || decoder.Channels != Channels || decoder.ChannelMask != ChannelMask;

    /// <summary>Releases the decoder and disposes the stream it reads.</summary>
    public void Dispose()
    {
        foreach (IAudioDecoder? output in converted) output?.Dispose();
        foreach (Mp4AacDecoder decoder in decoders) decoder.Dispose();
        stream.Dispose();
    }

    private static bool IsSync(ReadOnlySpan<byte> bytes) => bytes.Length >= HeaderBytes && bytes[0] == 0x56 && (bytes[1] & 0xE0) == 0xE0;

    private static int Length(ReadOnlySpan<byte> header) => (header[1] & 0x1F) << 8 | header[2];

    // Every access unit of the file, as a bit offset in the stream and a byte length. A frame is taken only when the next one follows exactly
    // where it ends, or the file ends there: a syncword in damaged data is not enough.
    // The stretches of one configuration are runs of consecutive access units.
    private static (List<(AudioSpecificConfig Config, int First, int Count)> Runs, long[] Bits, int[] Sizes, long Skipped) Index(Stream stream, long origin)
    {
        LatmParser parser = new();
        List<(AudioSpecificConfig Config, int First, int Count)> runs = [];
        int runVersion = 0;
        List<long> bits = [];
        List<int> sizes = [];
        List<(int Bit, int Bytes)> found = [];
        long length = stream.Length;
        // Room for a frame, the next frame's header, and reading ahead.
        byte[] window = new byte[1 << 17];
        long windowStart = origin;
        int windowLength = 0;
        long at = origin;
        int tag = Id3TagAt(stream, origin);
        long skipped = 0;
        at += tag;
        int bad = 0;
        string? problem = null;

        while (at + HeaderBytes <= length)
        {
            // Keep [at, at + a frame and the next header) in the window.
            if (at - windowStart + HeaderBytes + MaxElementBytes + HeaderBytes > windowLength && windowStart + windowLength < length)
            {
                int keep = (int)Math.Max(0, windowStart + windowLength - at);
                Array.Copy(window, windowLength - keep, window, 0, keep);
                windowStart = at;
                windowLength = keep;
                stream.Position = windowStart + windowLength;
                windowLength += stream.ReadAtLeast(window.AsSpan(windowLength), window.Length - windowLength, throwOnEndOfStream: false);
            }
            ReadOnlySpan<byte> here = window.AsSpan((int)(at - windowStart), (int)Math.Min(windowLength - (at - windowStart), HeaderBytes + MaxElementBytes + HeaderBytes));
            if (!IsSync(here))
            {
                at++;
                skipped++;
                continue;
            }
            int elementBytes = Length(here);
            long next = at + HeaderBytes + elementBytes;
            bool fits = next <= length;
            bool confirmed = fits && (next == length || next + HeaderBytes <= length && here.Length >= HeaderBytes + elementBytes + HeaderBytes
                && IsSync(here[(HeaderBytes + elementBytes)..]));
            if (!confirmed || elementBytes == 0)
            {
                at++;
                skipped++;
                continue;
            }
            found.Clear();
            try
            {
                if (parser.Read(here.Slice(HeaderBytes, elementBytes), found))
                {
                    bad = 0;
                    foreach ((int bit, int bytes) in found)
                    {
                        if (bytes == 0) continue;
                        if (bits.Count >= MaxFrames) throw new NotSupportedException("The LOAS file holds too many access units.");
                        if (parser.ConfigVersion != runVersion)
                        {
                            // A configuration that held no access unit leaves no stretch.
                            if (runs.Count >= MaxConfigurations) throw new NotSupportedException("The LOAS file changes its configuration too many times.");
                            runVersion = parser.ConfigVersion;
                            runs.Add((parser.Config!, bits.Count, 0));
                        }
                        bits.Add((at + HeaderBytes) * 8 + bit);
                        sizes.Add(bytes);
                        runs[^1] = runs[^1] with { Count = runs[^1].Count + 1 };
                    }
                }
                else skipped += HeaderBytes + elementBytes;
            }
            catch (InvalidDataException exception)
            {
                // A damaged element is skipped; the next one may carry the configuration again.
                problem ??= exception.Message;
                skipped += HeaderBytes + elementBytes;
                if (++bad > MaxBadElements && bits.Count == 0) break;
            }
            at = next;
        }
        if (bits.Count == 0 || parser.Config is null)
            throw new InvalidDataException(problem is null ? "The file holds no LOAS frames with an AAC configuration." : "The LOAS stream is damaged: " + problem);
        return (runs, [.. bits], [.. sizes], skipped);
    }

    private static int Id3TagAt(Stream stream, long origin)
    {
        Span<byte> head = stackalloc byte[10];
        stream.Position = origin;
        if (stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length) return 0;
        int tag = Id3.TagLength(head);
        return tag > 0 && origin + tag <= stream.Length ? tag : 0;
    }
}
