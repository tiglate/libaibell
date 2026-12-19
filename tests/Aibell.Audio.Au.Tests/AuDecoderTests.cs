using System.Buffers.Binary;
using System.IO.Compression;
using Aibell.Audio.Wav.Tests;

namespace Aibell.Audio.Au.Tests;

public class AuDecoderTests
{
    private static string FixturePath(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "au", name);

    private static byte[] Gunzip(string name)
    {
        using GZipStream gzip = new(File.OpenRead(FixturePath(name)), CompressionMode.Decompress);
        using MemoryStream output = new();
        gzip.CopyTo(output);
        return output.ToArray();
    }

    private static short[] Reference(string name)
    {
        byte[] bytes = Gunzip(name + ".s16.gz");
        short[] samples = new short[bytes.Length / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(2 * i));
        return samples;
    }

    // The G.721/G.723 reference: G.726 fed the codes of the file, through Annex A's LIMO, on the 16-bit scale.
    private static short[] Expected(string name, int bits)
    {
        G726 decoder = new(bits);
        return [.. Gunzip(name + ".codes.gz").Select(code => (short)(G726.Limit(decoder.Decode(code)) << 2))];
    }

    private static float[] DecodeAll(AuDecoder decoder)
    {
        List<float> all = [];
        float[] buffer = new float[333 * decoder.Channels];
        while (decoder.Read(buffer, 333) is int frames and > 0) all.AddRange(buffer.AsSpan(0, frames * decoder.Channels));
        return [.. all];
    }

