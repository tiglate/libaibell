namespace Aibell.Audio.Core.Tests;

/// <summary>MACE 3:1 and 6:1 packets decoded by hand-checked traces: every register step of short mono streams.</summary>
public class MaceCodecTests
{
    private static short[] Decode(MaceCodec codec, params byte[] data)
    {
        codec.Seek(0);
        List<short> samples = [];
        float[] block = new float[MaceCodec.FramesPerPacket * codec.Channels];
        for (int at = 0; at + codec.BlockBytes <= data.Length; at += codec.BlockBytes)
        {
            Assert.That(codec.Load(data.AsSpan(at, codec.BlockBytes)), Is.True);
            int frames = codec.Take(block, MaceCodec.FramesPerPacket);
            for (int i = 0; i < frames * codec.Channels; i++) samples.Add((short)(block[i] * 32768));
        }
        return [.. samples];
    }

    [Test]
    public void ThreeToOne_DecodesSymbolsLowBitsFirst_ThroughTheLeakyIntegrator()
    {
        short[] samples = Decode(new MaceCodec(1, false, -1), 0x2F, 0x85, 0x81, 0x32);
        Assert.That(samples, Is.EqualTo(new short[] { -1, 0, 257, -1, 0, -258, -1, 0, -772, 257, -772, 0 }));
    }

    [Test]
    public void SixToOne_DecodesSymbolsHighBitsFirst_TwoSamplesEach()
    {
        short[] samples = Decode(new MaceCodec(1, true, -1), 0x62, 0xD9, 0x1C, 0xA7);
        Assert.That(samples, Is.EqualTo(new short[]
        {
            0, 0, 0, 0, 0, 0, 0, 0, 0, -1, -1, -1,
            0, 0, 0, 0, -1, -258, -258, -515, -515, -258, -1, -1,
        }));
    }

    [Test]
    public void ThreeToOne_SaturatesAsymmetrically_AndWrapsTheStepRow()
    {
        // Ten bytes of the largest positive symbols, then ten of the largest negative ones: the level clips at +32767, the step index passes
        // 2047 (its row wraps), and a sum below -32768 clips to -32767, not -32768.
        byte[] data = [.. Enumerable.Repeat((byte)0x6B, 10), .. Enumerable.Repeat((byte)0x94, 10)];
        short[] samples = Decode(new MaceCodec(1, false, -1), data);
        Assert.That(samples, Has.Length.EqualTo(60));
        (int N, short Sample)[] expected =
        [
            (0, 257), (9, 32639), (10, 32639), (12, 32639), (13, 29041), (14, 25700), (15, 23387), (29, 32639),
            (30, -3856), (31, -32640), (32, -32640), (33, -32640), (34, -28785), (35, -25701), (36, -22874),
        ];
        foreach ((int n, short sample) in expected) Assert.That(samples[n], Is.EqualTo(sample), $"sample {n}");
    }

    [Test]
    public void Stereo_ThreeToOne_KeepsEachChannelsStateApart()
    {
        // Two packets per block; the left channel carries the mono stream above.
        short[] samples = Decode(new MaceCodec(2, false, -1), 0x2F, 0x85, 0x4A, 0x19, 0x81, 0x32, 0xB3, 0x0C);
        short[] left = [.. samples.Where((_, i) => i % 2 == 0)];
        short[] right = [.. samples.Where((_, i) => i % 2 == 1)];
        Assert.That(left, Is.EqualTo(new short[] { -1, 0, 257, -1, 0, -258, -1, 0, -772, 257, -772, 0 }));
        Assert.That(right, Is.EqualTo(new short[] { 0, 257, 514, 771, 514, 514, 1028, 257, -515, -2314, -1, 257 }));
    }

    [Test]
    public void Seek_ResumesFromASavedState_OnTheSameSamples()
    {
        Random random = new(5);
        byte[] data = new byte[2 * 1000];
        random.NextBytes(data);
        MaceCodec codec = new(2, true, 1000, interval: 64);
        short[] all = Decode(codec, data);
        foreach (long frame in new long[] { 5999, 0, 385, 384, 3000, 1 })
        {
            long block = codec.Seek(frame);
            Assert.That(block, Is.EqualTo(frame / 6 / 64 * 64), $"frame {frame}");
            float[] buffer = new float[12];
            for (long b = block; ; b++)
            {
                Assert.That(codec.Load(data.AsSpan((int)b * 2, 2)), Is.True);
                if (codec.Available > 0) break;
            }
            int got = codec.Take(buffer, 1);
            Assert.That(got, Is.EqualTo(1));
            Assert.That(((short)(buffer[0] * 32768), (short)(buffer[1] * 32768)), Is.EqualTo((all[frame * 2], all[frame * 2 + 1])), $"frame {frame}");
        }
    }

    [Test]
    public void ShortBlock_DecodesNothing() => Assert.That(new MaceCodec(2, false, -1).FramesIn(3), Is.Zero);
}
