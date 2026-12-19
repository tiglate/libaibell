using Aibell.Audio.Ogg;

namespace Aibell.Audio.Opus;

/// <summary>
/// Ogg Opus decoder (RFC 7845 on top of the Opus codec of RFC 6716): mono and stereo streams (channel mapping family 0) and the multistream layouts of families 1 (surround, up to 8 channels, output in WAVE order) and 255 (discrete channels), the ambisonics of families 2 and 3 (RFC 8486; family 3 through its demixing matrix), pre-skip and output gain from the
/// identification header, end-of-stream trimming by granule position, concealment of lost pages (their last packet recovered from the in-band FEC of the packet after them when it has some), chained streams with the same channel count, and seeking by bisecting the pages with an
/// 80 ms pre-roll. The links of a chained stream are found at open by bisecting the file for each link's end, so <see cref="TotalFrames"/> covers
/// the chain and a seek goes straight to its link. Output is 48 kHz. Decoding allocates nothing once the stream is open (seeking into a later link of
/// a chain does).
/// </summary>
public sealed class OggOpusDecoder : IAudioDecoder, IAudioTagSource
{
    private const int PreRollFrames = 3840;
    private const int ConcealChunk = 960;
    private const long ConcealLimit = 10 * OpusDecoder.SampleRate;

    private readonly Stream stream;
    private readonly OggPacketReader packets;
    private OpusMultistream multistream;
    private readonly float[] pcm;
    private readonly long audioStart;
    private readonly long streamEnd;
    private byte[] packetBuffer = new byte[4096];
    private OpusHead head;
    private float gain;
    // The first link of a chained stream, where every seek lands.
    private readonly OpusHead firstHead;
    private readonly OpusMultistream firstMultistream;
    private readonly uint firstSerial;
    private int pcmStart;
    private int pcmEnd;
    private long decodedEnd;
    private long skipRemaining;
    private bool anchored = true;
    private long seekTarget;
    private bool ended;
    private bool disposed;
    private bool havePending;
    private int pendingLength;
    private long pendingGranule;
    private bool pendingEnd;
    private long concealRemaining;

    // The links of a chained stream (null for one link): where each starts and ends, its header and length, and where it starts in the output.
    private readonly (OggLink Pages, OpusHead Head, long Frames, long OutputStart)[]? links;

    // A damaged file could hold thousands of one-page links; past this many the later ones are reached by decoding forward.
    private const int MaxLinks = 4096;

    private OggOpusDecoder(Stream stream, OggPacketReader packets, OpusHead head, long audioStart, long totalFrames,
        (OggLink Pages, OpusHead Head, long Frames, long OutputStart)[]? links = null)
    {
        this.links = links;
        this.stream = stream;
        this.packets = packets;
        this.head = head;
        this.audioStart = audioStart;
        TotalFrames = totalFrames;
        streamEnd = packets.CanSeek ? packets.Pages.Length : -1;
        multistream = firstMultistream = new OpusMultistream(head);
        firstHead = head;
        firstSerial = packets.SerialNumber;
        pcm = new float[OpusDecoder.MaxPacketFrames * head.Channels];
        gain = head.Gain;
        skipRemaining = head.PreSkip;
    }

    /// <inheritdoc />
    public int SampleRate => OpusDecoder.SampleRate;

    /// <inheritdoc />
    public int Channels => head.Channels;

    /// <inheritdoc />
    public long TotalFrames { get; }

    /// <summary>
    /// The tags of the OpusTags header (RFC 7845 section 5.2), with any <c>METADATA_BLOCK_PICTURE</c> pictures; those of the first link of a
    /// chained stream. <c>R128_TRACK_GAIN</c> and <c>R128_ALBUM_GAIN</c> are among the fields but are not applied.
    /// </summary>
    public VorbisComments Comments { get; private init; } = VorbisComments.Empty;

    /// <summary>
    /// The output gain of the stream being played (the ID header's Q7.8 field, RFC 7845 section 5.1), in decibels. The decoder already applies
    /// it; it can change where a chained stream begins. The R128 gains of <see cref="Tags"/> are relative to it.
    /// </summary>
    public double OutputGainDecibels => 20 * Math.Log10(gain);

