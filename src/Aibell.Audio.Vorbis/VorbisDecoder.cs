using Aibell.Audio.Ogg;

namespace Aibell.Audio.Vorbis;

/// <summary>
/// Ogg Vorbis I decoder written from the Vorbis I specification and RFC 3533: header parsing, floors 0 and 1, residue 0/1/2, channel coupling, the inverse MDCT with
/// overlap-add, granule-position based trimming at the start and end, chained streams, and seeking by bisecting the pages by granule position. The
/// links of a chained stream are found at open by bisecting the file for each link's end (serial numbers being unique, as RFC 3533 requires), so
/// <see cref="TotalFrames"/> covers the whole chain and a seek goes straight to the link it lands in.
/// Both floor types are decoded: floor 1, and floor 0 (the LSP envelope of the encoders before libVorbis 1.0). Decoding allocates nothing once the stream
/// has played a block of each size.
/// </summary>
/// <remarks>
/// The output format is the first link's. A later link of a chained stream with another sample rate or channel count is converted to it: its
/// rate with <see cref="AudioResampler"/>, its channels folded to stereo with <see cref="ChannelMixer"/> and from there to the first link's
/// channels (both sides averaged for mono; front left and right, the rest silent, for more than two). Starting a link allocates. A link whose
/// rate differs from the first's by more than <see cref="AudioResampler.MaxRatio"/> times ends the stream. A converted link lasts as many
/// frames as the resampler gives for it (its length times the rate ratio, rounded up), and each converted link is resampled on its own.
/// <see cref="FollowFormatChanges"/>, called before playback starts, plays every link in its own format instead.
/// </remarks>
public sealed class VorbisDecoder : IAudioDecoder, IAudioTagSource
{
    private readonly Stream stream;
    private readonly OggPacketReader packets;
    private readonly VorbisIdentification firstIdentification;
    private readonly VorbisSynthesizer firstSynthesizer;
    private VorbisIdentification identification;
    private VorbisSynthesizer synthesizer;

    // A link of another format: the headers of the next link once the current one has ended, and the conversion of the link playing.
    private (VorbisIdentification Identification, VorbisSetup Setup)? pendingLink;
    private IAudioDecoder? converter;
    private ChannelMixer? linkMixer;
    private float[] linkStereo = [];
    private long outputSkip;
    private readonly long audioStart;
    private readonly uint firstSerial;
    private readonly long streamEnd;

    // The links of a chained stream (null when there is one link, or the stream cannot seek): where each starts and ends, its format and
    // length, and where it starts in the output.
    private readonly LinkInfo[]? links;
    // How many of the links play: a link the converter cannot reach ends the stream unless format changes are followed.
    private int linkCount;
    private long totalFrames;

    // Set by FollowFormatChanges: each link plays in its own format, and FormatVersion counts the changes.
    private bool follow;
    private int formatVersion;
    private bool started;

    // The link playing: its stream, the page where its audio starts and the end of its pages, for seeking within it.
    private uint linkSerial;
    private long linkAudioStart;
    private long linkEnd;

    private sealed record LinkInfo(OggLink Pages, int SampleRate, int Channels, long Frames)
    {
        public long OutputStart { get; set; }

        public long OutputFrames { get; set; }
    }

    // A damaged file could hold thousands of one-page links; past this many the later ones are reached by decoding forward.
    private const int MaxLinks = 4096;
    private int pcmStart;
    private int pcmEnd;
    private long decodedEnd;
    private bool granuleSynced;
    private long skipRemaining;
    private bool anchored = true;
    private long seekTarget;
    private bool ended;
    private bool disposed;

    private VorbisDecoder(Stream stream, OggPacketReader packets, VorbisIdentification identification, VorbisSynthesizer synthesizer, long audioStart, long totalFrames,
        LinkInfo[]? links)
    {
        this.stream = stream;
        this.packets = packets;
        this.identification = firstIdentification = identification;
        this.synthesizer = firstSynthesizer = synthesizer;
        this.audioStart = linkAudioStart = audioStart;
        firstSerial = linkSerial = packets.SerialNumber;
        streamEnd = linkEnd = packets.CanSeek ? packets.Pages.Length : -1;
        this.links = links;
        this.totalFrames = totalFrames;
        LayOutLinks();
    }

