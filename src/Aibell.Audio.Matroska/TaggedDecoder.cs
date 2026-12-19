namespace Aibell.Audio.Matroska;

/// <summary>A decoder of a Matroska track with the file's tags (<see cref="MatroskaDecoder"/>): everything else is the inner decoder's.</summary>
internal sealed class TaggedDecoder(IAudioDecoder inner, AudioTags tags) : IAudioDecoder, IAudioTagSource
{
    /// <summary>The decoder of the track's codec.</summary>
    public IAudioDecoder Inner => inner;

    public AudioTags Tags => tags;

    public int SampleRate => inner.SampleRate;

    public int Channels => inner.Channels;

    public int ChannelMask => inner.ChannelMask;

    public long TotalFrames => inner.TotalFrames;

    public int Read(Span<float> destination, int frames) => inner.Read(destination, frames);

    public bool Seek(long frame) => inner.Seek(frame);

    public bool FollowFormatChanges() => inner.FollowFormatChanges();

    public int FormatVersion => inner.FormatVersion;

    public void Dispose() => inner.Dispose();
}
