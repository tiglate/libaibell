namespace Aibell.Audio.Dsd.Tests;

/// <summary>Native DSD output (<see cref="DsdDecoder.ReadDsd"/>) and DSD over PCM (<see cref="DopDecoder"/>, DoP open standard 1.1).</summary>
public class DopTests
{
    // Two channels of 0.1 s of DSD64 with an odd byte count, so that the last byte has no DoP frame.
    private static byte[][] Bits()
    {
        byte[][] bits = DsdTestFiles.Modulate(DsdTestFiles.Dsd64, 2, 282240, (c, t) => 0.5 * Math.Sin(2 * Math.PI * (c == 0 ? 1000 : 3000) * t));
        return [.. bits.Select(b => b[..^1])];
    }

    private static DsdDecoder[] Decoders(byte[][] bits) =>
        [DsfDecoder.Open(new MemoryStream(DsdTestFiles.Dsf(DsdTestFiles.Dsd64, bits))), DffDecoder.Open(new MemoryStream(DsdTestFiles.Dff(DsdTestFiles.Dsd64, bits)))];

    private static byte[] Interleaved(byte[][] bits, int from, int count)
    {
        byte[] result = new byte[count * bits.Length];
        for (int i = 0; i < count; i++)
            for (int c = 0; c < bits.Length; c++) result[i * bits.Length + c] = bits[c][from + i];
        return result;
    }

    [Test]
    public void ReadDsd_GivesTheBytesMostSignificantBitFirst_FromDsfAndDsdiff()
    {
        byte[][] bits = Bits();
        foreach (DsdDecoder decoder in Decoders(bits))
        {
            using (decoder)
            {
                Assert.That(decoder.DsdBytesPerChannel, Is.EqualTo(bits[0].Length));
                byte[] buffer = new byte[2 * 10000];
                Assert.That(decoder.ReadDsd(buffer, 10000), Is.EqualTo(10000));
                Assert.That(buffer, Is.EqualTo(Interleaved(bits, 0, 10000)));
                // The PCM side does not move the DSD position.
                decoder.Read(new float[2 * 100], 100);
                decoder.Seek(0);
                Assert.That(decoder.ReadDsd(buffer, 10000), Is.EqualTo(10000));
                Assert.That(buffer, Is.EqualTo(Interleaved(bits, 10000, 10000)));
                Assert.That(decoder.SeekDsd(bits[0].Length - 5), Is.True);
                Assert.That(decoder.ReadDsd(buffer, 10000), Is.EqualTo(5));
                Assert.That(decoder.ReadDsd(buffer, 10000), Is.Zero);
                Assert.That(decoder.SeekDsd(-1), Is.False);
                Assert.That(decoder.SeekDsd(bits[0].Length + 1), Is.False);
            }
        }
    }

    // The 24-bit words of DoP samples.
    private static int Word(float sample) => (int)(sample * (1 << 23)) & 0xFFFFFF;

    [Test]
    public void DopFrames_CarryAlternatingMarkers_AndSixteenSamplesOldestFirst()
    {
        byte[][] bits = Bits();
        foreach (DsdDecoder source in Decoders(bits))
        {
            using DopDecoder dop = new(source);
            Assert.That(dop.SampleRate, Is.EqualTo(176400));
            Assert.That(dop.TotalFrames, Is.EqualTo(bits[0].Length / 2));
            List<float> all = [];
            float[] block = new float[2 * 333];
            int got;
            while ((got = dop.Read(block, 333)) > 0) all.AddRange(block.AsSpan(0, 2 * got).ToArray());
            Assert.That(all, Has.Count.EqualTo(2 * dop.TotalFrames));
            for (int f = 0; f < dop.TotalFrames; f++)
            {
                int marker = f % 2 == 0 ? 0x05 : 0xFA;
                for (int c = 0; c < 2; c++)
                {
                    int expected = marker << 16 | bits[c][2 * f] << 8 | bits[c][2 * f + 1];
                    Assert.That(Word(all[2 * f + c]), Is.EqualTo(expected), $"frame {f} channel {c}");
                }
            }
        }
    }

    [Test]
    public void DopSeek_LandsOnTheFrame_AndTheMarkersKeepAlternating()
    {
        byte[][] bits = Bits();
        using DopDecoder dop = new(Decoders(bits)[0]);
        float[] frame = new float[2];
        Assert.That(dop.Read(frame, 1), Is.EqualTo(1));
        Assert.That(Word(frame[0]) >> 16, Is.EqualTo(0x05));
        // Frame 7 would carry 0xFA in a straight read, but the frame after a 0x05 frame carries 0xFA whatever its number.
        foreach (int target in new[] { 7, 8, 1000 })
        {
            int previous = Word(frame[0]) >> 16;
            Assert.That(dop.Seek(target), Is.True);
            Assert.That(dop.Read(frame, 1), Is.EqualTo(1));
            Assert.That(Word(frame[0]) >> 16, Is.EqualTo(previous == 0x05 ? 0xFA : 0x05));
            Assert.That(Word(frame[0]) & 0xFFFF, Is.EqualTo(bits[0][2 * target] << 8 | bits[0][2 * target + 1]));
        }
        Assert.That(dop.Seek(-1), Is.False);
        Assert.That(dop.Seek(dop.TotalFrames + 1), Is.False);
        Assert.That(dop.Seek(dop.TotalFrames), Is.True);
        Assert.That(dop.Read(frame, 1), Is.Zero);
    }

    [Test]
    public void Dop_SamplesAreExactTwentyFourBitWords()
    {
        // 0xFA markers make negative words; every sample must come back as the same integer.
        using DopDecoder dop = new(Decoders(Bits())[1]);
        float[] block = new float[2 * 1000];
        int got = dop.Read(block, 1000);
        for (int i = 0; i < 2 * got; i++)
        {
            float scaled = block[i] * (1 << 23);
            Assert.That(scaled, Is.EqualTo(MathF.Round(scaled)));
            Assert.That(block[i], Is.InRange(-1f, 1f));
        }
    }
}
