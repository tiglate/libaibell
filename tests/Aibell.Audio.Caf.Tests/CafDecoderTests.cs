using System.Buffers.Binary;
using System.IO.Compression;
using Aibell.Audio.Aac;
using Aibell.Audio.Aiff;
using Aibell.Audio.Alac;
using Aibell.Audio.Mp3;

namespace Aibell.Audio.Caf.Tests;

public class CafDecoderTests
{
    private static string Path(string name) => System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", name);

    private static float[] DecodeAll(IAudioDecoder decoder)
    {
        List<float> all = [];
        float[] block = new float[decoder.Channels * 1000];
        int got;
        while ((got = decoder.Read(block, 1000)) > 0) all.AddRange(block.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    // The generator's reference: interleaved little-endian 32-bit integers holding the samples shifted up to 32 bits.
    private static float[] Reference(string name)
    {
        using GZipStream gzip = new(File.OpenRead(Path("caf/" + name + ".pcm.gz")), CompressionMode.Decompress);
        using MemoryStream raw = new();
        gzip.CopyTo(raw);
        byte[] bytes = raw.ToArray();
        float[] samples = new float[bytes.Length / 4];
        for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i * 4)) / 2147483648f;
        return samples;
    }

    [TestCase("s16be_stereo_44k", "s16_stereo_44k", 44100, 2)]
    [TestCase("s16le_stereo_44k", "s16_stereo_44k", 44100, 2)]
    [TestCase("s32be_stereo_48k", "s32_stereo_48k", 48000, 2)]
    [TestCase("f32le_stereo_44k", "f_stereo_44k", 44100, 2)]
    [TestCase("f64be_stereo_44k", "f_stereo_44k", 44100, 2)]
    [TestCase("s24le_6ch_48k", "s24_6ch_48k", 48000, 6)]
    public void LinearPcm_ReproducesTheSourceBitForBit(string name, string source, int rate, int channels)
    {
        using CafTrack decoder = CafDecoder.Open(File.OpenRead(Path("caf/" + name + ".caf")));
        float[] reference = Reference(source);
        Assert.Multiple(() =>
        {
            Assert.That((decoder.SampleRate, decoder.Channels), Is.EqualTo((rate, channels)));
            Assert.That(decoder.TotalFrames * channels, Is.EqualTo(reference.Length));
        });
        Assert.That(DecodeAll(decoder), Is.EqualTo(reference));
    }

    [Test]
    public void FFmpegs51Layout_GivesTheWaveMask()
    {
        // FFmpeg writes the tag MPEG_5_1_A (L R C LFE Ls Rs): WAVE order already, with the surrounds at the back.
        using CafTrack decoder = CafDecoder.Open(File.OpenRead(Path("caf/s24le_6ch_48k.caf")));
        Assert.That(decoder.ChannelMask, Is.EqualTo(0x3F));
        using CafTrack stereo = CafDecoder.Open(File.OpenRead(Path("caf/s16le_stereo_44k.caf")));
        Assert.That(stereo.ChannelMask, Is.EqualTo(0x3));
    }

    [TestCase("ulaw")]
    [TestCase("alaw")]
    [TestCase("ima4")]
    public void CompandedAndAdpcmAudio_DecodesAsInAiffC(string codec)
    {
        using CafTrack caf = CafDecoder.Open(File.OpenRead(Path($"caf/{codec}_stereo_44k.caf")));
        using AiffDecoder aiff = AiffDecoder.Open(File.OpenRead(Path($"caf/{codec}_stereo_44k.aifc")));
        float[] decoded = DecodeAll(caf);
        Assert.That(decoded, Is.EqualTo(DecodeAll(aiff)));
        // And close to the signal that was encoded.
        float[] source = Reference("s16_stereo_44k");
        double error = 0;
        for (int i = 0; i < Math.Min(source.Length, decoded.Length); i++) error += (decoded[i] - source[i]) * (decoded[i] - source[i]);
        Assert.That(Math.Sqrt(error / source.Length), Is.LessThan(0.02));
    }

