using Aibell.Audio.Tests;

namespace Aibell.Audio.Aac.Tests;

/// <summary>
/// AAC in MP4 encrypted with ISO/IEC 23001-7 Common Encryption (tests/fixtures/generate-mp4-encrypted.sh): with the key, each file plays exactly
/// like the clear file whose packets it holds; without it, opening fails with <see cref="AudioKeyException"/>.
/// </summary>
public class Mp4EncryptedAacTests
{
    [TestCase("aac-cenc-ffmpeg.m4a", "aac.m4a")]
    [TestCase("aac-cenc16-sub.m4a", "aac.m4a")]
    [TestCase("aac-cenc-saio.m4a", "aac.m4a")]
    [TestCase("aac-cbcs.m4a", "aac.m4a")]
    [TestCase("aac-cbcs-pattern.m4a", "aac.m4a")]
    [TestCase("aac-frag-cenc.m4a", "aac-frag.m4a")]
    [TestCase("aac-frag-cbcs.m4a", "aac-frag.m4a")]
    [TestCase("aac-cens-pattern.m4a", "aac.m4a")]
    [TestCase("aac-cbc1.m4a", "aac.m4a")]
    [TestCase("aac-cbc1-sub.m4a", "aac.m4a")]
    [TestCase("aac-cenc-split.m4a", "aac.m4a")]
    [TestCase("aac-frag-cenc-split.m4a", "aac-frag.m4a")]
    [TestCase("aac-cenc-piff.m4a", "aac.m4a")]
    [TestCase("aac-frag-cenc-piff.m4a", "aac-frag.m4a")]
    [TestCase("aac-cenc-rotate.m4a", "aac.m4a")]
    [TestCase("aac-frag-cbcs-rotate.m4a", "aac-frag.m4a")]
    public void DecryptsToTheClearAudio(string encryptedName, string clearName)
    {
        using Mp4AacDecoder clear = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open(clearName));
        using Mp4AacDecoder encrypted = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open(encryptedName), EncryptedMp4Fixtures.RotationKeys());
        Assert.That((encrypted.SampleRate, encrypted.Channels, encrypted.TotalFrames), Is.EqualTo((clear.SampleRate, clear.Channels, clear.TotalFrames)));
        float[] expected = EncryptedMp4Fixtures.ReadAll(clear);
        Assert.That(expected.Any(s => Math.Abs(s) > 0.1f), Is.True);
        Assert.That(EncryptedMp4Fixtures.ReadAll(encrypted), Is.EqualTo(expected));
        Assert.That(EncryptedMp4Fixtures.ReadAfterSeek(encrypted, 9000, 2000), Is.EqualTo(EncryptedMp4Fixtures.ReadAfterSeek(clear, 9000, 2000)));
    }

    [Test]
    public void ImplicitSbrIsFoundThroughTheEncryption()
    {
        // The SBR payloads are inside the encrypted packets: the open-time probe must decrypt them to see HE-AAC (48 kHz stereo from a 24 kHz
        // mono core); reading ciphertext would leave the core rate.
        using Mp4AacDecoder clear = Mp4AacDecoder.Open(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "aac-he-synthetic", "implicit_24k_mono.m4a")));
        using Mp4AacDecoder encrypted = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open("aac-implicit-sbr-cenc.m4a"), EncryptedMp4Fixtures.Keys());
        Assert.That((encrypted.SampleRate, encrypted.Channels), Is.EqualTo((48000, 2)));
        Assert.That(EncryptedMp4Fixtures.ReadAll(encrypted), Is.EqualTo(EncryptedMp4Fixtures.ReadAll(clear)));
    }

    [Test]
    public void KeyRotationNeedsEveryKey()
    {
        // Only the first key: the samples of the rotation group need the second, named in the error.
        AudioKeyException? error = Assert.Throws<AudioKeyException>(() => Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open("aac-cenc-rotate.m4a"), EncryptedMp4Fixtures.Keys()));
        Assert.That(error!.KeyId, Is.EqualTo(EncryptedMp4Fixtures.RotatedKeyId));
    }

    [TestCase("aac-cenc-ffmpeg.m4a")]
    [TestCase("aac-frag-cbcs.m4a")]
    public void WithoutTheKeyOpeningFails(string name)
    {
        AudioKeyException? error = Assert.Throws<AudioKeyException>(() => Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open(name)));
        Assert.That(error!.KeyId, Is.EqualTo(EncryptedMp4Fixtures.KeyId));
        Assert.Throws<AudioKeyException>(() => Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open(name), new AudioDecryptionKeys().Add(new byte[16], new byte[16])));
    }

    [Test]
    public void AWrongKeyDoesNotGiveTheClearAudio()
    {
        // Common Encryption has no key check: a wrong key gives damaged packets (concealed, then refused after sixteen in a row).
        using Mp4AacDecoder clear = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open("aac.m4a"));
        float[] expected = EncryptedMp4Fixtures.ReadAll(clear);
        AudioDecryptionKeys wrong = new AudioDecryptionKeys().Add(EncryptedMp4Fixtures.KeyId, "ffeeddccbbaa99887766554433221100");
        try
        {
            using Mp4AacDecoder decoder = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open("aac-cenc16-sub.m4a"), wrong);
            Assert.That(EncryptedMp4Fixtures.ReadAll(decoder), Is.Not.EqualTo(expected));
        }
        catch (InvalidDataException)
        {
        }
    }

    [Test]
    public void ADefaultKeyServesAnyKeyId()
    {
        using Mp4AacDecoder decoder = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open("aac-cbcs.m4a"), new AudioDecryptionKeys().SetDefault(EncryptedMp4Fixtures.Key));
        using Mp4AacDecoder clear = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open("aac.m4a"));
        Assert.That(EncryptedMp4Fixtures.ReadAll(decoder), Is.EqualTo(EncryptedMp4Fixtures.ReadAll(clear)));
    }

    [Test]
    public void ClearFilesIgnoreKeys()
    {
        using Mp4AacDecoder withKeys = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open("aac.m4a"), EncryptedMp4Fixtures.Keys());
        using Mp4AacDecoder without = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open("aac.m4a"));
        Assert.That(EncryptedMp4Fixtures.ReadAll(withKeys), Is.EqualTo(EncryptedMp4Fixtures.ReadAll(without)));
    }

    [TestCase("aac-cenc16-sub.m4a")]
    [TestCase("aac-frag-cbcs.m4a")]
    public void DecodingAllocatesNothing(string name)
    {
        using Mp4AacDecoder decoder = Mp4AacDecoder.Open(EncryptedMp4Fixtures.Open(name), EncryptedMp4Fixtures.Keys());
        EncryptedMp4Fixtures.ReadAll(decoder);
        Assert.That(EncryptedMp4Fixtures.ReadAllocations(decoder), Is.Zero);
    }
}
