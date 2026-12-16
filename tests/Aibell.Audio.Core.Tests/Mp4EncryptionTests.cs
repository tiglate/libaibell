using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Aibell.Audio.Tests;

namespace Aibell.Audio.Core.Tests;

/// <summary>
/// ISO/IEC 23001-7 Common Encryption of MP4 audio: the protection boxes, the sample auxiliary information, and the cenc and cbcs decryption
/// (checked against encryption done here with .NET's AES), plus the caller's keys.
/// </summary>
public class Mp4EncryptionTests
{
    private static readonly byte[] Key = Convert.FromHexString(EncryptedMp4Fixtures.Key);
    private static readonly byte[] Kid = Convert.FromHexString(EncryptedMp4Fixtures.KeyId);
    private static readonly byte[] ConstantIv = Convert.FromHexString("0f0e0d0c0b0a09080706050403020100");

    [Test]
    public void Keys_AreFoundByKeyIdOrTheDefault()
    {
        AudioDecryptionKeys keys = new AudioDecryptionKeys().Add("01234567-89ab-cdef-0123-456789abcdef", EncryptedMp4Fixtures.Key);
        Assert.That(keys.Count, Is.EqualTo(1));
        Assert.That(keys.TryGetKey(Kid, out byte[]? found), Is.True);
        Assert.That(found, Is.EqualTo(Key));
        found![0] ^= 0xFF;
        Assert.That(keys.TryGetKey(Kid, out byte[]? again) && again[0] == Key[0], Is.True, "TryGetKey hands out a copy");
        Assert.That(keys.TryGetKey(new byte[16], out _), Is.False);
        keys.SetDefault("ffeeddccbbaa99887766554433221100");
        Assert.That(keys.TryGetKey(new byte[16], out byte[]? fallback) && fallback[0] == 0xFF, Is.True);
        Assert.That(keys.TryGetKey(Kid, out byte[]? own) && own[0] == Key[0], Is.True, "a key ID's own key wins over the default");
    }

    [Test]
    public void Keys_RejectWrongLengthsAndText()
    {
        AudioDecryptionKeys keys = new();
        Assert.Throws<ArgumentException>(() => keys.Add([], new byte[16]));
        Assert.Throws<ArgumentException>(() => keys.Add(new byte[AudioDecryptionKeys.MaxKeyIdLength + 1], new byte[16]));
        Assert.That(keys.Add("0123", EncryptedMp4Fixtures.Key).TryGetKey([0x01, 0x23], out _), Is.True);
        Assert.Throws<ArgumentException>(() => keys.Add(new byte[16], new byte[32]));
        Assert.Throws<ArgumentException>(() => keys.Add("012", EncryptedMp4Fixtures.Key));
        Assert.Throws<ArgumentException>(() => keys.Add(EncryptedMp4Fixtures.KeyId, "zz112233445566778899aabbccddeeff"));
        Assert.Throws<ArgumentException>(() => keys.SetDefault(new byte[8]));
        Assert.Throws<ArgumentNullException>(() => keys.Add(null!, EncryptedMp4Fixtures.Key));
    }

    [Test]
    public void AesCtr_MatchesTheNistVectorInAnyPieces()
    {
        // NIST SP 800-38A, F.5.1 (CTR-AES128.Encrypt).
        byte[] key = Convert.FromHexString("2b7e151628aed2a6abf7158809cf4f3c");
        byte[] counter = Convert.FromHexString("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");
        byte[] plain = Convert.FromHexString("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e51"
            + "30c81c46a35ce411e5fbc1191a0a52eff69f2445df4f9b17ad2b417be66c3710");
        byte[] cipher = Convert.FromHexString("874d6191b620e3261bef6864990db6ce9806f66b7970fdff8617187bb9fffdff"
            + "5ae4df3edbd5d35e5b4f09020db03eab1e031dda2fbe03d1792170a0f3009cee");
        using AesCtrCipher ctr = new(key);
        foreach (int piece in new[] { 64, 16, 7, 1 })
        {
            byte[] data = (byte[])plain.Clone();
            ctr.Reset(counter);
            for (int at = 0; at < data.Length; at += piece) ctr.Apply(data.AsSpan(at, Math.Min(piece, data.Length - at)));
            Assert.That(data, Is.EqualTo(cipher), $"in pieces of {piece}");
            ctr.Reset(counter);
            ctr.Apply(data);
            Assert.That(data, Is.EqualTo(plain));
        }
        Assert.Throws<ArgumentException>(() => ctr.Reset(new byte[12]));
        Assert.Throws<ArgumentException>(() => _ = new AesCtrCipher(new byte[24]));
        ctr.Dispose();
        Assert.Throws<ObjectDisposedException>(() => ctr.Apply(new byte[1]));
    }

