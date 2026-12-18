using System.Buffers.Binary;
using Aibell.Audio.Aac;
using Aibell.Audio.Alac;
using Aibell.Audio.Flac;
using Aibell.Audio.Mp3;
using Aibell.Audio.Opus;
using Aibell.Audio.Vorbis;
using Aibell.Audio.Wav;

namespace Aibell.Audio.Matroska;

/// <summary>
/// Plays the first audio track of a Matroska (.mka, .mkv) or WebM file that has a codec this player knows, from the Matroska codec mappings:
/// A_OPUS carries the Ogg Opus identification header as its private data (its pre-skip is dropped, which CodecDelay restates), A_VORBIS the three
/// Vorbis headers Xiph-laced, A_AAC the AudioSpecificConfig (the legacy A_AAC/MPEG2/... and A_AAC/MPEG4/... IDs have it rebuilt from the ID and
/// the Audio element), A_FLAC the "fLaC" marker and the metadata blocks; A_MPEG/L1 to L3 frames are MPEG audio frames, and A_PCM/INT/LIT,
/// A_PCM/INT/BIG and A_PCM/FLOAT/IEEE are PCM with the Audio element's rate, channels and bit depth, and A_TTA1 blocks are TTA1 frames. A_ALAC
/// carries the ALACSpecificConfig (one ALAC packet per block), and A_MS/ACM a WAVEFORMATEX: its blocks are played as the data chunk of a WAVE
/// file with that format. CodecDelay trims the start and the
/// DiscardPadding of the last block the end, as the granule position does in Ogg. Output is in the WAVE channel order. Seeking is exact (Opus
/// decodes 160 ms of pre-roll). The file is scanned once when it is opened.
/// <para>
/// The decoder returned is an <see cref="IAudioTagSource"/>: its tags are the file's Matroska tags that target the track or the whole file
/// (<see cref="MatroskaTags"/>), with its attached pictures (<see cref="MatroskaPictures"/>), and gaps filled from the tags the codec data
/// carries (the Vorbis comments in A_FLAC private data, for instance). Damaged tags are left out; they never fail the open.
/// </para>
/// <para>
/// An encrypted track (WebM encryption: ContentEncAlgo 5, AES-128 in counter mode) plays with the key the caller passes for its
/// ContentEncKeyID, through the overloads that take <see cref="AudioDecryptionKeys"/>; the library never obtains keys. Each frame's signal byte
/// says whether it is encrypted and whether it is partitioned into clear and encrypted sections.
/// </para>
/// </summary>
public static class MatroskaDecoder
{
    /// <summary>True when the bytes start an EBML document, as Matroska and WebM files do.</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) => MatroskaTrack.Sniff(head);

    /// <summary>
    /// Opens a Matroska or WebM file (seekable, positioned at its start). Throws <see cref="NotSupportedException"/> when it holds no track this
    /// player can decode and <see cref="InvalidDataException"/> when it is damaged.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder for the first audio track with a supported codec, positioned at its first frame.</returns>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file has no audio track with a supported codec.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    /// <example>
    /// <code language="csharp">
    /// using IAudioDecoder decoder = MatroskaDecoder.Open(File.OpenRead("concert.mka"));
    /// Console.WriteLine($"{decoder.SampleRate} Hz, {decoder.Channels} ch, {decoder.TotalFrames} frames");
    /// </code>
    /// </example>
    public static IAudioDecoder Open(Stream stream) => OpenTagged(stream, -1, null, true);

    /// <summary>
    /// Opens a Matroska or WebM file whose audio track may be encrypted, decrypting it with the caller's keys (a clear track ignores them).
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <param name="keys">The keys the caller holds, looked up by the track's ContentEncKeyID; null when it holds none.</param>
    /// <returns>A decoder for the first audio track with a supported codec, positioned at its first frame.</returns>
    /// <exception cref="AudioKeyException">The track is encrypted and <paramref name="keys"/> has no key for it.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file has no audio track with a supported codec, or its encryption is
    /// not WebM encryption.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    /// <example>
    /// <code language="csharp">
    /// AudioDecryptionKeys keys = new AudioDecryptionKeys().Add("0123456789abcdef0123456789abcdef", "00112233445566778899aabbccddeeff");
    /// using IAudioDecoder decoder = MatroskaDecoder.Open(File.OpenRead("protected.webm"), keys);
    /// </code>
    /// </example>
    public static IAudioDecoder Open(Stream stream, AudioDecryptionKeys? keys) => OpenTagged(stream, -1, keys, true);

