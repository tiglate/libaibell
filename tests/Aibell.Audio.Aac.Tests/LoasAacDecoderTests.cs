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

    // FFmpeg's remuxes one after another: each starts with its own StreamMuxConfig, so the stream changes its configuration three times
    // (22.05 kHz stereo; 4.0; HE-AAC v2, 44.1 kHz stereo; 22.05 kHz stereo again, sent in every element).
    private static readonly string[] Chain = ["ms_22k_stereo", "config_40", "noise_44k_ps", "ms_22k_stereo_smc1"];

    private static byte[] Chained() => [.. Chain.SelectMany(name => File.ReadAllBytes(Fixture("latm", name + ".latm")))];

    private static (int Rate, int Channels, float[] Samples) Alone(string name)
    {
        using LoasAacDecoder decoder = LoasAacDecoder.Open(File.OpenRead(Fixture("latm", name + ".latm")));
        return (decoder.SampleRate, decoder.Channels, DecodeAll(decoder));
    }

    [Test]
    public void ChangingConfigurations_FollowedPlayEachStretchInItsOwnFormat()
    {
        (int Rate, int Channels, float[] Samples)[] alone = [.. Chain.Select(Alone)];
        using LoasAacDecoder decoder = LoasAacDecoder.Open(new MemoryStream(Chained()));
        Assert.That(decoder.Configurations, Is.EqualTo(4));
        Assert.That(((IAudioDecoder)decoder).FollowFormatChanges(), Is.True);
        Assert.That(decoder.TotalFrames, Is.EqualTo(alone.Sum(a => a.Samples.Length / a.Channels)));
        // Read returns 0 once at each change of format, with the properties already describing what follows; each stretch plays exactly as it
        // does alone, from a fresh decoder.
        for (int i = 0; i < alone.Length; i++)
        {
            Assert.That((decoder.SampleRate, decoder.Channels, decoder.FormatVersion), Is.EqualTo((alone[i].Rate, alone[i].Channels, i)), $"stretch {i}");
            Assert.That(DecodeAll(decoder, 777), Is.EqualTo(alone[i].Samples), $"stretch {i}");
        }
        Assert.That(DecodeAll(decoder), Is.Empty);

        // Seeking into the third stretch, and back to the first.
        long third = (alone[0].Samples.Length / alone[0].Channels) + (alone[1].Samples.Length / alone[1].Channels);
        Assert.That(decoder.Seek(third + 3000), Is.True);
        Assert.That((decoder.SampleRate, decoder.Channels), Is.EqualTo((alone[2].Rate, alone[2].Channels)));
        using LoasAacDecoder reference = LoasAacDecoder.Open(File.OpenRead(Fixture("latm", "noise_44k_ps.latm")));
        Assert.That(reference.Seek(3000), Is.True);
        float[] expected = new float[500 * 2], got = new float[500 * 2];
        Assert.That(decoder.Read(got, 500), Is.EqualTo(reference.Read(expected, 500)));
        Assert.That(got, Is.EqualTo(expected));
        int version = decoder.FormatVersion;
        Assert.That(decoder.Seek(5), Is.True);
        Assert.That((decoder.SampleRate, decoder.Channels, decoder.FormatVersion), Is.EqualTo((alone[0].Rate, alone[0].Channels, version + 1)));
        Assert.That(decoder.Seek(decoder.TotalFrames + 1), Is.False);
    }

    [Test]
    public void ChangingConfigurations_AreConvertedToTheFirstFormat_ByDefault()
    {
        (int Rate, int Channels, float[] Samples)[] alone = [.. Chain.Select(Alone)];
        using LoasAacDecoder decoder = LoasAacDecoder.Open(new MemoryStream(Chained()));
        Assert.That((decoder.SampleRate, decoder.Channels, decoder.FormatVersion), Is.EqualTo((alone[0].Rate, alone[0].Channels, 0)));
        float[] all = DecodeAll(decoder, 1000);
        Assert.That(all.Length / 2, Is.EqualTo(decoder.TotalFrames));
        Assert.That(decoder.FormatVersion, Is.Zero);
        // The first and last stretches have the output's format and play untouched; the others are converted to it.
        Assert.That(all[..alone[0].Samples.Length], Is.EqualTo(alone[0].Samples));
        Assert.That(all[^alone[3].Samples.Length..], Is.EqualTo(alone[3].Samples));
        long converted = decoder.TotalFrames - (alone[0].Samples.Length + alone[3].Samples.Length) / 2;
        long noise = (long)Math.Ceiling(alone[2].Samples.Length / 2 * (double)alone[0].Rate / alone[2].Rate);
        long four = (long)Math.Ceiling(alone[1].Samples.Length / 4 * (double)alone[0].Rate / alone[1].Rate);
        Assert.That(converted, Is.EqualTo(noise + four));
        Assert.That(all.Skip(alone[0].Samples.Length).Take((int)converted * 2).Max(Math.Abs), Is.GreaterThan(0.01f));

        // A seek into the last stretch gives what a continuous read gives.
        Assert.That(decoder.Seek(decoder.TotalFrames - 2000), Is.True);
        float[] tail = new float[2000 * 2];
        Assert.That(decoder.Read(tail, 2000), Is.EqualTo(2000));
        Assert.That(tail, Is.EqualTo(all[^4000..]));
        Assert.Throws<InvalidOperationException>(() => ((IAudioDecoder)decoder).FollowFormatChanges());
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ChangingConfigurations_AllocateNothingOnceRunning(bool follow)
    {
        using LoasAacDecoder decoder = LoasAacDecoder.Open(new MemoryStream(Chained()));
        if (follow) ((IAudioDecoder)decoder).FollowFormatChanges();
        float[] buffer = new float[1000 * 8];
        // A first pass warms every stretch up; the measured ones, each from a seek, cross every change again. The fewest bytes of several
        // passes are kept, as the runtime now and then allocates while it recompiles running code; an allocation of the decoder shows in each.
        while (decoder.Read(buffer, 1000) > 0 || decoder.Read(buffer, 1000) > 0)
        {
        }
        // Seeking may allocate, so only the reads are measured.
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 3 && allocated > 0; attempt++)
        {
            Assert.That(decoder.Seek(0), Is.True);
            long frames = 0;
            int got;
            long before = GC.GetAllocatedBytesForCurrentThread();
            while ((got = decoder.Read(buffer, 1000)) > 0 || (got = decoder.Read(buffer, 1000)) > 0) frames += got;
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
            Assert.That(frames, Is.EqualTo(decoder.TotalFrames));
        }
        Assert.That(allocated, Is.Zero);
    }

    // Everything the live reader gives for `data` written `chunk` bytes at a time: each access unit with its configuration version and bytes.
    private static List<(byte[] Unit, int Version, byte[] Config)> Live(byte[] data, int chunk, LoasFrameReader? reader = null)
    {
        reader ??= new LoasFrameReader();
        List<(byte[], int, byte[])> units = [];
        void Drain()
        {
            while (reader.TryRead(out ReadOnlySpan<byte> unit)) units.Add((unit.ToArray(), reader.ConfigVersion, reader.AudioSpecificConfig.ToArray()));
        }
        for (int at = 0; at < data.Length;)
        {
            Span<byte> room = reader.GetWriteBuffer();
            int count = Math.Min(Math.Min(chunk, room.Length), data.Length - at);
            data.AsSpan(at, count).CopyTo(room);
            reader.Advance(count);
            at += count;
            Drain();
        }
        reader.Complete();
        Drain();
        return units;
    }

    [TestCase("aac", "ms_22k_stereo", "ms_22k_stereo", 1)]
    [TestCase("aac", "ms_22k_stereo", "ms_22k_stereo_smc1", 333)]
    [TestCase("aac-he", "noise_44k_ps", "noise_44k_ps", 5000)]
    [TestCase("aac-pce", "config_40", "config_40", 4096)]
    public void LiveReader_GivesTheAccessUnitsOfTheSource(string folder, string source, string name, int chunk)
    {
        List<byte[]> expected = Units(folder, source + ".aac").Units;
        LoasFrameReader reader = new();
        List<(byte[] Unit, int Version, byte[] Config)> units = Live(File.ReadAllBytes(Fixture("latm", name + ".latm")), chunk, reader);
        Assert.That(units.Select(u => u.Unit), Is.EqualTo(expected));
        Assert.That(units.Select(u => u.Version), Is.All.EqualTo(1));
        Assert.That((reader.SkippedBytes, reader.Frames, reader.TakeGap()), Is.EqualTo((0L, (long)expected.Count, false)));
        if (folder == "aac") Assert.That(units[0].Config, Is.EqualTo(Units(folder, source + ".aac").Config));
    }

    [Test]
    public void LiveReader_AccessUnits_DecodeLikeTheAdtsFrames()
    {
        byte[] file = File.ReadAllBytes(Fixture("aac", "ms_22k_stereo.aac"));
        AdtsFrameReader adts = new();
        file.CopyTo(adts.GetWriteBuffer());
        adts.Advance(file.Length);
        adts.Complete();
        AacDecoder fromAdts = new();
        List<float> expected = [];
        float[] stereo = new float[2 * 2048];
        while (adts.TryRead(out AdtsHeader header, out ReadOnlySpan<byte> payload))
        {
            fromAdts.Decode(header, payload);
            expected.AddRange(stereo.AsSpan(0, fromAdts.MixToStereo(stereo) * 2).ToArray());
        }

        List<(byte[] Unit, int Version, byte[] Config)> units = Live(File.ReadAllBytes(Fixture("latm", "ms_22k_stereo.latm")), 700);
        AacDecoder fromLatm = new();
        Assert.Throws<InvalidOperationException>(() => fromLatm.Decode(units[0].Unit));
        fromLatm.Configure(units[0].Config);
        List<float> decoded = [];
        foreach ((byte[] unit, _, _) in units)
        {
            fromLatm.Decode(unit);
            decoded.AddRange(stereo.AsSpan(0, fromLatm.MixToStereo(stereo) * 2).ToArray());
        }
        Assert.That(decoded, Is.EqualTo(expected));
    }

    [Test]
    public void LiveReader_CountsConfigurationChanges_AndSkipsJunk()
    {
        int[] counts = [.. Chain.Select(name => Live(File.ReadAllBytes(Fixture("latm", name + ".latm")), 4096).Count)];
        byte[] junk = new byte[500];
        LoasFrameReader reader = new();
        List<(byte[] Unit, int Version, byte[] Config)> units = Live([.. junk, .. Chained()], 1000, reader);
        Assert.That(units.GroupBy(u => u.Version).Select(g => (g.Key, g.Count())), Is.EqualTo(counts.Select((c, i) => (i + 1, c))));
        Assert.That(reader.SkippedBytes, Is.EqualTo(junk.Length));
        Assert.That(reader.TakeGap(), Is.True);
        Assert.That(reader.TakeGap(), Is.False);

        // A hole: what was buffered is dropped, and the elements after it, which mostly reuse the configuration already read (FFmpeg repeats
        // it every 20 elements), play on with it. They are the end of the source's access units.
        byte[] file = File.ReadAllBytes(Fixture("latm", "ms_22k_stereo.latm"));
        List<byte[]> all = Units("aac", "ms_22k_stereo.aac").Units;
        LoasFrameReader holed = new();
        List<byte[]> seen = [];
        file.AsSpan(0, 1000).CopyTo(holed.GetWriteBuffer());
        holed.Advance(1000);
        while (holed.TryRead(out ReadOnlySpan<byte> unit)) seen.Add(unit.ToArray());
        holed.MarkDiscontinuity();
        Assert.That(holed.TakeGap(), Is.True);
        int resume = file.Length / 3;
        List<(byte[] Unit, int Version, byte[] Config)> after = Live(file[resume..], 999, holed);
        Assert.That(seen, Is.Not.Empty);
        Assert.That(after.Count, Is.GreaterThan(all.Count / 2));
        Assert.That(after.Select(u => u.Unit), Is.EqualTo(all[^after.Count..]));
        Assert.That(after.Select(u => u.Version), Is.All.EqualTo(1));

        Assert.Throws<NotSupportedException>(() => Live(Stream(new Mux(Programs: 1), "aac", "ms_22k_stereo.aac"), 4096));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoasFrameReader().Advance(-1));
    }

    [Test]
    public void UnsupportedMultiplexes_AreRefused()
    {
        Assert.Throws<NotSupportedException>(() => LoasAacDecoder.Open(new MemoryStream(Stream(new Mux(Programs: 1), "aac", "ms_22k_stereo.aac"))));
        Assert.Throws<NotSupportedException>(() => LoasAacDecoder.Open(new MemoryStream(Stream(new Mux(Version: 1, VersionA: 1), "aac", "ms_22k_stereo.aac"))));
        Assert.Throws<NotSupportedException>(() => LoasAacDecoder.Open(new MemoryStream(Stream(new Mux(FrameLengthType: 3, FixedLength: 20), "aac", "ms_22k_stereo.aac"))));
        Assert.Throws<NotSupportedException>(() => LoasAacDecoder.Open(new NonSeekable(File.ReadAllBytes(Fixture("latm", "ms_22k_stereo.latm")))));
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
