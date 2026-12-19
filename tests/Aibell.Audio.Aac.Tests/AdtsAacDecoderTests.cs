namespace Aibell.Audio.Aac.Tests;

[TestFixture]
public sealed class AdtsAacDecoderTests
{
    private static string Fixture(string folder, string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", folder, name);

    private static float[] DecodeAll(AdtsAacDecoder decoder, int chunk = 1000)
    {
        List<float> all = [];
        float[] buffer = new float[chunk * decoder.Channels];
        int got;
        while ((got = decoder.Read(buffer, chunk)) > 0) all.AddRange(buffer.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    // The frame-by-frame route the decoder replaces: AdtsFrameReader into AacDecoder, interleaved in the decoder's own (mono or stereo) order.
    private static float[] DecodeStreaming(byte[] file)
    {
        AdtsFrameReader reader = new();
        AacDecoder aac = new();
        List<float> all = [];
        int offset = 0;
        bool more = true;
        while (true)
        {
            while (reader.TryRead(out AdtsHeader header, out ReadOnlySpan<byte> payload))
            {
                aac.Decode(header, payload);
                for (int n = 0; n < aac.OutputFrameLength; n++)
                {
                    for (int c = 0; c < aac.OutputChannels; c++) all.Add(aac.GetChannel(c)[n]);
                }
            }
            if (!more) break;
            Span<byte> space = reader.GetWriteBuffer();
            int count = Math.Min(space.Length, file.Length - offset);
            file.AsSpan(offset, count).CopyTo(space);
            reader.Advance(count);
            offset += count;
            if (count == 0)
            {
                reader.Complete();
                more = false;
            }
        }
        return [.. all];
    }

    [TestCase("aac", "ms_22k_stereo.aac")]
    [TestCase("aac", "rate_8000_mono.aac")]
    [TestCase("aac", "long_sweep_44k_stereo.aac")]
    [TestCase("aac-main", "main_stereo.aac")]
    [TestCase("aac-ltp", "ltp_stereo.aac")]
    public void Decoding_MatchesTheFrameByFrameRoute(string folder, string name)
    {
        byte[] file = File.ReadAllBytes(Fixture(folder, name));
        float[] expected = DecodeStreaming(file);
        using AdtsAacDecoder decoder = AdtsAacDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.TotalFrames * decoder.Channels, Is.EqualTo(expected.Length));
        Assert.That(DecodeAll(decoder), Is.EqualTo(expected));
    }

    [Test]
    public void Properties_DescribeTheStream()
    {
        using AdtsAacDecoder decoder = AdtsAacDecoder.Open(File.OpenRead(Fixture("aac", "ms_22k_stereo.aac")));
        Assert.That(decoder.SampleRate, Is.EqualTo(22050));
        Assert.That(decoder.Channels, Is.EqualTo(2));
        Assert.That(decoder.ChannelMask, Is.EqualTo(0x3));
        Assert.That(decoder.TotalFrames % AacDecoder.FrameLength, Is.Zero);
    }

    [Test]
    public void Seek_IsSampleExact()
    {
        byte[] file = File.ReadAllBytes(Fixture("aac", "long_sweep_44k_stereo.aac"));
        using AdtsAacDecoder decoder = AdtsAacDecoder.Open(new MemoryStream(file));
        float[] all = DecodeAll(decoder);
        int channels = decoder.Channels;
        float[] buffer = new float[700 * channels];
        foreach (long target in new long[] { 0, 1, 1023, 1024, 1025, decoder.TotalFrames / 2, decoder.TotalFrames - 300, 7 })
        {
            Assert.That(decoder.Seek(target), Is.True, $"seek {target}");
            int got = decoder.Read(buffer, 700);
            Assert.That(got, Is.EqualTo((int)Math.Min(700, decoder.TotalFrames - target)), $"seek {target}");
            Assert.That(buffer.AsSpan(0, got * channels).ToArray(), Is.EqualTo(all.AsSpan((int)target * channels, got * channels).ToArray()), $"seek {target}");
        }
        Assert.That(decoder.Seek(decoder.TotalFrames), Is.True);
        Assert.That(decoder.Read(buffer, 700), Is.Zero);
        Assert.That(decoder.Seek(decoder.TotalFrames + 1), Is.False);
        Assert.That(decoder.Seek(-1), Is.False);
    }

    [Test]
    public void Open_SkipsAnId3TagAndJunkBetweenFrames()
    {
        byte[] file = File.ReadAllBytes(Fixture("aac", "ms_22k_stereo.aac"));
        float[] expected;
        using (AdtsAacDecoder clean = AdtsAacDecoder.Open(new MemoryStream(file))) expected = DecodeAll(clean);
        byte[] tag = [(byte)'I', (byte)'D', (byte)'3', 4, 0, 0, 0, 0, 0, 20, .. new byte[20]];
        byte[] tagged = [.. tag, 1, 2, 3, .. file];
        using AdtsAacDecoder decoder = AdtsAacDecoder.Open(new MemoryStream(tagged));
        Assert.That(DecodeAll(decoder), Is.EqualTo(expected));
    }

    [Test]
    public void Tags_FromTheLeadingId3v2TagAndTheId3v1Tag()
    {
        byte[] file = File.ReadAllBytes(Fixture("aac", "ms_22k_stereo.aac"));
        byte[] text = [3, .. "ADTS Title"u8];
        byte[] frame = [.. "TIT2"u8, 0, 0, 0, (byte)text.Length, 0, 0, .. text];
        byte[] v2 = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, (byte)frame.Length, .. frame];
        byte[] v1 = new byte[128];
        "TAG"u8.CopyTo(v1);
        "V1 Artist"u8.CopyTo(v1.AsSpan(33));
        v1[127] = 255;
        float[] expected;
        using (AdtsAacDecoder clean = AdtsAacDecoder.Open(new MemoryStream(file)))
        {
            expected = DecodeAll(clean);
            Assert.That(clean.Tags, Is.SameAs(AudioTags.Empty));
        }
        using AdtsAacDecoder decoder = AdtsAacDecoder.Open(new MemoryStream([.. v2, .. file, .. v1]));
        Assert.That((decoder.Tags.Title, decoder.Tags.Artist), Is.EqualTo(("ADTS Title", "V1 Artist")));
        Assert.That(DecodeAll(decoder), Is.EqualTo(expected));
    }

    [TestCase("noise_44k_stereo.aac", 2)]
    [TestCase("noise_44k_ps.aac", 2)]
    // A mono core with SBR whose PS is not signalled off plays as stereo (Errata D15), as in MP4.
    [TestCase("sweep_48k_mono.aac", 2)]
    public void HeAac_PlaysAtTheSbrRateWithoutItsDelay(string name, int channels)
    {
        byte[] file = File.ReadAllBytes(Fixture("aac-he", name));
        int frames = 0;
        AdtsFrameReader reader = new();
        file.CopyTo(reader.GetWriteBuffer());
        reader.Advance(file.Length);
        reader.Complete();
        while (reader.TryRead(out _, out _)) frames++;
        using AdtsAacDecoder decoder = AdtsAacDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.Channels, Is.EqualTo(channels));
        Assert.That(decoder.SampleRate, Is.EqualTo(name.Contains("48k") ? 48000 : 44100));
        Assert.That(decoder.TotalFrames, Is.EqualTo(frames * 2048L - 962));
        Assert.That(DecodeAll(decoder), Has.Length.EqualTo(decoder.TotalFrames * channels));
    }

