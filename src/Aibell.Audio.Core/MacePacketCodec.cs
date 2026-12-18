namespace Aibell.Audio;

/// <summary>
/// MACE 3:1 and 6:1 as packets of a container's packet table (CAF runs, QuickTime / MP4 samples): each packet is whole blocks of 6 frames, a
/// 2-byte (3:1) or 1-byte (6:1) packet per channel in turn, decoded by <see cref="MaceCodec"/>; a trailing part of a block is ignored. The channels
/// come out in the order <c>order</c> gives. The codec's state carries across the whole track, so it saves the state before every so many
/// packets (about every 24 576 frames) and a seek resumes from the last saved one at or before its target.
/// </summary>
internal sealed class MacePacketCodec : IResumablePacketCodec
{
    private readonly MaceCodec codec;
    private readonly int blockBytes;
    private readonly int[] order;
    private readonly float[] block;
    private readonly short[] saved;
    private readonly int every;
    private int savedCount = 1;

    /// <param name="sampleRate">The track's sample rate.</param>
    /// <param name="channels">1 or 2.</param>
    /// <param name="sixToOne">True for 'MAC6', false for 'MAC3'.</param>
    /// <param name="maxPacketBytes">The largest packet of the track.</param>
    /// <param name="packets">The packets of the track.</param>
    /// <param name="typicalPacketBytes">The usual packet size, for spacing the saved states.</param>
    /// <param name="order">For each output channel, the stored channel it takes; null for the stored order.</param>
    public MacePacketCodec(int sampleRate, int channels, bool sixToOne, int maxPacketBytes, int packets, int typicalPacketBytes, int[]? order = null)
    {
        codec = new MaceCodec(channels, sixToOne, 0);
        blockBytes = codec.BlockBytes;
        this.order = order ?? [.. Enumerable.Range(0, channels)];
        block = new float[MaceCodec.FramesPerPacket * channels];
        SampleRate = sampleRate;
        Channels = channels;
        MaxPacketFrames = Math.Max(1, maxPacketBytes / blockBytes) * MaceCodec.FramesPerPacket;
        every = Math.Max(1, MaceCodec.DefaultInterval / Math.Max(1, typicalPacketBytes / blockBytes));
        saved = new short[(Math.Max(0, packets) / every + 1) * codec.StateLength];
        codec.Seek(0);
    }

    public int SampleRate { get; }

    public int Channels { get; }

    public int MaxPacketFrames { get; }

    public int PreRollPackets => 0;

    public int PreRollFrames => 0;

    public void Reset() => codec.Seek(0);

    public int ResumeAt(int target)
    {
        int slot = Math.Min(Math.Max(0, target) / every, savedCount - 1);
        codec.Seek(0);
        if (slot > 0) codec.RestoreState(saved.AsSpan(slot * codec.StateLength, codec.StateLength));
        return slot * every;
    }

    public void BeforePacket(int index)
    {
        // Packets decode in order from a saved state, so the state before the next unsaved multiple of `every` is the right one.
        if (index % every != 0 || index / every != savedCount || (savedCount + 1) * codec.StateLength > saved.Length) return;
        codec.SaveState(saved.AsSpan(savedCount * codec.StateLength));
        savedCount++;
    }

    public int Decode(ReadOnlySpan<byte> packet, Span<float> output)
    {
        int channels = Channels;
        int produced = 0;
        for (int at = 0; at + blockBytes <= packet.Length && produced < MaxPacketFrames; at += blockBytes)
        {
            if (!codec.Load(packet.Slice(at, blockBytes))) return -1;
            int frames = codec.Take(block, MaceCodec.FramesPerPacket);
            for (int f = 0; f < frames; f++)
            {
                for (int c = 0; c < channels; c++) output[(produced + f) * channels + c] = block[f * channels + order[c]];
            }
            produced += frames;
        }
        return produced;
    }
}
