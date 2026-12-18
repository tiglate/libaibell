using Aibell.Audio.Aiff;
using Aibell.Audio.Aiff.Tests;

namespace Aibell.Audio.Caf.Tests;

/// <summary>MACE 3:1 and 6:1 in CAF: the same packets as in AIFF-C decode to the same samples, FFmpeg agrees, and seeks are exact.</summary>
public class CafMaceTests
{
    private static float[] DecodeAll(CafTrack decoder, int chunk = 1000)
    {
        List<float> all = [];
        float[] block = new float[decoder.Channels * chunk];
        int got;
        while ((got = decoder.Read(block, chunk)) > 0) all.AddRange(block.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    private static byte[] Payload(int seed, int bytes)
    {
        byte[] data = new byte[bytes];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static byte[] Caf(string tag, int channels, byte[] data, int? bytesPerPacket = null) => new CafBuilder()
        .Desc(tag, 22050, 0, bytesPerPacket ?? (tag == "MAC6" ? 1 : 2) * channels, 6, channels, 0)
        .Data(data)
        .ToArray();

    [TestCase("MAC3", 1)]
    [TestCase("MAC3", 2)]
    [TestCase("MAC6", 1)]
    [TestCase("MAC6", 2)]
    public void Packets_DecodeAsInAiffC_AndAsFFmpegDecodesThem(string tag, int channels)
    {
        int blockBytes = (tag == "MAC6" ? 1 : 2) * channels;
        byte[] data = Payload(channels * 7 + tag[3], 3001 * blockBytes + blockBytes - 1);
        // A cut-off packet at the end (when a packet is more than a byte) is left out.
        byte[] file = Caf(tag, channels, data);
        using CafTrack decoder = CafDecoder.Open(new MemoryStream(file));
        Assert.That((decoder.Channels, decoder.SampleRate, decoder.TotalFrames), Is.EqualTo((channels, 22050, 3001L * 6)));
        float[] samples = DecodeAll(decoder, 777);
        byte[] aifc = AiffBuilder.Build(channels, 22050, 8, data[..(3001 * blockBytes)], tag, numSampleFrames: 3001);
        using AiffDecoder aiff = AiffDecoder.Open(new MemoryStream(aifc));
        float[] expected = new float[samples.Length + channels];
        Assert.That(aiff.Read(expected, 3001 * 6 + 1), Is.EqualTo(3001 * 6));
        Assert.That(samples, Is.EqualTo(expected[..samples.Length]));

        short[]? reference = FFmpegPcm.Decode(file, ".caf");
        if (reference is null) Assert.Ignore("ffmpeg is not installed.");
        Assert.That(samples.Select(s => (short)(s * 32768)), Is.EqualTo(reference));
    }

    [Test]
    public void Seek_LandsOnTheSamplesOfAnUninterruptedDecode()
    {
        // 3:1 stereo, long enough for saved states every 16 runs of 682 blocks.
        byte[] file = Caf("MAC3", 2, Payload(9, 4 * 40000));
        using CafTrack decoder = CafDecoder.Open(new MemoryStream(file));
        float[] all = DecodeAll(decoder);
        Assert.That(all, Has.Length.EqualTo(240000 * 2));
        float[] buffer = new float[2 * 500];
        foreach (long frame in new long[] { 200000, 5, 65472, 65471, 239999, 120001, 0, 70000 })
        {
            Assert.That(decoder.Seek(frame), Is.True);
            int got = decoder.Read(buffer, 500);
            Assert.That(got, Is.EqualTo((int)Math.Min(500, 240000 - frame)), $"frame {frame}");
            Assert.That(buffer[..(got * 2)], Is.EqualTo(all[(int)(frame * 2)..(int)((frame + got) * 2)]), $"frame {frame}");
        }
    }

    [Test]
    public void WrongPacketSize_IsInvalid() =>
        Assert.Throws<InvalidDataException>(() => CafDecoder.Open(new MemoryStream(Caf("MAC6", 2, Payload(1, 40), bytesPerPacket: 4))));

    [Test]
    public void MoreThanTwoChannels_IsNotSupported() =>
        Assert.Throws<NotSupportedException>(() => CafDecoder.Open(new MemoryStream(Caf("MAC3", 3, Payload(1, 60)))));
}
