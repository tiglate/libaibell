namespace Aibell.Audio.Caf;

/// <summary>
/// Apple's IMA 4:1 ADPCM in CAF ('ima4'): each CAF packet is 64 frames, a 34-byte packet per channel in turn, decoded by Core's
/// <see cref="Ima4Codec"/> as in AIFF-C. A packet here is a run of whole CAF packets; the channels come out in the order <c>order</c> gives.
/// </summary>
internal sealed class CafIma4Codec : IPacketCodec
{
    private readonly Ima4Codec codec;
    private readonly int blockBytes;
    private readonly int[] order;
    private readonly float[] block;

    public CafIma4Codec(int sampleRate, int channels, int blocksPerPacket, int[] order)
    {
        codec = new Ima4Codec(channels);
        blockBytes = Ima4Codec.PacketBytes * channels;
        this.order = order;
        block = new float[Ima4Codec.FramesPerPacket * channels];
        SampleRate = sampleRate;
        Channels = channels;
        MaxPacketFrames = blocksPerPacket * Ima4Codec.FramesPerPacket;
        codec.Seek(0);
    }

    public int SampleRate { get; }

    public int Channels { get; }

    public int MaxPacketFrames { get; }

    // The decoder carries each channel's state from packet to packet while the headers agree with it; one packet before a seek target
    // gives it that state back in most cases.
    public int PreRollPackets => 1;

    public int PreRollFrames => 0;

    public void Reset() => codec.Seek(0);

    public int Decode(ReadOnlySpan<byte> packet, Span<float> output)
    {
        int channels = Channels;
        int produced = 0;
        for (int at = 0; at + blockBytes <= packet.Length && produced < MaxPacketFrames; at += blockBytes)
        {
            if (!codec.Load(packet.Slice(at, blockBytes))) return -1;
            int frames = codec.Take(block, Ima4Codec.FramesPerPacket);
            for (int f = 0; f < frames; f++)
            {
                for (int c = 0; c < channels; c++) output[(produced + f) * channels + c] = block[f * channels + order[c]];
            }
            produced += frames;
        }
        return produced;
    }
}
