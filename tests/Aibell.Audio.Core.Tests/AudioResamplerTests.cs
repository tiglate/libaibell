namespace Aibell.Audio.Core.Tests;

public class AudioResamplerTests
{
    /// <summary>A seekable source of sines (one frequency per channel), optionally hiding its length, with tags and a channel mask.</summary>
    private sealed class SineSource(int rate, long length, double[] frequencies, double amplitude = 0.5, bool hideLength = false) : IAudioDecoder, IAudioTagSource
    {
        private long position;

        public bool Disposed { get; private set; }

        public int SampleRate => rate;

        public int Channels => frequencies.Length;

        public int ChannelMask => frequencies.Length == 2 ? 3 : 0;

        public long TotalFrames => hideLength ? -1 : length;

        public AudioTags Tags { get; } = new() { Title = "Sine" };

        public float Sample(long frame, int channel) => (float)(amplitude * Math.Sin(2 * Math.PI * frequencies[channel] * frame / rate));

        public int Read(Span<float> destination, int frames)
        {
            int n = (int)Math.Min(frames, length - position);
            for (int f = 0; f < n; f++)
            {
                for (int c = 0; c < Channels; c++) destination[f * Channels + c] = Sample(position + f, c);
            }
            position += n;
            return Math.Max(0, n);
        }

        public bool Seek(long frame)
        {
            if (frame < 0 || frame > length) return false;
            position = frame;
            return true;
        }

        public void Dispose() => Disposed = true;
    }

    private static float[] ReadAll(IAudioDecoder decoder, int block = 777)
    {
        List<float> all = [];
        float[] buffer = new float[block * decoder.Channels];
        int frames;
        while ((frames = decoder.Read(buffer, block)) > 0) all.AddRange(buffer.AsSpan(0, frames * decoder.Channels).ToArray());
        return [.. all];
    }

    // The amplitude of `frequency` in one channel of interleaved samples (Goertzel), over frames [from, to).
    private static double Amplitude(float[] samples, int channels, int channel, int rate, double frequency, int from, int to)
    {
        double w = 2 * Math.PI * frequency / rate, coefficient = 2 * Math.Cos(w), s1 = 0, s2 = 0;
        for (int i = from; i < to; i++)
        {
            double s0 = samples[i * channels + channel] + coefficient * s1 - s2;
            s2 = s1;
            s1 = s0;
        }
        double power = s1 * s1 + s2 * s2 - coefficient * s1 * s2;
        return 2 * Math.Sqrt(Math.Max(0, power)) / (to - from);
    }

    private static double Rms(float[] samples, int from, int to)
    {
        double sum = 0;
        for (int i = from; i < to; i++) sum += samples[i] * (double)samples[i];
        return Math.Sqrt(sum / (to - from));
    }

    [TestCase(32000, 48000)]
    [TestCase(32000, 44100)]
    [TestCase(44100, 48000)]
    [TestCase(48000, 44100)]
    [TestCase(48000, 22050)]
    public void Tones_KeepTheirFrequencyAndLevel(int from, int to)
    {
        using AudioResampler resampler = new(new SineSource(from, from, [1000, 3000]), to);
        float[] output = ReadAll(resampler);
        Assert.That(output, Has.Length.EqualTo(resampler.TotalFrames * 2));
        Assert.That(resampler.TotalFrames, Is.EqualTo((long)Math.Ceiling((double)from * to / from)));
        // Away from the edges, where the input counts as silence beyond its ends.
        int start = to / 10, end = to - to / 10;
        Assert.That(Amplitude(output, 2, 0, to, 1000, start, end), Is.EqualTo(0.5).Within(0.005));
        Assert.That(Amplitude(output, 2, 1, to, 3000, start, end), Is.EqualTo(0.5).Within(0.005));
        Assert.That(Amplitude(output, 2, 0, to, 3000, start, end), Is.LessThan(1e-3), "the channels stay apart");
    }

    [Test]
    public void TonesAboveTheNewNyquistFrequency_AreRemoved()
    {
        // 20 kHz at 48 kHz has no place at 32 kHz (Nyquist 16 kHz): it would fold back to 12 kHz.
        using AudioResampler resampler = new(new SineSource(48000, 48000, [20000]), 32000);
        float[] output = ReadAll(resampler);
        double rms = Rms(output, 3200, 28800);
        Assert.That(20 * Math.Log10(rms / (0.5 / Math.Sqrt(2))), Is.LessThan(-70));
    }

    [Test]
    public void Upsampling_LeavesNoImages()
    {
        // 12 kHz at 32 kHz has an image at 20 kHz, which a 48 kHz output could hold.
        using AudioResampler resampler = new(new SineSource(32000, 32000, [12000]), 48000);
        float[] output = ReadAll(resampler);
        Assert.That(Amplitude(output, 1, 0, 48000, 20000, 4800, 43200), Is.LessThan(0.5e-3));
        Assert.That(Amplitude(output, 1, 0, 48000, 12000, 4800, 43200), Is.EqualTo(0.5).Within(0.005));
    }

