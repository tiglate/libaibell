using Aibell.Audio.Tests;

namespace Aibell.Audio.Opus.Tests;

/// <summary>
/// Opus in MP4 encrypted with ISO/IEC 23001-7 Common Encryption (tests/fixtures/generate-mp4-encrypted.sh): with the key, each file plays
/// exactly like the clear file whose packets it holds; without it, opening fails with <see cref="AudioKeyException"/>.
/// </summary>
public class Mp4EncryptedOpusTests
{
    [TestCase("opus-cenc-ffmpeg.mp4", "opus.mp4")]
    [TestCase("opus-frag-cbcs.mp4", "opus-frag.mp4")]
    public void DecryptsToTheClearAudio(string encryptedName, string clearName)
    {
        using IAudioDecoder clear = Mp4OpusDecoder.Open(EncryptedMp4Fixtures.Open(clearName));
        using IAudioDecoder encrypted = Mp4OpusDecoder.Open(EncryptedMp4Fixtures.Open(encryptedName), EncryptedMp4Fixtures.Keys());
        Assert.That((encrypted.Channels, encrypted.TotalFrames), Is.EqualTo((clear.Channels, clear.TotalFrames)));
        float[] expected = EncryptedMp4Fixtures.ReadAll(clear);
        Assert.That(expected.Any(s => Math.Abs(s) > 0.1f), Is.True);
        Assert.That(EncryptedMp4Fixtures.ReadAll(encrypted), Is.EqualTo(expected));
        Assert.That(EncryptedMp4Fixtures.ReadAfterSeek(encrypted, 7000, 2000), Is.EqualTo(EncryptedMp4Fixtures.ReadAfterSeek(clear, 7000, 2000)));
        Assert.That(EncryptedMp4Fixtures.ReadAllocations(encrypted), Is.Zero);
    }

    [Test]
    public void WithoutTheKeyOpeningFails() =>
        Assert.Throws<AudioKeyException>(() => Mp4OpusDecoder.Open(EncryptedMp4Fixtures.Open("opus-cenc-ffmpeg.mp4")));
}