    [TestCase("surround_51")]
    [TestCase("surround_71")]
    [TestCase("front_60")]
    [TestCase("quad_side")]
    public void ChannelConfigurationZero_TakesTheLayoutOfTheFirstFramesPce(string name)
    {
        using AdtsAacDecoder adts = AdtsAacDecoder.Open(File.OpenRead(Fixture("aac-pce", name + ".aac")));
        using Mp4AacDecoder mp4 = Mp4AacDecoder.Open(File.OpenRead(Fixture("aac-pce", name + ".m4a")));
        Assert.That(adts.Channels, Is.EqualTo(mp4.Channels));
        Assert.That(adts.ChannelMask, Is.EqualTo(mp4.ChannelMask));
        Assert.That(DecodeAll(adts), Has.Length.EqualTo(adts.TotalFrames * adts.Channels));
    }

    // HE-AAC v2 too: its parametric stereo tables were spans built on every access in unoptimized code, about 10 MB a pass.
    [TestCase("aac", "long_sweep_44k_stereo.aac")]
    [TestCase("aac-he", "noise_44k_ps.aac")]
    public void Read_AllocatesNothingOnceRunning(string folder, string name)
    {
        using AdtsAacDecoder decoder = AdtsAacDecoder.Open(File.OpenRead(Fixture(folder, name)));
        float[] buffer = new float[4096 * decoder.Channels];
        decoder.Read(buffer, 4096);
        Assert.That(Allocations.Least(() => decoder.Read(buffer, 4096)), Is.Zero);
    }

    private static List<byte[]> SingleFrames(byte[] data)
    {
        List<byte[]> frames = [];
        for (int offset = 0; offset < data.Length && AdtsHeader.TryParse(data.AsSpan(offset), out AdtsHeader header); offset += header.FrameLength)
            frames.Add(data.AsSpan(offset, header.FrameLength).ToArray());
        return frames;
    }