    [Test]
    public void AesCtr_AnEightByteIvIsFollowedByZeros()
    {
        byte[] key = Convert.FromHexString(EncryptedMp4Fixtures.Key);
        byte[] iv = Convert.FromHexString("0102030405060708");
        byte[] a = new byte[40], b = new byte[40];
        using AesCtrCipher ctr = new(key);
        ctr.Reset(iv);
        ctr.Apply(a);
        ctr.Reset([.. iv, .. new byte[8]]);
        ctr.Apply(b);
        Assert.That(a, Is.EqualTo(b));
    }

    [Test]
    public void Protection_IsReadFromTheSampleEntry()
    {
        byte[] entry = Entry("cbcs", TencCbcs(1, 9));
        Mp4Protection protection = Mp4Protection.Read(Tag("enca"), entry)!;
        Assert.That(Mp4Protection.FormatOf(Tag("enca"), entry), Is.EqualTo(Tag("mp4a")));
        Assert.That(Mp4Protection.FormatOf(Tag("mp4a"), entry), Is.EqualTo(Tag("mp4a")));
        Assert.That((protection.OriginalFormat, protection.Scheme, protection.IsProtected, protection.PerSampleIvSize), Is.EqualTo((Tag("mp4a"), Mp4Protection.Cbcs, true, 0)));
        Assert.That((protection.CryptByteBlock, protection.SkipByteBlock), Is.EqualTo((1, 9)));
        Assert.That(protection.KeyId.ToArray(), Is.EqualTo(Kid));
        Assert.That(protection.ConstantIv.ToArray(), Is.EqualTo(ConstantIv));
        Assert.That(Mp4Protection.Read(Tag("mp4a"), entry), Is.Null);
    }

    [Test]
    public void Protection_RefusesOtherSchemesAndDamagedBoxes()
    {
        Assert.Throws<NotSupportedException>(() => Mp4Protection.Read(Tag("enca"), Entry("cens", TencCenc(8))));
        Assert.Throws<NotSupportedException>(() => Mp4Protection.Read(Tag("enca"), Entry("cbc1", TencCenc(8))));
        Assert.Throws<InvalidDataException>(() => Mp4Protection.Read(Tag("enca"), Entry("cenc", Box("free"))));
        Assert.Throws<InvalidDataException>(() => Mp4Protection.Read(Tag("enca"), Entry("cenc", TencCenc(4))));
        Assert.Throws<InvalidDataException>(() => Mp4Protection.Read(Tag("enca"), new byte[28]));
        Assert.That(Mp4Protection.FormatOf(Tag("enca"), new byte[28]), Is.Zero);
    }

    [Test]
    public void Cenc_KeystreamRunsOnAcrossSubsamples()
    {
        byte[] clear = Signal(100);
        byte[] iv = Convert.FromHexString("a1a2a3a4a5a6a7a8");
        (int Clear, int Protected)[] runs = [(3, 40), (4, 53)];
        byte[] encrypted = EncryptCtr(clear, iv, runs);
        using Mp4SampleDecryptor decryptor = Decryptor(TencCenc(8), Senc(2, [(iv, runs)]));
        Assert.That(decryptor.TryDecrypt(0, encrypted), Is.True);
        Assert.That(encrypted, Is.EqualTo(clear));
    }

    [Test]
    public void Cenc_WholeSampleWithA16ByteIvWrapsOnlyTheLow64Bits()
    {
        byte[] clear = Signal(70);
        byte[] iv = Convert.FromHexString("0011223344556677fffffffffffffffe");
        byte[] encrypted = EncryptCtr(clear, iv, [(0, clear.Length)]);
        using Mp4SampleDecryptor decryptor = Decryptor(TencCenc(16), Senc(0, [(iv, [])]));
        Assert.That(decryptor.TryDecrypt(0, encrypted), Is.True);
        Assert.That(encrypted, Is.EqualTo(clear));
    }

