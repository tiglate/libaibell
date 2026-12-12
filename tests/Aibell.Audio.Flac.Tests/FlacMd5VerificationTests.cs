using Aibell.Audio.Wav.Tests;

namespace Aibell.Audio.Flac.Tests;

public class FlacMd5VerificationTests
{
    private static string Path(string name) => FlacFixtureTests.Path(name);

    [TestCase("s16_stereo_44k_mid_side")]
    [TestCase("s16_mono_8k")]
    [TestCase("s24_stereo_96k")]
    [TestCase("s16_surround_48k")]
    [TestCase("s16_wasted_44k")]
    [TestCase("s32_stereo_48k_mid_side")]
    public void VerifyAudioMd5_IsTrueForAnIntactFile(string name)
    {
        using FlacDecoder decoder = FlacDecoder.Open(File.OpenRead(Path(name + ".flac")));
        Assert.That(decoder.VerifyAudioMd5(), Is.True);
    }

    [Test]
    public void VerifyAudioMd5_ReturnsToTheFrameItWasAt()
    {
        float[] expected;
        using (FlacDecoder reference = FlacDecoder.Open(File.OpenRead(Path("s16_stereo_44k.flac"))))
        {
            expected = FlacFixtureTests.DecodeAll(reference);
        }
        using FlacDecoder decoder = FlacDecoder.Open(File.OpenRead(Path("s16_stereo_44k.flac")));
        float[] first = new float[1234 * 2];
        Assert.That(decoder.Read(first, 1234), Is.EqualTo(1234));
        Assert.That(decoder.VerifyAudioMd5(), Is.True);
        float[] rest = FlacFixtureTests.DecodeAll(decoder);
        Assert.That(first.Concat(rest).ToArray(), Is.EqualTo(expected));
    }

    [Test]
    public void VerifyAudioMd5_IsFalseWhenAFrameIsDamaged()
    {
        byte[] file = File.ReadAllBytes(Path("s16_stereo_44k.flac"));
        file[file.Length / 2] ^= 0x5A;
        using FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.VerifyAudioMd5(), Is.False);
    }

    [Test]
    public void VerifyAudioMd5_IsNullWithoutASignature()
    {
        int[][] signal = [Enumerable.Range(0, 3000).Select(i => (i * 37 % 2000) - 1000).ToArray()];
        byte[] file = FlacTestEncoder.Encode(signal, new FlacEncodeOptions { BitsPerSample = 16, Md5 = false });
        using FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.VerifyAudioMd5(), Is.Null);
    }

    [Test]
    public void VerifyAudioMd5_RefusesAStreamThatCannotSeek()
    {
        using FlacDecoder decoder = FlacDecoder.Open(new ForwardOnlyStream(File.ReadAllBytes(Path("s16_mono_8k.flac"))));
        Assert.Throws<NotSupportedException>(() => decoder.VerifyAudioMd5());
    }

    [Test]
    public void VerifyAudioMd5_ThrowsOnceDisposed()
    {
        FlacDecoder decoder = FlacDecoder.Open(File.OpenRead(Path("s16_mono_8k.flac")));
        decoder.Dispose();
        Assert.Throws<ObjectDisposedException>(() => decoder.VerifyAudioMd5());
    }
}