    // Places the links in the output: converted links last as long at the first link's rate as the resampler makes them, and followed ones
    // keep their own length.
    private void LayOutLinks()
    {
        if (links is null) return;
        long position = 0;
        int first = firstIdentification.SampleRate;
        linkCount = 0;
        foreach (LinkInfo link in links)
        {
            int rate = link.SampleRate;
            if (!follow && ((long)rate * AudioResampler.MaxRatio < first || (long)first * AudioResampler.MaxRatio < rate)) break;
            link.OutputStart = position;
            // A link's length at the output rate: what the resampler gives for it (every input frame has an output frame at or after its time).
            link.OutputFrames = follow || rate == first ? link.Frames : (long)(((Int128)link.Frames * first + rate - 1) / rate);
            position += link.OutputFrames;
            linkCount++;
        }
        totalFrames = position;
    }

    /// <summary>The sample rate of the output: the first link's, or the link playing when format changes are followed.</summary>
    public int SampleRate => follow ? identification.SampleRate : firstIdentification.SampleRate;

    /// <summary>The channel count of the output: the first link's, or the link playing when format changes are followed.</summary>
    public int Channels => follow ? identification.Channels : firstIdentification.Channels;

    /// <summary>
    /// The length in frames: of the whole chain for a chained stream, with converted links counted at the output rate (or, when format changes are
    /// followed, each link in its own frames); -1 when unknown.
    /// </summary>
    public long TotalFrames => totalFrames;

