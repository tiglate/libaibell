namespace Aibell.Audio.Aac;

/// <summary>
/// Plays a decoder with another channel count, as a chained Vorbis link is converted: its channels folded to stereo with
/// <see cref="ChannelMixer"/>, then both sides averaged for mono, or front left and right with the other channels silent for more than two.
/// The source is not disposed with the converter. Reads allocate nothing.
/// </summary>
internal sealed class ChannelConverter : IAudioDecoder
{
    private const int ChunkFrames = 1024;

    private readonly IAudioDecoder source;
    private readonly ChannelMixer mixer;
    private readonly float[] input;
    private readonly float[] stereo = new float[2 * ChunkFrames];

    public ChannelConverter(IAudioDecoder source, int channels, int channelMask)
    {
        this.source = source;
        Channels = channels;
        ChannelMask = channelMask;
        mixer = new ChannelMixer(source.Channels, source.ChannelMask);
        input = new float[source.Channels * ChunkFrames];
    }

    public int SampleRate => source.SampleRate;

    public int Channels { get; }

    public int ChannelMask { get; }

    public long TotalFrames => source.TotalFrames;

    public int Read(Span<float> destination, int frames)
    {
        int channels = Channels;
        int produced = 0;
        while (produced < frames)
        {
            int got = source.Read(input, Math.Min(frames - produced, ChunkFrames));
            if (got <= 0) break;
            mixer.ToStereo(input, stereo, got);
            Span<float> output = destination.Slice(produced * channels, got * channels);
            if (channels == 2) stereo.AsSpan(0, got * 2).CopyTo(output);
            else if (channels == 1)
            {
                for (int i = 0; i < got; i++) output[i] = 0.5f * (stereo[2 * i] + stereo[2 * i + 1]);
            }
            else
            {
                output.Clear();
                for (int i = 0; i < got; i++)
                {
                    output[i * channels] = stereo[2 * i];
                    output[i * channels + 1] = stereo[2 * i + 1];
                }
            }
            produced += got;
        }
        return produced;
    }

    public bool Seek(long frame) => source.Seek(frame);

    public void Dispose()
    {
    }
}
