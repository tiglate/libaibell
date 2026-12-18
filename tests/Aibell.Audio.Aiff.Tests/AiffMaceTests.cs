namespace Aibell.Audio.Aiff.Tests;

/// <summary>
/// MACE 3:1 and 6:1 ('MAC3', 'MAC6') in AIFF-C: a hand-checked stereo file, FFmpeg's decode of random packets (every byte is valid MACE, so
/// random data reaches the clipping and step-row wrapping paths), exact seeks and allocation-free reads.
/// </summary>
public class AiffMaceTests
{
    // A 90-byte stereo 'MAC3' file at 22 050 Hz: two blocks of a 2-byte packet per channel.
    private static readonly byte[] StereoFile = Convert.FromHexString(
        "464F524D000000524149464346564552"
        + "00000004A2805140434F4D4D00000022"
        + "0002000000020008400DAC4400000000"
        + "00004D4143330B4D41434520332D746F"
        + "2D3153534E4400000010000000000000"
        + "00002F854A198132B30C");

    private static float[] DecodeAll(AiffDecoder decoder, int chunk = 1000)
    {
        List<float> all = [];
        float[] block = new float[decoder.Channels * chunk];
        int got;
        while ((got = decoder.Read(block, chunk)) > 0) all.AddRange(block.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    private static short[] ToShorts(float[] samples) => [.. samples.Select(s => (short)(s * 32768))];

    private static byte[] RandomPayload(int seed, int bytes)
    {
        byte[] data = new byte[bytes];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static byte[] MaceFile(string tag, int channels, byte[] data)
    {
        int block = (tag is "MAC6" or "mac6" ? 1 : 2) * channels;
        return AiffBuilder.Build(channels, 22050, 8, data, tag, numSampleFrames: (uint)(data.Length / block));
    }

    [Test]
    public void StereoFile_DecodesToTheKnownSamples()
    {
        Assert.That(StereoFile, Has.Length.EqualTo(90));
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(StereoFile));
        Assert.That((decoder.Channels, decoder.SampleRate, decoder.TotalFrames), Is.EqualTo((2, 22050, 12L)));
        short[] samples = ToShorts(DecodeAll(decoder));
        Assert.That(samples, Is.EqualTo(new short[]
        {
            -1, 0, 0, 257, 257, 514, -1, 771, 0, 514, -258, 514,
            -1, 1028, 0, 257, -772, -515, 257, -2314, -772, -1, 0, 257,
        }));
    }

    [TestCase("MAC3", 1)]
    [TestCase("MAC3", 2)]
    [TestCase("MAC6", 1)]
    [TestCase("MAC6", 2)]
    public void RandomPackets_MatchFFmpegSampleForSample(string tag, int channels)
    {
        byte[] file = MaceFile(tag, channels, RandomPayload(channels * 31 + tag[3], 6000 * channels));
        short[]? reference = FFmpegPcm.Decode(file, ".aifc");
        if (reference is null) Assert.Ignore("ffmpeg is not installed.");
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(file));
        short[] samples = ToShorts(DecodeAll(decoder, 777));
        Assert.That(samples, Has.Length.EqualTo(reference!.Length));
        for (int i = 0; i < samples.Length; i++)
        {
            if (samples[i] != reference[i]) Assert.Fail($"Sample {i} is {samples[i]} instead of {reference[i]}");
        }
    }

    [Test]
    public void LowercaseTags_AreRead()
    {
        byte[] data = RandomPayload(3, 60);
        using AiffDecoder upper = AiffDecoder.Open(new MemoryStream(MaceFile("MAC6", 1, data)));
        using AiffDecoder lower = AiffDecoder.Open(new MemoryStream(MaceFile("mac6", 1, data)));
        Assert.That(DecodeAll(lower), Is.EqualTo(DecodeAll(upper)));
        Assert.That(upper.TotalFrames, Is.EqualTo(360));
    }

    [TestCase("MAC3", 2)]
    [TestCase("MAC6", 1)]
    public void Seek_LandsOnTheSamplesOfAnUninterruptedDecode(string tag, int channels)
    {
        // Long enough for several saved states (one every 4096 blocks).
        int blockBytes = (tag == "MAC6" ? 1 : 2) * channels;
        byte[] file = MaceFile(tag, channels, RandomPayload(11, 20000 * blockBytes));
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(file));
        float[] all = DecodeAll(decoder);
        Assert.That(all, Has.Length.EqualTo(120000 * channels));
        float[] buffer = new float[300 * channels];
        foreach (long frame in new long[] { 100000, 7, 24576, 24575, 119999, 50001, 0, 24577 * 3, 120000 })
        {
            Assert.That(decoder.Seek(frame), Is.True);
            int got = decoder.Read(buffer, 300);
            Assert.That(got, Is.EqualTo((int)Math.Min(300, 120000 - frame)), $"frame {frame}");
            Assert.That(buffer[..(got * channels)], Is.EqualTo(all[(int)(frame * channels)..(int)((frame + got) * channels)]), $"frame {frame}");
        }
    }

    [Test]
    public void TrailingPartialPacket_IsDropped()
    {
        byte[] data = RandomPayload(4, 4 * 10 + 3);
        byte[] file = AiffBuilder.Build(2, 22050, 8, data, "MAC3", numSampleFrames: 0);
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(file));
        Assert.That(DecodeAll(decoder), Has.Length.EqualTo(60 * 2));
    }

    [Test]
    public void MoreThanTwoChannels_IsNotSupported()
    {
        byte[] file = MaceFile("MAC3", 3, RandomPayload(5, 60));
        Assert.Throws<NotSupportedException>(() => AiffDecoder.Open(new MemoryStream(file)));
    }

    [Test]
    public void Decoding_AllocatesNothingOnceRunning()
    {
        byte[] file = MaceFile("MAC6", 2, RandomPayload(6, 40000));
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(file));
        float[] buffer = new float[2 * 1024];
        decoder.Read(buffer, 1024);
        decoder.Seek(50000);
        decoder.Read(buffer, 1024);
        long before = GC.GetAllocatedBytesForCurrentThread();
        decoder.Seek(3);
        while (decoder.Read(buffer, 1024) > 0)
        {
        }
        decoder.Seek(100000);
        decoder.Read(buffer, 1024);
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }
}