    [TestCase(2, false)]
    [TestCase(3, false)]
    [TestCase(4, false)]
    [TestCase(2, true)]
    [TestCase(4, true)]
    public void MultiBlockFrames_PlayAndSeekLikeSingleBlockFrames(int perFrame, bool crc)
    {
        byte[] single = File.ReadAllBytes(Fixture("aac", "long_noise_48k_stereo.aac"));
        byte[] multi = [.. AacTestData.Regroup(SingleFrames(single), perFrame, crc).SelectMany(f => f)];
        using AdtsAacDecoder expected = AdtsAacDecoder.Open(new MemoryStream(single));
        using AdtsAacDecoder actual = AdtsAacDecoder.Open(new MemoryStream(multi));
        Assert.That(actual.TotalFrames, Is.EqualTo(expected.TotalFrames));
        Assert.That(DecodeAll(actual), Is.EqualTo(DecodeAll(expected)));
        Assert.That((actual.Seek(5000), expected.Seek(5000)), Is.EqualTo((true, true)));
        Assert.That(DecodeAll(actual, 777), Is.EqualTo(DecodeAll(expected, 777)));
        Assert.That(actual.Statistics.ConcealedFrames, Is.Zero);
    }

    [Test]
    public void MultiBlockFrames_WithDamagedBlockPositions_AreParsedInstead()
    {
        byte[] single = File.ReadAllBytes(Fixture("aac", "long_noise_48k_stereo.aac"));
        List<byte[]> frames = AacTestData.Regroup(SingleFrames(single), 3, crc: true);
        frames[1][7] = frames[1][8] = 0; // the second block "starts" where the first does
        using AdtsAacDecoder expected = AdtsAacDecoder.Open(new MemoryStream(single));
        using AdtsAacDecoder actual = AdtsAacDecoder.Open(new MemoryStream([.. frames.SelectMany(f => f)]));
        Assert.That(DecodeAll(actual), Is.EqualTo(DecodeAll(expected)));
    }

    [Test]
    public void MultiBlockFrame_WithDamagedBlocks_KeepsTheLength()
    {
        byte[] single = File.ReadAllBytes(Fixture("aac", "long_noise_48k_stereo.aac"));
        List<byte[]> frames = AacTestData.Regroup(SingleFrames(single), 2, crc: false);
        frames[3].AsSpan(7).Fill(0xFF);
        using AdtsAacDecoder actual = AdtsAacDecoder.Open(new MemoryStream([.. frames.SelectMany(f => f)]));
        using AdtsAacDecoder expected = AdtsAacDecoder.Open(new MemoryStream(single));
        Assert.That(actual.TotalFrames, Is.EqualTo(expected.TotalFrames));
        Assert.That(DecodeAll(actual), Has.Length.EqualTo(DecodeAll(expected).Length));
    }

    [Test]
    public void Sniff_RecognisesAdtsAndNotOtherData()
    {
        byte[] file = File.ReadAllBytes(Fixture("aac", "ms_22k_stereo.aac"));
        Assert.That(AdtsAacDecoder.Sniff(file), Is.True);
        Assert.That(AdtsAacDecoder.Sniff(file.AsSpan(0, 7)), Is.True);
        byte[] tag = [(byte)'I', (byte)'D', (byte)'3', 4, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0];
        Assert.That(AdtsAacDecoder.Sniff([.. tag, .. file]), Is.True);
        Assert.That(AdtsAacDecoder.Sniff(tag), Is.False);
        Assert.That(AdtsAacDecoder.Sniff(File.ReadAllBytes(Fixture("aac-pce", "surround_51.m4a"))), Is.False);
        Assert.That(AdtsAacDecoder.Sniff(new byte[64]), Is.False);
    }

    [Test]
    public void Open_RefusesWhatItCannotPlay()
    {
        Assert.Throws<ArgumentNullException>(() => AdtsAacDecoder.Open(null!));
        Assert.Throws<InvalidDataException>(() => AdtsAacDecoder.Open(new MemoryStream(new byte[5000])));
        byte[] file = File.ReadAllBytes(Fixture("aac", "ms_22k_stereo.aac"));
        Assert.Throws<NotSupportedException>(() => AdtsAacDecoder.Open(new ForwardOnly(file)));
    }

    [Test]
    public void Open_LeavesAStreamItRefusesToTheCaller()
    {
        MemoryStream stream = new(new byte[5000]);
        Assert.Throws<InvalidDataException>(() => AdtsAacDecoder.Open(stream));
        Assert.That(stream.CanRead, Is.True);
    }

    private sealed class ForwardOnly(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