    [Test]
    public void MpegPacketTable_TrimsAStreamWithoutItsOwnGaplessHeader()
    {
        // The CAF's packets, with 576 priming and 100 remainder frames added to its packet table.
        byte[] mp3 = File.ReadAllBytes(Path("caf/mp3_stereo_44k.mp3"));
        float[] expected;
        long frames;
        using (Mp3Decoder bare = Mp3Decoder.Open(new MemoryStream(mp3)))
        {
            frames = bare.TotalFrames;
            expected = DecodeAll(bare);
        }
        byte[] original = File.ReadAllBytes(Path("caf/mp3_stereo_44k.caf"));
        int pakt = original.AsSpan().IndexOf("pakt"u8) + 12;
        BinaryPrimitives.WriteInt64BigEndian(original.AsSpan(pakt + 8), frames - 676);
        BinaryPrimitives.WriteInt32BigEndian(original.AsSpan(pakt + 16), 576);
        BinaryPrimitives.WriteInt32BigEndian(original.AsSpan(pakt + 20), 100);
        using CafTrack trimmed = CafDecoder.Open(new MemoryStream(original));
        Assert.That(trimmed.TotalFrames, Is.EqualTo(frames - 676));
        Assert.That(DecodeAll(trimmed), Is.EqualTo(expected[(576 * 2)..^(100 * 2)]));
    }

    [TestCase("mp2")]
    [TestCase("mp3")]
    public void MpegAudio_DecodesAsTheBareStream(string codec)
    {
        using CafTrack caf = CafDecoder.Open(File.OpenRead(Path($"caf/{codec}_stereo_44k.caf")));
        using Mp3Decoder bare = Mp3Decoder.Open(File.OpenRead(Path($"caf/{codec}_stereo_44k.{codec}")));
        Assert.That(caf.TotalFrames, Is.EqualTo(bare.TotalFrames));
        Assert.That(DecodeAll(caf), Is.EqualTo(DecodeAll(bare)));
    }

    [Test]
    public void AppleLossless_IsHandedToTheAlacDecoder()
    {
        using CafTrack caf = CafDecoder.Open(File.OpenRead(Path("alac/s16_mono_8k.caf")));
        using AlacDecoder alac = AlacDecoder.Open(File.OpenRead(Path("alac/s16_mono_8k.caf")));
        Assert.That(caf.TotalFrames, Is.EqualTo(alac.TotalFrames));
        Assert.That(DecodeAll(caf), Is.EqualTo(DecodeAll(alac)));
    }

    // ---- AAC, built from the frames of an ADTS file --------------------------------------------------------------------------------------

    private static (byte[] Config, List<byte[]> Packets) ReadAdts(string name)
    {
        byte[] adts = File.ReadAllBytes(Path("aac/" + name));
        List<byte[]> packets = [];
        byte[] config = [];
        for (int at = 0; at + 7 <= adts.Length;)
        {
            int length = (adts[at + 3] & 3) << 11 | adts[at + 4] << 3 | adts[at + 5] >> 5;
            int header = (adts[at + 1] & 1) != 0 ? 7 : 9;
            if (config.Length == 0)
            {
                int objectType = (adts[at + 2] >> 6) + 1, rateIndex = adts[at + 2] >> 2 & 15, channels = (adts[at + 2] & 1) << 2 | adts[at + 3] >> 6;
                int asc = objectType << 11 | rateIndex << 7 | channels << 3;
                config = [(byte)(asc >> 8), (byte)asc];
            }
            packets.Add(adts[(at + header)..(at + length)]);
            at += length;
        }
        return (config, packets);
    }

