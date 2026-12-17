using System.Buffers.Binary;

namespace Aibell.Audio;

/// <summary>
/// GSM 06.10 frames in the plain 33-byte packing (<see cref="Gsm610Frames.UnpackStandard"/>) as packets of one or more whole frames: raw .gsm files
/// and QuickTime 'agsm' samples. 8 kHz mono. A packet that is not whole GSM frames (a missing signature) is damaged, and plays as silence. Seeks are
/// exact (<see cref="Gsm610SeekPoints"/>).
/// </summary>
public sealed class Gsm610PacketCodec : IResumablePacketCodec, IDisposable
{
    /// <summary>
    /// Frames to decode before a seek target: 128 GSM frames (2.56 s), after which the decoder's state has caught up with the encoder's on the signals
    /// measured (see <see cref="Gsm610Decoder"/>).
    /// </summary>
    public const int SeekPreRollFrames = 128 * Gsm610Decoder.FrameSamples;

    private readonly Gsm610Decoder decoder = new();
    private readonly short[] parameters = new short[Gsm610Decoder.Parameters];
    private readonly short[] pcm = new short[Gsm610Decoder.FrameSamples];

    private readonly Gsm610SeekPoints points;

    /// <param name="maxPacketBytes">The largest packet of the track.</param>
    /// <param name="packetBytes">The usual packet size (the GSM frames in most packets, for spacing the saved states).</param>
    public Gsm610PacketCodec(int maxPacketBytes, int packetBytes)
    {
        MaxPacketFrames = Math.Max(1, maxPacketBytes / Gsm610Frames.StandardBytes) * Gsm610Decoder.FrameSamples;
        points = new Gsm610SeekPoints(decoder, Math.Max(1, packetBytes / Gsm610Frames.StandardBytes));
    }

    /// <summary>States saved for seeking (tests).</summary>
    public int SavedStates => points.Saved;

    /// <summary>The background scan of the seek points (tests), once started.</summary>
    public Task? Scan => points.Scan;

    /// <summary>Lets <see cref="Gsm610SeekPoints"/> scan packets of <paramref name="packetBytes"/> lying back to back from <paramref name="dataStart"/>.</summary>
    public void ScanLater(Stream stream, long dataStart, long dataLength, int packetBytes) =>
        points.ScanLater(stream, dataStart, dataLength, packetBytes, static (decoder, unit, parameters, pcm) => DecodeFrames(decoder, unit, parameters, pcm) >= 0);

    /// <summary>Lets <see cref="Gsm610SeekPoints"/> scan the packets of a packet table (an MP4 track's samples).</summary>
    public void ScanPacketsLater(Stream stream, long[] offsets, int[] sizes) => ScanPacketsLater(stream, offsets, sizes, null);

    /// <summary>
    /// Lets <see cref="Gsm610SeekPoints"/> scan the packets of a packet table, decrypting them with <paramref name="decryptor"/> (a decryptor of
    /// the scan's own, which is taken over and disposed) when the track is encrypted.
    /// </summary>
    public void ScanPacketsLater(Stream stream, long[] offsets, int[] sizes, IPacketDecryptor? decryptor) =>
        points.ScanPacketsLater(stream, offsets, sizes, static (decoder, unit, parameters, pcm) => DecodeFrames(decoder, unit, parameters, pcm) >= 0, decryptor);

    /// <summary>Stops the background seek scan, if one is running.</summary>
    public void Dispose() => points.Dispose();

    // The plain frames of a packet in order, up to the first without the signature (the packet is then damaged); the frames decoded.
    private static int DecodeFrames(Gsm610Decoder decoder, ReadOnlySpan<byte> packet, Span<short> parameters, Span<short> pcm)
    {
        int frames = packet.Length / Gsm610Frames.StandardBytes;
        for (int f = 0; f < frames; f++)
        {
            if (!Gsm610Frames.UnpackStandard(packet.Slice(f * Gsm610Frames.StandardBytes, Gsm610Frames.StandardBytes), parameters)) return -1;
            decoder.Decode(parameters, pcm[..Gsm610Decoder.FrameSamples]);
        }
        return frames;
    }

    /// <inheritdoc />
    /// <value>Always 8000.</value>
    public int SampleRate => 8000;

    /// <inheritdoc />
    /// <value>Always 1.</value>
    public int Channels => 1;

    /// <inheritdoc />
    public int MaxPacketFrames { get; }

    /// <inheritdoc />
    public int PreRollPackets => 0;

    /// <inheritdoc />
    /// <value><see cref="SeekPreRollFrames"/>.</value>
    public int PreRollFrames => SeekPreRollFrames;

    /// <inheritdoc />
    public void Reset() => decoder.Reset();

    /// <inheritdoc />
    public int ResumeAt(int target) => (int)points.Resume(target);

    /// <inheritdoc />
    public void BeforePacket(int index) => points.Before(index);

