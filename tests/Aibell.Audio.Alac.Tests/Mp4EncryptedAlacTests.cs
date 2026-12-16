using Aibell.Audio.Tests;

namespace Aibell.Audio.Alac.Tests;

/// <summary>
/// ALAC in MP4 encrypted with ISO/IEC 23001-7 Common Encryption (tests/fixtures/generate-mp4-encrypted.sh): with the key, each file plays
/// exactly like the clear file whose packets it holds; without it, opening fails with <see cref="AudioKeyException"/>.
/// </summary>
public class Mp4EncryptedAlacTests
{
    [TestCase("alac-cenc-ffmpeg.m4a")]
    [TestCase("alac-cbcs.m4a")]
    public void DecryptsToTheClearAudio(string name)
    {
        using AlacDecoder clear = AlacDecoder.Open(EncryptedMp4Fixtures.Open("alac.m4a"));
        using AlacDecoder encrypted = AlacDecoder.Open(EncryptedMp4Fixtures.Open(name), EncryptedMp4Fixtures.Keys());
        Assert.That((encrypted.SampleRate, encrypted.Channels, encrypted.TotalFrames), Is.EqualTo((clear.SampleRate, clear.Channels, clear.TotalFrames)));
        float[] expected = EncryptedMp4Fixtures.ReadAll(clear);
        Assert.That(expected.Any(s => Math.Abs(s) > 0.1f), Is.True);
        Assert.That(EncryptedMp4Fixtures.ReadAll(encrypted), Is.EqualTo(expected));
        Assert.That(EncryptedMp4Fixtures.ReadAfterSeek(encrypted, 3000, 1500), Is.EqualTo(EncryptedMp4Fixtures.ReadAfterSeek(clear, 3000, 1500)));
        Assert.That(EncryptedMp4Fixtures.ReadAllocations(encrypted), Is.Zero);
    }

    [Test]
    public void WithoutTheKeyOpeningFails()
    {
        AudioKeyException? error = Assert.Throws<AudioKeyException>(() => AlacDecoder.Open(EncryptedMp4Fixtures.Open("alac-cbcs.m4a")));
        Assert.That(error!.KeyId, Is.EqualTo(EncryptedMp4Fixtures.KeyId));
    }
}
