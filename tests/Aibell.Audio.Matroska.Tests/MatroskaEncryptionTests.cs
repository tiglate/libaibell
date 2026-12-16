using Aibell.Audio.Tests;

namespace Aibell.Audio.Matroska.Tests;

/// <summary>
/// WebM encryption (tests/fixtures/generate-matroska-encrypted.sh): every encrypted file decrypts to the frames of a clear file of the
/// matroska-codecs or xiph-containers set, so its decode must equal the clear file's sample for sample, through every codec path.
/// </summary>
public class MatroskaEncryptionTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    private static MemoryStream Encrypted(string name) => new(File.ReadAllBytes(Fixture("matroska-encrypted/" + name)));

    private static readonly object[] Pairs =
    [
        new object[] { "webm-opus.webm", "xiph-containers/opus_stereo.webm" },
        new object[] { "webm-vorbis.webm", "xiph-containers/vorbis_stereo.webm" },
        new object[] { "mka-aac.mka", "matroska-codecs/aac_stereo.mka" },
        new object[] { "mka-flac.mka", "matroska-codecs/flac_stereo.mka" },
        new object[] { "mka-mp3.mka", "matroska-codecs/mp3_stereo.mka" },
        new object[] { "mka-alac.mka", "matroska-codecs/alac_stereo.mka" },
        new object[] { "mka-pcm.mka", "matroska-codecs/pcm_u8_mono.mka" },
        new object[] { "mka-gsm.mka", "matroska-codecs/gsm_mono.mka" },
    ];

    [TestCaseSource(nameof(Pairs))]
    public void DecryptedTrack_DecodesAsTheClearOne(string encrypted, string clear)
    {
        using IAudioDecoder expected = MatroskaDecoder.Open(File.OpenRead(Fixture(clear)));
        using IAudioDecoder decoder = MatroskaDecoder.Open(Encrypted(encrypted), EncryptedMp4Fixtures.Keys());
        Assert.That((decoder.SampleRate, decoder.Channels, decoder.ChannelMask, decoder.TotalFrames),
            Is.EqualTo((expected.SampleRate, expected.Channels, expected.ChannelMask, expected.TotalFrames)));
        float[] all = EncryptedMp4Fixtures.ReadAll(decoder);
        Assert.That(all, Has.Length.GreaterThan(0));
        Assert.That(all, Is.EqualTo(EncryptedMp4Fixtures.ReadAll(expected)));
    }

    [TestCaseSource(nameof(Pairs))]
    public void DecryptedTrack_SeeksAsTheClearOne(string encrypted, string clear)
    {
        using IAudioDecoder expected = MatroskaDecoder.Open(File.OpenRead(Fixture(clear)));
        using IAudioDecoder decoder = MatroskaDecoder.Open(Encrypted(encrypted), EncryptedMp4Fixtures.Keys());
        long total = expected.TotalFrames > 0 ? expected.TotalFrames : EncryptedMp4Fixtures.ReadAll(expected).Length / expected.Channels;
        foreach (long at in new[] { total / 2, total / 7, 0 })
        {
            Assert.That(EncryptedMp4Fixtures.ReadAfterSeek(decoder, at, 3000), Is.EqualTo(EncryptedMp4Fixtures.ReadAfterSeek(expected, at, 3000)), $"at {at}");
        }
    }

    [Test]
    public void WithoutTheKey_OpeningFailsAndNamesTheKeyId()
    {
        AudioKeyException? none = Assert.Throws<AudioKeyException>(() => MatroskaDecoder.Open(Encrypted("webm-opus.webm")));
        Assert.That(none!.KeyId, Is.EqualTo(EncryptedMp4Fixtures.KeyId));
        AudioDecryptionKeys other = new AudioDecryptionKeys().Add("ffffffffffffffffffffffffffffffff", EncryptedMp4Fixtures.Key);
        Assert.Throws<AudioKeyException>(() => MatroskaDecoder.Open(Encrypted("mka-flac.mka"), other));
        Assert.Throws<AudioKeyException>(() => MatroskaDecoder.Open(Encrypted("mka-flac.mka"), 1, null));
    }

    [Test]
    public void AShortKeyId_IsFoundByItsOwnKeyOrTheDefault()
    {
        using IAudioDecoder expected = MatroskaDecoder.Open(File.OpenRead(Fixture("xiph-containers/opus_stereo.webm")));
        float[] clear = EncryptedMp4Fixtures.ReadAll(expected);
        AudioKeyException? none = Assert.Throws<AudioKeyException>(() => MatroskaDecoder.Open(Encrypted("webm-opus-kid8.webm"), EncryptedMp4Fixtures.Keys()));
        Assert.That(none!.KeyId, Is.EqualTo("0011223344556677"));
        using (IAudioDecoder own = MatroskaDecoder.Open(Encrypted("webm-opus-kid8.webm"), new AudioDecryptionKeys().Add("0011223344556677", EncryptedMp4Fixtures.Key)))
            Assert.That(EncryptedMp4Fixtures.ReadAll(own), Is.EqualTo(clear));
        using IAudioDecoder fallback = MatroskaDecoder.Open(Encrypted("webm-opus-kid8.webm"), new AudioDecryptionKeys().SetDefault(EncryptedMp4Fixtures.Key));
        Assert.That(EncryptedMp4Fixtures.ReadAll(fallback), Is.EqualTo(clear));
    }

    [TestCase("mka-pcm.mka", "matroska-codecs/pcm_u8_mono.mka")]
    [TestCase("webm-opus.webm", "xiph-containers/opus_stereo.webm")]
    [TestCase("mka-flac.mka", "matroska-codecs/flac_stereo.mka")]
    public void AWrongKey_GivesOtherAudioWithoutThrowing(string encrypted, string clear)
    {
        using IAudioDecoder expected = MatroskaDecoder.Open(File.OpenRead(Fixture(clear)));
        float[] wrong = [];
        Assert.DoesNotThrow(() =>
        {
            using IAudioDecoder decoder = MatroskaDecoder.Open(Encrypted(encrypted), new AudioDecryptionKeys().SetDefault("ffeeddccbbaa99887766554433221100"));
            wrong = EncryptedMp4Fixtures.ReadAll(decoder);
        });
        Assert.That(wrong, Is.Not.EqualTo(EncryptedMp4Fixtures.ReadAll(expected)));
    }

    [Test]
    public void AClearFile_IgnoresTheKeys()
    {
        using IAudioDecoder expected = MatroskaDecoder.Open(File.OpenRead(Fixture("matroska-codecs/flac_stereo.mka")));
        using IAudioDecoder decoder = MatroskaDecoder.Open(File.OpenRead(Fixture("matroska-codecs/flac_stereo.mka")), EncryptedMp4Fixtures.Keys());
        Assert.That(EncryptedMp4Fixtures.ReadAll(decoder), Is.EqualTo(EncryptedMp4Fixtures.ReadAll(expected)));
    }

    [Test]
    public void TheTrackList_SaysTheTrackIsEncrypted()
    {
        MatroskaAudioTrack track = MatroskaDecoder.GetAudioTracks(Encrypted("webm-opus.webm")).Single();
        Assert.That((track.IsSupported, track.IsEncrypted, track.KeyId), Is.EqualTo((true, true, EncryptedMp4Fixtures.KeyId)));
        MatroskaAudioTrack clear = MatroskaDecoder.GetAudioTracks(File.OpenRead(Fixture("xiph-containers/opus_stereo.webm"))).Single();
        Assert.That((clear.IsEncrypted, clear.KeyId), Is.EqualTo((false, "")));
    }

    [Test]
    public void OtherCiphers_AreRefused()
    {
        // AESSettingsCipherMode 2 (CBC) in place of 1 (CTR).
        byte[] file = Encrypted("webm-opus.webm").ToArray();
        int at = file.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x47, 0xE8, 0x81, 0x01]);
        Assert.That(at, Is.GreaterThan(0));
        file[at + 3] = 2;
        Assert.Throws<NotSupportedException>(() => MatroskaDecoder.Open(new MemoryStream(file), EncryptedMp4Fixtures.Keys()));
        Assert.That(MatroskaDecoder.GetAudioTracks(new MemoryStream(file)).Single().IsSupported, Is.False);
    }

    [Test]
    public void DamagedFrameHeaders_GiveEmptyFrames()
    {
        byte[][] frames =
        [
            [0x00, 0xAA, 0xBB],                                              // clear: the two bytes
            [0x04, 0xAA, 0xBB],                                              // a reserved bit
            [0x02, 0xAA, 0xBB],                                              // partitioned but not encrypted
            [0x01, 1, 2, 3],                                                 // shorter than its IV
            [0x03, 1, 2, 3, 4, 5, 6, 7, 8, 2, 0, 0, 0, 2, 0, 0, 0, 1, 9, 9], // decreasing partition offsets
            [0x03, 1, 2, 3, 4, 5, 6, 7, 8, 1, 0, 0, 0, 3, 9, 9],             // an offset past the frame
            [0x03, 1, 2, 3, 4, 5, 6, 7, 8, 1, 0, 0, 0, 1, 9, 9],             // valid: one clear byte, one encrypted
            [],
            [0x03, 1, 2, 3, 4, 5, 6, 7, 8, 0, 0x55, 0x66],                   // partitioned without offsets: clear
            [0x03, 1, 2, 3, 4, 5, 6, 7, 8, 2, 0, 0, 0, 1, 0, 0, 0, 2, 9, 9, 9, 9], // clear, encrypted, clear (two bytes)
        ];
        byte[] file = [.. frames.SelectMany(f => f)];
        long[] offsets = new long[frames.Length];
        for (int i = 1; i < frames.Length; i++) offsets[i] = offsets[i - 1] + frames[i - 1].Length;
        using MatroskaEncryptedStream view = MatroskaEncryptedStream.Create(new MemoryStream(file), new byte[16], offsets, [.. frames.Select(f => f.Length)]);
        Assert.That(view.Frames.Sizes, Is.EqualTo(new[] { 2, 0, 0, 0, 0, 0, 2, 0, 2, 4 }));
        byte[] all = new byte[view.Length];
        view.ReadExactly(all);
        Assert.That(all[..3], Is.EqualTo(new byte[] { 0xAA, 0xBB, 9 }));
        Assert.That(all[3], Is.Not.EqualTo(9), "the second byte is decrypted");
        Assert.That(all[4..6], Is.EqualTo(new byte[] { 0x55, 0x66 }));
        Assert.That((all[6], all[8], all[9]), Is.EqualTo(((byte)9, (byte)9, (byte)9)));
        Assert.That(all[7], Is.EqualTo(all[3]), "the same IV gives the same first keystream byte");
        // Peeking decrypts as reading does, and leaves reads intact.
        for (int i = 0; i < frames.Length; i++)
        {
            byte[] head = new byte[3];
            int n = view.Peek(i, head);
            Assert.That(head[..n], Is.EqualTo(all[(int)view.Frames.Offsets[i]..][..n]), $"frame {i}");
        }
        view.Position = 0;
        byte[] again = new byte[view.Length];
        view.ReadExactly(again);
        Assert.That(again, Is.EqualTo(all));
    }

    // Not the Opus fixture: its source (hybrid SWB Opus) allocates while decoding even in Ogg (TODO.md).
    [TestCase("webm-vorbis.webm")]
    [TestCase("mka-flac.mka")]
    [TestCase("mka-aac.mka")]
    [TestCase("mka-pcm.mka")]
    public void Decrypting_AllocatesNothing(string name)
    {
        using IAudioDecoder decoder = MatroskaDecoder.Open(Encrypted(name), EncryptedMp4Fixtures.Keys());
        Assert.That(EncryptedMp4Fixtures.ReadAllocations(decoder), Is.Zero);
    }
}
