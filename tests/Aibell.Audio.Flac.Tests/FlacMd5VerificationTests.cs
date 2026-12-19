using Aibell.Audio.Ogg.Tests;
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

    // ---- Ogg FLAC ------------------------------------------------------------------------------------------------------------------------

    private static byte[] OggFile(int frames = 30_000, bool md5 = true, Func<int, byte[], byte[]>? alterFrame = null) =>
        OggFlacTests.Wrap(FlacTestEncoder.Encode(OggFlacTests.Signal(frames), new FlacEncodeOptions { BlockSizes = [1152], Md5 = md5 }), alterFrame: alterFrame);

    // FFmpeg writes the signature into the Ogg FLAC opening packet, so these check the hash against an independent encoder.
    [TestCase("s16_stereo_44k_mid_side")]
    [TestCase("s16_stereo_44k_block1000")]
    [TestCase("s16_mono_8k")]
    [TestCase("s24_stereo_96k")]
    [TestCase("s16_surround_48k")]
    [TestCase("s32_stereo_48k_mid_side")]
    public void OggFlac_VerifyAudioMd5_IsTrueForTheFFmpegFixtures(string name)
    {
        using OggFlacDecoder decoder = OggFlacDecoder.Open(File.OpenRead(Path(name + ".oga")));
        Assert.That(decoder.VerifyAudioMd5(), Is.True);
    }

    [Test]
    public void OggFlac_VerifyAudioMd5_IsTrueForAnIntactStream()
    {
        using OggFlacDecoder decoder = OggFlacDecoder.Open(new MemoryStream(OggFile()));
        Assert.That(decoder.AudioMd5.ToArray(), Has.Some.Not.Zero);
        Assert.That(decoder.VerifyAudioMd5(), Is.True);
    }

    [Test]
    public void OggFlac_VerifyAudioMd5_IsTrueWithAnUnknownLength()
    {
        byte[] ogg = OggFlacTests.Wrap(FlacTestEncoder.Encode(OggFlacTests.Signal(10_000), new FlacEncodeOptions { KnownLength = false }));
        using OggFlacDecoder decoder = OggFlacDecoder.Open(new MemoryStream(ogg));
        Assert.That(decoder.VerifyAudioMd5(), Is.True);
    }

    [Test]
    public void OggFlac_VerifyAudioMd5_ReturnsToTheFrameItWasAt()
    {
        byte[] ogg = OggFile();
        float[] expected;
        using (OggFlacDecoder reference = OggFlacDecoder.Open(new MemoryStream(ogg)))
        {
            expected = OggFlacTests.DecodeAll(reference);
        }
        using OggFlacDecoder decoder = OggFlacDecoder.Open(new MemoryStream(ogg));
        float[] first = new float[4321 * 2];
        Assert.That(decoder.Read(first, 4321), Is.EqualTo(4321));
        Assert.That(decoder.VerifyAudioMd5(), Is.True);
        float[] rest = OggFlacTests.DecodeAll(decoder);
        Assert.That(first.Concat(rest).ToArray(), Is.EqualTo(expected));
        // At the end it stays at the end.
        Assert.That(decoder.VerifyAudioMd5(), Is.True);
        Assert.That(decoder.Read(first, 4321), Is.Zero);
    }

    [Test]
    public void OggFlac_VerifyAudioMd5_IsFalseWhenAFrameIsDamaged()
    {
        byte[] ogg = OggFile(alterFrame: (index, frame) =>
        {
            if (index != 5) return frame;
            byte[] copy = [.. frame];
            copy[copy.Length / 2] ^= 0x5A;
            return copy;
        });
        using OggFlacDecoder decoder = OggFlacDecoder.Open(new MemoryStream(ogg));
        Assert.That(decoder.VerifyAudioMd5(), Is.False);
    }

    [Test]
    public void OggFlac_VerifyAudioMd5_IsNullWithoutASignature()
    {
        using OggFlacDecoder decoder = OggFlacDecoder.Open(new MemoryStream(OggFile(md5: false)));
        Assert.That(decoder.VerifyAudioMd5(), Is.Null);
    }

    [Test]
    public void OggFlac_VerifyAudioMd5_ChecksOnlyTheFirstLinkOfAChain()
    {
        OggTestWriter writer = new(1);
        OggFlacTests.Wrap(FlacTestEncoder.Encode(OggFlacTests.Signal(6000, 2, 1), new FlacEncodeOptions()), writer: writer);
        OggTestWriter link = new(2);
        // The second link's signature is wrong for its audio, which must not matter.
        OggFlacTests.Wrap(FlacTestEncoder.Encode(OggFlacTests.Signal(5000, 2, 2), new FlacEncodeOptions()), writer: link, alterFrame: (index, frame) =>
        {
            if (index != 1) return frame;
            byte[] copy = [.. frame];
            copy[copy.Length / 2] ^= 0x5A;
            return copy;
        });
        byte[] chained = [.. writer.ToArray(), .. link.ToArray()];
        using OggFlacDecoder decoder = OggFlacDecoder.Open(new MemoryStream(chained));
        Assert.That(decoder.VerifyAudioMd5(), Is.True);
        // Playback still crosses into the second link afterwards.
        Assert.That(OggFlacTests.DecodeAll(decoder), Has.Length.EqualTo((6000 + 5000) * 2));
        // A check made while the second link plays comes back to where it was.
        Assert.That(decoder.Seek(9000), Is.True);
        Assert.That(decoder.VerifyAudioMd5(), Is.True);
        Assert.That(OggFlacTests.DecodeAll(decoder), Has.Length.EqualTo(2000 * 2));
    }

    [Test]
    public void OggFlac_VerifyAudioMd5_RefusesAStreamThatCannotSeek()
    {
        using OggFlacDecoder decoder = OggFlacDecoder.Open(new ForwardOnlyStream(OggFile()));
        Assert.Throws<NotSupportedException>(() => decoder.VerifyAudioMd5());
    }

    [Test]
    public void OggFlac_VerifyAudioMd5_ThrowsOnceDisposed()
    {
        OggFlacDecoder decoder = OggFlacDecoder.Open(new MemoryStream(OggFile()));
        decoder.Dispose();
        Assert.Throws<ObjectDisposedException>(() => decoder.VerifyAudioMd5());
    }
}
