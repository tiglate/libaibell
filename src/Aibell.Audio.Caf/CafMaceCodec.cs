namespace Aibell.Audio.Caf;

/// <summary>
/// MACE 3:1 and 6:1 in CAF ('MAC3', 'MAC6'): each CAF packet is 6 frames, a 2-byte (3:1) or 1-byte (6:1) packet per channel in turn, decoded by
/// Core's <see cref="MaceCodec"/> as in AIFF-C. A packet here is a run of whole CAF packets; the channels come out in the order <c>order</c>
/// gives. The codec's state carries across the whole file, so a seek resumes from a state saved while decoding, at the start of a run.
/// </summary>
internal sealed class CafMaceCodec : IResumablePacketCodec
{
    private readonly MaceCodec codec;
    private readonly int blockBytes;
    private readonly int blocksPerRun;
    private readonly int[] order;
    private readonly float[] block;

    public CafMaceCodec(int sampleRate, int channels, bool sixToOne, int blocksPerRun, long blocks, int[] order)
    {
        // Saved states fall on run boundaries: every 16 runs.
        codec = new MaceCodec(channels, sixToOne, blocks, blocksPerRun * 16);
        blockBytes = codec.BlockBytes;
        this.blocksPerRun = blocksPerRun;
        this.order = order;
        block = new float[MaceCodec.FramesPerPacket * channels];
        SampleRate = sampleRate;
        Channels = channels;
        MaxPacketFrames = blocksPerRun * MaceCodec.FramesPerPacket;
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
        long start = codec.ResumeBlock((long)target * blocksPerRun);
        codec.Seek(start * MaceCodec.FramesPerPacket);
        return (int)(start / blocksPerRun);
    }

    public void BeforePacket(int index)
    {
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