    /// <inheritdoc />
    public int Decode(ReadOnlySpan<byte> packet, Span<float> output)
    {
        if (packet.Length == 0 || packet.Length % Gsm610Frames.StandardBytes != 0) return -1;
        int frames = packet.Length / Gsm610Frames.StandardBytes;
        for (int f = 0; f < frames; f++)
        {
            if (!Gsm610Frames.UnpackStandard(packet.Slice(f * Gsm610Frames.StandardBytes, Gsm610Frames.StandardBytes), parameters)) return -1;
            decoder.Decode(parameters, pcm);
            Span<float> target = output.Slice(f * Gsm610Decoder.FrameSamples, Gsm610Decoder.FrameSamples);
            for (int i = 0; i < pcm.Length; i++) target[i] = pcm[i] / 32768f;
        }
        return frames * Gsm610Decoder.FrameSamples;
    }
}

/// <summary>
/// GSM 06.10 frames in the plain 33-byte packing as the blocks of an AIFF-C file ('GSM '): one frame (160 samples) per block. A block without the
/// signature plays as silence. Seeks are exact (<see cref="Gsm610SeekPoints"/>).
/// </summary>
public sealed class Gsm610BlockCodec : BlockCodec, IDisposable
{
    private readonly Gsm610Decoder decoder = new();
    private readonly short[] parameters = new short[Gsm610Decoder.Parameters];
    private readonly Gsm610SeekPoints points;

    /// <summary>A codec for mono blocks of one 33-byte GSM frame each.</summary>
    public Gsm610BlockCodec()
        : base(1, Gsm610Decoder.FrameSamples)
    {
        points = new Gsm610SeekPoints(decoder, 1);
    }

    /// <summary>The seek pre-roll of <see cref="Gsm610PacketCodec.SeekPreRollFrames"/>, in blocks.</summary>
    public override int PreRollBlocks => Gsm610PacketCodec.SeekPreRollFrames / Gsm610Decoder.FrameSamples;

    /// <inheritdoc />
    public override int FramesIn(int bytes) => bytes >= Gsm610Frames.StandardBytes ? FramesPerBlock : 0;

    /// <inheritdoc />
    protected override void OnReset() => decoder.Reset();

    /// <inheritdoc />
    protected override long StartBlock(long targetBlock) => points.Resume(targetBlock) is long from and >= 0 ? from : targetBlock - PreRollBlocks;

    /// <inheritdoc />
    protected override void BeforeBlock(long block) => points.Before(block);

    /// <summary>The background scan of the seek points (tests), once started.</summary>
    public Task? Scan => points.Scan;

    /// <summary>Lets <see cref="Gsm610SeekPoints"/> scan the blocks of the data at <paramref name="dataStart"/>.</summary>
    public void ScanLater(Stream stream, long dataStart, long dataLength) =>
        points.ScanLater(stream, dataStart, dataLength, Gsm610Frames.StandardBytes, static (decoder, unit, parameters, pcm) =>
        {
            if (!Gsm610Frames.UnpackStandard(unit, parameters)) return false;
            decoder.Decode(parameters, pcm[..Gsm610Decoder.FrameSamples]);
            return true;
        });

    /// <summary>Stops the background seek scan, if one is running.</summary>
    public void Dispose() => points.Dispose();

    /// <inheritdoc />
    protected override int Decode(ReadOnlySpan<byte> block, Span<short> output)
    {
        if (block.Length < Gsm610Frames.StandardBytes) return 0;
        if (Gsm610Frames.UnpackStandard(block, parameters)) decoder.Decode(parameters, output);
        else output[..FramesPerBlock].Clear();
        return FramesPerBlock;
    }
}

/// <summary>Opens GSM 06.10 in the files that store plain 33-byte frames: raw .gsm and QuickTime / MP4 'agsm' tracks.</summary>
public static class GsmDecoders
{
    // Raw files are played in packets of this many frames (half a second), so a long file needs few packet entries.
    private const int RawPacketFrames = 25;

    private static readonly uint AgsmEntry = Mp4AudioTrack.Tag("agsm");

    /// <summary>True when <paramref name="head"/> starts with two GSM frames in the plain packing (each opens with the signature 0xD).</summary>
    /// <param name="head">The first bytes of the file, at least 66.</param>
    /// <returns>True when the bytes look like a raw .gsm file.</returns>
    public static bool StartsWithRawFrames(ReadOnlySpan<byte> head) =>
        head.Length > Gsm610Frames.StandardBytes && head[0] >> 4 == 0xD && head[Gsm610Frames.StandardBytes] >> 4 == 0xD;

