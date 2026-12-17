namespace Aibell.Audio.Caf;

/// <summary>
/// Opens Apple's Core Audio Format files (.caf; Apple, Core Audio Format Specification 1.0) whatever audio they hold: linear PCM ('lpcm':
/// 8 to 32-bit integers of either byte order, high-aligned in their container, and 32 and 64-bit floats), μ-law and A-law ('ulaw', 'alaw':
/// ITU-T G.711), Apple IMA 4:1 ADPCM ('ima4'), MPEG-4 AAC ('aac ', the magic cookie holding its ES descriptor), MPEG-1/2 audio layers I to III
/// ('.mp1', '.mp2', '.mp3') and Apple Lossless ('alac', through <see cref="Alac.AlacDecoder"/>). The packet table's priming and remainder
/// frames are trimmed, the information chunk gives the tags, and for the uncompressed and ADPCM formats the channel layout chunk ('chan': a
/// layout tag, a channel bitmap or channel descriptions, with the values of Apple's CoreAudioBaseTypes.h) puts the channels in WAVE order and
/// sets <see cref="IAudioDecoder.ChannelMask"/>. A layout with channels WAVE has no speaker for (ambisonics, mid/side, wide speakers) keeps
/// the stored order, with a mask of 0. A damaged packet plays as silence; decoding allocates nothing once the file is open.
/// </summary>
public static class CafDecoder
{
    // Frames per packet handed to the codec for the formats whose packets are single frames or tiny blocks.
    private const int FramesPerRun = 4096;

    /// <summary>True when the bytes start a CAF file (version 1).</summary>
    /// <param name="head">The first bytes of the file; eight are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) => CafFile.Sniff(head) && head[4] == 0 && head[5] == 1;

