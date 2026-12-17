using System.Buffers.Binary;
using Aibell.Audio.Ogg;

namespace Aibell.Audio.Flac;

/// <summary>
/// FLAC carried in Ogg (the Xiph "FLAC to Ogg" mapping, version 1.0, over RFC 3533): the 51-byte opening packet holding STREAMINFO, one packet per further
/// metadata block (VORBIS_COMMENT, CUESHEET and PICTURE are read), then one FLAC frame per packet, decoded by the same frame decoder as native FLAC. Chained links of the same format play on; seeking
/// bisects the pages by granule position and finishes on the sample numbers in the frame headers. A damaged frame is replaced by silence of its length
/// when its header survives, and dropped otherwise. Decoding allocates nothing once the stream is open.
/// </summary>
public sealed class OggFlacDecoder : IAudioDecoder, IAudioTagSource
{
    /// <summary>The length of the opening packet: 0x7F, "FLAC", the mapping version, the header count, "fLaC", and the STREAMINFO block with its header.</summary>
    private const int HeadLength = 13 + 4 + FlacStreamInfo.Length;

    private readonly Stream stream;
    private readonly OggPacketReader packets;
    private readonly FlacStreamInfo info;
    private readonly FlacFrameDecoder frameDecoder;
    private readonly long audioStart;
    private readonly uint firstSerial;
    private readonly long streamEnd;
    private int frameLength;
    private int frameRead;
    private long seekTarget = -1;
    private bool inFailure;
    private bool ended;
    // Set while VerifyAudioMd5 runs: the signature covers the first link only, so a chained link ends the stream.
    private bool firstLinkOnly;
    // The frame the next Read returns, so VerifyAudioMd5 can come back to it.
    private long position;
    private bool disposed;

    private OggFlacDecoder(Stream stream, OggPacketReader packets, FlacStreamInfo info, long audioStart, long totalFrames)
    {
        this.stream = stream;
        this.packets = packets;
        this.info = info;
        this.audioStart = audioStart;
        firstSerial = packets.SerialNumber;
        TotalFrames = totalFrames;
        streamEnd = packets.CanSeek ? packets.Pages.Length : -1;
        frameDecoder = new FlacFrameDecoder(info.Channels, info.BitsPerSample, info.MaxBlockSize);
    }

    /// <inheritdoc />
    public int SampleRate => info.SampleRate;

    /// <inheritdoc />
    public int Channels => info.Channels;

    /// <inheritdoc />
    public long TotalFrames { get; }

    /// <summary>The tags of the first stream's VORBIS_COMMENT block (RFC 9639 section 8.6); <see cref="VorbisComments.Empty"/> when it has none.</summary>
    public VorbisComments Comments { get; private init; } = VorbisComments.Empty;

    /// <summary>The pictures of the first stream's PICTURE blocks (RFC 9639 section 8.8), in storage order; damaged blocks are left out.</summary>
    public IReadOnlyList<AudioPicture> Pictures { get; private init; } = [];

    /// <summary>The library fields of the first stream's VORBIS_COMMENT block and PICTURE blocks (then any <c>METADATA_BLOCK_PICTURE</c> comments).</summary>
    public AudioTags Tags => tags ??= FlacDecoder.WithPictures(AudioTags.FromVorbisComments(Comments), Pictures);

    private AudioTags? tags;

    /// <summary>The first stream's CUESHEET block (RFC 9639 section 8.7), or null when it has none or it is damaged.</summary>
    public FlacCueSheet? CueSheet { get; private init; }

    /// <summary>The MD5 signature of the unencoded audio stored in the first stream's STREAMINFO (all zero when the encoder did not compute it).</summary>
    public ReadOnlySpan<byte> AudioMd5 => info.Md5;