    // The contents of an 'esds' box: version and flags, then the ES descriptor with its decoder configuration.
    private static byte[] EsdsContents(byte[] config)
    {
        byte[] decoderConfig = [0x04, (byte)(13 + 2 + config.Length), 0x40, 0x15, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x05, (byte)config.Length, .. config];
        byte[] es = [0x03, (byte)(3 + decoderConfig.Length), 0, 1, 0, .. decoderConfig];
        return [0, 0, 0, 0, .. es];
    }

    private static byte[] AacCaf(byte[] cookie, List<byte[]> packets, int priming, int remainder)
    {
        long total = packets.Count * 1024L;
        return new CafBuilder()
            .Desc("aac ", 22050, 2, 0, 1024, 2, 0)
            .Chunk("kuki", cookie)
            .PacketTable(packets.Count, total - priming - remainder, priming, remainder, packets.Select(p => (long)p.Length))
            .Data(packets.SelectMany(p => p).ToArray())
            .ToArray();
    }

    [Test]
    public void Aac_DecodesAsTheAdtsStream_AndTrimsThePacketTable()
    {
        (byte[] config, List<byte[]> packets) = ReadAdts("ms_22k_stereo.aac");
        float[] expected;
        using (AdtsAacDecoder adts = AdtsAacDecoder.Open(File.OpenRead(Path("aac/ms_22k_stereo.aac"))))
        {
            expected = DecodeAll(adts);
        }
        using (CafTrack whole = CafDecoder.Open(new MemoryStream(AacCaf(EsdsContents(config), packets, 0, 0))))
        {
            Assert.That(DecodeAll(whole), Is.EqualTo(expected));
        }
        using CafTrack trimmed = CafDecoder.Open(new MemoryStream(AacCaf(EsdsContents(config), packets, 1024, 300)));
        Assert.That(trimmed.TotalFrames, Is.EqualTo(packets.Count * 1024L - 1324));
        Assert.That(DecodeAll(trimmed), Is.EqualTo(expected[(1024 * 2)..^(300 * 2)]));
    }

    [Test]
    public void AacCookie_IsAlsoReadBareOrAsAWholeBox()
    {
        (byte[] config, List<byte[]> packets) = ReadAdts("ms_22k_stereo.aac");
        byte[] contents = EsdsContents(config);
        byte[] box = [0, 0, 0, (byte)(8 + contents.Length), .. "esds"u8.ToArray(), .. contents];
        foreach (byte[] cookie in new[] { contents[4..], box })
        {
            using CafTrack decoder = CafDecoder.Open(new MemoryStream(AacCaf(cookie, packets, 0, 0)));
            Assert.That((decoder.SampleRate, decoder.Channels), Is.EqualTo((22050, 2)));
            Assert.That(DecodeAll(decoder), Has.Length.EqualTo(packets.Count * 1024 * 2));
        }
        Assert.Throws<InvalidDataException>(() => CafDecoder.Open(new MemoryStream(AacCaf([1, 2, 3], packets, 0, 0))));
    }

    // ---- Built files: layouts, trimming, sample formats ----------------------------------------------------------------------------------

    // Linear PCM, 16-bit big-endian, where channel c of frame f holds (c + 1) * 1000 + f.
    private static CafBuilder Pcm16(int channels, int frames, Action<CafBuilder>? extra = null)
    {
        byte[] audio = new byte[frames * channels * 2];
        for (int f = 0; f < frames; f++)
        {
            for (int c = 0; c < channels; c++) BinaryPrimitives.WriteInt16BigEndian(audio.AsSpan((f * channels + c) * 2), (short)((c + 1) * 1000 + f));
        }
        CafBuilder builder = new CafBuilder().Desc("lpcm", 44100, 0, channels * 2, 1, channels, 16);
        extra?.Invoke(builder);
        return builder.Data(audio);
    }

    // The stored channel each output channel comes from, read off the first frame.
    private static int[] Sources(CafTrack decoder)
    {
        float[] frame = new float[decoder.Channels];
        Assert.That(decoder.Read(frame, 1), Is.EqualTo(1));
        return [.. frame.Select(v => (int)Math.Round(v * 32768) / 1000 - 1)];
    }

