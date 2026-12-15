namespace Aibell.Audio.Aac.Tests;

/// <summary>
/// AAC in LOAS/LATM (ISO/IEC 14496-3 subclause 1.7): FFmpeg's remuxes of ADTS fixtures (tests/fixtures/latm), and streams built here from the
/// same access units with the syntax FFmpeg does not write.
/// </summary>
[TestFixture]
public sealed class LoasAacDecoderTests
{
    private static string Fixture(string folder, string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", folder, name);

    private static float[] DecodeAll(IAudioDecoder decoder, int chunk = 1000)
    {
        List<float> all = [];
        float[] buffer = new float[chunk * decoder.Channels];
        int got;
        while ((got = decoder.Read(buffer, chunk)) > 0) all.AddRange(buffer.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    private static float[] Adts(string folder, string name, out AdtsAacDecoder decoder)
    {
        decoder = AdtsAacDecoder.Open(File.OpenRead(Fixture(folder, name)));
        return DecodeAll(decoder);
    }

    [TestCase("aac", "ms_22k_stereo", "ms_22k_stereo")]
    [TestCase("aac", "ms_22k_stereo", "ms_22k_stereo_smc1")]
    [TestCase("aac-he", "noise_44k_ps", "noise_44k_ps")]
    [TestCase("aac-pce", "config_40", "config_40")]
    public void FfmpegLatm_DecodesLikeItsAdtsSource(string folder, string source, string name)
    {
        float[] expected = Adts(folder, source + ".aac", out AdtsAacDecoder adts);
        using (adts)
        using (LoasAacDecoder loas = LoasAacDecoder.Open(File.OpenRead(Fixture("latm", name + ".latm"))))
        {
            Assert.That((loas.SampleRate, loas.Channels, loas.ChannelMask, loas.TotalFrames), Is.EqualTo((adts.SampleRate, adts.Channels, adts.ChannelMask, adts.TotalFrames)));
            Assert.That(loas.SkippedBytes, Is.Zero);
            Assert.That(DecodeAll(loas, 777), Is.EqualTo(expected));
        }
    }

    [TestCase("aac-pce", "config_40")]
    [TestCase("aac", "ms_22k_stereo")]
    public void Seek_LandsWhereTheAdtsDecoderLands(string folder, string name)
    {
        // The same access units through the same packet decoder: every seek gives what seeking the ADTS file gives.
        using LoasAacDecoder decoder = LoasAacDecoder.Open(File.OpenRead(Fixture("latm", name + ".latm")));
        using AdtsAacDecoder adts = AdtsAacDecoder.Open(File.OpenRead(Fixture(folder, name + ".aac")));
        int channels = decoder.Channels;
        float[] block = new float[300 * channels];
        float[] expected = new float[300 * channels];
        foreach (long target in new long[] { 0, 1, 1023, 1024, 3000, decoder.TotalFrames - 300, 2047 })
        {
            Assert.That(decoder.Seek(target), Is.True);
            Assert.That(adts.Seek(target), Is.True);
            Assert.That(decoder.Read(block, 300), Is.EqualTo(adts.Read(expected, 300)));
            Assert.That(block, Is.EqualTo(expected), $"frame {target}");
        }
        Assert.That(decoder.Seek(decoder.TotalFrames + 1), Is.False);
    }

    [Test]
    public void Sniff_RecognisesLoas_AndNotAdts()
    {
        byte[] loas = File.ReadAllBytes(Fixture("latm", "ms_22k_stereo.latm"));
        Assert.That(LoasAacDecoder.Sniff(loas), Is.True);
        Assert.That(LoasAacDecoder.Sniff(File.ReadAllBytes(Fixture("aac", "ms_22k_stereo.aac"))), Is.False);
        Assert.That(AdtsAacDecoder.Sniff(loas), Is.False);
        // A first frame whose successor is not a frame.
        byte[] broken = [.. loas];
        int next = 3 + ((broken[1] & 0x1F) << 8 | broken[2]);
        broken[next] = 0;
        Assert.That(LoasAacDecoder.Sniff(broken), Is.False);
    }

    // ---- Streams built here ----

    // The access units of an ADTS fixture, with its AudioSpecificConfig (2 bytes).
    private static (List<byte[]> Units, byte[] Config) Units(string folder, string name)
    {
        byte[] file = File.ReadAllBytes(Fixture(folder, name));
        AdtsFrameReader reader = new();
        List<byte[]> units = [];
        AdtsHeader first = default;
        file.CopyTo(reader.GetWriteBuffer());
        reader.Advance(file.Length);
        reader.Complete();
        while (reader.TryRead(out AdtsHeader header, out ReadOnlySpan<byte> payload))
        {
            if (units.Count == 0) first = header;
            units.Add(payload.ToArray());
        }
        int bits = first.ObjectType << 11 | first.SamplingIndex << 7 | first.ChannelConfiguration << 3;
        return (units, [(byte)(bits >> 8), (byte)bits]);
    }

    private sealed class BitWriter
    {
        private readonly List<bool> bits = [];

        public int Count => bits.Count;

        public BitWriter Put(long value, int count)
        {
            for (int i = count - 1; i >= 0; i--) bits.Add((value >> i & 1) != 0);
            return this;
        }

        public BitWriter Bytes(byte[] data, int bitCount = -1)
        {
            int count = bitCount < 0 ? data.Length * 8 : bitCount;
            for (int i = 0; i < count; i++) bits.Add((data[i >> 3] >> (7 - (i & 7)) & 1) != 0);
            return this;
        }

        public byte[] ToArray()
        {
            byte[] result = new byte[(bits.Count + 7) / 8];
            for (int i = 0; i < bits.Count; i++)
            {
                if (bits[i]) result[i >> 3] |= (byte)(0x80 >> (i & 7));
            }
            return result;
        }
    }

    private sealed record Mux(int Version = 0, int SubFrames = 0, int FrameLengthType = 0, int FixedLength = 0, long OtherBits = 0, bool Crc = false,
        int Programs = 0, int VersionA = 0, int AscFill = 0);

    // StreamMuxConfig() (Table 1.42) for one program and layer.
    private static void StreamMuxConfig(BitWriter w, Mux mux, byte[] config, int configBits = 16)
    {
        w.Put(mux.Version, 1);
        if (mux.Version == 1) w.Put(mux.VersionA, 1);
        if (mux.Version == 1) w.Put(0, 2).Put(0xFF, 8); // taraBufferFullness, one byte
        w.Put(1, 1).Put(mux.SubFrames, 6).Put(mux.Programs, 4).Put(0, 3);
        if (mux.Version == 1)
        {
            int length = configBits + mux.AscFill;
            w.Put(1, 2).Put(length, 16); // ascLen
            w.Bytes(config, configBits).Put(0, mux.AscFill);
        }
        else w.Bytes(config, configBits);
        w.Put(mux.FrameLengthType, 3);
        if (mux.FrameLengthType == 0) w.Put(0xFF, 8);
        else w.Put(mux.FixedLength - 20, 9);
        w.Put(mux.OtherBits > 0 ? 1 : 0, 1);
        if (mux.OtherBits > 0)
        {
            if (mux.Version == 1) w.Put(1, 2).Put(mux.OtherBits, 16);
            else w.Put(0, 1).Put(mux.OtherBits, 8);
        }
        w.Put(mux.Crc ? 1 : 0, 1);
        if (mux.Crc) w.Put(0x5A, 8);
    }

    // One LOAS frame (Table 1.36) around an AudioMuxElement(1) carrying `units`, with or without a StreamMuxConfig.
    private static byte[] Frame(Mux mux, byte[] config, IEnumerable<byte[]> units, bool withConfig)
    {
        BitWriter w = new();
        w.Put(withConfig ? 0 : 1, 1);
        if (withConfig) StreamMuxConfig(w, mux, config);
        foreach (byte[] unit in units)
        {
            if (mux.FrameLengthType == 0)
            {
                int left = unit.Length;
                while (left >= 255)
                {
                    w.Put(255, 8);
                    left -= 255;
                }
                w.Put(left, 8);
            }
            w.Bytes(unit);
        }
        w.Put(0, (int)mux.OtherBits);
        byte[] element = w.ToArray();
        return [0x56, (byte)(0xE0 | element.Length >> 8), (byte)element.Length, .. element];
    }

    private static byte[] Stream(Mux mux, string folder, string name, int configEvery = 3, Func<List<byte[]>, List<byte[]>>? shape = null)
    {
        (List<byte[]> units, byte[] config) = Units(folder, name);
        if (mux.FrameLengthType == 1) units = [.. units.Select(u => u.Concat(new byte[mux.FixedLength - u.Length]).ToArray())];
        List<byte[]> frames = [];
        int per = mux.SubFrames + 1;
        for (int i = 0, n = 0; i + per <= units.Count; i += per, n++) frames.Add(Frame(mux, config, units.Skip(i).Take(per), n % configEvery == 0));
        if (shape is not null) frames = shape(frames);
        return [.. frames.SelectMany(f => f)];
    }

    private static float[] Decode(byte[] file, out LoasAacDecoder decoder)
    {
        decoder = LoasAacDecoder.Open(new MemoryStream(file));
        return DecodeAll(decoder);
    }

    [TestCase(0, 0, 0, 0, false, 0)]
    [TestCase(1, 0, 0, 0, true, 5)]
    [TestCase(0, 1, 0, 0, false, 0)]
    [TestCase(1, 3, 0, 24, true, 0)]
    [TestCase(0, 0, 0, 13, true, 0)]
    public void BuiltStreams_DecodeLikeTheAdtsSource(int version, int subFrames, int frameLengthType, int otherBits, bool crc, int ascFill)
    {
        Mux mux = new(version, subFrames, frameLengthType, OtherBits: otherBits, Crc: crc, AscFill: ascFill);
        float[] expected = Adts("aac", "ms_22k_stereo.aac", out AdtsAacDecoder adts);
        int units = (int)(adts.TotalFrames / 1024);
        adts.Dispose();
        int used = units / (subFrames + 1) * (subFrames + 1);
        float[] decoded = Decode(Stream(mux, "aac", "ms_22k_stereo.aac"), out LoasAacDecoder decoder);
        using (decoder)
        {
            Assert.That(decoder.TotalFrames, Is.EqualTo(used * 1024L));
            Assert.That(decoded, Is.EqualTo(expected[..decoded.Length]));
        }
    }

    [Test]
    public void FixedFrameLength_PayloadsArePaddedToIt()
    {
        (List<byte[]> units, _) = Units("aac", "ms_22k_stereo.aac");
        Mux mux = new(FrameLengthType: 1, FixedLength: units.Max(u => u.Length) + 3);
        float[] expected = Adts("aac", "ms_22k_stereo.aac", out AdtsAacDecoder adts);
        adts.Dispose();
        float[] decoded = Decode(Stream(mux, "aac", "ms_22k_stereo.aac"), out LoasAacDecoder decoder);
        decoder.Dispose();
        Assert.That(decoded, Is.EqualTo(expected));
    }

    [Test]
    public void LongPayloads_UseTheLengthEscape()
    {
        // HE-AAC v2 payloads; padded past 255 bytes so their lengths need the escape value.
        (List<byte[]> units, byte[] config) = Units("aac-he", "noise_44k_ps.aac");
        byte[] file = [.. units.Select((u, i) => Frame(new Mux(), config, [[.. u, .. new byte[300]]], i == 0)).SelectMany(f => f)];
        float[] expected = Adts("aac-he", "noise_44k_ps.aac", out AdtsAacDecoder adts);
        adts.Dispose();
        float[] decoded = Decode(file, out LoasAacDecoder decoder);
        decoder.Dispose();
        Assert.That(decoded, Is.EqualTo(expected));
    }

    [Test]
    public void JunkBetweenFrames_AndAStreamJoinedMidWay_AreSkipped()
    {
        // A syncword with a valid-looking element (one access unit of one byte) that no frame follows, then stray bytes.
        byte[] junk = [0x56, 0xE0, 0x03, 0x80, 0xFF, 0x80, 1, 2, 3, 0x56];
        (List<byte[]> units, byte[] config) = Units("aac", "ms_22k_stereo.aac");
        // Two elements without a configuration come first (joined mid-way); then junk between every two frames.
        List<byte[]> frames = [Frame(new Mux(), config, [units[0]], false), Frame(new Mux(), config, [units[1]], false)];
        for (int i = 2; i < units.Count; i++)
        {
            frames.Add(Frame(new Mux(), config, [units[i]], i == 2));
            if (i % 2 == 0) frames.Add(junk);
        }
        byte[] file = [.. junk, .. frames.SelectMany(f => f)];
        float[] decoded = Decode(file, out LoasAacDecoder decoder);
        using (decoder)
        {
            Assert.That(decoder.TotalFrames, Is.EqualTo((units.Count - 2) * 1024L));
            Assert.That(decoder.SkippedBytes, Is.GreaterThan(junk.Length * (units.Count / 2 - 1)));
        }
        Assert.That(decoded.Length, Is.EqualTo((units.Count - 2) * 1024 * 2));
    }

    [Test]
    public void ADamagedElement_IsSkipped()
    {
        (List<byte[]> units, byte[] config) = Units("aac", "ms_22k_stereo.aac");
        List<byte[]> frames = [.. units.Select((u, i) => Frame(new Mux(), config, [u], i == 0))];
        // The third element (no configuration: useSameStreamMux, then the length) claims 255 + 255 + 254 bytes, more than it holds.
        frames[2][3] = frames[2][4] = frames[2][5] = 0xFF;
        frames[2][6] &= 0x7F;
        float[] decoded = Decode([.. frames.SelectMany(f => f)], out LoasAacDecoder decoder);
        using (decoder)
        {
            Assert.That(decoder.TotalFrames, Is.EqualTo((units.Count - 1) * 1024L));
            Assert.That(decoder.SkippedBytes, Is.EqualTo(frames[2].Length));
        }
        Assert.That(decoded, Has.Length.EqualTo((units.Count - 1) * 1024 * 2));
    }

    [Test]
    public void UnsupportedMultiplexes_AreRefused()
    {
        Assert.Throws<NotSupportedException>(() => LoasAacDecoder.Open(new MemoryStream(Stream(new Mux(Programs: 1), "aac", "ms_22k_stereo.aac"))));
        Assert.Throws<NotSupportedException>(() => LoasAacDecoder.Open(new MemoryStream(Stream(new Mux(Version: 1, VersionA: 1), "aac", "ms_22k_stereo.aac"))));
        Assert.Throws<NotSupportedException>(() => LoasAacDecoder.Open(new MemoryStream(Stream(new Mux(FrameLengthType: 3, FixedLength: 20), "aac", "ms_22k_stereo.aac"))));
        // A configuration that changes part-way (another sampling rate index).
        (List<byte[]> units, byte[] config) = Units("aac", "ms_22k_stereo.aac");
        byte[] other = [config[0], (byte)(config[1] ^ 0x80)];
        byte[] changing = [.. Frame(new Mux(), config, [units[0]], true), .. Frame(new Mux(), other, [units[1]], true)];
        Assert.Throws<NotSupportedException>(() => LoasAacDecoder.Open(new MemoryStream(changing)));
        Assert.Throws<NotSupportedException>(() => LoasAacDecoder.Open(new NonSeekable(changing)));
        Assert.Throws<InvalidDataException>(() => LoasAacDecoder.Open(new MemoryStream(File.ReadAllBytes(Fixture("aac", "ms_22k_stereo.aac")))));
    }

    [Test]
    public void LatmParser_RealignsBits()
    {
        byte[] source = [0b1010_1100, 0b0101_1111, 0b1000_0001];
        Assert.That(LatmParser.Realign(source, 3, 13), Is.EqualTo(new byte[] { 0b0110_0010, 0b1111_1000 }));
        Assert.That(LatmParser.Realign(source, 0, 24), Is.EqualTo(source));
    }

    private sealed class NonSeekable(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}
