using Aibell.Audio.Aiff.Tests;

namespace Aibell.Audio.Core.Tests;

/// <summary>
/// MACE 3:1 and 6:1 in QuickTime (<see cref="QuickTimeMaceBuilder"/>): sample tables that size each sample and QuickTime's frame-counted ones
/// decode as the packets do on their own and as FFmpeg decodes the movie; edits trim, seeks are exact, reads allocate nothing.
/// </summary>
public class MaceMp4Tests
{
    private static byte[] Payload(int seed, int bytes)
    {
        byte[] data = new byte[bytes];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static float[] DecodeAll(IAudioDecoder decoder, int chunk = 1000)
    {
        List<float> all = [];
        float[] block = new float[decoder.Channels * chunk];
        int got;
        while ((got = decoder.Read(block, chunk)) > 0) all.AddRange(block.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    // The packets decoded on their own, as one stream.
    private static float[] Reference(int channels, bool sixToOne, byte[] data)
    {
        MaceCodec codec = new(channels, sixToOne, -1);
        codec.Seek(0);
        List<float> all = [];
        float[] block = new float[6 * channels];
        for (int at = 0; at + codec.BlockBytes <= data.Length; at += codec.BlockBytes)
        {
            codec.Load(data.AsSpan(at, codec.BlockBytes));
            all.AddRange(block.AsSpan(0, codec.Take(block, 6) * channels).ToArray());
        }
        return [.. all];
    }

    [TestCase("MAC3", 2, false)]
    [TestCase("MAC3", 2, true)]
    [TestCase("MAC6", 1, false)]
    [TestCase("MAC6", 1, true)]
    [TestCase("MAC3", 1, true)]
    [TestCase("MAC6", 2, false)]
    public void Track_DecodesAsItsPackets_AndAsFFmpegDecodesIt(string tag, int channels, bool countFrames)
    {
        int block = (tag == "MAC6" ? 1 : 2) * channels;
        // Chunks of 700 blocks, the last one shorter.
        byte[] data = Payload(channels * 13 + tag[3] + (countFrames ? 1 : 0), 2500 * block);
        byte[] movie = QuickTimeMaceBuilder.Build(tag, channels, 22050, data, countFrames, 700 * block);
        using IAudioDecoder decoder = MaceDecoders.OpenMp4(new MemoryStream(movie));
        Assert.That((decoder.Channels, decoder.SampleRate, decoder.TotalFrames), Is.EqualTo((channels, 22050, 2500L * 6)));
        float[] samples = DecodeAll(decoder, 777);
        Assert.That(samples, Is.EqualTo(Reference(channels, tag == "MAC6", data)));

        short[]? ffmpeg = FFmpegPcm.Decode(movie, ".mov");
        if (ffmpeg is null) Assert.Ignore("ffmpeg is not installed.");
        Assert.That(samples.Select(s => (short)(s * 32768)), Is.EqualTo(ffmpeg));
    }

    [Test]
    public void LowercaseTag_IsRead()
    {
        byte[] data = Payload(2, 600);
        using IAudioDecoder upper = MaceDecoders.OpenMp4(new MemoryStream(QuickTimeMaceBuilder.Build("MAC6", 1, 11025, data, true, 300)));
        using IAudioDecoder lower = MaceDecoders.OpenMp4(new MemoryStream(QuickTimeMaceBuilder.Build("mac6", 1, 11025, data, true, 300)));
        Assert.That(DecodeAll(lower), Is.EqualTo(DecodeAll(upper)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MediaEdit_TrimsThePresentation(bool countFrames)
    {
        byte[] data = Payload(3, 4 * 2000);
        float[] all = Reference(2, false, data);
        byte[] movie = QuickTimeMaceBuilder.Build("MAC3", 2, 22050, data, countFrames, 4 * 512, edit: (600, 6000));
        using IAudioDecoder decoder = MaceDecoders.OpenMp4(new MemoryStream(movie));
        Assert.That(decoder.TotalFrames, Is.EqualTo(6000));
        Assert.That(DecodeAll(decoder), Is.EqualTo(all[(600 * 2)..(6600 * 2)]));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Seek_LandsOnTheSamplesOfAnUninterruptedDecode(bool countFrames)
    {
        // Saved states every 16 chunks of 256 blocks.
        byte[] data = Payload(4, 40000);
        byte[] movie = QuickTimeMaceBuilder.Build("MAC6", 1, 22050, data, countFrames, 256);
        using IAudioDecoder decoder = MaceDecoders.OpenMp4(new MemoryStream(movie));
        float[] all = DecodeAll(decoder);
        Assert.That(all, Has.Length.EqualTo(240000));
        float[] buffer = new float[400];
        foreach (long frame in new long[] { 200000, 5, 24576, 24575, 239999, 100001, 0, 30000 })
        {
            Assert.That(decoder.Seek(frame), Is.True);
            int got = decoder.Read(buffer, 400);
            Assert.That(got, Is.EqualTo((int)Math.Min(400, 240000 - frame)), $"frame {frame}");
            Assert.That(buffer[..got], Is.EqualTo(all[(int)frame..(int)(frame + got)]), $"frame {frame}");
        }
    }

    [Test]
    public void Decoding_AllocatesNothingOnceRunning()
    {
        byte[] movie = QuickTimeMaceBuilder.Build("MAC3", 2, 22050, Payload(5, 40000), true, 4096);
        using IAudioDecoder decoder = MaceDecoders.OpenMp4(new MemoryStream(movie));
        float[] buffer = new float[2 * 1024];
        decoder.Read(buffer, 1024);
        decoder.Seek(50000);
        decoder.Read(buffer, 1024);
        long before = GC.GetAllocatedBytesForCurrentThread();
        decoder.Seek(3);
        while (decoder.Read(buffer, 1024) > 0)
        {
        }
        decoder.Seek(40000);
        decoder.Read(buffer, 1024);
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    [Test]
    public void ClassicMovieWithoutFtyp_IsDetectedAsMp4()
    {
        byte[] movie = QuickTimeMaceBuilder.Build("MAC3", 1, 22050, Payload(6, 120), true, 60, ftyp: false);
        Assert.That(AudioSniffer.Detect(movie), Is.EqualTo(AudioContainer.Mp4));
        Assert.That(AudioSniffer.Detect([0, 0, 0, 9, .. "wide"u8, 0, 0, 0, 0]), Is.EqualTo(AudioContainer.Unknown));
        using IAudioDecoder decoder = MaceDecoders.OpenMp4(new MemoryStream(movie));
        Assert.That(decoder.TotalFrames, Is.EqualTo(360));
    }

    [Test]
    public void OtherTracks_AndMoreThanTwoChannels_AreRefused()
    {
        Assert.Throws<NotSupportedException>(() => MaceDecoders.OpenMp4(new MemoryStream(QuickTimeMaceBuilder.Build("MAC3", 3, 22050, Payload(7, 60), false, 60))));
        Assert.Throws<NotSupportedException>(() => MaceDecoders.OpenMp4(new MemoryStream(QuickTimeMaceBuilder.Build("ima4", 1, 22050, Payload(7, 68), false, 68))));
    }
}
