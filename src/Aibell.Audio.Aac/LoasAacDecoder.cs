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
/// One program of one layer is read, with all payloads on one time framing (as DVB uses LATM); a stream of several programs or layers, CELP
/// or HVXC payloads, or one that changes its AudioSpecificConfig part-way is refused. The other forms of the synchronization layer
/// (EPAudioSyncStream, AudioPointerStream) and LATM without LOAS (StreamMuxConfig sent out of band) are not read.
/// </remarks>
public sealed class LoasAacDecoder : IAudioDecoder, IAudioTagSource
{
    /// <summary>The most access units a file may hold: 2^22, more than 24 hours at 48 kHz. The index costs 20 bytes an access unit.</summary>
    public const int MaxFrames = 1 << 22;

    private const int HeaderBytes = 3;
    private const int MaxElementBytes = (1 << 13) - 1;
    // Damaged elements skipped in a row before the file is taken for something else.
    private const int MaxBadElements = 64;

    private readonly Mp4AacDecoder inner;

    private LoasAacDecoder(Mp4AacDecoder inner) => this.inner = inner;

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
            (LatmParser parser, long[] bits, int[] sizes, long skipped) = Index(stream, origin);
            LatmPayloadStream payloads = new(stream, bits, sizes);
            AudioSpecificConfig config = parser.Config!;
            long ticks = (long)sizes.Length * AacDecoder.FrameLength;
            Mp4Timing timing = new((uint)config.SampleRate, (uint)config.SampleRate, ticks, AacDecoder.FrameLength, null, null);
            Mp4AacTrack track = Mp4AacTrack.Create(config, payloads.Starts[..^1], sizes, timing);
            AudioTags tags = AdtsAacDecoder.ReadTags(stream, origin);
            return new LoasAacDecoder(Mp4AacDecoder.Open(payloads, track, SbrHandling.Decode)) { Tags = tags, SkippedBytes = skipped };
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

    private static bool IsSync(ReadOnlySpan<byte> bytes) => bytes.Length >= HeaderBytes && bytes[0] == 0x56 && (bytes[1] & 0xE0) == 0xE0;

    private static int Length(ReadOnlySpan<byte> header) => (header[1] & 0x1F) << 8 | header[2];

    // Every access unit of the file, as a bit offset in the stream and a byte length. A frame is taken only when the next one follows exactly
    // where it ends, or the file ends there: a syncword in damaged data is not enough.
    private static (LatmParser Parser, long[] Bits, int[] Sizes, long Skipped) Index(Stream stream, long origin)
    {
        LatmParser parser = new();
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
                        bits.Add((at + HeaderBytes) * 8 + bit);
                        sizes.Add(bytes);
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
        return (parser, [.. bits], [.. sizes], skipped);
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