    private const uint Tag = 1u << 16;

    [TestCase(124u << 16 | 6, 0x3F, new[] { 1, 2, 0, 5, 3, 4 })] // MPEG_5_1_D: C L R Ls Rs LFE
    [TestCase(122u << 16 | 6, 0x3F, new[] { 0, 1, 4, 5, 2, 3 })] // MPEG_5_1_B: L R Ls Rs C LFE
    [TestCase(128u << 16 | 8, 0x63F, new[] { 0, 1, 2, 3, 6, 7, 4, 5 })] // MPEG_7_1_C: L R C LFE Ls Rs Rls Rrs; the rear pair goes to the back
    [TestCase(189u << 16 | 8, 0x63F, new[] { 0, 1, 2, 3, 4, 5, 6, 7 })] // WAVE_7_1: L R C LFE Rls Rrs Ls Rs
    [TestCase(114u << 16 | 3, 0x7, new[] { 1, 2, 0 })] // MPEG_3_0_B: C L R
    [TestCase(100u << 16 | 1, 0x4, new[] { 0 })] // Mono: front centre
    public void LayoutTags_PutTheChannelsInWaveOrder(uint tag, int mask, int[] sources)
    {
        int channels = (int)(tag & 0xFFFF);
        using CafTrack decoder = CafDecoder.Open(Pcm16(channels, 100, b => b.Layout(tag)).ToStream());
        Assert.That(decoder.ChannelMask, Is.EqualTo(mask));
        Assert.That(Sources(decoder), Is.EqualTo(sources));
    }

    [Test]
    public void ChannelBitmap_IsInWaveOrderAlready()
    {
        // L R C LFE Lsd Rsd: the side surrounds of WAVE 5.1.
        using CafTrack decoder = CafDecoder.Open(Pcm16(6, 100, b => b.Layout(Tag, 0x60F)).ToStream());
        Assert.That(decoder.ChannelMask, Is.EqualTo(0x60F));
        Assert.That(Sources(decoder), Is.EqualTo(new[] { 0, 1, 2, 3, 4, 5 }));
    }

    [Test]
    public void ChannelDescriptions_GiveEachChannelItsSpeaker()
    {
        // Stored as LFE, right, left, centre.
        using CafTrack decoder = CafDecoder.Open(Pcm16(4, 100, b => b.Layout(0, 0, 4, 2, 1, 3)).ToStream());
        Assert.That(decoder.ChannelMask, Is.EqualTo(0xF));
        Assert.That(Sources(decoder), Is.EqualTo(new[] { 2, 1, 3, 0 }));
    }

    [Test]
    public void LayoutsWithoutWaveSpeakers_KeepTheStoredOrder()
    {
        (uint Tag, uint Bitmap, int[] Labels)[] layouts =
        [
            (107u << 16 | 4, 0, []), // Ambisonic B format
            (0, 0, [1, 2, 35, 36]), // wide speakers
            (0, 0, [1, 1, 2, 3]), // the same speaker twice
            (0, 0, [1, 2, 3]), // fewer descriptions than channels
            (113u << 16 | 3, 0, []), // a tag of another channel count
            (Tag, 0x7, []), // a bitmap of another channel count
            (0xFFFF0000 | 4, 0, []), // unknown
        ];
        foreach ((uint tag, uint bitmap, int[] labels) in layouts)
        {
            using CafTrack decoder = CafDecoder.Open(Pcm16(4, 100, b => b.Layout(tag, bitmap, labels)).ToStream());
            Assert.That(decoder.ChannelMask, Is.Zero, $"tag {tag:X}");
            Assert.That(Sources(decoder), Is.EqualTo(new[] { 0, 1, 2, 3 }), $"tag {tag:X}");
        }
    }

