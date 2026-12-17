namespace Aibell.Audio.Caf;

/// <summary>
/// The audio of a CAF file, as <see cref="CafDecoder.Open"/> returns it: the codec's decoder with what the container adds, namely the tags of
/// the information chunk, the speakers of the channel layout, the frames that play (after the priming frames and before the remainder frames),
/// and the markers, regions, instruments and MIDI data of the file.
/// </summary>
public sealed class CafTrack : IAudioDecoder, IAudioTagSource
{
    private readonly IAudioDecoder inner;
    private readonly long start;
    private long position;

    internal CafTrack(IAudioDecoder inner, AudioTags tags, int channelMask, CafMetadata metadata, long start = 0, long length = -1)
    {
        this.inner = inner;
        this.start = start;
        Tags = inner is IAudioTagSource source ? tags.MergeWith(source.Tags) : tags;
        ChannelMask = channelMask != 0 ? channelMask : inner.ChannelMask;
        TotalFrames = length >= 0 ? length : inner.TotalFrames < 0 ? -1 : Math.Max(0, inner.TotalFrames - start);
        Markers = metadata.Markers;
        Regions = metadata.Regions;
        Instruments = metadata.Instruments;
        Midi = metadata.Midi;
        if (start > 0) inner.Seek(start);
    }

    /// <inheritdoc />
    public int SampleRate => inner.SampleRate;

    /// <inheritdoc />
    public int Channels => inner.Channels;

    /// <inheritdoc />
    public int ChannelMask { get; }

    /// <inheritdoc />
    public long TotalFrames { get; }

    /// <inheritdoc />
    public AudioTags Tags { get; }

    /// <summary>The markers of the marker chunk ('mark'), in file order; empty without one.</summary>
    public IReadOnlyList<CafMarker> Markers { get; }

    /// <summary>The regions of the region chunk ('regn'), in file order; empty without one.</summary>
    public IReadOnlyList<CafRegion> Regions { get; }

    /// <summary>The instrument chunks ('inst'), in file order; empty without any.</summary>
    public IReadOnlyList<CafInstrument> Instruments { get; }

    /// <summary>
    /// The contents of the MIDI chunk ('midi'): what a standard MIDI file holds, such as tempo, key and time signatures, or a MIDI rendering of
    /// the audio; empty without one. Where it disagrees with the information chunk, it wins.
    /// </summary>
    public ReadOnlyMemory<byte> Midi { get; }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        if (TotalFrames >= 0) frames = (int)Math.Min(frames, TotalFrames - position);
        if (frames <= 0) return 0;
        int read = inner.Read(destination, frames);
        position += read;
        return read;
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        if (frame < 0 || TotalFrames >= 0 && frame > TotalFrames) return false;
        if (!inner.Seek(start + frame)) return false;
        position = frame;
        return true;
    }

    /// <inheritdoc />
    public void Dispose() => inner.Dispose();
}