    [TestCase(32000, 44100)]
    [TestCase(48000, 32000)]
    public void Seek_GivesWhatAContinuousReadGives(int from, int to)
    {
        using AudioResampler whole = new(new SineSource(from, 20000, [440, 5000]), to);
        float[] continuous = ReadAll(whole);
        using AudioResampler resampler = new(new SineSource(from, 20000, [440, 5000]), to);
        float[] buffer = new float[500 * 2];
        foreach (long target in new long[] { 12345, 0, 1, 77, resampler.TotalFrames - 100, 5000 })
        {
            Assert.That(resampler.Seek(target), Is.True);
            int got = resampler.Read(buffer, 500);
            Assert.That(got, Is.EqualTo((int)Math.Min(500, resampler.TotalFrames - target)));
            Assert.That(buffer.AsSpan(0, got * 2).ToArray(), Is.EqualTo(continuous.AsSpan((int)target * 2, got * 2).ToArray()), $"seek {target}");
        }
        Assert.That(resampler.Seek(resampler.TotalFrames), Is.True);
        Assert.That(resampler.Read(buffer, 500), Is.Zero);
        Assert.That(resampler.Seek(resampler.TotalFrames + 1), Is.False);
        Assert.That(resampler.Seek(-1), Is.False);
    }

    [Test]
    public void AnUnknownLength_EndsWhenTheSourceDoes()
    {
        using AudioResampler known = new(new SineSource(32000, 10001, [440]), 48000);
        using AudioResampler unknown = new(new SineSource(32000, 10001, [440], hideLength: true), 48000);
        Assert.That(unknown.TotalFrames, Is.EqualTo(-1));
        Assert.That(ReadAll(unknown), Is.EqualTo(ReadAll(known)));
        Assert.That(known.TotalFrames, Is.EqualTo(15002), "ceil(10001 × 3 / 2)");
    }

    [Test]
    public void EqualRates_PassTheSamplesThrough()
    {
        SineSource source = new(44100, 5000, [440, 880]);
        using AudioResampler resampler = new(source, 44100);
        SineSource reference = new(44100, 5000, [440, 880]);
        Assert.That(ReadAll(resampler), Is.EqualTo(ReadAll(reference)));
        Assert.That(resampler.TotalFrames, Is.EqualTo(5000));
        Assert.That(resampler.Seek(10), Is.True);
    }

    [Test]
    [Retry(3)]
    public void Reading_AllocatesNothing()
    {
        using AudioResampler resampler = new(new SineSource(32000, 200000, [440, 880]), 44100);
        float[] buffer = new float[1024 * 2];
        resampler.Read(buffer, 1024);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++) resampler.Read(buffer, 1024);
        resampler.Seek(1000);
        resampler.Read(buffer, 1024);
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    [Test]
    public void TheSource_SharesItsTagsAndMask_AndIsDisposedWithTheResampler()
    {
        SineSource source = new(32000, 1000, [440, 880]);
        AudioResampler resampler = new(source, 48000);
        Assert.That(resampler.Tags.Title, Is.EqualTo("Sine"));
        Assert.That(resampler.ChannelMask, Is.EqualTo(3));
        Assert.That(resampler.Channels, Is.EqualTo(2));
        Assert.That(resampler.SampleRate, Is.EqualTo(48000));
        Assert.That(resampler.Source, Is.SameAs(source));
        resampler.Dispose();
        resampler.Dispose();
        Assert.That(source.Disposed, Is.True);
        Assert.Throws<ObjectDisposedException>(() => resampler.Read(new float[2], 1));
        Assert.Throws<ObjectDisposedException>(() => resampler.Seek(0));
    }

    [Test]
    public void Arguments_AreChecked()
    {
        Assert.Throws<ArgumentNullException>(() => _ = new AudioResampler(null!, 48000));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new AudioResampler(new SineSource(48000, 10, [1]), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new AudioResampler(new SineSource(8000, 10, [1]), 8000 * 16 + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new AudioResampler(new SineSource(192000, 10, [1]), 11999));
        Assert.DoesNotThrow(() => new AudioResampler(new SineSource(192000, 10, [1]), 12000).Dispose());
        using AudioResampler resampler = new(new SineSource(32000, 100, [1]), 48000);
        Assert.Throws<ArgumentException>(() => resampler.Read(new float[1], 2), "a mono frame needs one float");
        Assert.Throws<ArgumentOutOfRangeException>(() => resampler.Read(new float[2], -1));
    }
}