    [Test]
    public void Cbcs_PatternRestartsTheIvAtEachSubsampleAndLeavesPartialBlocksClear()
    {
        byte[] clear = Signal(140);
        (int Clear, int Protected)[] runs = [(5, 90), (2, 43)];
        byte[] encrypted = EncryptCbcs(clear, ConstantIv, runs, 1, 2);
        Assert.That(encrypted.AsSpan(5 + 80, 10).SequenceEqual(clear.AsSpan(5 + 80, 10)), Is.True, "the partial block of the first run is clear");
        using Mp4SampleDecryptor decryptor = Decryptor(TencCbcs(1, 2), Senc(2, [([], runs)]));
        Assert.That(decryptor.TryDecrypt(0, encrypted), Is.True);
        Assert.That(encrypted, Is.EqualTo(clear));
    }

    [Test]
    public void Cbcs_WithoutPatternOrAuxiliaryInformationEncryptsEveryWholeBlock()
    {
        byte[] clear = Signal(77);
        byte[] encrypted = EncryptCbcs(clear, ConstantIv, [(0, clear.Length)], 0, 0);
        // No senc at all: a constant IV and no subsamples need none.
        using Mp4SampleDecryptor decryptor = Decryptor(TencCbcs(0, 0), []);
        Assert.That(decryptor.TryDecrypt(0, encrypted), Is.True);
        Assert.That(encrypted, Is.EqualTo(clear));
    }

    [Test]
    public void DamagedAuxiliaryInformationMakesThePacketDamaged()
    {
        // A per-sample IV is needed but missing; subsamples that cover more than the sample.
        using Mp4SampleDecryptor missing = Decryptor(TencCenc(8), []);
        Assert.That(missing.TryDecrypt(0, new byte[32]), Is.False);
        using Mp4SampleDecryptor overrun = Decryptor(TencCenc(8), Senc(2, [(new byte[8], [(4, 40)])]));
        Assert.That(overrun.TryDecrypt(0, new byte[32]), Is.False);
        Assert.That(overrun.TryDecrypt(5, new byte[32]), Is.False, "a packet past the track");
    }

    [Test]
    public void SamplesOfAClearEntryAreLeftAlone()
    {
        Mp4Protection protection = Mp4Protection.Read(Tag("enca"), Entry("cenc", TencCenc(8)))!;
        Mp4TrackEncryption encryption = new([protection, null]);
        encryption.ReadSampleTable(Stream.Null, Senc(0, [(new byte[8], []), (new byte[8], [])]), [1, 2], 0);
        using Mp4SampleDecryptor decryptor = encryption.CreateDecryptor([1, 2], EncryptedMp4Fixtures.Keys())!;
        byte[] data = Signal(20), copy = [.. data];
        Assert.That(decryptor.TryDecrypt(1, data), Is.True);
        Assert.That(data, Is.EqualTo(copy));
        Assert.That(encryption.CreateDecryptor([2, 2], null), Is.Null, "no sample uses the encrypted entry");
    }

    [Test]
    public void AMissingKeyNamesItsKeyId()
    {
        Mp4Protection protection = Mp4Protection.Read(Tag("enca"), Entry("cenc", TencCenc(8)))!;
        Mp4TrackEncryption encryption = new([protection]);
        AudioKeyException? none = Assert.Throws<AudioKeyException>(() => encryption.CreateDecryptor([1], null));
        Assert.That(none!.KeyId, Is.EqualTo(EncryptedMp4Fixtures.KeyId));
        Assert.That(none.Message, Does.Contain(EncryptedMp4Fixtures.KeyId));
        Assert.Throws<AudioKeyException>(() => encryption.CreateDecryptor([1], new AudioDecryptionKeys().Add(new byte[16], Key)));
        using Mp4SampleDecryptor? byDefault = encryption.CreateDecryptor([1], new AudioDecryptionKeys().SetDefault(Key));
        Assert.That(byDefault, Is.Not.Null);
    }

