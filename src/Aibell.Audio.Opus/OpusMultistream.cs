namespace Aibell.Audio.Opus;

/// <summary>
/// The coded streams of one Opus track (RFC 7845 section 5.1.1): one decoder per stream, the coupled (stereo) streams first, put together into the
/// output channels by the channel mapping, surround layouts in WAVE order. Shared by the Ogg, MP4 and Matroska decoders.
/// </summary>
internal sealed class OpusMultistream
{
    private readonly OpusHead head;
    private readonly OpusDecoder[] decoders;
    private readonly float[][] streamPcm = [];
    private readonly bool direct;
    private readonly int[] waveOrder;

    // Sets up one decoder per coded stream: the coupled (stereo) streams come first, then the mono ones.
    public OpusMultistream(OpusHead layout)
    {
        head = layout;
        decoders = new OpusDecoder[layout.Streams];
        for (int i = 0; i < decoders.Length; i++) decoders[i] = new OpusDecoder(i < layout.Coupled ? 2 : 1);
        direct = layout.Demixing is null && layout.Streams == 1 && layout.Mapping.AsSpan().SequenceEqual(layout.Channels == 2 ? (byte[])[0, 1] : [0]);
        waveOrder = layout.Surround ? WaveOrder(layout.Channels) : [.. Enumerable.Range(0, layout.Channels)];
        if (!direct)
        {
            streamPcm = new float[layout.Streams][];
            for (int i = 0; i < streamPcm.Length; i++) streamPcm[i] = new float[OpusDecoder.MaxPacketFrames * (i < layout.Coupled ? 2 : 1)];
        }
    }

    public void Reset()
    {
        foreach (OpusDecoder decoder in decoders) decoder.Reset();
    }

    // Decodes the Opus packet in packetBuffer into pcm (interleaved, the output channel order). The packet of a multistream layout holds one self-delimited packet per stream, the last one plain.
    public int Decode(byte[] packetBuffer, int length, float[] pcm)
    {
        if (direct) return decoders[0].Decode(packetBuffer, 0, length, pcm, 0, OpusDecoder.MaxPacketFrames);
        int offset = 0;
        int frames = -1;
        for (int s = 0; s < decoders.Length; s++)
        {
            if (offset >= length) return -1;
            int decoded;
            if (s < decoders.Length - 1)
            {
                decoded = decoders[s].DecodeSelfDelimited(packetBuffer, offset, length - offset, out int used, streamPcm[s], 0, OpusDecoder.MaxPacketFrames);
                offset += used;
            }
            else decoded = decoders[s].Decode(packetBuffer, offset, length - offset, streamPcm[s], 0, OpusDecoder.MaxPacketFrames);
            if (decoded <= 0 || (frames >= 0 && decoded != frames)) return -1;
            frames = decoded;
        }
        Assemble(frames, pcm);
        return frames;
    }

    // Recovers `frames` lost samples from the forward error correction of the packet that follows them, in every stream.
    public int DecodeFec(byte[] packetBuffer, int length, int frames, float[] pcm)
    {
        if (direct) return decoders[0].DecodeFec(packetBuffer, 0, length, false, out _, pcm, 0, frames);
        int offset = 0;
        for (int s = 0; s < decoders.Length; s++)
        {
            if (offset >= length) return -1;
            int decoded = decoders[s].DecodeFec(packetBuffer, offset, length - offset, s < decoders.Length - 1, out int used, streamPcm[s], 0, frames);
            if (decoded != frames) return -1;
            offset += used;
        }
        Assemble(frames, pcm);
        return frames;
    }

    // Conceals a lost stretch in every stream.
    public int Conceal(int chunk, float[] pcm)
    {
        if (direct) return decoders[0].Decode(null, 0, 0, pcm, 0, chunk);
        int frames = chunk;
        for (int s = 0; s < decoders.Length; s++)
        {
            frames = decoders[s].Decode(null, 0, 0, streamPcm[s], 0, chunk);
            if (frames <= 0) return frames;
        }
        Assemble(frames, pcm);
        return frames;
    }

    // Interleaves the decoded streams into the output channels: channel c takes the stream channel the mapping table names (255 is silence), and
    // surround layouts are put in WAVE order. Mapping family 3 mixes them through its demixing matrix instead.
    private void Assemble(int frames, float[] pcm)
    {
        int channels = head.Channels;
        int coupled = head.Coupled;
        if (head.Demixing is { } demixing)
        {
            Demix(demixing, frames, pcm);
            return;
        }
        for (int c = 0; c < channels; c++)
        {
            int target = waveOrder[c];
            int m = head.Mapping[c];
            if (m == 255)
            {
                for (int i = 0; i < frames; i++) pcm[i * channels + target] = 0f;
                continue;
            }
            int stream = m < 2 * coupled ? m / 2 : coupled + (m - 2 * coupled);
            int width = stream < coupled ? 2 : 1;
            int offset = stream < coupled ? m & 1 : 0;
            float[] source = streamPcm[stream];
            for (int i = 0; i < frames; i++) pcm[i * channels + target] = source[i * width + offset];
        }
    }

