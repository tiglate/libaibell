using System.Buffers.Binary;
using System.Security.Cryptography;
using Aibell.Audio.Aiff.Tests;

namespace Aibell.Audio.Wav.Tests;

/// <summary>
/// DSP Group TrueSpeech (WAVE format tag 0x0022). Three synthetic frames pin the arithmetic: A has no pitch prediction, B has it in every
/// subframe and interpolated coefficients, C has the lowest ranks and the smallest gain. Their decodes, alone and in sequence, are pinned by
/// SHA-256, for the Windows decoder's arithmetic and for the variant older FFmpeg releases decode.
/// </summary>
public class TrueSpeechTests
{
    private static readonly byte[] FrameA = Convert.FromHexString("E6313C8DFFFFFF0F1B5B5505AA6A660E03000000144B592905000000164B5929");
    private static readonly byte[] FrameB = Convert.FromHexString("65BA438E80CD6C0CAA5A552533338D24174B59A904000000144B59A902000080");
    private static readonly byte[] FrameC = Convert.FromHexString("E6313C8DFFFFFF0F000000000000000001000000010000000100000001000000");

    private static short[] DecodeFrames(byte[] data, bool legacy = false)
    {
        TrueSpeechCodec codec = new(data.Length, legacy);
        List<short> samples = [];
        float[] block = new float[TrueSpeechCodec.FrameSamples];
        for (int at = 0; at + TrueSpeechCodec.FrameBytes <= data.Length; at += TrueSpeechCodec.FrameBytes)
        {
            Assert.That(codec.Load(data.AsSpan(at, TrueSpeechCodec.FrameBytes)), Is.True);
            int got = codec.Take(block, block.Length);
            Assert.That(got, Is.EqualTo(TrueSpeechCodec.FrameSamples));
            foreach (float sample in block) samples.Add((short)(sample * 32768f));
        }
        return [.. samples];
    }