    [Test]
    public void AuxiliaryInformationIsFoundThroughSaizAndSaio()
    {
        byte[] clear = Signal(60);
        byte[] iv = Convert.FromHexString("0102030405060708");
        (int Clear, int Protected)[] runs = [(7, 53)];
        byte[] encrypted = EncryptCtr(clear, iv, runs);
        // The information (IV, subsample count, one run) at offset 100 of the file.
        byte[] info = [.. iv, 0, 1, 0, 7, 0, 0, 0, 53];
        byte[] file = new byte[200];
        info.CopyTo(file, 100);
        byte[] stbl = [.. FullBox("saiz", 0, 0, [(byte)info.Length], U32(1)), .. FullBox("saio", 0, 0, U32(1), U32(100))];
        Mp4Protection protection = Mp4Protection.Read(Tag("enca"), Entry("cenc", TencCenc(8)))!;
        Mp4TrackEncryption encryption = new([protection]);
        encryption.ReadSampleTable(new MemoryStream(file), stbl, [1], file.Length);
        using Mp4SampleDecryptor decryptor = encryption.CreateDecryptor([1], EncryptedMp4Fixtures.Keys())!;
        Assert.That(decryptor.TryDecrypt(0, encrypted), Is.True);
        Assert.That(encrypted, Is.EqualTo(clear));
        Assert.Throws<InvalidDataException>(() => new Mp4TrackEncryption([protection]).ReadSampleTable(new MemoryStream(file), stbl, [1], 104));
    }

    [Test]
    public void EncryptionSampleGroupsAreRefusedUnlessUnused()
    {
        Mp4Protection protection = Mp4Protection.Read(Tag("enca"), Entry("cenc", TencCenc(8)))!;
        byte[] Sbgp(uint group) => FullBox("sbgp", 0, 0, Encoding.ASCII.GetBytes("seig"), U32(1), U32(1), U32(group));
        Assert.Throws<NotSupportedException>(() => new Mp4TrackEncryption([protection]).ReadSampleTable(Stream.Null, Sbgp(1), [1], 0));
        Mp4TrackEncryption unused = new([protection]);
        unused.ReadSampleTable(Stream.Null, Sbgp(0), [1], 0);
        Assert.That(unused.Count, Is.EqualTo(1));
    }

    [Test]
    public void DecryptingAllocatesNothing()
    {
        byte[] clear = Signal(600);
        byte[] iv = new byte[8];
        using Mp4SampleDecryptor ctr = Decryptor(TencCenc(8), Senc(2, [(iv, [(3, 300), (4, 293)])]));
        using Mp4SampleDecryptor cbc = Decryptor(TencCbcs(1, 9), Senc(2, [([], [(3, 300), (4, 293)])]));
        byte[] data = [.. clear];
        ctr.TryDecrypt(0, data);
        cbc.TryDecrypt(0, data);
        long least = long.MaxValue;
        for (int attempt = 0; attempt < 3 && least > 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                ctr.TryDecrypt(0, data);
                cbc.TryDecrypt(0, data);
            }
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.That(least, Is.Zero);
    }

