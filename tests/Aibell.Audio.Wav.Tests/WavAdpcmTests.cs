using System.Buffers.Binary;
using System.IO.Compression;

namespace Aibell.Audio.Wav.Tests;

/// <summary>
/// IMA ADPCM (0x0011), Microsoft ADPCM (0x0002), Yamaha ADPCM (0x0020) and G.721/G.723 ADPCM (0x0040/0x0014) against FFmpeg's own decode of FFmpeg-encoded files (tests/fixtures/generate-adpcm.sh).
/// ADPCM decoding is integer arithmetic, so every sample must match; the reference holds whole blocks, the decoder stops at the fact length.
/// </summary>
public class WavAdpcmTests
{
    private static string FixturePath(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "adpcm", name);

    internal static short[] Reference(string file)
    {
        byte[] bytes = Gunzip(file + ".s16.gz");
        short[] samples = new short[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 2);
        return samples;
    }

    private static byte[] Gunzip(string file)
    {
        using GZipStream gzip = new(File.OpenRead(FixturePath(file)), CompressionMode.Decompress);
        using MemoryStream bytes = new();
        gzip.CopyTo(bytes);
        return bytes.ToArray();
    }

    internal static float[] DecodeAll(WavDecoder decoder, int chunk = 777)
    {
        List<float> all = [];
        float[] block = new float[decoder.Channels * chunk];
        int got;
        while ((got = decoder.Read(block, chunk)) > 0) all.AddRange(block.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    internal static void AssertMatches(float[] decoded, short[] reference, int offset = 0)
    {
        Assert.That(offset + decoded.Length, Is.LessThanOrEqualTo(reference.Length));
        for (int i = 0; i < decoded.Length; i++)
        {
            if (decoded[i] != reference[offset + i] / 32768f) Assert.Fail($"Sample {offset + i} is {decoded[i] * 32768} instead of {reference[offset + i]}");
        }
    }

    private static long FactLength(byte[] file)
    {
        int at = file.AsSpan().IndexOf("fact"u8);
        return BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 8));
    }