    /// <summary>
    /// A raw .gsm file (seekable): 33-byte frames back to back, 8 kHz mono, with no header. A trailing partial frame is ignored. Throws
    /// <see cref="InvalidDataException"/> when the file does not start with a GSM frame.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>An 8 kHz mono decoder with exact seeking.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek.</exception>
    /// <example>
    /// <code language="csharp">
    /// using IAudioDecoder decoder = GsmDecoders.OpenRaw(File.OpenRead("message.gsm"));
    /// Console.WriteLine($"{decoder.SampleRate} Hz, {decoder.Channels} ch, {decoder.TotalFrames} frames");
    /// </code>
    /// </example>
    public static IAudioDecoder OpenRaw(Stream stream)
    {
        if (!stream.CanSeek) throw new NotSupportedException("Raw GSM needs a seekable stream.");
        long start = stream.Position;
        Span<byte> head = stackalloc byte[1];
        if (stream.Read(head) != 1 || head[0] >> 4 != 0xD) throw new InvalidDataException("The file does not start with a GSM 06.10 frame.");
        long frames = (stream.Length - start) / Gsm610Frames.StandardBytes;
        int packets = (int)((frames + RawPacketFrames - 1) / RawPacketFrames);
        long[] offsets = new long[packets];
        int[] sizes = new int[packets];
        long[] starts = new long[packets + 1];
        for (int i = 0; i < packets; i++)
        {
            long first = (long)i * RawPacketFrames;
            int count = (int)Math.Min(RawPacketFrames, frames - first);
            offsets[i] = start + first * Gsm610Frames.StandardBytes;
            sizes[i] = count * Gsm610Frames.StandardBytes;
            starts[i + 1] = starts[i] + count * Gsm610Decoder.FrameSamples;
        }
        Gsm610PacketCodec codec = new(RawPacketFrames * Gsm610Frames.StandardBytes, RawPacketFrames * Gsm610Frames.StandardBytes);
        codec.ScanLater(stream, start, frames * Gsm610Frames.StandardBytes, RawPacketFrames * Gsm610Frames.StandardBytes);
        return new PacketTrackDecoder(stream, codec, offsets, sizes, starts, 0, starts[^1]);
    }

    /// <summary>
    /// The first 'agsm' track of a QuickTime or MP4 file (seekable), each sample whole 33-byte frames. A single media edit trims the presentation.
    /// Throws <see cref="NotSupportedException"/> when the file has no such track, or one that is not 8 kHz mono or counts its samples in bytes.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>An 8 kHz mono decoder with exact seeking.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    public static IAudioDecoder OpenMp4(Stream stream) => OpenMp4(stream, null);

    /// <summary>
    /// <see cref="OpenMp4(Stream)"/> for a track that may be encrypted (ISO/IEC 23001-7: <c>cenc</c>, <c>cens</c>, <c>cbc1</c> or <c>cbcs</c>),
    /// decrypted with <paramref name="keys"/>. The background scan of the seek points decrypts the packets with a decryptor of its own.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <param name="keys">The keys for an encrypted track, or null.</param>
    /// <returns>An 8 kHz mono decoder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    /// <exception cref="AudioKeyException">The track is encrypted and <paramref name="keys"/> lacks its key.</exception>
    public static IAudioDecoder OpenMp4(Stream stream, AudioDecryptionKeys? keys)
    {
        Mp4AudioTrack track = Mp4AudioTrack.Read(stream, type => type == AgsmEntry);
        ReadOnlySpan<byte> entry = track.Entry;
        if (entry.Length < 28) throw new InvalidDataException("The GSM sample entry is too short.");
        int channels = BinaryPrimitives.ReadUInt16BigEndian(entry[16..]);
        uint rate = BinaryPrimitives.ReadUInt32BigEndian(entry[24..]) >> 16;
        if (channels != 1 || rate != 8000) throw new NotSupportedException("Only 8 kHz mono GSM 06.10 is supported.");
        if (track.Sizes.Any(size => size == 0 || size % Gsm610Frames.StandardBytes != 0))
            throw new NotSupportedException("The GSM track's samples are not whole GSM frames.");
        long[] starts = new long[track.Sizes.Length + 1];
        for (int i = 0; i < track.Sizes.Length; i++) starts[i + 1] = starts[i] + track.Sizes[i] / Gsm610Frames.StandardBytes * Gsm610Decoder.FrameSamples;
        long start = 0, length = starts[^1];
        Mp4EditListEntry[] media = [.. track.Edits.Where(e => e.MediaTime >= 0)];
        if (track.Edits.Length == 1 && media.Length == 1 && media[0].RateInteger == 1 && track.MovieTimescale != 0 && track.MediaTimescale != 0)
        {
            start = Math.Min(length, media[0].MediaTime * 8000 / track.MediaTimescale);
            if (media[0].SegmentDuration > 0) length = Math.Min(length - start, media[0].SegmentDuration * 8000 / track.MovieTimescale);
            else length -= start;
        }
        Mp4SampleDecryptor? decryptor = track.CreateDecryptor(keys);
        Gsm610PacketCodec codec = new(track.Sizes.Max(), track.Sizes[0]);
        // The background scan reads the packets as stored, on its own thread: an encrypted track gets it a decryptor of its own.
        codec.ScanPacketsLater(stream, track.Offsets, track.Sizes, decryptor is null ? null : track.CreateDecryptor(keys));
        return new PacketTrackDecoder(stream, codec, track.Offsets, track.Sizes, starts, start, length) { Decryptor = decryptor, Tags = track.Tags };
    }
}