    /// <summary>
    /// Decodes the first stream from its first frame and compares the MD5 of the decoded samples with the signature in its STREAMINFO
    /// (<see cref="AudioMd5"/>). This is an opt-in integrity check that reads the whole first stream; it never runs on its own. Chained links that
    /// follow carry their own signatures and are not checked. Afterwards the decoder returns to the frame it was at, so playback can carry on; like
    /// <see cref="Seek(long)"/>, that return reaches the first link only, so a check made while a later link plays ends playback there.
    /// </summary>
    /// <returns>True when the decoded audio matches the signature, false when it does not (a damaged frame or a lost page makes it differ),
    /// and null when the encoder stored no signature.</returns>
    /// <exception cref="NotSupportedException">The stream cannot seek, so the decoder cannot read it again from the start.</exception>
    /// <exception cref="ObjectDisposedException">The decoder has been disposed.</exception>
    /// <example>
    /// <code language="csharp">
    /// using OggFlacDecoder decoder = OggFlacDecoder.Open(File.OpenRead(path));
    /// if (decoder.VerifyAudioMd5() == false) Console.WriteLine("The file is damaged.");
    /// </code>
    /// </example>
    public bool? VerifyAudioMd5()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!FlacAudioMd5.IsPresent(info)) return null;
        if (!packets.CanSeek || audioStart < 0) throw new NotSupportedException("The Ogg FLAC stream cannot seek, so its MD5 signature cannot be checked.");
        long resume = position;
        bool match;
        firstLinkOnly = true;
        try
        {
            using FlacAudioMd5 md5 = new(info);
            Seek(0);
            while (!md5.Complete && frameLength > 0)
            {
                md5.Append(frameDecoder, frameLength);
                if (!DecodeNext()) break;
            }
            match = md5.Matches();
        }
        finally
        {
            firstLinkOnly = false;
        }
        Seek(resume);
        return match;
    }

    /// <summary>Bits per sample of the encoded audio (4 to 32), from STREAMINFO.</summary>
    public int BitsPerSample => info.BitsPerSample;

    /// <summary>True when the bytes start an Ogg stream carrying FLAC.</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head)
    {
        if (head.Length < 28 || !head[..4].SequenceEqual("OggS"u8)) return false;
        int start = 27 + head[26];
        return start < head.Length && IsHead(head[start..]);
    }

    /// <summary>True when <paramref name="packet"/> is the opening packet of an Ogg FLAC stream (of any mapping version).</summary>
    public static bool IsHead(ReadOnlySpan<byte> packet) =>
        packet.Length >= 13 && packet[0] == 0x7F && packet.Slice(1, 4).SequenceEqual("FLAC"u8) && packet.Slice(9, 4).SequenceEqual("fLaC"u8);

    /// <summary>Reads the header packets and decodes the first frame. Throws <see cref="InvalidDataException"/> or <see cref="NotSupportedException"/>.</summary>
    /// <param name="stream">The file, positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The stream is not Ogg FLAC or its headers are damaged.</exception>
    /// <exception cref="NotSupportedException">The stream uses a feature the decoder does not implement.</exception>
    /// <example>
    /// <code language="csharp">
    /// using OggFlacDecoder decoder = OggFlacDecoder.Open(File.OpenRead(path));
    /// float[] buffer = new float[4096 * decoder.Channels];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..(frames * decoder.Channels)].
    /// }
    /// </code>
    /// </example>
    public static OggFlacDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        OggPacketReader packets = new(stream, IsHead);
        if (!packets.ReadPacket(out OggPacket first) || !IsHead(first.Data)) throw new InvalidDataException("This is not an Ogg FLAC stream.");
        FlacStreamInfo info = ReadHeaders(packets, first.Data, out VorbisComments comments, out AudioPicture[] pictures, out FlacCueSheet? cueSheet);
        if (info.Channels > 8 || info.BitsPerSample > 32) throw new NotSupportedException("This FLAC stream's format is not supported.");
        long audioStart = packets.CanSeek ? packets.Pages.Position : -1;
        long total = info.TotalSamples > 0 ? info.TotalSamples : -1;
        if (total < 0 && packets.CanSeek)
        {
            if (OggSeeker.FindLastPage(packets.Pages, packets.SerialNumber, audioStart, packets.Pages.Length, out OggPageHeader last, out bool foreignAfter) && !foreignAfter && last.Granule > 0)
                total = last.Granule;
            packets.SeekToPage(audioStart);
        }
        OggFlacDecoder decoder = new(stream, packets, info, audioStart, total) { Comments = comments, Pictures = pictures, CueSheet = cueSheet };
        if (!decoder.DecodeNext()) throw new InvalidDataException("The Ogg FLAC stream has no audio frames.");
        return decoder;
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int channels = info.Channels;
        int produced = 0;
        while (produced < frames)
        {
            if (frameRead >= frameLength && !DecodeNext()) break;
            int count = Math.Min(frameLength - frameRead, frames - produced);
            frameDecoder.Interleave(destination.Slice(produced * channels, count * channels), frameRead, count);
            frameRead += count;
            produced += count;
        }
        position += produced;
        return produced;
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!packets.CanSeek || frame < 0 || audioStart < 0) return false;
        frameLength = frameRead = 0;
        inFailure = false;
        ended = false;
        position = TotalFrames >= 0 ? Math.Min(frame, TotalFrames) : frame;
        if (TotalFrames >= 0 && frame >= TotalFrames)
        {
            ended = true;
            return true;
        }
        // The page found ends at or before the target, so the frame holding it starts on that page or after it.
        long offset = audioStart;
        // Every seek lands in the first link of a chained stream.
        if (frame > 0 && OggSeeker.FindLastPageAtOrBefore(packets.Pages, firstSerial, audioStart, streamEnd, frame, out long found, out _)) offset = found;
        packets.SeekToPage(offset, firstSerial);
        seekTarget = frame;
        DecodeNext();
        return true;
    }

    /// <summary>Releases the decoder and disposes the stream it reads.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stream.Dispose();
    }

    // Parses the opening packet and reads the metadata packets after it, leaving the reader at the first audio packet.
    private static FlacStreamInfo ReadHeaders(OggPacketReader packets, ReadOnlySpan<byte> head) => ReadHeaders(packets, head, out _, out _, out _);

    // The same, also returning the VORBIS_COMMENT block, the PICTURE blocks and the CUESHEET block among the metadata packets.
    private static FlacStreamInfo ReadHeaders(OggPacketReader packets, ReadOnlySpan<byte> head, out VorbisComments comments, out AudioPicture[] pictures,
        out FlacCueSheet? cueSheet)
    {
        comments = VorbisComments.Empty;
        cueSheet = null;
        bool cueSheetSeen = false;
        List<AudioPicture> found = [];
        bool commentsSeen = false;
        if (head[5] != 1) throw new NotSupportedException($"Ogg FLAC mapping version {head[5]}.{head[6]} is not supported.");
        if (head.Length < HeadLength || (head[13] & 0x7F) != 0) throw new InvalidDataException("The Ogg FLAC STREAMINFO block is missing.");
        FlacStreamInfo info = FlacStreamInfo.Parse(head.Slice(17, FlacStreamInfo.Length));
        // The count of further header packets; zero means unknown, in which case the metadata ends at the block flagged as the last.
        int count = BinaryPrimitives.ReadUInt16BigEndian(head.Slice(7, 2));
        bool last = (head[13] & 0x80) != 0;
        for (int read = 0; !last && (count == 0 || read < count); read++)
        {
            if (!packets.ReadPacket(out OggPacket block) || block.Data.Length < 4) throw new InvalidDataException("An Ogg FLAC metadata packet is missing.");
            if ((block.Data[0] & 0x7F) == 127) throw new InvalidDataException("The FLAC metadata block type is invalid.");
            last = (block.Data[0] & 0x80) != 0;
            int type = block.Data[0] & 0x7F;
            if (type == 4 && !commentsSeen)
            {
                comments = VorbisComments.Parse(block.Data[4..]);
                commentsSeen = true;
            }
            else if (type == 5 && !cueSheetSeen)
            {
                cueSheet = FlacCueSheet.TryParse(block.Data[4..]);
                cueSheetSeen = true;
            }
            else if (type == 6 && AudioPicture.TryParse(block.Data[4..]) is { } picture) found.Add(picture);
        }
        pictures = [.. found];
        return info;
    }

    /// <summary>Decodes packets until a block with audio at or past the seek target is ready. False at the end of the stream.</summary>
    private bool DecodeNext()
    {
        frameLength = frameRead = 0;
        if (ended) return false;
        while (packets.ReadPacket(out OggPacket packet))
        {
            if (packet.BeginOfStream)
            {
                if (!firstLinkOnly && ContinueChain(packet.Data)) continue;
                break;
            }
            if (packet.Data.Length == 0) continue;
            int blockSize;
            long start = -1;
            try
            {
                frameDecoder.Decode(packet.Data, out blockSize);
                FlacFrameDecoder.FrameHeader header = frameDecoder.Header;
                // With a fixed block size every frame but the last has the largest size, so the frame number counts blocks of that size.
                start = header.Variable ? header.Number : header.Number * (info.MaxBlockSize > 0 ? info.MaxBlockSize : blockSize);
                inFailure = false;
            }
            catch (Exception exception) when (exception is InvalidDataException or FlacUnderflowException)
            {
                // A damaged frame: the first of a run becomes silence of its length (when its header can still be read), the rest are dropped.
                if (inFailure || seekTarget >= 0 || !frameDecoder.TryPeekBlockSize(packet.Data, out blockSize))
                {
                    inFailure = true;
                    continue;
                }
                inFailure = true;
                frameDecoder.Silence(blockSize);
            }
            if (seekTarget >= 0)
            {
                if (start + blockSize <= seekTarget) continue;
                frameRead = (int)Math.Clamp(seekTarget - start, 0, blockSize);
                seekTarget = -1;
                if (frameRead >= blockSize) continue;
            }
            frameLength = blockSize;
            return true;
        }
        seekTarget = -1;
        ended = true;
        return false;
    }

    // A chained link plays on when it is Ogg FLAC of the same format, since the output format cannot change mid-stream.
    private bool ContinueChain(ReadOnlySpan<byte> head)
    {
        if (!IsHead(head)) return false;
        try
        {
            FlacStreamInfo next = ReadHeaders(packets, head);
            return next.Channels == info.Channels && next.SampleRate == info.SampleRate && next.BitsPerSample == info.BitsPerSample;
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return false;
        }
    }
}
