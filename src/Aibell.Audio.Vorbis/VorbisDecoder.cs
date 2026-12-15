using Aibell.Audio.Ogg;

namespace Aibell.Audio.Vorbis;

/// <summary>
/// Ogg Vorbis I decoder written from the Vorbis I specification and RFC 3533: header parsing, floors 0 and 1, residue 0/1/2, channel coupling, the inverse MDCT with
/// overlap-add, granule-position based trimming at the start and end, chained streams, and seeking by bisecting the pages by granule position.
/// Both floor types are decoded: floor 1, and floor 0 (the LSP envelope of the encoders before libVorbis 1.0). Decoding allocates nothing once the stream
/// has played a block of each size.
/// </summary>
/// <remarks>
/// The output format is the first link's. A later link of a chained stream with another sample rate or channel count is converted to it: its
/// rate with <see cref="AudioResampler"/>, its channels folded to stereo with <see cref="ChannelMixer"/> and from there to the first link's
/// channels (both sides averaged for mono; front left and right, the rest silent, for more than two). Starting a link allocates. A link whose
/// rate differs from the first's by more than <see cref="AudioResampler.MaxRatio"/> times ends the stream.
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
    private int pcmStart;
    private int pcmEnd;
    private long decodedEnd;
    private bool granuleSynced;
    private long skipRemaining;
    private bool anchored = true;
    private long seekTarget;
    private bool ended;
    private bool disposed;

    private VorbisDecoder(Stream stream, OggPacketReader packets, VorbisIdentification identification, VorbisSynthesizer synthesizer, long audioStart, long totalFrames)
    {
        this.stream = stream;
        this.packets = packets;
        this.identification = firstIdentification = identification;
        this.synthesizer = firstSynthesizer = synthesizer;
        this.audioStart = audioStart;
        firstSerial = packets.SerialNumber;
        TotalFrames = totalFrames;
        streamEnd = packets.CanSeek ? packets.Pages.Length : -1;
    }

    /// <inheritdoc />
    public int SampleRate => firstIdentification.SampleRate;

    /// <inheritdoc />
    public int Channels => firstIdentification.Channels;

    /// <inheritdoc />
    public long TotalFrames { get; }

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
        if (packets.CanSeek)
        {
            long length = packets.Pages.Length;
            if (OggSeeker.FindLastPage(packets.Pages, packets.SerialNumber, audioStart, length, out OggPageHeader last, out bool foreignAfter) && !foreignAfter) total = last.Granule;
            packets.SeekToPage(audioStart);
        }
        VorbisSynthesizer synthesizer = new(identification, setup);
        VorbisDecoder decoder = new(stream, packets, identification, synthesizer, audioStart, total) { Comments = comments };
        decoder.Prime();
        return decoder;
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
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
        identification = link.Identification;
        synthesizer = new VorbisSynthesizer(link.Identification, link.Setup);
        decodedEnd = 0;
        granuleSynced = false;
        ended = false;
        pcmStart = pcmEnd = 0;
        if (link.Identification.SampleRate == SampleRate && link.Identification.Channels == Channels) return true;
        int rate = link.Identification.SampleRate;
        if ((long)rate * AudioResampler.MaxRatio < SampleRate || (long)SampleRate * AudioResampler.MaxRatio < rate)
        {
            // Too far from the first link's rate for the resampler: the stream ends here.
            ended = true;
            return false;
        }
        linkMixer = new ChannelMixer(link.Identification.Channels);
        linkStereo = new float[2 * 1024];
        IAudioDecoder source = new LinkSource(this, link.Identification.SampleRate);
        converter = link.Identification.SampleRate == SampleRate ? source : new AudioResampler(source, SampleRate);
        outputSkip = skipRemaining;
        skipRemaining = 0;
        return true;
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

        public bool Seek(long frame) => false;

        public void Dispose()
        {
        }
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!packets.CanSeek || frame < 0 || audioStart < 0) return false;
        pcmStart = pcmEnd = 0;
        ended = false;
        // Every seek lands in the first link: its decoder comes back.
        converter?.Dispose();
        converter = null;
        pendingLink = null;
        outputSkip = 0;
        identification = firstIdentification;
        synthesizer = firstSynthesizer;
        if (TotalFrames >= 0 && frame >= TotalFrames)
        {
            ended = true;
            return true;
        }
        synthesizer.Reset();
        if (frame > 0 && OggSeeker.FindLastPageAtOrBefore(packets.Pages, firstSerial, audioStart, streamEnd, frame, out long offset, out long granule) && granule > 0)
        {
            packets.SeekToPage(offset, firstSerial);
            anchored = false;
            seekTarget = frame;
            skipRemaining = 0;
            granuleSynced = true;
            decodedEnd = 0;
            return true;
        }
        packets.SeekToPage(audioStart, firstSerial);
        anchored = true;
        granuleSynced = false;
        decodedEnd = 0;
        skipRemaining = frame;
        return true;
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
                    if (next.Channels != identification.Channels || next.SampleRate != identification.SampleRate)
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
