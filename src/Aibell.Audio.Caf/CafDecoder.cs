using System.Buffers.Binary;
using Aibell.Audio.Opus;

namespace Aibell.Audio.Caf;

/// <summary>
/// Opens Apple's Core Audio Format files (.caf; Apple, Core Audio Format Specification 1.0) whatever audio they hold: linear PCM ('lpcm':
/// 8 to 32-bit integers of either byte order, high-aligned in their container, and 32 and 64-bit floats), μ-law and A-law ('ulaw', 'alaw':
/// ITU-T G.711), Apple IMA 4:1 ADPCM ('ima4'), MACE 3:1 and 6:1 ('MAC3', 'MAC6'), MPEG-4 AAC ('aac ', the magic cookie holding its ES
/// descriptor), MPEG-1/2 audio layers I to III ('.mp1', '.mp2', '.mp3'), Apple Lossless ('alac', through <see cref="Alac.AlacDecoder"/>),
/// FLAC ('flac') and Opus ('opus'). The specification does not define the last two; they are read as FFmpeg reads them: a FLAC magic cookie is the 'dfLa' box of Xiph's
/// "Encapsulation of FLAC in ISO Base Media File Format" (or its contents), whose STREAMINFO heads the frames of the data chunk; an Opus file
/// has no cookie it needs (one holding an RFC 7845 identification header is used, which allows more than two channels), its packets are
/// counted by their TOC bytes (RFC 6716 section 3.1), and its packet table's priming frames are the pre-skip. The packet table's priming and
/// remainder frames are trimmed, the information chunk gives the tags, the marker, region, instrument and MIDI chunks are exposed
/// (<see cref="CafTrack"/>), and for the uncompressed, ADPCM and MACE formats the channel layout chunk ('chan': a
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
    /// <returns>A decoder positioned at the first frame, with the file's tags, markers, regions, instruments and MIDI data.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The stream is not a CAF file, or its chunks are damaged.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file holds a format this library does not decode (AC-3,
    /// QDesign and others).</exception>
    /// <example>
    /// <code language="csharp">
    /// using CafTrack decoder = CafDecoder.Open(File.OpenRead("loop.caf"));
    /// foreach (CafMarker marker in decoder.Markers) Console.WriteLine($"{marker.Label}: frame {marker.Frame}");
    /// float[] buffer = new float[4096 * decoder.Channels];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..(frames * decoder.Channels)], in WAVE channel order (decoder.ChannelMask says which speakers).
    /// }
    /// </code>
    /// </example>
    public static CafTrack Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("CAF decoding needs a seekable stream.");
        long origin = stream.Position;
        CafFile file = CafFile.Read(stream);
        uint format = file.FormatId;
        if (format == CafFile.Code("alac"))
        {
            stream.Position = origin;
            // The ALAC decoder drops the priming frames itself.
            return new CafTrack(Alac.AlacDecoder.Open(stream), AudioTags.Empty, 0, Metadata(file, file.HasPacketTable ? Math.Max(0, file.PrimingFrames) : 0));
        }
        if (format == CafFile.Code("aac ")) return OpenAac(stream, file);
        if (format == CafFile.Code(".mp1") || format == CafFile.Code(".mp2") || format == CafFile.Code(".mp3")) return OpenMpeg(stream, file);
        if (format == CafFile.Code("flac")) return OpenFlac(stream, file);
        if (format == CafFile.Code("opus")) return OpenOpus(stream, file);
        return OpenUncompressed(stream, file);
    }

    private static CafMetadata Metadata(CafFile file, long shift, double scale = 1) => CafMetadata.Read(file, scale, shift);

    private static int Rate(CafFile file)
    {
        if (file.SampleRate is < 1 or > int.MaxValue) throw new NotSupportedException($"A CAF sample rate of {file.SampleRate} Hz is not supported.");
        return (int)Math.Round(file.SampleRate);
    }

    // PCM, G.711, IMA4 and MACE: constant packets, grouped into runs of about FramesPerRun frames, in the channel layout's WAVE order.
    private static CafTrack OpenUncompressed(Stream stream, CafFile file)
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
        else if (file.FormatId == CafFile.Code("MAC3") || file.FormatId == CafFile.Code("MAC6"))
        {
            if (channels > 2) throw new NotSupportedException("MACE of more than two channels is not supported.");
            bool sixToOne = file.FormatId == CafFile.Code("MAC6");
            if (file.BytesPerPacket != (sixToOne ? 1 : 2) * channels || file.FramesPerPacket != MaceCodec.FramesPerPacket)
                throw new InvalidDataException("The CAF MACE audio description is invalid.");
            int blocks = FramesPerRun / MaceCodec.FramesPerPacket;
            int runBlockBytes = blocks * file.BytesPerPacket;
            long runCount = (file.DataEnd - file.DataStart) / file.BytesPerPacket / blocks + 1;
            codec = new MacePacketCodec(rate, channels, sixToOne, runBlockBytes, (int)Math.Min(int.MaxValue, runCount), runBlockBytes, order);
            runBytes = blocks * file.BytesPerPacket;
            runFrames = blocks * MaceCodec.FramesPerPacket;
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
        return new CafTrack(decoder, file.Tags, mask, Metadata(file, start));
    }

    // AAC: the packet table gives each packet's size; the magic cookie the AudioSpecificConfig.
    private static CafTrack OpenAac(Stream stream, CafFile file)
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
        IAudioDecoder decoder = Aac.Mp4AacDecoder.Open(stream, config, offsets, sizes, priming, padding, (uint)rate);
        return new CafTrack(decoder, file.Tags, 0, Metadata(file, priming));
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

    // MPEG audio: the data chunk is the frames back to back, read by the MPEG audio decoder. When opening fails the view is dropped
    // undisposed, so the caller still owns the file.
    private static CafTrack OpenMpeg(Stream stream, CafFile file)
    {
        long tableTotal = TableTotal(file, 1152);
        return Trimmed(Mp3.Mp3Decoder.Open(new CafDataStream(stream, file.DataStart, file.DataEnd - file.DataStart)), file, tableTotal);
    }

    // FLAC: the frames of the data chunk after the stream header the magic cookie gives.
    private static CafTrack OpenFlac(Stream stream, CafFile file)
    {
        byte[] header = FlacHeader(file.Cookie ?? throw new InvalidDataException("The CAF FLAC audio has no magic cookie."));
        long tableTotal = TableTotal(file, 4096);
        return Trimmed(Flac.FlacDecoder.Open(new CafDataStream(stream, file.DataStart, file.DataEnd - file.DataStart, header)), file, tableTotal);
    }

    // The frames of the packet table, or -1 without a usable one: for a stream that describes itself the table only trims, so a damaged
    // table trims nothing rather than failing. Read before the stream's decoder opens, which owns the file once it has.
    private static long TableTotal(CafFile file, int framesPerPacket)
    {
        if (!file.HasPacketTable) return -1;
        try
        {
            return file.Packets(framesPerPacket).Starts[^1];
        }
        catch (InvalidDataException)
        {
            return -1;
        }
    }

    // A decoder of an elementary stream, trimmed by the packet table. A stream that trims itself (an MPEG stream with a Xing/LAME frame, whose
    // length then differs from the packet table's) is not trimmed twice.
    private static CafTrack Trimmed(IAudioDecoder decoder, CafFile file, long tableTotal)
    {
        long total = decoder.TotalFrames > 0 ? decoder.TotalFrames : tableTotal;
        if (total > 0 && total == tableTotal && file.Presentation(total) is (long start, long length))
            return new CafTrack(decoder, file.Tags, 0, Metadata(file, start), start, length);
        return new CafTrack(decoder, file.Tags, 0, Metadata(file, 0));
    }

    // The magic cookie of FLAC: the 'dfLa' box (its size and type, its version and flags, then FLAC metadata blocks, STREAMINFO first), its
    // contents without the size and type, or a native stream header ("fLaC" and the blocks). Returns the native stream header, the last block
    // whole and marked as the last.
    internal static byte[] FlacHeader(byte[] cookie)
    {
        ReadOnlySpan<byte> blocks = cookie;
        if (blocks.Length >= 4 && blocks[..4].SequenceEqual("fLaC"u8))
        {
            blocks = blocks[4..];
        }
        else
        {
            if (blocks.Length >= 8 && blocks.Slice(4, 4).SequenceEqual("dfLa"u8))
            {
                long size = BinaryPrimitives.ReadUInt32BigEndian(blocks);
                blocks = blocks[8..(int)Math.Clamp(size, 8, blocks.Length)];
            }
            if (blocks.Length < 4 || blocks[0] != 0) throw new InvalidDataException("The CAF FLAC magic cookie is not a 'dfLa' box of version 0.");
            blocks = blocks[4..];
        }
        if (blocks.Length < 4 + 34 || (blocks[0] & 0x7F) != 0 || (blocks[1] << 16 | blocks[2] << 8 | blocks[3]) != 34)
            throw new InvalidDataException("The CAF FLAC magic cookie does not start with STREAMINFO.");
        int end = 0, last = 0;
        while (end + 4 <= blocks.Length)
        {
            int size = blocks[end + 1] << 16 | blocks[end + 2] << 8 | blocks[end + 3];
            if (end + 4 + size > blocks.Length) break;
            last = end;
            bool final = (blocks[end] & 0x80) != 0;
            end += 4 + size;
            if (final) break;
        }
        byte[] header = [.. "fLaC"u8, .. blocks[..end]];
        header[4 + last] |= 0x80;
        return header;
    }

    // Opus: 48 kHz packets counted by their TOC bytes, decoded with the identification header of the magic cookie or one made from the
    // description (mapping family 0, one or two channels). The packet table's priming frames are the pre-skip and its valid frames the
    // length; its counts are at the description's rate, which an Opus decoder always turns into 48 kHz.
    private static CafTrack OpenOpus(Stream stream, CafFile file)
    {
        OpusHead head;
        if (file.Cookie is { } cookie && OpusHead.IsHead(cookie))
        {
            head = OpusHead.Parse(cookie);
        }
        else
        {
            if (file.Channels > 2) throw new NotSupportedException("Opus in CAF of more than two channels needs an identification header in its magic cookie.");
            head = OpusHead.Parse([.. "OpusHead"u8, 1, (byte)file.Channels, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        }
        if (head.Channels != file.Channels) throw new InvalidDataException("The CAF Opus channel count does not match its identification header.");

        (long[] offsets, int[] sizes, _) = file.Packets(960);
        if (sizes.Length == 0) throw new InvalidDataException("The CAF file holds no Opus packets.");
        long[] starts = new long[offsets.Length + 1];
        Span<byte> toc = stackalloc byte[2];
        for (int i = 0; i < offsets.Length; i++)
        {
            stream.Position = offsets[i];
            toc[1] = 0;
            stream.ReadAtLeast(toc[..Math.Min(2, sizes[i])], Math.Min(2, sizes[i]));
            starts[i + 1] = starts[i] + Math.Max(0, Opus.OpusPacketCodec.PacketFrames(toc));
        }
        long total = starts[^1];
        double scale = Opus.OpusDecoder.SampleRate / file.SampleRate;
        long start = head.PreSkip, length = total - start;
        if (file.HasPacketTable && file.PrimingFrames >= 0 && file.ValidFrames >= 0)
        {
            long priming = (long)Math.Round(file.PrimingFrames * scale);
            long valid = (long)Math.Round(file.ValidFrames * scale);
            if (priming > 0) start = priming;
            if (start + valid <= total) length = valid;
        }
        start = Math.Min(start, total);
        length = Math.Clamp(length, 0, total - start);
        PacketTrackDecoder decoder = new(stream, new Opus.OpusPacketCodec(head), offsets, sizes, starts, start, length);
        return new CafTrack(decoder, file.Tags, 0, Metadata(file, start, scale));
    }
}