    [Test]
    public void PrimingAndRemainderFrames_AreTrimmed_AndSeekingCountsFromThePresentation()
    {
        using CafTrack decoder = CafDecoder.Open(Pcm16(1, 10_000, b => b.PacketTable(0, 9_000, 600, 400)).ToStream());
        Assert.That(decoder.TotalFrames, Is.EqualTo(9_000));
        float[] all = DecodeAll(decoder);
        Assert.That(all, Has.Length.EqualTo(9_000));
        Assert.That((int)Math.Round(all[0] * 32768), Is.EqualTo(1000 + 600));
        Assert.That((int)Math.Round(all[^1] * 32768), Is.EqualTo(1000 + 9_599));
        Assert.That(decoder.Seek(5_000), Is.True);
        float[] one = new float[1];
        decoder.Read(one, 1);
        Assert.That((int)Math.Round(one[0] * 32768), Is.EqualTo(1000 + 5_600));
    }

    [TestCase(1, 8, 2u, new byte[] { 0x80 }, -1f)] // 8-bit signed
    [TestCase(3, 20, 0u, new byte[] { 0x40, 0x00, 0x10 }, 0.5f + 16f / 8388608f)] // 20 bits high-aligned in 3 bytes, big-endian
    [TestCase(4, 24, 2u, new byte[] { 0x00, 0x00, 0x00, 0xC0 }, -0.5f)] // 24 bits high-aligned in 4 bytes, little-endian
    [TestCase(4, 32, 3u, new byte[] { 0x00, 0x00, 0x40, 0x3F }, 0.75f)] // float, little-endian
    public void SampleLayouts_AreReadHighAligned(int bytes, int bits, uint flags, byte[] sample, float expected)
    {
        byte[] file = new CafBuilder().Desc("lpcm", 8000, flags, bytes, 1, 1, bits).Data(sample).ToArray();
        using CafTrack decoder = CafDecoder.Open(new MemoryStream(file));
        float[] value = new float[1];
        Assert.That(decoder.Read(value, 1), Is.EqualTo(1));
        Assert.That(value[0], Is.EqualTo(expected));
    }

    [Test]
    public void Seeking_IsSampleExact()
    {
        using CafTrack reference = CafDecoder.Open(File.OpenRead(Path("caf/s16be_stereo_44k.caf")));
        float[] all = DecodeAll(reference);
        using CafTrack decoder = CafDecoder.Open(File.OpenRead(Path("caf/s16be_stereo_44k.caf")));
        float[] block = new float[2 * 300];
        foreach (long target in new long[] { 0, 1, 4095, 4096, 10_000, decoder.TotalFrames - 10 })
        {
            Assert.That(decoder.Seek(target), Is.True);
            int got = decoder.Read(block, 300);
            Assert.That(block.AsSpan(0, got * 2).ToArray(), Is.EqualTo(all.AsSpan((int)target * 2, got * 2).ToArray()), $"target {target}");
        }
        Assert.That(decoder.Seek(decoder.TotalFrames + 1), Is.False);
    }

    [Test]
    public void Ima4Seeking_LandsOnTheTargetFrame()
    {
        using CafTrack reference = CafDecoder.Open(File.OpenRead(Path("caf/ima4_stereo_44k.caf")));
        float[] all = DecodeAll(reference);
        using CafTrack decoder = CafDecoder.Open(File.OpenRead(Path("caf/ima4_stereo_44k.caf")));
        float[] block = new float[2 * 200];
        foreach (long target in new long[] { 0, 63, 64, 5000, 12_345 })
        {
            Assert.That(decoder.Seek(target), Is.True);
            int got = decoder.Read(block, 200);
            float[] expected = all.AsSpan((int)target * 2, got * 2).ToArray();
            // Only the low predictor bits a packet header does not carry may differ after a seek.
            Assert.That(block.AsSpan(0, got * 2).ToArray(), Is.EqualTo(expected).Within(1e-3f), $"target {target}");
        }
    }