    [TestCase("ima_stereo_22k.wav", 2, 22050)]
    [TestCase("ima_mono_11k.wav", 1, 11025)]
    [TestCase("ima_loud_8k.wav", 1, 8000)]
    [TestCase("ms_stereo_22k.wav", 2, 22050)]
    [TestCase("ms_mono_11k.wav", 1, 11025)]
    [TestCase("ms_loud_8k.wav", 1, 8000)]
    [TestCase("yamaha_stereo_22k.wav", 2, 22050)]
    [TestCase("yamaha_mono_11k.wav", 1, 11025)]
    [TestCase("yamaha_loud_8k.wav", 1, 8000)]
    public void Decoding_MatchesTheReferenceSampleForSample(string name, int channels, int rate)
    {
        byte[] file = File.ReadAllBytes(FixturePath(name));
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(file));
        Assert.That((decoder.Channels, decoder.SampleRate, decoder.TotalFrames), Is.EqualTo((channels, rate, FactLength(file))));
        float[] pcm = DecodeAll(decoder);
        Assert.That(pcm, Has.Length.EqualTo(decoder.TotalFrames * channels));
        AssertMatches(pcm, Reference(name));
    }

    [TestCase("ima_stereo_22k.wav")]
    [TestCase("ms_mono_11k.wav")]
    [TestCase("yamaha_stereo_22k.wav")]
    [TestCase("yamaha_mono_11k.wav")]
    public void Seek_IsExactInsideAndAcrossBlocks(string name)
    {
        short[] reference = Reference(name);
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(File.ReadAllBytes(FixturePath(name))));
        int channels = decoder.Channels;
        float[] buffer = new float[300 * channels];
        foreach (long frame in new long[] { 0, 1, 505, 1016, 1017, 1018, 2500, decoder.TotalFrames - 10, 3 })
        {
            Assert.That(decoder.Seek(frame), Is.True);
            int got = decoder.Read(buffer, 300);
            Assert.That(got, Is.EqualTo((int)Math.Min(300, decoder.TotalFrames - frame)), $"frame {frame}");
            AssertMatches(buffer[..(got * channels)], reference, (int)frame * channels);
        }
        Assert.That(decoder.Seek(decoder.TotalFrames + 50), Is.True);
        Assert.That(decoder.Read(buffer, 300), Is.Zero);
    }

    [TestCase("ima_stereo_22k.wav")]
    [TestCase("ms_stereo_22k.wav")]
    [TestCase("yamaha_stereo_22k.wav")]
    public void ForwardOnlyStream_DecodesTheSame(string name)
    {
        byte[] file = File.ReadAllBytes(FixturePath(name));
        using WavDecoder forward = WavDecoder.Open(new ForwardOnlyStream(file));
        Assert.That(forward.Seek(10), Is.False);
        AssertMatches(DecodeAll(forward, 1000), Reference(name));
    }

    [Test]
    public void WithoutAFactChunk_TheLastBlockIsPlayedWhole()
    {
        byte[] file = File.ReadAllBytes(FixturePath("ima_mono_11k.wav"));
        int at = file.AsSpan().IndexOf("fact"u8);
        "junk"u8.CopyTo(file.AsSpan(at));
        short[] reference = Reference("ima_mono_11k.wav");
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.TotalFrames, Is.EqualTo(reference.Length));
        AssertMatches(DecodeAll(decoder), reference);
    }

    [Test]
    public void ACutFile_EndsAtItsLastWholeSample()
    {
        byte[] file = File.ReadAllBytes(FixturePath("ms_mono_11k.wav"));
        // Keep the header, 3 blocks of 256 bytes and 100 bytes of the fourth: 2 + (100 − 7) · 2 = 188 frames of it.
        int data = file.AsSpan().IndexOf("data"u8) + 8;
        byte[] cut = file[..(data + 3 * 256 + 100)];
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(cut));
        int perBlock = (256 - 7) * 2 + 2;
        Assert.That(decoder.TotalFrames, Is.EqualTo(3 * perBlock + 188));
        float[] pcm = DecodeAll(decoder);
        Assert.That(pcm, Has.Length.EqualTo(3 * perBlock + 188));
        AssertMatches(pcm, Reference("ms_mono_11k.wav"));
    }

    [Test]
    public void ImaBlock_DecodesByTheStepTable()
    {
        // One mono block of 8 bytes: first sample 1000 with step index 0, then codes 7, 7, 0, 8, 15, 4, 1, 2 (low nibble first).
        byte[] block = [0xE8, 0x03, 0, 0, 0x77, 0x80, 0x4F, 0x21];
        byte[] file = Adpcm(0x11, 1, 8, block, extension: [9, 0]);
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(file));
        float[] pcm = DecodeAll(decoder);
        // This layout rounds the difference once, ((2·code + 1)·step) >> 3: step 7, code 7 adds 105 >> 3 = 13, index 8 (step 16); code 7 adds
        // 240 >> 3 = 30, index 16 (34); code 0 adds 34 >> 3 = 4, index 15 (31); code 8 subtracts 31 >> 3 = 3, index 14 (28); code 15 subtracts
        // 420 >> 3 = 52, index 22 (60); code 4 adds 540 >> 3 = 67, index 24 (73); code 1 adds 219 >> 3 = 27, index 23 (66); code 2 adds 330 >> 3 = 41.
        short[] expected = [1000, 1013, 1043, 1047, 1044, 992, 1059, 1086, 1127];
        Assert.That(pcm.Select(v => (short)(v * 32768)), Is.EqualTo(expected));
    }

    [Test]
    public void MsBlock_UsesTheCoefficientsOfTheFormatChunk()
    {
        // Mono block: predictor 1 (512, −256), delta 16, sample1 100, sample2 90, then codes 1 and −1 (0x1F).
        byte[] block = [1, 16, 0, 100, 0, 90, 0, 0x1F];
        byte[] extension = [4, 0, 2, 0, 0, 1, 0, 0, 0, 2, 0, 0xFF];
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(Adpcm(2, 1, 8, block, extension)));
        // 90 and 100 come out first; then (100·512 − 90·256) >> 8 = 110, + 1·16 → 126, delta stays 16 (230·16 >> 8 = 14 → 16);
        // then (126·512 − 100·256) >> 8 = 152, − 16 → 136.
        Assert.That(DecodeAll(decoder).Select(v => (short)(v * 32768)), Is.EqualTo(new short[] { 90, 100, 126, 136 }));
    }

    [Test]
    public void YamahaCodes_FollowTheY8950Recurrence()
    {
        // Codes 7, 0, 15, 8 (low nibble first) from predictor 0 and step 127: the difference is ((2·magnitude + 1)·step) >> 3 and the step
        // scales by 230, 307, 409, 512 or 614 / 256. Code 7 adds 1905 >> 3 = 238, step 304; code 0 adds 304 >> 3 = 38, step 273; code 15
        // subtracts 4095 >> 3 = 511, step 654; code 8 subtracts 654 >> 3 = 81.
        byte[] data = [0x07, 0x8F];
        using (WavDecoder mono = WavDecoder.Open(new MemoryStream(Adpcm(0x20, 1, 1, data, extension: []))))
            Assert.That(DecodeAll(mono).Select(v => (short)(v * 32768)), Is.EqualTo(new short[] { 238, 276, -235, -316 }));
        // In stereo the codes alternate: left 7 then 15 (238, then 238 − (15·304 >> 3) = −332), right 0 then 8 (+15, step 127 at its floor,
        // then −15).
        using WavDecoder stereo = WavDecoder.Open(new MemoryStream(Adpcm(0x20, 2, 1, data, extension: [])));
        Assert.That(DecodeAll(stereo).Select(v => (short)(v * 32768)), Is.EqualTo(new short[] { 238, 15, -332, 0 }));
    }

    [Test]
    public void YamahaSeek_ResumesFromSavedStatesExactly()
    {
        // 200 000 frames of random codes, far longer than the 16 384 frames between saved states: every seek, forward or back, must land on
        // the samples of a decode from the start.
        byte[] data = new byte[100_000];
        new Random(11).NextBytes(data);
        byte[] file = Adpcm(0x20, 1, 1, data, extension: []);
        using WavDecoder whole = WavDecoder.Open(new MemoryStream(file));
        short[] reference = [.. DecodeAll(whole, 4096).Select(v => (short)(v * 32768))];
        Assert.That(reference, Has.Length.EqualTo(200_000));
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(file));
        float[] buffer = new float[500];
        foreach (long frame in new long[] { 150_000, 16_383, 16_384, 70_001, 199_990, 0, 33_000, 120_000 })
        {
            Assert.That(decoder.Seek(frame), Is.True);
            int got = decoder.Read(buffer, 500);
            Assert.That(got, Is.EqualTo((int)Math.Min(500, 200_000 - frame)), $"frame {frame}");
            AssertMatches(buffer[..got], reference, (int)frame);
        }
    }

    // G.721 and G.723: the WAVE file must decode as G.726 decodes the codes FFmpeg wrote (read from FFmpeg's own raw stream, so the Antex
    // layout, the bit order, the channel interleaving and the auxiliary bytes are checked). G726VectorTests checks the arithmetic itself.
    [TestCase("g721_mono_8k.wav", 4)]
    [TestCase("g721_stereo_8k.wav", 4)]
    [TestCase("g723_24_mono_8k.wav", 3)]
    [TestCase("g723_24_stereo_aux_8k.wav", 3)]
    [TestCase("g723_40_mono_8k.wav", 5)]
    [TestCase("g723_40_loud_aux_8k.wav", 5)]
    public void G72x_DecodesTheCodesOfTheStream(string name, int bits)
    {
        byte[] file = File.ReadAllBytes(FixturePath(name));
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(file));
        byte[] codes = Gunzip(name + ".codes.gz");
        int channels = decoder.Channels;
        Assert.That((decoder.SampleRate, decoder.TotalFrames), Is.EqualTo((8000, codes.Length / channels)));
        G726[] direct = [.. Enumerable.Range(0, channels).Select(_ => new G726(bits))];
        short[] expected = [.. codes.Select((code, n) => (short)(G726.Limit(direct[n % channels].Decode(code)) << 2))];
        float[] pcm = DecodeAll(decoder);
        Assert.That(pcm, Has.Length.EqualTo(expected.Length));
        AssertMatches(pcm, expected);

        // Seeks, forward and back, land on the same samples; a forward-only stream decodes the same.
        float[] buffer = new float[300 * channels];
        foreach (long frame in new long[] { 0, 1, 127, 128, 129, 1500, decoder.TotalFrames - 10, 3 })
        {
            Assert.That(decoder.Seek(frame), Is.True);
            int got = decoder.Read(buffer, 300);
            Assert.That(got, Is.EqualTo((int)Math.Min(300, decoder.TotalFrames - frame)), $"frame {frame}");
            AssertMatches(buffer[..(got * channels)], expected, (int)frame * channels);
        }
        using WavDecoder forward = WavDecoder.Open(new ForwardOnlyStream(file));
        AssertMatches(DecodeAll(forward, 1000), expected);
    }

    // FFmpeg's G.726 decoder drifts from the Recommendation (51, 40 and 17 dB from this decoder at 32, 24 and 40 kbit/s), so its decode only
    // bounds the error: a decoder that went wrong would fall far below.
    [TestCase("g721_mono_8k.wav", 45)]
    [TestCase("g723_24_mono_8k.wav", 35)]
    [TestCase("g723_40_mono_8k.wav", 12)]
    public void G72x_StaysCloseToFFmpeg(string name, double minimumSnr)
    {
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(File.ReadAllBytes(FixturePath(name))));
        float[] pcm = DecodeAll(decoder);
        short[] reference = Reference(name);
        double signal = 0, noise = 0;
        for (int i = 0; i < pcm.Length; i++)
        {
            signal += (double)reference[i] * reference[i];
            noise += Math.Pow(pcm[i] * 32768 - reference[i], 2);
        }
        Assert.That(10 * Math.Log10(signal / noise), Is.GreaterThan(minimumSnr));
    }

    // Without AIBELL_G726_VECTORS nothing else in CI holds the arithmetic exact, so the output of each rate is pinned: these FNV-1a hashes of
    // the decoded samples were recorded once the decoder matched every G.726 Appendix II sequence. No WAVE format carries 16 kbit/s, so its
    // codes are the top two bits (sign and largest magnitude bit) of the 32 kbit/s file's.
    [TestCase("g721_mono_8k.wav", 4, 0, 2283588866u)]
    [TestCase("g723_24_mono_8k.wav", 3, 0, 981976276u)]
    [TestCase("g723_40_mono_8k.wav", 5, 0, 3034465993u)]
    [TestCase("g721_mono_8k.wav", 2, 2, 322757475u)]
    public void G726_OutputIsPinned(string name, int bits, int shift, uint expected)
    {
        G726 decoder = new(bits);
        uint hash = 2166136261;
        foreach (byte code in Gunzip(name + ".codes.gz"))
        {
            int sr = decoder.Decode(code >> shift);
            hash = (hash ^ (uint)(sr & 0xFFFF)) * 16777619;
        }
        Assert.That(hash, Is.EqualTo(expected), $"0x{hash:X8}");
    }

    [Test]
    public void G72xSeek_ResumesFromSavedStatesExactly()
    {
        // 160 000 frames of random 3-bit codes in 48-byte blocks, far longer than the 16 384 frames between saved states: every seek,
        // forward or back, must land on the samples of a decode from the start.
        byte[] data = new byte[60_000];
        new Random(5).NextBytes(data);
        byte[] file = Adpcm(0x14, 1, 48, data, extension: [0, 0], bits: 3);
        using WavDecoder whole = WavDecoder.Open(new MemoryStream(file));
        short[] reference = [.. DecodeAll(whole, 4096).Select(v => (short)(v * 32768))];
        Assert.That(reference, Has.Length.EqualTo(160_000));
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(file));
        float[] buffer = new float[500];
        foreach (long frame in new long[] { 120_000, 16_383, 16_384, 70_001, 159_990, 0, 33_000, 100_000 })
        {
            Assert.That(decoder.Seek(frame), Is.True);
            int got = decoder.Read(buffer, 500);
            Assert.That(got, Is.EqualTo((int)Math.Min(500, 160_000 - frame)), $"frame {frame}");
            AssertMatches(buffer[..got], reference, (int)frame);
        }
    }

    // LIMO (G.726 Annex A, with Corrigendum 1): SR (16-bit two's complement) limited to 14 bits. SR = 57 344, which the original text left
    // out, is −8192 itself.
    [TestCase(0, 0)]
    [TestCase(8191, 8191)]
    [TestCase(8192, 8191)]
    [TestCase(32767, 8191)]
    [TestCase(-8192, -8192)]
    [TestCase(57344 - 65536, -8192)]
    [TestCase(-8193, -8192)]
    [TestCase(-32768, -8192)]
    public void G726Limit_KeepsFourteenBits(int sr, int expected) => Assert.That(G726.Limit(sr), Is.EqualTo(expected));

    [Test]
    public void G72xCodes_AreReadMostSignificantBitFirst()
    {
        // A 5-byte sub-block of eight 5-bit codes, 11111000 then zeros: read most significant bit first, the first code is 31 (read least
        // significant bit first it would be 24), so the first sample equals a fresh decoder's output for code 31.
        G726 direct = new(5);
        short expected = (short)(direct.Decode(31) * 4);
        byte[] data = [0xF8, 0x00, 0x00, 0x00, 0x00];
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(Adpcm(0x14, 1, 5, data, extension: [0, 0], bits: 5)));
        float[] pcm = DecodeAll(decoder);
        Assert.That(pcm, Has.Length.EqualTo(8));
        Assert.That((short)(pcm[0] * 32768), Is.EqualTo(expected));
    }

    [Test]
    public void DamagedOrUnsupportedAdpcm_IsRefusedClearly()
    {
        byte[] block = [0, 0, 89, 0, 0x11, 0x11, 0x11, 0x11];
        using (WavDecoder decoder = WavDecoder.Open(new MemoryStream(Adpcm(0x11, 1, 8, block, extension: [9, 0]))))
            Assert.Throws<InvalidDataException>(() => decoder.Read(new float[16], 16));
        Assert.Throws<InvalidDataException>(() => WavDecoder.Open(new MemoryStream(Adpcm(0x11, 1, 8, block, extension: [10, 0]))));
        Assert.Throws<InvalidDataException>(() => WavDecoder.Open(new MemoryStream(Adpcm(0x11, 1, 2, block[..2], extension: []))));
        Assert.Throws<NotSupportedException>(() => WavDecoder.Open(new MemoryStream(Adpcm(0x11, 1, 8, block, extension: [9, 0], bits: 3))));
        byte[] ms = [7, 16, 0, 0, 0, 0, 0, 0];
        using (WavDecoder decoder = WavDecoder.Open(new MemoryStream(Adpcm(2, 1, 8, ms, extension: [4, 0, 1, 0, 0, 1, 0, 0]))))
            Assert.Throws<InvalidDataException>(() => decoder.Read(new float[16], 16));
        Assert.Throws<NotSupportedException>(() => WavDecoder.Open(new MemoryStream(Adpcm(0x20, 1, 1, [0x11], extension: [], bits: 3))));
        Assert.Throws<NotSupportedException>(() => WavDecoder.Open(new MemoryStream(Adpcm(0x20, 3, 1, [0x11, 0x11, 0x11], extension: []))));
        // G.721 is 4-bit only, G.723 3- or 5-bit, both mono or stereo; the auxiliary data must leave room for a frame.
        Assert.Throws<NotSupportedException>(() => WavDecoder.Open(new MemoryStream(Adpcm(0x40, 1, 64, new byte[64], extension: [0, 0], bits: 3))));
        Assert.Throws<NotSupportedException>(() => WavDecoder.Open(new MemoryStream(Adpcm(0x14, 1, 64, new byte[64], extension: [0, 0], bits: 4))));
        Assert.Throws<NotSupportedException>(() => WavDecoder.Open(new MemoryStream(Adpcm(0x40, 3, 64, new byte[64], extension: [0, 0]))));
        Assert.Throws<InvalidDataException>(() => WavDecoder.Open(new MemoryStream(Adpcm(0x40, 1, 8, new byte[8], extension: [8, 0]))));
    }

    [TestCase("ms_stereo_22k.wav")]
    [TestCase("yamaha_stereo_22k.wav")]
    [TestCase("g721_stereo_8k.wav")]
    [Retry(3)]
    public void Decoding_AllocatesNothing(string name)
    {
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(File.ReadAllBytes(FixturePath(name))));
        float[] buffer = new float[2 * 512];
        decoder.Read(buffer, 512);
        long before = GC.GetAllocatedBytesForCurrentThread();
        while (decoder.Read(buffer, 512) > 0) { }
        decoder.Seek(100);
        decoder.Read(buffer, 512);
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    // A WAVE file with a 4-bit ADPCM format: blockAlign is the whole data here, so the data is one block.
    private static byte[] Adpcm(ushort tag, int channels, int align, byte[] data, byte[] extension, int bits = 4)
    {
        using MemoryStream output = new();
        using BinaryWriter w = new(output);
        w.Write("RIFF"u8);
        w.Write(0u);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write((uint)(18 + extension.Length));
        w.Write(tag);
        w.Write((ushort)channels);
        w.Write(8000u);
        w.Write(4000u);
        w.Write((ushort)align);
        w.Write((ushort)bits);
        w.Write((ushort)extension.Length);
        w.Write(extension);
        w.Write("data"u8);
        w.Write((uint)data.Length);
        w.Write(data);
        byte[] bytes = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)(bytes.Length - 8));
        return bytes;
    }

    private sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => base.Position; set => throw new NotSupportedException(); }

        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