    /// <summary>
    /// The ambisonic layout of a stream with channel mapping family 2 or 3 (RFC 8486), whose channels are ambisonic components in ACN order rather
    /// than speakers (<see cref="IAudioDecoder.ChannelMask"/> is 0 for them); null for every other stream. Family 3 is mixed through its demixing
    /// matrix, so both families give the same components.
    /// </summary>
    public OpusAmbisonics? Ambisonics => head.Ambisonics;

    /// <summary>
    /// The library fields of <see cref="Comments"/>. The ReplayGain values come from <c>R128_TRACK_GAIN</c> and <c>R128_ALBUM_GAIN</c>
    /// (converted to the −18 LUFS reference, see <see cref="ReplayGain"/>), else from <c>REPLAYGAIN_*</c> fields.
    /// </summary>
    public AudioTags Tags => tags ??= OpusTags(Comments);

    private AudioTags? tags;

    internal static AudioTags OpusTags(VorbisComments comments)
    {
        AudioTags tags = AudioTags.FromVorbisComments(comments);
        ReplayGain r128 = ReplayGain.FromR128(comments["R128_TRACK_GAIN"], comments["R128_ALBUM_GAIN"]);
        if (r128.IsEmpty) return tags;
        return (tags.IsEmpty ? new AudioTags() : tags) with { ReplayGain = r128 };
    }