    [Test]
    public void EncryptedGsmInQuickTimePlaysLikeTheClearFile()
    {
        using IAudioDecoder clear = GsmDecoders.OpenMp4(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "gsm", "tone_8k.mov")));
        using IAudioDecoder encrypted = GsmDecoders.OpenMp4(EncryptedMp4Fixtures.Open("gsm-cenc.mov"), EncryptedMp4Fixtures.Keys());
        Assert.That(encrypted.TotalFrames, Is.EqualTo(clear.TotalFrames));
        Assert.That(EncryptedMp4Fixtures.ReadAll(encrypted), Is.EqualTo(EncryptedMp4Fixtures.ReadAll(clear)));
        Assert.That(EncryptedMp4Fixtures.ReadAfterSeek(encrypted, 12000, 500), Is.EqualTo(EncryptedMp4Fixtures.ReadAfterSeek(clear, 12000, 500)));
        Assert.Throws<AudioKeyException>(() => GsmDecoders.OpenMp4(EncryptedMp4Fixtures.Open("gsm-cenc.mov")));
    }

    // A decryptor for one sample of an encrypted 'mp4a' entry, whose sample table holds `stbl` (a senc box, or nothing).
    private static Mp4SampleDecryptor Decryptor(byte[] tenc, byte[] stbl)
    {
        // Version 1 (with its pattern and constant IV) is the cbcs box here, version 0 the cenc one.
        Mp4Protection protection = Mp4Protection.Read(Tag("enca"), Entry(tenc[8] == 1 ? "cbcs" : "cenc", tenc))!;
        Mp4TrackEncryption encryption = new([protection]);
        encryption.ReadSampleTable(Stream.Null, stbl, [1], 0);
        return encryption.CreateDecryptor([1], EncryptedMp4Fixtures.Keys())!;
    }

    private static byte[] Signal(int length) => [.. Enumerable.Range(0, length).Select(i => (byte)(i * 37 + 11))];

    private static byte[] EncryptCtr(byte[] clear, byte[] iv, (int Clear, int Protected)[] runs)
    {
        using Aes aes = Aes.Create();
        aes.Key = Key;
        byte[] counter = new byte[16];
        iv.CopyTo(counter, 0);
        byte[] result = [.. clear];
        byte[] keystream = [];
        int used = 0, at = 0;
        foreach ((int c, int p) in runs)
        {
            at += c;
            for (int i = 0; i < p; i++)
            {
                if (used == keystream.Length)
                {
                    keystream = aes.EncryptEcb(counter, PaddingMode.None);
                    used = 0;
                    ulong low = BinaryPrimitives.ReadUInt64BigEndian(counter.AsSpan(8)) + 1;
                    BinaryPrimitives.WriteUInt64BigEndian(counter.AsSpan(8), low);
                }
                result[at + i] ^= keystream[used++];
            }
            at += p;
        }
        return result;
    }

    private static byte[] EncryptCbcs(byte[] clear, byte[] iv, (int Clear, int Protected)[] runs, int crypt, int skip)
    {
        using Aes aes = Aes.Create();
        aes.Key = Key;
        if (crypt == 0 && skip == 0) crypt = int.MaxValue;
        byte[] result = [.. clear];
        int at = 0;
        foreach ((int c, int p) in runs)
        {
            at += c;
            List<int> chosen = [];
            for (int block = 0; block < p / 16;)
            {
                int run = Math.Min(crypt, p / 16 - block);
                chosen.AddRange(Enumerable.Range(block, run));
                block += run + skip;
            }
            byte[] plain = [.. chosen.SelectMany(k => result.AsSpan(at + 16 * k, 16).ToArray())];
            byte[] cipher = aes.EncryptCbc(plain, iv, PaddingMode.None);
            for (int n = 0; n < chosen.Count; n++) cipher.AsSpan(16 * n, 16).CopyTo(result.AsSpan(at + 16 * chosen[n]));
            at += p;
        }
        return result;
    }

    private static byte[] Senc(int flags, (byte[] Iv, (int Clear, int Protected)[] Runs)[] samples)
    {
        List<byte> body = [.. U32((uint)samples.Length)];
        foreach ((byte[] iv, (int Clear, int Protected)[] runs) in samples)
        {
            body.AddRange(iv);
            if ((flags & 2) == 0) continue;
            body.AddRange([(byte)(runs.Length >> 8), (byte)runs.Length]);
            foreach ((int c, int p) in runs) body.AddRange([(byte)(c >> 8), (byte)c, .. U32((uint)p)]);
        }
        return FullBox("senc", 0, flags, [.. body]);
    }

    private static byte[] TencCenc(int ivSize) => FullBox("tenc", 0, 0, [0, 0, 1, (byte)ivSize], Kid);

    private static byte[] TencCbcs(int crypt, int skip) => FullBox("tenc", 1, 0, [0, (byte)(crypt << 4 | skip), 1, 0], Kid, [16], ConstantIv);

    // An encrypted audio sample entry's content: the 28 bytes of audio sample entry fields, then a sinf box.
    private static byte[] Entry(string scheme, byte[] tenc) =>
        [.. new byte[28], .. Box("sinf", Box("frma", "mp4a"u8.ToArray()), FullBox("schm", 0, 0, Encoding.ASCII.GetBytes(scheme), U32(0x10000)), Box("schi", tenc))];

    private static byte[] Box(string type, params byte[][] parts)
    {
        byte[] body = [.. parts.SelectMany(p => p)];
        return [.. U32((uint)(8 + body.Length)), .. Encoding.ASCII.GetBytes(type), .. body];
    }

    private static byte[] FullBox(string type, byte version, int flags, params byte[][] parts) =>
        Box(type, [[version, (byte)(flags >> 16), (byte)(flags >> 8), (byte)flags], .. parts]);

    private static byte[] U32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static uint Tag(string name) => Mp4AudioTrack.Tag(name);
}
