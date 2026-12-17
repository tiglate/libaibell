namespace Aibell.Audio.Caf;

/// <summary>
/// The decoder of a CAF file's audio with what the container adds: the tags of its information chunk, the speakers of its channel layout, and
/// the frames that play (after the priming frames, before the remainder frames) when the codec's decoder does not trim them itself.
/// </summary>
internal sealed class CafTrackDecoder : IAudioDecoder, IAudioTagSource
{
    private readonly IAudioDecoder inner;
    private readonly long start;
    private long position;

    public CafTrackDecoder(IAudioDecoder inner, AudioTags tags, int channelMask, long start = 0, long length = -1)
    {
        this.inner = inner;
        this.start = start;
        Tags = inner is IAudioTagSource source ? tags.MergeWith(source.Tags) : tags;
        ChannelMask = channelMask != 0 ? channelMask : inner.ChannelMask;
        TotalFrames = length >= 0 ? length : inner.TotalFrames < 0 ? -1 : Math.Max(0, inner.TotalFrames - start);
        if (start > 0) inner.Seek(start);
    }

    public int SampleRate => inner.SampleRate;

    public int Channels => inner.Channels;

    public int ChannelMask { get; }

    public long TotalFrames { get; }

    public AudioTags Tags { get; }

    public int Read(Span<float> destination, int frames)
    {
        if (TotalFrames >= 0) frames = (int)Math.Min(frames, TotalFrames - position);
        if (frames <= 0) return 0;
        int read = inner.Read(destination, frames);
        position += read;
        return read;
    }

    public bool Seek(long frame)
    {
        if (frame < 0 || TotalFrames >= 0 && frame > TotalFrames) return false;
        if (!inner.Seek(start + frame)) return false;
        position = frame;
        return true;
    }

    public void Dispose() => inner.Dispose();
}