    private static string Sha256(short[] samples)
    {
        byte[] bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(2 * i), samples[i]);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    // A TrueSpeech WAVE file with the canonical 50-byte format chunk (revision 1, 240 samples per frame) and a fact chunk.
    internal static byte[] File(byte[] data, long? fact = null, int channels = 1, int align = 32, int revision = 1, int samplesPerBlock = 240)
    {
        using MemoryStream output = new();
        using BinaryWriter w = new(output);
        w.Write("RIFF"u8);
        w.Write(0u);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(50u);
        w.Write((ushort)0x0022);
        w.Write((ushort)channels);
        w.Write(8000u);
        w.Write(1067u);
        w.Write((ushort)align);
        w.Write((ushort)1);
        w.Write((ushort)32);
        w.Write((ushort)revision);
        w.Write((ushort)samplesPerBlock);
        w.Write(new byte[28]);
        w.Write("fact"u8);
        w.Write(4u);
        w.Write((uint)(fact ?? data.Length / 32 * 240));
        w.Write("data"u8);
        w.Write((uint)data.Length);
        w.Write(data);
        if ((data.Length & 1) != 0) w.Write((byte)0);
        byte[] file = output.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(file.Length - 8));
        return file;
    }

    // Valid frames with every field random: pitch delays within the history, ranks within range.
    internal static byte[] RandomFrames(int count, int seed)
    {
        Random random = new(seed);
        byte[] data = new byte[count * TrueSpeechCodec.FrameBytes];
        for (int f = 0; f < count; f++)
        {
            uint[] w = new uint[8];
            w[0] = (uint)random.Next(2) | (uint)random.Next() << 1;
            int pitch0 = random.Next(121), pitch1 = random.Next(121);
            for (int j = 0; j < 4; j++)
            {
                int index = random.Next(8) == 0 ? 127 : random.Next(125);
                w[1] |= (uint)index << (7 * j);
                w[2 + j / 2] |= (uint)random.Next(1 << 14) << (14 * (j & 1));
                uint rank = (uint)random.Next(4060) << 15 | (uint)random.Next(27405);
                w[4 + j] = (uint)random.Next(16) | rank << 4 | (uint)(pitch0 >> j & 1) << 31;
            }
            w[1] |= (uint)(pitch0 >> 4) << 28;
            w[2] |= (uint)(pitch1 & 15) << 28;
            w[3] |= (uint)(pitch1 >> 4) << 28;
            for (int m = 0; m < 8; m++) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(f * 32 + 4 * m), w[m]);
        }
        return data;
    }

    [TestCase(1, false, "c33bb73cb430a2cc988ec2fd49bfe189338e8bc4418949d83d1d95cbfe1e3376")]
    [TestCase(2, false, "3dd9151cc40d466923555b80c6de0298e55e8a7f2ce4dd39c65891c4ecca10fb")]
    [TestCase(3, false, "a6d271d0a8ff779091756a0f4bf06f45172a3ce11627dccb47a93bb1e0c9442d")]
    [TestCase(1, true, "a8fde2bc91c19477557666b96f2a60ce212ec7c70ae78cd4d58539ae58436b11")]
    [TestCase(2, true, "7a079ef03aba934ca8ac70e5d94edc6403978857f7d8b22e5992480248e90a0e")]
    [TestCase(3, true, "5b267316bd4c5c608689dad6ee3fcfb0ffbbcfc068f64f6c6e015eb581be9fc1")]
    public void Frames_DecodeToPinnedOutput(int frames, bool legacy, string sha256)
    {
        byte[] data = [.. FrameA, .. FrameB, .. FrameC];
        Assert.That(Sha256(DecodeFrames(data[..(32 * frames)], legacy)), Is.EqualTo(sha256));
    }

    [Test]
    public void Frames_MatchTheTraceOfEachStage()
    {
        short[] pcm = DecodeFrames([.. FrameA, .. FrameB]);
        // Frame A, subframe 0: no coefficients yet, so only the postfilter's tilt shapes the pulses 30, -10, -30.
        Assert.That(pcm[..12], Is.EqualTo(new short[] { 26, -13, -25, 4, 0, 0, 0, 0, 0, 0, 0, 0 }));
        Assert.That(pcm[60..72], Is.EqualTo(new short[] { 0, 0, 0, 42, 24, 2, 25, 1, -11, 5, -2, -5 }));
        Assert.That(pcm[120..132], Is.EqualTo(new short[] { -23, -8, -35, -38, -8, -10, -3, 2, 0, -1, -3, 2 }));
        // Frame B, subframes 0 and 3: pitch prediction from frame A's excitation.
        Assert.That(pcm[240..252], Is.EqualTo(new short[] { 115, 96, -57, 186, 102, -61, 91, 2, 60, 45, -35, 52 }));
        Assert.That(pcm[420..432], Is.EqualTo(new short[] { 64, -11, -16, 78, 12, -13, 16, 4, 9, -24, -12, -6 }));
    }

    [Test]
    public void WaveFile_DecodesToTheFactLength()
    {
        byte[] data = [.. FrameA, .. FrameB, .. FrameC, 1, 2, 3];
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(File(data, fact: 700)));
        Assert.Multiple(() =>
        {
            Assert.That(decoder.SampleRate, Is.EqualTo(8000));
            Assert.That(decoder.Channels, Is.EqualTo(1));
            Assert.That(decoder.TotalFrames, Is.EqualTo(700));
        });
        float[] all = WavAdpcmTests.DecodeAll(decoder);
        short[] expected = DecodeFrames([.. FrameA, .. FrameB, .. FrameC]);
        Assert.That(all, Has.Length.EqualTo(700));
        WavAdpcmTests.AssertMatches(all, expected);
    }

    [Test]
    public void WaveFile_WithoutFactRunsToTheLastWholeFrame()
    {
        byte[] data = [.. FrameA, .. FrameB, 1, 2, 3, 4, 5];
        using WavDecoder decoder = WavDecoder.Open(new ForwardOnlyStream(File(data, fact: uint.MaxValue)));
        Assert.That(WavAdpcmTests.DecodeAll(decoder), Has.Length.EqualTo(480));
    }

    // A frame with a pulse rank or pitch delay out of range plays as silence and leaves the state alone, so the next frame decodes as if it
    // were not there.
    [TestCase("first-half rank")]
    [TestCase("second-half rank")]
    [TestCase("pitch delay")]
    public void DamagedFrame_PlaysAsSilenceAndKeepsTheState(string field)
    {
        byte[] damaged = (byte[])FrameA.Clone();
        Span<byte> word1 = damaged.AsSpan(4), word4 = damaged.AsSpan(16);
        switch (field)
        {
            case "first-half rank":
                BinaryPrimitives.WriteUInt32LittleEndian(word4, BinaryPrimitives.ReadUInt32LittleEndian(word4) & 0x8000000Fu | 4060u << 19);
                break;
            case "second-half rank":
                BinaryPrimitives.WriteUInt32LittleEndian(word4, BinaryPrimitives.ReadUInt32LittleEndian(word4) & 0x8000000Fu | 27405u << 4);
                break;
            default:
                // The first half's coarse pitch 255 (its high nibble in word 1, a low bit atop each of words 4 to 7) and index 124: delay 277.
                BinaryPrimitives.WriteUInt32LittleEndian(word1, BinaryPrimitives.ReadUInt32LittleEndian(word1) & ~0xF000007Fu | 0xF0000000u | 124u);
                for (int j = 0; j < 4; j++) damaged[16 + 4 * j + 3] |= 0x80;
                break;
        }

        short[] withDamage = DecodeFrames([.. FrameA, .. damaged, .. FrameB]);
        short[] without = DecodeFrames([.. FrameA, .. FrameB]);
        Assert.Multiple(() =>
        {
            Assert.That(withDamage[240..480], Is.All.Zero);
            Assert.That(withDamage[480..], Is.EqualTo(without[240..]));
        });
    }

    [Test]
    public void Seek_ResumesFromSavedStatesExactly()
    {
        byte[] file = File(RandomFrames(1500, 20261219));
        using WavDecoder straight = WavDecoder.Open(new MemoryStream(file));
        float[] all = WavAdpcmTests.DecodeAll(straight);
        Assert.That(all, Has.Length.EqualTo(1500 * 240));
        short[] reference = [.. all.Select(s => (short)(s * 32768f))];

        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(file));
        float[] buffer = new float[1000];
        // Forward and backward, before and after the first saved states (one every 512 frames), and straight into a never-decoded stretch.
        foreach (long target in new long[] { 300_000, 5, 122_880, 122_879, 240_000, 359_000, 1 })
        {
            Assert.That(decoder.Seek(target), Is.True);
            int got = decoder.Read(buffer, buffer.Length);
            WavAdpcmTests.AssertMatches(buffer[..got], reference, (int)target);
        }
    }

    [Test]
    public void Decoding_AllocatesNothing()
    {
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(File(RandomFrames(600, 7))));
        float[] buffer = new float[512];
        decoder.Read(buffer, 512);
        long before = GC.GetAllocatedBytesForCurrentThread();
        while (decoder.Read(buffer, 512) > 0) { }
        decoder.Seek(100_000);
        decoder.Read(buffer, 512);
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    [TestCase(2, 32, 1, 240)]
    [TestCase(1, 64, 1, 240)]
    [TestCase(1, 32, 2, 240)]
    [TestCase(1, 32, 1, 480)]
    public void UnsupportedLayouts_AreRefused(int channels, int align, int revision, int samplesPerBlock)
    {
        byte[] file = File(FrameA, channels: channels, align: align, revision: revision, samplesPerBlock: samplesPerBlock);
        Assert.Throws<NotSupportedException>(() => WavDecoder.Open(new MemoryStream(file)));
    }

    // FFmpeg's decoder is bit-exact with one of the two arithmetics: older releases (6.1, for one) the legacy one, newer ones the Windows decoder's.
    [Test]
    public void RandomFrames_MatchFFmpegBitForBit()
    {
        byte[] data = RandomFrames(200, 1234);
        short[]? ffmpeg = FFmpegPcm.Decode(File(data), ".wav");
        if (ffmpeg is null) Assert.Ignore("ffmpeg is not installed.");
        short[] windows = DecodeFrames(data);
        short[] legacy = DecodeFrames(data, legacy: true);
        Assert.That(ffmpeg, Is.EqualTo(legacy).Or.EqualTo(windows));
    }
}