    [Test]
    public void InformationStrings_BecomeTags()
    {
        byte[] file = Pcm16(2, 10, b => b.Info(("title", "Loop"), ("artist", "Nobody"), ("track number", "3/9"))).ToArray();
        using CafTrack decoder = CafDecoder.Open(new MemoryStream(file));
        AudioTags tags = ((IAudioTagSource)decoder).Tags;
        Assert.Multiple(() =>
        {
            Assert.That(tags.Title, Is.EqualTo("Loop"));
            Assert.That(tags.Artists, Is.EqualTo(new[] { "Nobody" }));
            Assert.That((tags.TrackNumber, tags.TrackTotal), Is.EqualTo((3, 9)));
        });
    }

    [Test]
    public void ADataChunkOfUnknownSize_RunsToTheEnd_AndACutFrameIsLeftOut()
    {
        byte[] audio = new byte[4 * 50 + 3];
        byte[] file = new CafBuilder().Desc("lpcm", 44100, 0, 4, 1, 2, 16).Data(audio, unknownSize: true).ToArray();
        using CafTrack decoder = CafDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.TotalFrames, Is.EqualTo(50));
    }

    [Test]
    public void UnsupportedFormatsAndStreams_AreRefused()
    {
        foreach (string format in new[] { "MAC3", "MAC6", "ac-3" })
        {
            byte[] file = new CafBuilder().Desc(format, 48000, 0, 0, 960, 2, 0).Data(new byte[100]).ToArray();
            Assert.Throws<NotSupportedException>(() => CafDecoder.Open(new MemoryStream(file)), format);
        }
        byte[] wide = new CafBuilder().Desc("lpcm", 44100, 0, 10, 1, 2, 40).Data(new byte[100]).ToArray();
        Assert.Throws<NotSupportedException>(() => CafDecoder.Open(new MemoryStream(wide)));
        byte[] odd = new CafBuilder().Desc("lpcm", 44100, 0, 3, 1, 2, 8).Data(new byte[100]).ToArray();
        Assert.Throws<InvalidDataException>(() => CafDecoder.Open(new MemoryStream(odd)));
        Assert.Throws<InvalidDataException>(() => CafDecoder.Open(new MemoryStream(new byte[64])));
        Assert.Throws<NotSupportedException>(() => CafDecoder.Open(new ForwardOnlyStream(File.ReadAllBytes(Path("caf/s16le_stereo_44k.caf")))));
        Assert.Throws<ArgumentNullException>(() => CafDecoder.Open(null!));
    }

    [Test]
    public void Sniff_RecognizesCafVersion1()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CafDecoder.Sniff(File.ReadAllBytes(Path("caf/s16le_stereo_44k.caf"))), Is.True);
            Assert.That(CafDecoder.Sniff("caff\0\x02\0\0"u8), Is.False);
            Assert.That(CafDecoder.Sniff("RIFF"u8), Is.False);
        });
    }

    [TestCase("s16le_stereo_44k")]
    [TestCase("ima4_stereo_44k")]
    [TestCase("ulaw_stereo_44k")]
    [TestCase("mp3_stereo_44k")]
    [TestCase("aac")]
    [Retry(3)]
    public void Decoding_AllocatesNothingOnceRunning(string name)
    {
        Stream file;
        if (name == "aac")
        {
            (byte[] config, List<byte[]> packets) = ReadAdts("ms_22k_stereo.aac");
            file = new MemoryStream(AacCaf(EsdsContents(config), packets, 1024, 300));
        }
        else
        {
            file = File.OpenRead(Path("caf/" + name + ".caf"));
        }
        using CafTrack decoder = CafDecoder.Open(file);
        float[] block = new float[2 * 512];
        decoder.Read(block, 512);
        long before = GC.GetAllocatedBytesForCurrentThread();
        while (decoder.Read(block, 512) > 0) { }
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    private sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}
