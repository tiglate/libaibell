namespace Aibell.Audio.Matroska;

/// <summary>
/// Plays the chapters of an ordered edition (RFC 9559 section 20.1.3) one after the other: each a range of frames of a decoder that seeks
/// exactly, the output being their concatenation. Frames are counted on this timeline, for <see cref="TotalFrames"/> and <see cref="Seek"/>.
/// </summary>
internal sealed class OrderedEditionDecoder : IAudioDecoder
{
    private readonly IAudioDecoder inner;
    private readonly long[] starts;
    private readonly long[] lengths;
    // Where each chapter starts on this timeline, and one more entry for the end.
    private readonly long[] offsets;
    private int chapter;
    private long position;

    private OrderedEditionDecoder(IAudioDecoder inner, long[] starts, long[] lengths)
    {
        this.inner = inner;
        this.starts = starts;
        this.lengths = lengths;
        offsets = new long[lengths.Length + 1];
        for (int i = 0; i < lengths.Length; i++) offsets[i + 1] = offsets[i] + lengths[i];
    }

    /// <summary>
    /// The decoder of the chapters at <paramref name="timeline"/> (nanoseconds on the Segment's timeline), or null when none of them holds audio
    /// or the decoder cannot seek to the first. Chapters are cut where the audio ends.
    /// </summary>
    public static OrderedEditionDecoder? Create(IAudioDecoder inner, List<(ulong Start, ulong End)> timeline)
    {
        int rate = inner.SampleRate;
        long total = inner.TotalFrames;
        List<long> starts = [], lengths = [];
        foreach ((ulong startNs, ulong endNs) in timeline)
        {
            long start = Frames(startNs, rate), end = Frames(endNs, rate);
            if (total >= 0)
            {
                start = Math.Min(start, total);
                end = Math.Min(end, total);
            }
            if (end <= start) continue;
            starts.Add(start);
            lengths.Add(end - start);
        }
        if (starts.Count == 0) return null;
        OrderedEditionDecoder decoder = new(inner, [.. starts], [.. lengths]);
        return decoder.Seek(0) ? decoder : null;
    }

    private static long Frames(ulong nanoseconds, int rate) => (long)Math.Round(nanoseconds * (double)rate / 1e9, MidpointRounding.ToEven);

    public int SampleRate => inner.SampleRate;

    public int Channels => inner.Channels;

    public int ChannelMask => inner.ChannelMask;

    public long TotalFrames => offsets[^1];

    public int Read(Span<float> destination, int frames)
    {
        int channels = Channels;
        int produced = 0;
        while (produced < frames && chapter < lengths.Length)
        {
            long left = offsets[chapter + 1] - position;
            if (left <= 0)
            {
                // The next chapter starts wherever it lies in the file.
                if (++chapter >= lengths.Length || !inner.Seek(starts[chapter])) break;
                continue;
            }
            int got = inner.Read(destination[(produced * channels)..], (int)Math.Min(frames - produced, left));
            if (got <= 0)
            {
                // The audio ended inside the chapter: the rest of it is missing, and the next chapter follows.
                position = offsets[chapter + 1];
                continue;
            }
            produced += got;
            position += got;
        }
        return produced;
    }

    public bool Seek(long frame)
    {
        if (frame < 0) return false;
        if (frame >= TotalFrames)
        {
            chapter = lengths.Length;
            position = TotalFrames;
            return true;
        }
        int index = Array.BinarySearch(offsets, frame);
        if (index < 0) index = ~index - 1;
        if (!inner.Seek(starts[index] + frame - offsets[index])) return false;
        chapter = index;
        position = frame;
        return true;
    }

    public void Dispose() => inner.Dispose();
}