    // RFC 8486 section 3.2: S = D X, where X holds the decoded channels (the coupled streams' two channels each, then the mono streams'), and
    // D, with a row per output channel and a column per decoded channel, is stored column by column.
    private void Demix(float[] demixing, int frames, float[] pcm)
    {
        int channels = head.Channels;
        int coupled = head.Coupled;
        int decoded = head.Streams + coupled;
        pcm.AsSpan(0, frames * channels).Clear();
        for (int k = 0; k < decoded; k++)
        {
            int stream = k < 2 * coupled ? k / 2 : coupled + (k - 2 * coupled);
            int width = stream < coupled ? 2 : 1;
            int offset = stream < coupled ? k & 1 : 0;
            float[] source = streamPcm[stream];
            for (int c = 0; c < channels; c++)
            {
                float gain = demixing[k * channels + c];
                if (gain == 0f) continue;
                for (int i = 0; i < frames; i++) pcm[i * channels + c] += gain * source[i * width + offset];
            }
        }
    }

    // Vorbis channel order (which Ogg Opus uses for mapping family 1) to WAVE order: where channel c goes.
    private static int[] WaveOrder(int channels) => channels switch
    {
        3 => [0, 2, 1],
        5 => [0, 2, 1, 3, 4],
        6 => [0, 2, 1, 4, 5, 3],
        7 => [0, 2, 1, 5, 6, 4, 3],
        8 => [0, 2, 1, 6, 7, 4, 5, 3],
        _ => [.. Enumerable.Range(0, channels)]
    };

}

/// <summary>
/// The identification header (RFC 7845 section 5.1) with the channel mapping, or for ambisonics (RFC 8486) the order and, for mapping family 3,
/// the demixing matrix (output channel c of decoded channel k at k × Channels + c).
/// </summary>
internal readonly record struct OpusHead(int Channels, int PreSkip, float Gain, int Streams, int Coupled, byte[] Mapping, bool Surround)
{
    /// <summary>The ambisonic order and whether a non-diegetic stereo pair follows, for mapping families 2 and 3; null otherwise.</summary>
    public OpusAmbisonics? Ambisonics { get; init; }

    /// <summary>The demixing matrix of mapping family 3, Q15 values scaled to floats; null for the other families.</summary>
    public float[]? Demixing { get; init; }

    public static bool IsHead(ReadOnlySpan<byte> data) => data.Length >= 8 && data[..8].SequenceEqual("OpusHead"u8);

    public static OpusHead Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 19) throw new InvalidDataException("The Opus identification header is truncated.");
        if (data[8] >> 4 != 0) throw new NotSupportedException("Unsupported Opus header version.");
        int channels = data[9];
        int preSkip = data[10] | data[11] << 8;
        short gainQ8 = (short)(data[16] | data[17] << 8);
        float gain = (float)Math.Pow(10.0, gainQ8 / (20.0 * 256.0));
        int family = data[18];
        if (family == 0)
        {
            if (channels is not (1 or 2)) throw new InvalidDataException("Opus mapping family 0 carries one or two channels.");
            return new OpusHead(channels, preSkip, gain, 1, channels - 1, channels == 2 ? [0, 1] : [0], false);
        }
        if (family is not (1 or 2 or 3 or 255)) throw new NotSupportedException($"Opus channel mapping family {family} is not supported.");
        if (channels < 1 || (family == 1 && channels > 8)) throw new InvalidDataException("The Opus channel count does not fit the mapping family.");
        OpusAmbisonics? ambisonics = null;
        if (family is 2 or 3)
        {
            // RFC 8486 section 3.3: (1 + n)² channels of order n up to 14, and two more when a non-diegetic stereo pair follows.
            int order = (int)Math.Sqrt(channels);
            while ((order + 1) * (order + 1) <= channels) order++;
            while (order * order > channels) order--;
            int rest = channels - order * order;
            if (order < 1 || order > 15 || rest is not (0 or 2)) throw new InvalidDataException("The Opus channel count is not an ambisonic one.");
            ambisonics = new OpusAmbisonics(order - 1, rest == 2);
        }
        if (data.Length < 21) throw new InvalidDataException("The Opus channel mapping table is truncated.");
        int streams = data[19];
        int coupled = data[20];
        if (streams < 1 || coupled > streams || streams + coupled > 255) throw new InvalidDataException("The Opus stream counts are invalid.");
        if (family == 3)
        {
            // RFC 8486 section 3.2: the mapping is a demixing matrix of signed little-endian Q15 values, one column per decoded channel.
            int decoded = streams + coupled;
            if (data.Length < 21 + 2 * decoded * channels) throw new InvalidDataException("The Opus demixing matrix is truncated.");
            float[] demixing = new float[decoded * channels];
            for (int i = 0; i < demixing.Length; i++) demixing[i] = (short)(data[21 + 2 * i] | data[22 + 2 * i] << 8) / 32768f;
            return new OpusHead(channels, preSkip, gain, streams, coupled, [], false) { Ambisonics = ambisonics, Demixing = demixing };
        }
        if (data.Length < 21 + channels) throw new InvalidDataException("The Opus channel mapping table is truncated.");
        byte[] mapping = data.Slice(21, channels).ToArray();
        foreach (byte entry in mapping)
        {
            if (entry != 255 && entry >= streams + coupled) throw new InvalidDataException("The Opus channel mapping names a missing stream.");
        }
        return new OpusHead(channels, preSkip, gain, streams, coupled, mapping, family == 1) { Ambisonics = ambisonics };
    }
}