    private static byte[] Header(uint encoding, uint channels, byte[] data, uint rate = 8000, uint? size = null, byte[]? annotation = null, uint? offset = null)
    {
        annotation ??= [];
        byte[] file = new byte[24 + annotation.Length + data.Length];
        "\x2esnd"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), offset ?? (uint)(24 + annotation.Length));
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(8), size ?? (uint)data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(12), encoding);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(16), rate);
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(20), channels);
        annotation.CopyTo(file, 24);
        data.CopyTo(file, 24 + annotation.Length);
        return file;
    }

    private static readonly string[] PcmFiles =
        ["mulaw_mono_8k.au", "alaw_mono_8k.au", "s8_stereo_22k.au", "s16_stereo_22k.au", "s24_mono_8k.au", "s32_stereo_22k.au", "f32_stereo_22k.au", "f64_mono_8k.au"];

    private static readonly object[] AdpcmFiles = [new object[] { "g721_mono_8k.au", 4 }, new object[] { "g723_24_mono_8k.au", 3 },
        new object[] { "g723_40_mono_8k.au", 5 }, new object[] { "g721_loud_8k.au", 4 }];

    [TestCaseSource(nameof(PcmFiles))]
    public void Pcm_MatchesFFmpegSampleForSample(string name)
    {
        using AuDecoder decoder = AuDecoder.Open(File.OpenRead(FixturePath(name)));
        short[] expected = Reference(name);
        float[] pcm = DecodeAll(decoder);
        Assert.That(pcm, Has.Length.EqualTo(expected.Length));
        Assert.That(decoder.TotalFrames * decoder.Channels, Is.EqualTo(expected.Length));
        for (int i = 0; i < pcm.Length; i++)
        {
            if (pcm[i] * 32768f != expected[i]) Assert.Fail($"Sample {i}: {pcm[i] * 32768f} instead of {expected[i]}");
        }
    }

    // The codes come from FFmpeg's most-significant-bit-first WAVE encode of the same source, so the .au file's least-significant-bit-first
    // packing is checked against a layout the reader did not produce.
    [TestCaseSource(nameof(AdpcmFiles))]
    public void Adpcm_DecodesTheCodesOfTheStream(string name, int bits)
    {
        using AuDecoder decoder = AuDecoder.Open(File.OpenRead(FixturePath(name)));
        short[] expected = Expected(name, bits);
        Assert.That(decoder.Channels, Is.EqualTo(1));
        Assert.That(decoder.SampleRate, Is.EqualTo(8000));
        Assert.That(decoder.TotalFrames, Is.EqualTo(expected.Length));
        float[] pcm = DecodeAll(decoder);
        Assert.That(pcm, Has.Length.EqualTo(expected.Length));
        for (int i = 0; i < pcm.Length; i++)
        {
            if (pcm[i] * 32768f != expected[i]) Assert.Fail($"Sample {i}: {pcm[i] * 32768f} instead of {expected[i]}");
        }
    }

    [TestCase("s16_stereo_22k.au")]
    [TestCase("s24_mono_8k.au")]
    [TestCase("g721_mono_8k.au")]
    [TestCase("g723_24_mono_8k.au")]
    [TestCase("g723_40_mono_8k.au")]
    public void Seek_LandsOnTheSameSamples(string name)
    {
        byte[] file = File.ReadAllBytes(FixturePath(name));
        float[] all;
        using (AuDecoder whole = AuDecoder.Open(new MemoryStream(file))) all = DecodeAll(whole);
        using AuDecoder decoder = AuDecoder.Open(new MemoryStream(file));
        int channels = decoder.Channels;
        long total = decoder.TotalFrames;
        float[] buffer = new float[64 * channels];
        foreach (long frame in new long[] { 0, 1, 511, 512, 513, 1500, total - 10, 3 })
        {
            Assert.That(decoder.Seek(frame), Is.True);
            int frames = decoder.Read(buffer, 64);
            Assert.That(frames, Is.EqualTo(Math.Min(64, total - frame)));
            Assert.That(buffer.AsSpan(0, frames * channels).ToArray(), Is.EqualTo(all.AsSpan((int)frame * channels, frames * channels).ToArray()), $"frame {frame}");
        }
        Assert.That(decoder.Seek(total + 100), Is.True);
        Assert.That(decoder.Read(buffer, 64), Is.Zero);
    }

    [TestCase("s16_stereo_22k.au")]
    [TestCase("mulaw_mono_8k.au")]
    [TestCase("g723_24_mono_8k.au")]
    public void ForwardOnlyStream_DecodesTheSameAndCannotSeek(string name)
    {
        byte[] file = File.ReadAllBytes(FixturePath(name));
        float[] all;
        using (AuDecoder whole = AuDecoder.Open(new MemoryStream(file))) all = DecodeAll(whole);
        using AuDecoder decoder = AuDecoder.Open(new ForwardOnlyStream(file));
        Assert.That(decoder.TotalFrames * decoder.Channels, Is.EqualTo(all.Length));
        Assert.That(decoder.Seek(0), Is.False);
        Assert.That(DecodeAll(decoder), Is.EqualTo(all));
    }

    [TestCase("s16_stereo_22k.au")]
    [TestCase("g721_mono_8k.au")]
    public void UnknownDataSize_RunsToTheEndOfTheStream(string name)
    {
        byte[] file = File.ReadAllBytes(FixturePath(name));
        float[] all;
        using (AuDecoder whole = AuDecoder.Open(new MemoryStream(file))) all = DecodeAll(whole);
        byte[] unknown = (byte[])file.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(unknown.AsSpan(8), 0xFFFFFFFF);
        using (AuDecoder seekable = AuDecoder.Open(new MemoryStream(unknown)))
        {
            Assert.That(seekable.TotalFrames * seekable.Channels, Is.EqualTo(all.Length));
            Assert.That(DecodeAll(seekable), Is.EqualTo(all));
        }
        using AuDecoder piped = AuDecoder.Open(new ForwardOnlyStream(unknown));
        Assert.That(piped.TotalFrames, Is.EqualTo(-1));
        Assert.That(DecodeAll(piped), Is.EqualTo(all));
    }

    [Test]
    public void DataSize_LimitsTheSamples()
    {
        byte[] data = [0x00, 0x01, 0x00, 0x02, 0x00, 0x03, 0x00, 0x04];
        using AuDecoder decoder = AuDecoder.Open(new MemoryStream(Header(3, 1, data, size: 6)));
        Assert.That(decoder.TotalFrames, Is.EqualTo(3));
        Assert.That(DecodeAll(decoder), Is.EqualTo(new[] { 1 / 32768f, 2 / 32768f, 3 / 32768f }));
    }

    [Test]
    public void AdpcmCodes_AreReadLeastSignificantBitFirst()
    {
        // As Sun's reference decoder reads them, byte 0x21 holds code 1 in its low nibble, then code 2 in its high one.
        G726 direct = new(4);
        float[] expected = [(G726.Limit(direct.Decode(1)) << 2) / 32768f, (G726.Limit(direct.Decode(2)) << 2) / 32768f];
        using AuDecoder decoder = AuDecoder.Open(new MemoryStream(Header(23, 1, [0x21])));
        Assert.That(DecodeAll(decoder), Is.EqualTo(expected));
    }

    [Test]
    public void AdpcmTrailingBits_ShorterThanACode_AreDropped()
    {
        // Eight bits hold two 3-bit codes; the last two bits are not a code.
        using AuDecoder decoder = AuDecoder.Open(new MemoryStream(Header(25, 1, [0xFF])));
        Assert.That(decoder.TotalFrames, Is.EqualTo(2));
        Assert.That(DecodeAll(decoder), Has.Length.EqualTo(2));
    }

    [Test]
    public void Annotation_IsExposed()
    {
        byte[] annotation = "hello\0\0\0"u8.ToArray();
        using AuDecoder decoder = AuDecoder.Open(new MemoryStream(Header(1, 1, [0xFF, 0x7F], annotation: annotation)));
        Assert.That(decoder.Annotation.ToArray(), Is.EqualTo(annotation));
        Assert.That(decoder.Encoding, Is.EqualTo(1));
        Assert.That(DecodeAll(decoder), Has.Length.EqualTo(2));
    }

    [Test]
    public void LongAnnotation_IsCutAndSkipped()
    {
        byte[] annotation = new byte[AuDecoder.MaxAnnotationBytes + 100];
        annotation[^1] = 7;
        byte[] file = Header(2, 1, [0x40], annotation: annotation);
        using AuDecoder decoder = AuDecoder.Open(new ForwardOnlyStream(file));
        Assert.That(decoder.Annotation.Length, Is.EqualTo(AuDecoder.MaxAnnotationBytes));
        Assert.That(DecodeAll(decoder), Is.EqualTo(new[] { 0.5f }));
    }

    [Test]
    public void Sniff_RequiresTheMagicAndAHeaderSizedOffset()
    {
        Assert.That(AuDecoder.Sniff(Header(1, 1, [])), Is.True);
        Assert.That(AuDecoder.Sniff(Header(1, 1, [], offset: 23)), Is.False);
        Assert.That(AuDecoder.Sniff("RIFF\0\0\0\0WAVE"u8), Is.False);
        Assert.That(AuDecoder.Sniff(".snd"u8), Is.False);
    }

    [TestCase(24u, 1u)]
    [TestCase(8u, 1u)]
    [TestCase(23u, 2u)]
    [TestCase(26u, 2u)]
    public void UnsupportedEncodings_AreRefused(uint encoding, uint channels) =>
        Assert.Throws<NotSupportedException>(() => AuDecoder.Open(new MemoryStream(Header(encoding, channels, [0, 0, 0, 0]))));

    [Test]
    public void DamagedHeaders_AreRejected()
    {
        Assert.Throws<InvalidDataException>(() => AuDecoder.Open(new MemoryStream("RIFF\0\0\0\0WAVEfmt \0\0\0\0\0\0\0\0\0\0\0\0"u8.ToArray())));
        Assert.Throws<InvalidDataException>(() => AuDecoder.Open(new MemoryStream(Header(1, 1, [], offset: 20))));
        Assert.Throws<InvalidDataException>(() => AuDecoder.Open(new MemoryStream(Header(1, 1, [], offset: AuDecoder.MaxHeaderBytes + 1))));
        Assert.Throws<InvalidDataException>(() => AuDecoder.Open(new MemoryStream(Header(1, 0, [0]))));
        Assert.Throws<InvalidDataException>(() => AuDecoder.Open(new MemoryStream(Header(1, 65, [0]))));
        Assert.Throws<InvalidDataException>(() => AuDecoder.Open(new MemoryStream(Header(1, 1, [0], rate: 0))));
        Assert.Throws<InvalidDataException>(() => AuDecoder.Open(new MemoryStream(Header(1, 1, [], offset: 40))));
        Assert.Throws<InvalidDataException>(() => AuDecoder.Open(new MemoryStream(".snd\0\0\0\x18"u8.ToArray())));
        Assert.Throws<ArgumentNullException>(() => AuDecoder.Open(null!));
    }

    [Test]
    public void DisposedDecoder_Throws()
    {
        AuDecoder decoder = AuDecoder.Open(new MemoryStream(Header(1, 1, [0xFF])));
        decoder.Dispose();
        Assert.Throws<ObjectDisposedException>(() => decoder.Read(new float[4], 4));
        Assert.Throws<ObjectDisposedException>(() => decoder.Seek(0));
    }

    [Test]
    public void NonFiniteFloats_PlayAsSilence()
    {
        byte[] data = new byte[12];
        BinaryPrimitives.WriteSingleBigEndian(data, float.NaN);
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(4), float.PositiveInfinity);
        BinaryPrimitives.WriteSingleBigEndian(data.AsSpan(8), 0.25f);
        using (AuDecoder single = AuDecoder.Open(new MemoryStream(Header(6, 1, data)))) Assert.That(DecodeAll(single), Is.EqualTo(new[] { 0f, 0f, 0.25f }));
        byte[] doubles = new byte[16];
        BinaryPrimitives.WriteDoubleBigEndian(doubles, double.NegativeInfinity);
        BinaryPrimitives.WriteDoubleBigEndian(doubles.AsSpan(8), -0.5);
        using AuDecoder wide = AuDecoder.Open(new MemoryStream(Header(7, 1, doubles)));
        Assert.That(DecodeAll(wide), Is.EqualTo(new[] { 0f, -0.5f }));
    }

    [TestCase("s16_stereo_22k.au")]
    [TestCase("mulaw_mono_8k.au")]
    [TestCase("g721_mono_8k.au")]
    [Retry(3)]
    public void Decoding_AllocatesNothing(string name)
    {
        using AuDecoder decoder = AuDecoder.Open(new MemoryStream(File.ReadAllBytes(FixturePath(name))));
        float[] buffer = new float[2 * 512];
        decoder.Read(buffer, 512);
        long before = GC.GetAllocatedBytesForCurrentThread();
        while (decoder.Read(buffer, 512) > 0) { }
        decoder.Seek(100);
        decoder.Read(buffer, 512);
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }
}