    /// <summary>
    /// Opens one audio track of a Matroska or WebM file, chosen by its track number: a different language, a commentary, or a lossless track
    /// beside a lossy one. <see cref="GetAudioTracks"/> lists the numbers.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <param name="trackNumber">The <see cref="MatroskaAudioTrack.Number"/> of the track to play.</param>
    /// <returns>A decoder for that track, positioned at its first frame.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="trackNumber"/> is not positive.</exception>
    /// <exception cref="ArgumentException">The file has no audio track with that number.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the track's codec or content encoding is not supported.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    /// <example>
    /// <code language="csharp">
    /// using FileStream file = File.OpenRead("film.mka");
    /// MatroskaAudioTrack? french = MatroskaDecoder.GetAudioTracks(file).FirstOrDefault(t => t.IsSupported &amp;&amp; t.Language is "fre" or "fr");
    /// using IAudioDecoder decoder = french is null ? MatroskaDecoder.Open(file) : MatroskaDecoder.Open(file, french.Number);
    /// </code>
    /// </example>
    public static IAudioDecoder Open(Stream stream, long trackNumber) => Open(stream, trackNumber, null);

    /// <summary>
    /// Opens one audio track of a Matroska or WebM file, chosen by its track number, decrypting it with the caller's keys when it is encrypted.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <param name="trackNumber">The <see cref="MatroskaAudioTrack.Number"/> of the track to play.</param>
    /// <param name="keys">The keys the caller holds, looked up by the track's ContentEncKeyID; null when it holds none.</param>
    /// <returns>A decoder for that track, positioned at its first frame.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="trackNumber"/> is not positive.</exception>
    /// <exception cref="ArgumentException">The file has no audio track with that number.</exception>
    /// <exception cref="AudioKeyException">The track is encrypted and <paramref name="keys"/> has no key for it.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the track's codec, content encoding or encryption is not supported.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    public static IAudioDecoder Open(Stream stream, long trackNumber, AudioDecryptionKeys? keys)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(trackNumber);
        return OpenTagged(stream, trackNumber, keys, true);
    }

    /// <summary>
    /// Opens an audio track of a Matroska or WebM file, choosing whether an ordered edition is played as its own timeline. Every other overload
    /// plays it so (RFC 9559 section 20.1.3): when the default edition is ordered, its lowest-level chapters play one after the other, each from
    /// its ChapterTimeStart to its ChapterTimeEnd, and <see cref="IAudioDecoder.TotalFrames"/> and <see cref="IAudioDecoder.Seek"/> count frames
    /// on that timeline. An edition that plays another Segment (ChapterSegmentUUID) or lacks a chapter end cannot be played from this file alone,
    /// and the track then plays as stored.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <param name="trackNumber">The <see cref="MatroskaAudioTrack.Number"/> of the track to play, or 0 for the first audio track with a supported codec.</param>
    /// <param name="keys">The keys the caller holds, looked up by the track's ContentEncKeyID; null when it holds none.</param>
    /// <param name="orderedEdition">True to play an ordered default edition as its timeline; false to play the track as stored.</param>
    /// <returns>A decoder for that track, positioned at its first frame.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="trackNumber"/> is negative.</exception>
    /// <exception cref="ArgumentException">The file has no audio track with that number.</exception>
    /// <exception cref="AudioKeyException">The track is encrypted and <paramref name="keys"/> has no key for it.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the track's codec, content encoding or encryption is not supported.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    /// <example>
    /// <code language="csharp">
    /// // The audio as stored, for an editor that shows the Segment's own timeline.
    /// using IAudioDecoder stored = MatroskaDecoder.Open(File.OpenRead("concert.mka"), 0, null, orderedEdition: false);
    /// </code>
    /// </example>
    public static IAudioDecoder Open(Stream stream, long trackNumber, AudioDecryptionKeys? keys, bool orderedEdition)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(trackNumber);
        return OpenTagged(stream, trackNumber == 0 ? -1 : trackNumber, keys, orderedEdition);
    }

    /// <summary>
    /// Lists the audio tracks of a Matroska or WebM file from its track list, supported or not, in the order the file gives them. Nothing is
    /// decoded and the frames are not read.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start; the position is restored afterwards and the caller keeps the stream.</param>
    /// <returns>The audio tracks; empty when the file has no track list before its first cluster.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or it is not a Matroska file.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    public static IReadOnlyList<MatroskaAudioTrack> GetAudioTracks(Stream stream) => MatroskaTrack.ReadAudioTracks(stream);

    /// <summary>Opens the first supported audio track without reading the file's tags (<see cref="MatroskaTags.Read(Stream, long)"/> uses it).</summary>
    internal static IAudioDecoder OpenUntagged(Stream stream, long trackNumber = -1) => Open(MatroskaTrack.Read(stream, trackNumber), stream, null);

    // The decoder of the track, with the file's tags: those that target the track (or the whole file) and its pictures, then the tags its codec
    // data carries (the Vorbis comments of FLAC's private data, for instance) where they leave gaps. Damaged tags are left out, never thrown.
    private static IAudioDecoder OpenTagged(Stream stream, long trackNumber, AudioDecryptionKeys? keys, bool orderedEdition)
    {
        ArgumentNullException.ThrowIfNull(stream);
        long origin = stream.CanSeek ? stream.Position : 0;
        MatroskaTrack track = MatroskaTrack.Read(stream, trackNumber);
        AudioTags tags = ReadTags(stream, origin, track.Uid);
        List<(ulong, ulong)>? timeline = orderedEdition ? ReadTimeline(stream, origin) : null;
        IAudioDecoder decoder = Open(track, stream, keys);
        AudioTags own = decoder is IAudioTagSource source ? source.Tags : AudioTags.Empty;
        if (timeline is not null && OrderedEditionDecoder.Create(decoder, timeline) is { } ordered) return new TaggedDecoder(ordered, tags.MergeWith(own));
        if (tags.IsEmpty && decoder is IAudioTagSource) return decoder;
        return new TaggedDecoder(decoder, tags.MergeWith(own));
    }

    // The timeline of an ordered default edition; null when there is none, or the chapters are damaged (they never fail the open).
    private static List<(ulong, ulong)>? ReadTimeline(Stream stream, long origin)
    {
        long position = stream.Position;
        try
        {
            stream.Position = origin;
            return MatroskaChapters.OrderedTimeline(stream);
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or EndOfStreamException or IOException)
        {
            return null;
        }
        finally
        {
            stream.Position = position;
        }
    }

    private static AudioTags ReadTags(Stream stream, long origin, ulong trackUid)
    {
        long position = stream.Position;
        try
        {
            stream.Position = origin;
            MatroskaTags fields = MatroskaTags.ReadFields(stream, trackUid == 0 ? null : trackUid);
            stream.Position = origin;
            return fields.ToAudioTags(MatroskaPictures.Read(stream));
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or EndOfStreamException or IOException)
        {
            return AudioTags.Empty;
        }
        finally
        {
            stream.Position = position;
        }
    }

    // An encrypted track is read through a decrypting view of its frames: the frames' offsets, sizes and first bytes become those of the view.
    private static IAudioDecoder Open(MatroskaTrack track, Stream stream, AudioDecryptionKeys? keys)
    {
        if (track.KeyId is not { } keyId) return Open(track, stream);
        if (keys is null || !keys.TryGetKey(keyId, out byte[]? key)) throw new AudioKeyException(keyId);
        MatroskaEncryptedStream view = MatroskaEncryptedStream.Create(stream, key, [.. track.Offsets], [.. track.Sizes]);
        try
        {
            (long[] at, int[] lengths) = view.Frames;
            Span<byte> head = stackalloc byte[2];
            for (int i = 0; i < at.Length; i++)
            {
                track.Offsets[i] = at[i];
                track.Sizes[i] = lengths[i];
                head.Clear();
                view.Peek(i, head);
                track.Starts[i] = (ushort)(head[0] << 8 | head[1]);
            }
            return Open(track, view);
        }
        catch
        {
            view.Abandon();
            throw;
        }
    }

    private static IAudioDecoder Open(MatroskaTrack track, Stream stream)
    {
        long[] offsets = [.. track.Offsets];
        int[] sizes = [.. track.Sizes];
        string id = track.CodecId;
        if (id == "A_AAC" || id.StartsWith("A_AAC/", StringComparison.Ordinal))
        {
            byte[] config = track.Private.Length >= 2 ? track.Private : LegacyAacConfig(track);
            (Stream source, long[] at, int[] lengths) = Unstripped(stream, track, offsets, sizes);
            return Mp4AacDecoder.Open(source, config, at, lengths, track.CodecDelayNanoseconds, track.EndPaddingNanoseconds, 1_000_000_000);
        }
        if (id == "A_FLAC")
        {
            if (track.Private.Length < 4 || !FlacDecoder.Sniff(track.Private)) throw new InvalidDataException("The Matroska FLAC track has no FLAC headers.");
            return Trim(FlacDecoder.Open(new MatroskaFrameStream(stream, track.Private, track.Prefix, offsets, sizes)), track);
        }
        if (id.StartsWith("A_MPEG/", StringComparison.Ordinal))
            return Trim(Mp3Decoder.Open(new MatroskaFrameStream(stream, [], track.Prefix, offsets, sizes)), track);
        if (id.StartsWith("A_PCM/", StringComparison.Ordinal)) return OpenPcm(stream, track, offsets, sizes);
        if (id == "A_ALAC")
        {
            (Stream source, long[] at, int[] lengths) = Unstripped(stream, track, offsets, sizes);
            return OpenAlac(source, track, at, lengths);
        }
        if (id == "A_MS/ACM") return Trim(WavDecoder.Open(new MatroskaFrameStream(stream, WaveHeader(track, sizes), track.Prefix, offsets, sizes)), track);
        if (id == "A_TTA1")
        {
            (Stream source, long[] at, int[] lengths) = Unstripped(stream, track, offsets, sizes);
            return MatroskaTtaDecoder.Open(source, track, at, lengths);
        }
        return OpenXiph(stream, track, offsets, sizes);
    }

    // Header stripping (RFC 9559: ContentCompAlgo 3) removes bytes every frame shares. A codec that reads its own packets from the
    // file reads them from a view with those bytes put back: the view's frames are back to back, so its offsets are running sums of its sizes.
    // On success the decoder owns the view, which disposes the file.
    private static (Stream, long[], int[]) Unstripped(Stream stream, MatroskaTrack track, long[] offsets, int[] sizes)
    {
        if (track.Prefix.Length == 0) return (stream, offsets, sizes);
        long[] at = new long[offsets.Length];
        int[] lengths = new int[sizes.Length];
        long position = 0;
        for (int i = 0; i < sizes.Length; i++)
        {
            at[i] = position;
            lengths[i] = checked(track.Prefix.Length + sizes[i]);
            position += lengths[i];
        }
        return (new MatroskaFrameStream(stream, [], track.Prefix, offsets, sizes), at, lengths);
    }

    private static PacketTrackDecoder OpenPcm(Stream stream, MatroskaTrack track, long[] offsets, int[] sizes)
    {
        int maxBytes = track.Prefix.Length + (sizes.Length == 0 ? 0 : sizes.Max());
        PcmPacketCodec pcm = new(track.CodecId, (int)Math.Round(track.SampleRate), track.Channels, track.BitDepth, maxBytes);
        long[] starts = new long[offsets.Length + 1];
        for (int i = 0; i < sizes.Length; i++) starts[i + 1] = starts[i] + pcm.Frames(track.Prefix.Length + sizes[i]);
        long delay = Frames(track.CodecDelayNanoseconds, pcm.SampleRate), padding = Frames(track.EndPaddingNanoseconds, pcm.SampleRate);
        return new PacketTrackDecoder(stream, pcm, offsets, sizes, starts, delay, starts[^1] - delay - padding, track.Prefix.Length == 0 ? null : track.Prefix);
    }

    private static PacketTrackDecoder OpenAlac(Stream stream, MatroskaTrack track, long[] offsets, int[] sizes)
    {
        AlacPacketCodec alac = new(track.Private);
        // Every packet holds a whole ALAC frame except one that says otherwise in its header (the last, normally).
        long[] starts = new long[offsets.Length + 1];
        byte[] head = new byte[7];
        for (int i = 0; i < offsets.Length; i++)
        {
            int read;
            if (stream is MatroskaEncryptedStream view)
            {
                // Decrypts the header alone, not the whole frame.
                read = view.Peek(i, head);
            }
            else
            {
                stream.Position = offsets[i];
                read = stream.ReadAtLeast(head, Math.Min(head.Length, sizes[i]), throwOnEndOfStream: false);
            }
            starts[i + 1] = starts[i] + AlacFrameDecoder.PacketFrames(head.AsSpan(0, read), alac.Config.FrameLength);
        }
        long delay = Frames(track.CodecDelayNanoseconds, alac.SampleRate), padding = Frames(track.EndPaddingNanoseconds, alac.SampleRate);
        delay = Math.Min(delay, starts[^1]);
        return new PacketTrackDecoder(stream, alac, offsets, sizes, starts, delay, Math.Max(0, starts[^1] - delay - padding), null);
    }

    // A RIFF/WAVE header for A_MS/ACM: the private data (a WAVEFORMATEX, padded to even length) as the "fmt " chunk, then a "data" chunk header
    // whose size is that of all the blocks.
    internal static byte[] WaveHeader(MatroskaTrack track, int[] sizes)
    {
        byte[] format = track.Private;
        if (format.Length < 16) throw new InvalidDataException("The Matroska A_MS/ACM track has no WAVEFORMATEX.");
        long data = (long)track.Prefix.Length * sizes.Length + sizes.Sum(s => (long)s);
        if (data > uint.MaxValue - 64) throw new NotSupportedException("The Matroska A_MS/ACM track is too long.");
        int padded = format.Length + (format.Length & 1);
        byte[] header = new byte[12 + 8 + padded + 8];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)(header.Length - 8 + data));
        "WAVE"u8.CopyTo(header.AsSpan(8));
        "fmt "u8.CopyTo(header.AsSpan(12));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)format.Length);
        format.CopyTo(header, 20);
        "data"u8.CopyTo(header.AsSpan(20 + padded));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24 + padded), (uint)data);
        return header;
    }

    // CodecDelay and DiscardPadding on a decoder of the elementary stream (which seeks exactly).
    private static IAudioDecoder Trim(IAudioDecoder decoder, MatroskaTrack track)
    {
        long delay = Frames(track.CodecDelayNanoseconds, decoder.SampleRate), padding = Frames(track.EndPaddingNanoseconds, decoder.SampleRate);
        if (delay <= 0 && padding <= 0) return decoder;
        if (decoder.TotalFrames < 0) return delay <= 0 ? decoder : new TrimmedDecoder(decoder, delay, long.MaxValue);
        return new TrimmedDecoder(decoder, Math.Min(delay, decoder.TotalFrames), decoder.TotalFrames - delay - padding);
    }

    private static long Frames(long nanoseconds, int rate) => nanoseconds <= 0 ? 0 : (long)Math.Round(nanoseconds * (double)rate / 1e9, MidpointRounding.ToEven);

    private static readonly int[] AacRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

    /// <summary>
    /// The AudioSpecificConfig (ISO/IEC 14496-3 1.6.2.1) of a legacy AAC codec ID without private data: the object type from the ID (MAIN 1, LC 2,
    /// SSR 3, LTP 4), the Audio element's rate and channels, and for an ID ending in /SBR an explicit SBR configuration (object type 5) whose
    /// extension rate is OutputSamplingFrequency (twice the core rate when it is not given).
    /// </summary>
    internal static byte[] LegacyAacConfig(MatroskaTrack track)
    {
        string[] parts = track.CodecId.Split('/');
        if (parts.Length < 3 || parts[1] is not ("MPEG2" or "MPEG4")) throw new NotSupportedException($"The Matroska codec {track.CodecId} is not supported.");
        int objectType = parts[2] switch
        {
            "MAIN" => 1,
            "LC" => 2,
            "SSR" => 3,
            "LTP" => 4,
            _ => throw new NotSupportedException($"The Matroska codec {track.CodecId} is not supported.")
        };
        bool sbr = parts.Length > 3 && parts[3] == "SBR";
        int core = (int)Math.Round(track.SampleRate);
        int output = (int)Math.Round(track.OutputSampleRate);
        if (sbr && output <= core) output = core * 2;
        int channels = track.Channels == 8 ? 7 : track.Channels;
        if (channels is < 1 or > 7) throw new NotSupportedException("The Matroska AAC track has no channel configuration.");
        ulong bits = 0;
        int count = 0;
        void Put(int value, int width)
        {
            bits = bits << width | (uint)value;
            count += width;
        }
        Put(sbr ? 5 : objectType, 5);
        Put(RateIndex(core), 4);
        Put(channels, 4);
        if (sbr)
        {
            Put(RateIndex(output), 4);
            Put(objectType, 5);
        }
        Put(0, 3); // GASpecificConfig: 1024-sample frames, no core coder, no extension.
        int length = (count + 7) / 8;
        bits <<= length * 8 - count;
        byte[] config = new byte[length];
        for (int i = 0; i < length; i++) config[i] = (byte)(bits >> (8 * (length - 1 - i)));
        return config;
    }

    private static int RateIndex(int rate)
    {
        int index = Array.IndexOf(AacRates, rate);
        return index >= 0 ? index : throw new NotSupportedException($"A legacy Matroska AAC track at {rate} Hz is not supported.");
    }

    private static PacketTrackDecoder OpenXiph(Stream stream, MatroskaTrack track, long[] offsets, int[] sizes)
    {
        long[] starts = new long[offsets.Length + 1];
        IPacketCodec codec;
        long presentStart = 0;
        int firstVorbisBlock = 0;
        if (track.CodecId == "A_OPUS")
        {
            OpusPacketCodec opus = new(OpusHead.Parse(track.Private));
            codec = opus;
            Span<byte> head = stackalloc byte[2];
            for (int i = 0; i < offsets.Length; i++)
            {
                head[0] = (byte)(track.Starts[i] >> 8);
                head[1] = (byte)track.Starts[i];
                starts[i + 1] = starts[i] + Math.Max(0, OpusPacketCodec.PacketFrames(head));
            }
            presentStart = opus.Head.PreSkip;
        }
        else
        {
            (byte[] identification, byte[] comment, byte[] setup) = SplitVorbisHeaders(track.Private);
            VorbisPacketCodec vorbis = new(identification, comment, setup);
            codec = vorbis;
            Span<byte> head = stackalloc byte[2];
            int previous = 0;
            int firstBlock = 0;
            for (int i = 0; i < offsets.Length; i++)
            {
                head[0] = (byte)(track.Starts[i] >> 8);
                head[1] = (byte)track.Starts[i];
                int block = vorbis.BlockSize(head);
                long frames = 0;
                if (block > 0)
                {
                    if (previous > 0) frames = previous / 4 + block / 4;
                    else firstBlock = block;
                    previous = block;
                }
                starts[i + 1] = starts[i] + frames;
            }
            // The block timeline DiscardPadding is measured on gives the first packet half its block (as if the one before it were as long), though
            // it only primes the overlap and plays nothing (Vorbis I section 4.3.8): that half is not in the decoded audio.
            firstVorbisBlock = firstBlock;
        }
        long padding = (long)Math.Round(track.EndPaddingNanoseconds * (double)codec.SampleRate / 1e9, MidpointRounding.ToEven);
        long length = starts[^1] - presentStart - Math.Max(0, padding - firstVorbisBlock / 2);
        return new PacketTrackDecoder(stream, codec, offsets, sizes, starts, presentStart, length, track.Prefix.Length == 0 ? null : track.Prefix);
    }

    // A_VORBIS private data: the number of packets less one (2), the sizes of the first two Xiph-laced, then the three packets.
    private static (byte[], byte[], byte[]) SplitVorbisHeaders(byte[] data)
    {
        if (data.Length < 3 || data[0] != 2) throw new InvalidDataException("The Matroska Vorbis headers are damaged.");
        int position = 1;
        int[] sizes = new int[2];
        for (int i = 0; i < 2; i++)
        {
            int b;
            do
            {
                if (position >= data.Length) throw new InvalidDataException("The Matroska Vorbis headers are damaged.");
                b = data[position++];
                sizes[i] += b;
            } while (b == 255);
        }
        if (data.Length - position < sizes[0] + sizes[1]) throw new InvalidDataException("The Matroska Vorbis headers are damaged.");
        byte[] identification = data[position..(position + sizes[0])];
        byte[] comment = data[(position + sizes[0])..(position + sizes[0] + sizes[1])];
        byte[] setup = data[(position + sizes[0] + sizes[1])..];
        return (identification, comment, setup);
    }
}