    /// <summary>
    /// Plays every link of a chained stream in its own sample rate and channel count instead of converting it to the first link's format. At a
    /// link of another format <see cref="Read"/> returns 0 once, with <see cref="SampleRate"/>, <see cref="Channels"/> and
    /// <see cref="FormatVersion"/> already describing the link that follows. <see cref="TotalFrames"/> and <see cref="Seek"/> then count each
    /// link in its own frames, and a link whose rate the converter could not reach plays too.
    /// </summary>
    /// <returns>True: Vorbis can follow format changes.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Read"/> or <see cref="Seek"/> has already been called.</exception>
    /// <exception cref="ObjectDisposedException">The decoder has been disposed.</exception>
    public bool FollowFormatChanges()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (follow) return true;
        if (started) throw new InvalidOperationException("Format changes must be followed from the start, before the first Read or Seek.");
        follow = true;
        LayOutLinks();
        return true;
    }

    /// <summary>The number of format changes so far: it grows by one each time <see cref="SampleRate"/> or <see cref="Channels"/> changes.</summary>
    public int FormatVersion => formatVersion;

    /// <summary>
    /// The tags of the comment header (Vorbis I section 5), with any <c>METADATA_BLOCK_PICTURE</c> pictures; those of the first link of a chained
    /// stream.
    /// </summary>
    public VorbisComments Comments { get; private init; } = VorbisComments.Empty;

    /// <summary>The library fields of <see cref="Comments"/>.</summary>
    public AudioTags Tags => tags ??= AudioTags.FromVorbisComments(Comments);

    private AudioTags? tags;

    /// <summary>True when the bytes start an Ogg stream carrying Vorbis.</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head)
    {
        // "OggS", then the first page's segment table and its first packet: 27 header bytes + one lace + the identification header's first 7 bytes.
        if (head.Length < 35 || !head[..4].SequenceEqual("OggS"u8)) return false;
        int segments = head[26];
        return head.Length >= 27 + segments + 7 && VorbisIdentification.IsIdentification(head[(27 + segments)..]);
    }

    /// <summary>Reads the three Vorbis headers. On a seekable stream the length is read from the last page.</summary>
    /// <param name="stream">The file, positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The stream is not Ogg Vorbis or its headers are damaged.</exception>
    /// <exception cref="NotSupportedException">The stream uses a feature the decoder does not implement.</exception>
    /// <example>
    /// <code language="csharp">
    /// using VorbisDecoder decoder = VorbisDecoder.Open(File.OpenRead(path));
    /// float[] buffer = new float[4096 * decoder.Channels];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..(frames * decoder.Channels)].
    /// }
    /// </code>
    /// </example>
    public static VorbisDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        OggPacketReader packets = new(stream, VorbisIdentification.IsIdentification);
        (VorbisIdentification identification, VorbisComments comments, VorbisSetup setup, long setupPage) = ReadHeaders(packets);
        // Audio starts on the page where the setup header ends: early encoders put the first audio packets on that page too. Going back there
        // replays the end of the headers, which the synthesizer skips (header packets have bit 0 of their first byte set).
        long audioStart = packets.CanSeek ? setupPage : -1;
        long total = -1;
        LinkInfo[]? links = null;
        if (packets.CanSeek)
        {
            long length = packets.Pages.Length;
            if (OggSeeker.FindLastPage(packets.Pages, packets.SerialNumber, audioStart, length, out OggPageHeader last, out bool foreignAfter))
            {
                if (!foreignAfter) total = last.Granule;
                else links = ReadLinks(packets, length);
            }
            packets.SeekToPage(audioStart);
        }
        VorbisSynthesizer synthesizer = new(identification, setup);
        VorbisDecoder decoder = new(stream, packets, identification, synthesizer, audioStart, total, links) { Comments = comments };
        decoder.Prime();
        return decoder;
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        started = true;
        int channels = Channels;
        int produced = 0;
        while (produced < frames)
        {
            if (converter is not null)
            {
                int got = converter.Read(destination[(produced * channels)..], frames - produced);
                if (got > 0)
                {
                    // What a seek left to skip is counted in output frames while a link is converted.
                    int drop = (int)Math.Min(outputSkip, got);
                    outputSkip -= drop;
                    if (drop > 0) destination.Slice((produced + drop) * channels, (got - drop) * channels).CopyTo(destination[(produced * channels)..]);
                    produced += got - drop;
                    continue;
                }
                converter.Dispose();
                converter = null;
                skipRemaining = outputSkip;
                outputSkip = 0;
                if (!StartPendingLink()) break;
                continue;
            }
            if (pcmStart >= pcmEnd && !DecodeNext())
            {
                if (follow && pendingLink is not null)
                {
                    // A link of another format (one of the same format goes on inside DecodeNext): what came before it is returned
                    // first, then a call that returns nothing starts it.
                    if (produced == 0) StartPendingLink();
                    break;
                }
                if (!StartPendingLink()) break;
                continue;
            }
            int count = Math.Min(pcmEnd - pcmStart, frames - produced);
            synthesizer.Output.AsSpan(pcmStart * channels, count * channels).CopyTo(destination[(produced * channels)..]);
            pcmStart += count;
            produced += count;
        }
        return produced;
    }

    // Starts the link whose headers ended the previous one; false when there is none. A link of the first link's format is played directly,
    // another through a converter.
    private bool StartPendingLink()
    {
        if (pendingLink is not { } link) return false;
        pendingLink = null;
        VorbisIdentification previous = identification;
        identification = link.Identification;
        synthesizer = new VorbisSynthesizer(link.Identification, link.Setup);
        decodedEnd = 0;
        granuleSynced = false;
        ended = false;
        pcmStart = pcmEnd = 0;
        linkSerial = packets.SerialNumber;
        linkAudioStart = -1;
        linkEnd = streamEnd;
        if (links is not null)
        {
            foreach (LinkInfo info in links)
            {
                if (info.Pages.Serial != linkSerial) continue;
                linkEnd = info.Pages.End;
                break;
            }
        }
        if (follow)
        {
            if (link.Identification.SampleRate != previous.SampleRate || link.Identification.Channels != previous.Channels) formatVersion++;
            return true;
        }
        if (link.Identification.SampleRate == SampleRate && link.Identification.Channels == Channels) return true;
        int rate = link.Identification.SampleRate;
        if ((long)rate * AudioResampler.MaxRatio < SampleRate || (long)SampleRate * AudioResampler.MaxRatio < rate)
        {
            // Too far from the first link's rate for the resampler: the stream ends here.
            ended = true;
            return false;
        }
        StartConverter(rate, link.Identification.Channels);
        outputSkip = skipRemaining;
        skipRemaining = 0;
        return true;
    }

    // Converts the link playing (of this rate and channel count) to the first link's format.
    private void StartConverter(int rate, int channels)
    {
        linkMixer = new ChannelMixer(channels);
        linkStereo = new float[2 * 1024];
        IAudioDecoder source = new LinkSource(this, rate);
        converter = rate == SampleRate ? source : new AudioResampler(source, SampleRate);
    }

    // The current link's samples with the first link's channel count, for the converter; 0 at the end of the link.
    private int ReadLink(Span<float> destination, int frames)
    {
        int channels = Channels;
        int linkChannels = identification.Channels;
        int produced = 0;
        while (produced < frames)
        {
            if (pcmStart >= pcmEnd && !DecodeNext()) break;
            int count = Math.Min(Math.Min(pcmEnd - pcmStart, frames - produced), linkStereo.Length / 2);
            Span<float> output = destination.Slice(produced * channels, count * channels);
            ReadOnlySpan<float> input = synthesizer.Output.AsSpan(pcmStart * linkChannels, count * linkChannels);
            if (linkChannels == channels)
            {
                input.CopyTo(output);
            }
            else
            {
                linkMixer!.ToStereo(input, linkStereo, count);
                if (channels == 2) linkStereo.AsSpan(0, count * 2).CopyTo(output);
                else if (channels == 1) for (int i = 0; i < count; i++) output[i] = 0.5f * (linkStereo[2 * i] + linkStereo[2 * i + 1]);
                else
                {
                    output.Clear();
                    for (int i = 0; i < count; i++)
                    {
                        output[i * channels] = linkStereo[2 * i];
                        output[i * channels + 1] = linkStereo[2 * i + 1];
                    }
                }
            }
            pcmStart += count;
            produced += count;
        }
        return produced;
    }

    private sealed class LinkSource(VorbisDecoder owner, int sampleRate) : IAudioDecoder
    {
        public int SampleRate => sampleRate;

        public int Channels => owner.Channels;

        public long TotalFrames => -1;

        public int Read(Span<float> destination, int frames) => owner.ReadLink(destination, frames);

        public bool Seek(long frame)
        {
            if (owner.linkAudioStart < 0 || frame < 0) return false;
            owner.PositionInLink(frame);
            return true;
        }

        public void Dispose()
        {
        }
    }

    // The links of a chained stream with their formats (read from each link's identification header), up to the first that is not Vorbis,
    // where playback ends too; null when the chain cannot be mapped.
    private static LinkInfo[]? ReadLinks(OggPacketReader packets, long length)
    {
        OggPageReader pages = packets.Pages;
        // The first link starts at the first page of the followed stream, found again from the start of the data.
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
        List<LinkInfo> links = [];
        foreach (OggLink link in found)
        {
            if (!pages.Seek(link.Start) || !pages.ReadPage() || !VorbisIdentification.IsIdentification(pages.Body)) break;
            VorbisIdentification format;
            try
            {
                format = VorbisIdentification.Parse(pages.Body);
            }
            catch (InvalidDataException)
            {
                break;
            }
            links.Add(new LinkInfo(link, format.SampleRate, format.Channels, Math.Max(0, link.LastGranule)));
        }
        return links.Count == 0 ? null : [.. links];
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        started = true;
        if (!packets.CanSeek || frame < 0 || audioStart < 0) return false;
        (int rate, int channels) = (SampleRate, Channels);
        bool done = SeekTo(frame);
        if (SampleRate != rate || Channels != channels) formatVersion++;
        return done;
    }

    private bool SeekTo(long frame)
    {
        pcmStart = pcmEnd = 0;
        ended = false;
        converter?.Dispose();
        converter = null;
        pendingLink = null;
        outputSkip = 0;
        if (TotalFrames >= 0 && frame >= TotalFrames)
        {
            identification = firstIdentification;
            synthesizer = firstSynthesizer;
            ended = true;
            return true;
        }
        int index = 0;
        if (links is not null)
        {
            while (index + 1 < linkCount && links[index + 1].OutputStart <= frame) index++;
            frame -= links[index].OutputStart;
        }
        if (index == 0)
        {
            // Without a map of the links, a seek lands in the first link and decodes forward from there.
            identification = firstIdentification;
            synthesizer = firstSynthesizer;
            linkSerial = firstSerial;
            linkAudioStart = audioStart;
            linkEnd = links is null ? streamEnd : links[0].Pages.End;
            PositionInLink(frame);
            return true;
        }
        LinkInfo link = links![index];
        if (!StartLink(link)) return false;
        if (follow || (link.SampleRate == firstIdentification.SampleRate && link.Channels == firstIdentification.Channels))
        {
            PositionInLink(frame);
            return true;
        }
        StartConverter(link.SampleRate, link.Channels);
        return converter!.Seek(frame);
    }

    // Reads the headers of a link that is not the first and prepares to decode it.
    private bool StartLink(LinkInfo link)
    {
        packets.SeekToPage(link.Pages.Start, link.Pages.Serial);
        try
        {
            (VorbisIdentification format, _, VorbisSetup setup, long setupPage) = ReadHeaders(packets);
            identification = format;
            synthesizer = new VorbisSynthesizer(format, setup);
            linkSerial = link.Pages.Serial;
            linkAudioStart = setupPage;
            linkEnd = link.Pages.End;
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            identification = firstIdentification;
            synthesizer = firstSynthesizer;
            ended = true;
            return false;
        }
    }

    // Positions the link playing at its frame `frame`: on the last page that ends before it, else at the link's first audio page.
    private void PositionInLink(long frame)
    {
        pcmStart = pcmEnd = 0;
        ended = false;
        synthesizer.Reset();
        if (frame > 0 && OggSeeker.FindLastPageAtOrBefore(packets.Pages, linkSerial, linkAudioStart, linkEnd, frame, out long offset, out long granule) && granule > 0)
        {
            packets.SeekToPage(offset, linkSerial);
            anchored = false;
            seekTarget = frame;
            skipRemaining = 0;
            granuleSynced = true;
            decodedEnd = 0;
            return;
        }
        packets.SeekToPage(linkAudioStart, linkSerial);
        anchored = true;
        granuleSynced = false;
        decodedEnd = 0;
        skipRemaining = frame;
    }

    /// <summary>Releases the decoder and disposes the stream it reads.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stream.Dispose();
    }

    private static (VorbisIdentification, VorbisComments, VorbisSetup, long SetupPage) ReadHeaders(OggPacketReader packets)
    {
        if (!packets.ReadPacket(out OggPacket first) || !VorbisIdentification.IsIdentification(first.Data)) throw new InvalidDataException("This is not an Ogg Vorbis stream.");
        VorbisIdentification identification = VorbisIdentification.Parse(first.Data);
        if (!packets.ReadPacket(out OggPacket comment) || comment.Data.Length < 7 || comment.Data[0] != 3 || !comment.Data.Slice(1, 6).SequenceEqual("vorbis"u8))
            throw new InvalidDataException("The Vorbis comment header is missing.");
        VorbisComments comments = VorbisComments.Parse(comment.Data[7..]);
        if (!packets.ReadPacket(out OggPacket setupPacket)) throw new InvalidDataException("The Vorbis setup header is missing.");
        VorbisSetup setup = VorbisSetup.Parse(setupPacket.Data, identification.Channels);
        return (identification, comments, setup, setupPacket.PageOffset);
    }

    // Decodes the first audio packets now so an unplayable stream is refused up front.
    private void Prime()
    {
        if (!DecodeNext()) throw new InvalidDataException("The Vorbis stream has no audio.");
        // A stream that cannot seek keeps what was just decoded; otherwise start over so that playback begins from the first packet.
        if (!packets.CanSeek) return;
        pcmStart = 0;
        granuleSynced = false;
        decodedEnd = 0;
        packets.SeekToPage(audioStart);
        synthesizer.Reset();
        pcmEnd = 0;
        anchored = true;
        ended = false;
    }

    /// <summary>Decodes packets until some audio is ready. False at the end of the stream.</summary>
    private bool DecodeNext()
    {
        // A link of another format waits for Read to start it.
        if (ended || pendingLink is not null) return false;
        while (packets.ReadPacket(out OggPacket packet))
        {
            if (packet.BeginOfStream)
            {
                // A chained stream: the next link starts. One of the same format as the link playing goes on in this loop; another ends the
                // link, and Read starts it with a converter.
                try
                {
                    if (!VorbisIdentification.IsIdentification(packet.Data)) continue;
                    VorbisIdentification next = VorbisIdentification.Parse(packet.Data);
                    if (!packets.ReadPacket(out _) || !packets.ReadPacket(out OggPacket setupPacket)) break;
                    VorbisSetup setup = VorbisSetup.Parse(setupPacket.Data, next.Channels);
                    // A converted link is resampled on its own, so that its length is the one TotalFrames counts.
                    if (converter is not null || next.Channels != identification.Channels || next.SampleRate != identification.SampleRate)
                    {
                        pendingLink = (next, setup);
                        return false;
                    }
                    identification = next;
                    synthesizer = new VorbisSynthesizer(next, setup);
                    decodedEnd = 0;
                    granuleSynced = false;
                    continue;
                }
                catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
                {
                    break;
                }
            }
            if (packet.LostBefore) synthesizer.Reset();
            int frames = synthesizer.Decode(packet.Data);
            if (frames < 0) continue;
            long positionAfter = decodedEnd + frames;
            pcmStart = 0;
            pcmEnd = frames;
            long granule = packet.PageGranule;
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
                    granuleSynced = true;
                }
                else if (!granuleSynced)
                {
                    granuleSynced = true;
                    // A first page whose granule is below the number of samples decoded asks to discard the excess at the start of the stream (the
                    // stream's last page does the same at its end, which is handled below).
                    if (!packet.EndOfStream && granule < positionAfter) pcmStart = (int)Math.Min(frames, positionAfter - granule);
                }
                if (packet.EndOfStream && positionAfter > granule) pcmEnd -= (int)Math.Min(pcmEnd - pcmStart, positionAfter - granule);
            }
            decodedEnd = positionAfter;
            if (!anchored) pcmStart = pcmEnd;
            if (skipRemaining > 0)
            {
                int drop = (int)Math.Min(skipRemaining, pcmEnd - pcmStart);
                pcmStart += drop;
                skipRemaining -= drop;
            }
            if (pcmStart < pcmEnd) return true;
        }
        ended = true;
        return false;
    }
}
