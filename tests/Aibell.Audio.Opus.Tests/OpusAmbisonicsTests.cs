using System.IO.Compression;

namespace Aibell.Audio.Opus.Tests;

/// <summary>Ambisonic Ogg Opus (RFC 8486 mapping families 2 and 3) against libopus's own multistream and projection decoders.</summary>
public class OpusAmbisonicsTests
{
    private static string Path(string name) => System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "opus-ambisonics", name);

    private static float[] Reference(string name)
    {
        using GZipStream gzip = new(File.OpenRead(Path(name + ".f32.gz")), CompressionMode.Decompress);
        using MemoryStream bytes = new();
        gzip.CopyTo(bytes);
        float[] samples = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes.ToArray(), 0, samples, 0, samples.Length * 4);
        return samples;
    }

    [TestCase("family2_foa", 4, 1, false)]
    [TestCase("family2_foa_stereo", 6, 1, true)]
    [TestCase("family3_foa", 4, 1, false)]
    [TestCase("family3_soa", 9, 2, false)]
    public void Decoding_AgreesWithLibopus(string name, int channels, int order, bool nonDiegetic)
    {
        using OggOpusDecoder decoder = OggOpusDecoder.Open(File.OpenRead(Path(name + ".opus")));
        float[] pcm = OpusFixtureTests.DecodeAll(decoder);
        float[] reference = Reference(name);
        TestContext.Out.WriteLine($"{name}: frames {pcm.Length / channels} vs {reference.Length / channels}, SNR {OpusFixtureTests.SnrDb(pcm, reference):F1} dB");
        Assert.Multiple(() =>
        {
            Assert.That(decoder.Channels, Is.EqualTo(channels));
            Assert.That(decoder.Ambisonics, Is.EqualTo(new OpusAmbisonics(order, nonDiegetic)));
            Assert.That(((IAudioDecoder)decoder).ChannelMask, Is.Zero);
            Assert.That(pcm.Length / channels, Is.EqualTo(decoder.TotalFrames));
            Assert.That(pcm, Has.Length.EqualTo(reference.Length));
            Assert.That(OpusFixtureTests.SnrDb(pcm, reference), Is.GreaterThan(80));
        });
    }

    [Test]
    public void OtherStreams_AreNotAmbisonic()
    {
        using OggOpusDecoder decoder = OggOpusDecoder.Open(File.OpenRead(OpusFixtureTests.Path("celt_stereo_20ms.opus")));
        Assert.That(decoder.Ambisonics, Is.Null);
    }

    [TestCase("opus-ambisonics/family2_foa.opus")]
    [TestCase("opus-ambisonics/family3_foa.opus")]
    [TestCase("opus-ambisonics/family3_soa.opus")]
    [TestCase("opus-surround/surround_6ch.opus")]
    public void Seeking_LandsCloseToPlayingThrough(string file)
    {
        using OggOpusDecoder decoder = OggOpusDecoder.Open(File.OpenRead(System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", file)));
        float[] all = OpusFixtureTests.DecodeAll(decoder);
        int channels = decoder.Channels;
        float[] block = new float[channels * 1000];
        foreach (int target in new[] { 5000, 9000, 15000 })
        {
            Assert.That(decoder.Seek(target), Is.True);
            Assert.That(decoder.Read(block, 1000), Is.EqualTo(1000));
            // The decoder restarts 80 ms before the target, so its state only has to be close, not identical; with several coded streams
            // to converge it lands near 30 dB.
            double snr = OpusFixtureTests.SnrDb(block, all.AsSpan(channels * target, channels * 1000).ToArray());
            TestContext.Out.WriteLine($"{file} at {target}: {snr:F1} dB");
            Assert.That(snr, Is.GreaterThan(25), $"at {target}");
        }
    }
}