    /// <summary>
    /// Reads the chunks of a CAF file and returns the decoder of its audio. Throws <see cref="InvalidDataException"/> or
    /// <see cref="NotSupportedException"/>.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when
    /// opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame; it implements <see cref="IAudioTagSource"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The stream is not a CAF file, or its chunks are damaged.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file holds a format this library does not decode (MACE, Opus,
    /// FLAC, AC-3 and others).</exception>
    /// <example>
    /// <code language="csharp">
    /// using IAudioDecoder decoder = CafDecoder.Open(File.OpenRead("loop.caf"));
    /// float[] buffer = new float[4096 * decoder.Channels];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..(frames * decoder.Channels)], in WAVE channel order (decoder.ChannelMask says which speakers).
    /// }
    /// </code>
    /// </example>
    public static IAudioDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("CAF decoding needs a seekable stream.");
        long origin = stream.Position;
        CafFile file = CafFile.Read(stream);
        uint format = file.FormatId;
        if (format == CafFile.Code("alac"))
        {
            stream.Position = origin;
            return Alac.AlacDecoder.Open(stream);
        }
        if (format == CafFile.Code("aac ")) return OpenAac(stream, file);
        if (format == CafFile.Code(".mp1") || format == CafFile.Code(".mp2") || format == CafFile.Code(".mp3")) return OpenMpeg(stream, file);
        return OpenUncompressed(stream, file);
    }

    private static int Rate(CafFile file)
    {
        if (file.SampleRate is < 1 or > int.MaxValue) throw new NotSupportedException($"A CAF sample rate of {file.SampleRate} Hz is not supported.");
        return (int)Math.Round(file.SampleRate);
    }

    // PCM, G.711 and IMA4: constant packets, grouped into runs of about FramesPerRun frames, in the channel layout's WAVE order.
    private static CafTrackDecoder OpenUncompressed(Stream stream, CafFile file)
    {
        int rate = Rate(file);
        int channels = file.Channels;
        if (channels > 32) throw new NotSupportedException("CAF files of more than 32 channels are not supported.");
        int mask = 0;
        int[] order = [.. Enumerable.Range(0, channels)];
        if (file.ChannelLayout is { } layout && CafChannelLayout.TryMap(layout, channels, out int mapped, out int[] wave))
        {
            mask = mapped;
            order = wave;
        }

        IPacketCodec codec;
        int runBytes, runFrames;
        if (file.FormatId == CafFile.Code("ima4"))
        {
            if (file.BytesPerPacket != Ima4Codec.PacketBytes * channels || file.FramesPerPacket != Ima4Codec.FramesPerPacket)
                throw new InvalidDataException("The CAF IMA4 audio description is invalid.");
            int blocks = FramesPerRun / Ima4Codec.FramesPerPacket;
            codec = new CafIma4Codec(rate, channels, blocks, order);
            runBytes = blocks * file.BytesPerPacket;
            runFrames = blocks * Ima4Codec.FramesPerPacket;
        }
        else
        {
            codec = CafPcmCodec.Create(file, rate, FramesPerRun, order)
                ?? throw new NotSupportedException($"The CAF file holds '{CafFile.Name(file.FormatId)}' audio, which is not supported.");
            runBytes = FramesPerRun * file.BytesPerPacket;
            runFrames = FramesPerRun;
        }

        // Whole packets only: a cut-off packet at the end is left out.
        long packetBytes = file.BytesPerPacket;
        int framesPerPacket = file.FramesPerPacket;
        long packets = (file.DataEnd - file.DataStart) / packetBytes;
        long runs = (packets * framesPerPacket + runFrames - 1) / runFrames;
        if (runs > int.MaxValue) throw new NotSupportedException("The CAF file is too long.");
        long[] offsets = new long[runs];
        int[] sizes = new int[runs];
        long[] starts = new long[runs + 1];
        long packetsPerRun = runBytes / packetBytes;
        for (long i = 0; i < runs; i++)
        {
            long count = Math.Min(packetsPerRun, packets - i * packetsPerRun);
            offsets[i] = file.DataStart + i * runBytes;
            sizes[i] = (int)(count * packetBytes);
            starts[i + 1] = starts[i] + count * framesPerPacket;
        }
        long total = starts[^1];
        (long start, long length) = file.Presentation(total) ?? (0, total);
        PacketTrackDecoder decoder = new(stream, codec, offsets, sizes, starts, start, length);
        return new CafTrackDecoder(decoder, file.Tags, mask);
    }

    // AAC: the packet table gives each packet's size; the magic cookie the AudioSpecificConfig.
    private static CafTrackDecoder OpenAac(Stream stream, CafFile file)
    {
        byte[] config = AudioSpecificConfig(file.Cookie ?? throw new InvalidDataException("The CAF AAC audio has no magic cookie."));
        int rate = Rate(file);
        (long[] offsets, int[] sizes, long[] starts) = file.Packets(1024);
        if (sizes.Length == 0) throw new InvalidDataException("The CAF file holds no AAC packets.");
        long total = starts[^1];
        long priming = 0, padding = 0;
        if (file.Presentation(total) is (long start, long length))
        {
            priming = start;
            padding = total - start - length;
        }
        Aac.Mp4AacDecoder decoder = Aac.Mp4AacDecoder.Open(stream, config, offsets, sizes, priming, padding, (uint)rate);
        return new CafTrackDecoder(decoder, file.Tags, 0);
    }

    // The magic cookie of AAC is the contents of an 'esds' box (the specification's wording): its version and flags, then the ES descriptor.
    // A cookie that starts with the ES descriptor itself, or with the whole box, is taken too.
    internal static byte[] AudioSpecificConfig(byte[] cookie)
    {
        ReadOnlySpan<byte> esds = cookie;
        if (esds.Length >= 8 && esds.Slice(4, 4).SequenceEqual("esds"u8)) esds = esds[8..];
        if (esds.Length > 0 && esds[0] == 0x03) return Aac.Mp4AacTrack.ParseEsds([0, 0, 0, 0, .. esds]);
        return Aac.Mp4AacTrack.ParseEsds(esds);
    }

    // MPEG audio: the data chunk is the frames back to back, read by the MPEG audio decoder; the packet table only trims. A stream whose
    // Xing/LAME frame already trimmed it (its length differs from the packet table's) is not trimmed twice.
    private static CafTrackDecoder OpenMpeg(Stream stream, CafFile file)
    {
        CafDataStream data = new(stream, file.DataStart, file.DataEnd - file.DataStart);
        // When opening fails the view is dropped undisposed, so the caller still owns the file.
        Mp3.Mp3Decoder decoder = Mp3.Mp3Decoder.Open(data);
        try
        {
            long total = decoder.TotalFrames;
            long tableTotal = file.HasPacketTable ? file.Packets(1152).Starts[^1] : -1;
            if (total > 0 && total == tableTotal && file.Presentation(total) is (long start, long length))
                return new CafTrackDecoder(decoder, file.Tags, 0, start, length);
            return new CafTrackDecoder(decoder, file.Tags, 0);
        }
        catch
        {
            decoder.Dispose();
            throw;
        }
    }
}