    /// <summary>True when the bytes start an Ogg stream carrying Opus.</summary>
    /// <param name="bytes">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 35 || !bytes[..4].SequenceEqual("OggS"u8)) return false;
        int segments = bytes[26];
        return bytes.Length >= 27 + segments + 8 && OpusHead.IsHead(bytes[(27 + segments)..]);
    }

    /// <summary>Reads the identification and comment headers. On a seekable stream the length is read from the last page.</summary>
    /// <param name="stream">The file, positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The stream is not Ogg Opus or its headers are damaged.</exception>
    /// <exception cref="NotSupportedException">The stream uses a feature the decoder does not implement.</exception>
    /// <example>
    /// <code language="csharp">
    /// using OggOpusDecoder decoder = OggOpusDecoder.Open(File.OpenRead(path));
    /// float[] buffer = new float[4096 * decoder.Channels];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..(frames * decoder.Channels)].
    /// }
    /// </code>
    /// </example>
    public static OggOpusDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        OggPacketReader packets = new(stream, OpusHead.IsHead);
        if (!packets.ReadPacket(out OggPacket first) || !OpusHead.IsHead(first.Data)) throw new InvalidDataException("This is not an Ogg Opus stream.");
        OpusHead head = OpusHead.Parse(first.Data);
        if (!packets.ReadPacket(out OggPacket tags) || tags.Data.Length < 8 || !tags.Data[..8].SequenceEqual("OpusTags"u8))
            throw new InvalidDataException("The Opus comment header is missing.");
        VorbisComments comments = VorbisComments.Parse(tags.Data[8..]);
        long audioStart = packets.CanSeek ? packets.Pages.Position : -1;
        long total = -1;
        if (packets.CanSeek)
        {
            long length = packets.Pages.Length;
            (OggLink, OpusHead, long, long)[]? links = null;
            if (OggSeeker.FindLastPage(packets.Pages, packets.SerialNumber, audioStart, length, out OggPageHeader last, out bool foreignAfter))
            {
                if (!foreignAfter) total = Math.Max(0, last.Granule - head.PreSkip);
                else if ((links = ReadLinks(packets, head, length)) is not null) total = links[^1].Item4 + links[^1].Item3;
            }
            packets.SeekToPage(audioStart);
            return new OggOpusDecoder(stream, packets, head, audioStart, total, links) { Comments = comments };
        }
        return new OggOpusDecoder(stream, packets, head, audioStart, total) { Comments = comments };
    }

    // The links of a chained stream, up to the first that is not Opus or has another channel count (where playback ends too); null when the
    // chain cannot be mapped.
    private static (OggLink, OpusHead, long, long)[]? ReadLinks(OggPacketReader packets, OpusHead first, long length)
    {
        OggPageReader pages = packets.Pages;
        if (!pages.Seek(0)) return null;
        long start = -1;
        while (pages.ReadPage())
        {
            if (pages.Header.IsFirst && pages.Header.Serial == packets.SerialNumber)
            {
                start = pages.Header.Offset;
                break;
            }
        }
        if (start < 0) return null;
        List<OggLink> found = OggSeeker.FindLinks(pages, start, length, MaxLinks);
        if (found.Count < 2 || found.Count == MaxLinks) return null;
        List<(OggLink, OpusHead, long, long)> links = [];
        long position = 0;
        foreach (OggLink link in found)
        {
            if (!pages.Seek(link.Start) || !pages.ReadPage() || !OpusHead.IsHead(pages.Body)) break;
            OpusHead head;
            try
            {
                head = OpusHead.Parse(pages.Body);
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                break;
            }
            if (head.Channels != first.Channels) break;
            long frames = Math.Max(0, link.LastGranule - head.PreSkip);
            links.Add((link, head, frames, position));
            position += frames;
        }
        return links.Count == 0 ? null : [.. links];
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int channels = head.Channels;
        int produced = 0;
        while (produced < frames)
        {
            if (pcmStart >= pcmEnd && !DecodeNext()) break;
            int count = Math.Min(pcmEnd - pcmStart, frames - produced);
            Span<float> target = destination.Slice(produced * channels, count * channels);
            pcm.AsSpan(pcmStart * channels, count * channels).CopyTo(target);
            if (gain != 1f)
            {
                for (int i = 0; i < target.Length; i++) target[i] *= gain;
            }
            pcmStart += count;
            produced += count;
        }
        return produced;
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!packets.CanSeek || frame < 0 || audioStart < 0) return false;
        pcmStart = pcmEnd = 0;
        ended = false;
        if (TotalFrames >= 0 && frame >= TotalFrames)
        {
            ended = true;
            return true;
        }
        int index = 0;
        if (links is not null)
        {
            while (index + 1 < links.Length && links[index + 1].OutputStart <= frame) index++;
            frame -= links[index].OutputStart;
        }
        if (index == 0)
        {
            head = firstHead;
            gain = firstHead.Gain;
            multistream = firstMultistream;
            multistream.Reset();
            PositionInLink(firstSerial, audioStart, links is null ? streamEnd : links[0].Pages.End, frame);
            return true;
        }
        // A later link: its headers are read again, and its decoder made anew.
        OggLink link = links![index].Pages;
        packets.SeekToPage(link.Start, link.Serial);
        // The identification packet is parsed before the comment packet is read, which reuses the packet buffer.
        if (!packets.ReadPacket(out OggPacket idPacket) || !OpusHead.IsHead(idPacket.Data))
        {
            ended = true;
            return false;
        }
        head = OpusHead.Parse(idPacket.Data);
        if (!packets.ReadPacket(out _))
        {
            ended = true;
            return false;
        }
        gain = head.Gain;
        multistream = new OpusMultistream(head);
        PositionInLink(link.Serial, packets.Pages.Position, link.End, frame);
        return true;
    }

    // Positions at frame `frame` of the link playing (pre-skip excluded): on the last page at least 80 ms before it, else at the link's first
    // audio page.
    private void PositionInLink(uint serial, long start, long end, long frame)
    {
        long target = frame + head.PreSkip;
        if (OggSeeker.FindLastPageAtOrBefore(packets.Pages, serial, start, end, target - PreRollFrames, out long offset, out long granule) && granule > 0)
        {
            packets.SeekToPage(offset, serial);
            anchored = false;
            seekTarget = target;
            skipRemaining = 0;
            decodedEnd = 0;
            return;
        }
        packets.SeekToPage(start, serial);
        anchored = true;
        decodedEnd = 0;
        skipRemaining = target;
    }

    /// <summary>Releases the decoder and disposes the stream it reads.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stream.Dispose();
    }

    /// <summary>Decodes packets until some audio is ready. False at the end of the stream.</summary>
    private bool DecodeNext()
    {
        if (ended) return false;
        while (true)
        {
            if (concealRemaining > 0)
            {
                if (Conceal()) return true;
                continue;
            }
            int length;
            long granule;
            bool endOfStream;
            if (havePending)
            {
                havePending = false;
                length = pendingLength;
                granule = pendingGranule;
                endOfStream = pendingEnd;
            }
            else
            {
                if (!packets.ReadPacket(out OggPacket packet)) break;
                if (packet.BeginOfStream)
                {
                    // A chained stream: only continued when the channel count is the same, since the output format cannot change mid-stream.
                    try
                    {
                        if (!OpusHead.IsHead(packet.Data)) continue;
                        OpusHead next = OpusHead.Parse(packet.Data);
                        if (next.Channels != head.Channels) break;
                        if (!packets.ReadPacket(out _)) break;
                        head = next;
                        gain = next.Gain;
                        multistream = new OpusMultistream(next);
                        decodedEnd = 0;
                        skipRemaining = next.PreSkip;
                        anchored = true;
                        continue;
                    }
                    catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
                    {
                        break;
                    }
                }
                if (packet.Data.Length == 0) continue;
                if (packet.Data.Length > packetBuffer.Length) Array.Resize(ref packetBuffer, packet.Data.Length);
                packet.Data.CopyTo(packetBuffer);
                length = packet.Data.Length;
                granule = packet.PageGranule;
                endOfStream = packet.EndOfStream;
                if (packet.LostBefore && anchored && decodedEnd > 0)
                {
                    // Pages went missing: the granule position of this page says how much audio is gone, and it is concealed before this packet plays.
                    long missing = MissingSamples(length);
                    if (missing > 0)
                    {
                        concealRemaining = missing;
                        havePending = true;
                        pendingLength = length;
                        pendingGranule = granule;
                        pendingEnd = endOfStream;
                        continue;
                    }
                }
            }
            int frames = multistream.Decode(packetBuffer, length, pcm);
            if (frames <= 0) continue;
            long positionAfter = decodedEnd + frames;
            pcmStart = 0;
            pcmEnd = frames;
            if (granule >= 0)
            {
                if (!anchored)
                {
                    // After a seek the position is unknown until the end of the first page; everything before it precedes the target.
                    anchored = true;
                    positionAfter = granule;
                    long startOfPacket = granule - frames;
                    pcmStart = (int)Math.Clamp(seekTarget - startOfPacket, 0, frames);
                    skipRemaining = Math.Max(0, seekTarget - granule);
                }
                if (endOfStream && positionAfter > granule) pcmEnd -= (int)Math.Min(pcmEnd - pcmStart, positionAfter - granule);
            }
            decodedEnd = positionAfter;
            if (!anchored) pcmStart = pcmEnd;
            if (SkipAudio()) return true;
        }
        ended = true;
        return false;
    }

    // Drops the audio that precedes the wanted position (the pre-skip, or the run-up to a seek). True when some audio is left.
    private bool SkipAudio()
    {
        if (skipRemaining > 0)
        {
            int drop = (int)Math.Min(skipRemaining, pcmEnd - pcmStart);
            pcmStart += drop;
            skipRemaining -= drop;
        }
        return pcmStart < pcmEnd;
    }

    // How many samples the lost pages held: the granule position at the end of the current page, less what has been played and what this page will play.
    private long MissingSamples(int length)
    {
        long pageGranule = packets.Pages.Header.Granule;
        if (pageGranule < 0) return 0;
        long own = Math.Max(0, OpusDecoder.PacketSamples(packetBuffer.AsSpan(0, length))) + packets.MeasureRestOfPage(OpusDecoder.PacketSamples);
        long missing = pageGranule - (decodedEnd + own);
        if (missing <= 0 || missing > ConcealLimit) return 0;
        return missing / 120 * 120;
    }

    // Produces up to 20 ms of concealment. False when nothing was produced.
    private bool Conceal()
    {
        int frames = -1;
        // The last stretch of the gap is recovered from the in-band forward error correction of the packet after it, when it has some.
        if (havePending && concealRemaining <= OpusDecoder.MaxPacketFrames) frames = multistream.DecodeFec(packetBuffer, pendingLength, (int)concealRemaining, pcm);
        if (frames <= 0) frames = multistream.Conceal((int)Math.Min(concealRemaining, ConcealChunk), pcm);
        if (frames <= 0)
        {
            concealRemaining = 0;
            return false;
        }
        concealRemaining -= frames;
        decodedEnd += frames;
        pcmStart = 0;
        pcmEnd = frames;
        return SkipAudio();
    }
}
