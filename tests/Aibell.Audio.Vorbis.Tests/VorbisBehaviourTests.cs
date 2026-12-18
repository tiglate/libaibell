namespace Aibell.Audio.Vorbis.Tests;

public class VorbisBehaviourTests
{
    private static VorbisDecoder OpenFixture(string name) => VorbisDecoder.Open(File.OpenRead(VorbisFixtureTests.Path(name)));

    private static byte[] Bytes(string name) => File.ReadAllBytes(VorbisFixtureTests.Path(name));

    [Test]
    public void Properties_DescribeTheStream()
    {
        using VorbisDecoder decoder = OpenFixture("surround_48k_q4.ogg");
        Assert.That(decoder.SampleRate, Is.EqualTo(48000));
        Assert.That(decoder.Channels, Is.EqualTo(6));
        Assert.That(decoder.TotalFrames, Is.EqualTo(14400));
    }

    [Test]
    public void Seek_LandsOnTheSameSamplesAsPlayingStraightThrough()
    {
        using VorbisDecoder decoder = OpenFixture("long_44k_q1.ogg");
        float[] all = VorbisFixtureTests.DecodeAll(decoder);
        int frames = all.Length / 2;
        Assert.That(frames, Is.EqualTo(decoder.TotalFrames));
        Assert.That(frames, Is.GreaterThan(600_000));
        Random random = new(4);
        float[] block = new float[2 * 700];
        foreach (long target in new long[] { 0, 1, 100, 2047, 2048, 4096, 300_000, frames - 700, frames - 1 }.Concat(Enumerable.Range(0, 15).Select(_ => (long)random.Next(frames))))
        {
            Assert.That(decoder.Seek(target), Is.True, $"seek {target}");
            int got = decoder.Read(block, 700);
            Assert.That(got, Is.EqualTo((int)Math.Min(700, frames - target)), $"count at {target}");
            Assert.That(block.AsSpan(0, got * 2).ToArray(), Is.EqualTo(all.AsSpan((int)(target * 2), got * 2).ToArray()), $"samples at {target}");
        }
    }

    [Test]
    public void Seek_PastTheEnd_YieldsNothing_AndSeekingBackWorks()
    {
        using VorbisDecoder decoder = OpenFixture("stereo_44k_q3.ogg");
        float[] all = VorbisFixtureTests.DecodeAll(decoder);
        Assert.That(decoder.Seek(decoder.TotalFrames + 10), Is.True);
        Assert.That(decoder.Read(new float[20], 10), Is.Zero);
        Assert.That(decoder.Seek(0), Is.True);
        Assert.That(VorbisFixtureTests.DecodeAll(decoder), Is.EqualTo(all));
        Assert.That(decoder.Seek(-1), Is.False);
    }

    [Test]
    public void ChainedStreams_OfTheSameFormat_PlayOneAfterTheOther()
    {
        float[] first = VorbisFixtureTests.DecodeAll(OpenFixture("stereo_44k_q3.ogg"));
        float[] second = VorbisFixtureTests.DecodeAll(OpenFixture("stereo_44k_clicks_q5.ogg"));
        byte[] chained = [.. Bytes("stereo_44k_q3.ogg"), .. Bytes("stereo_44k_clicks_q5.ogg")];
        using VorbisDecoder decoder = VorbisDecoder.Open(new MemoryStream(chained));
        float[] decoded = VorbisFixtureTests.DecodeAll(decoder);
        Assert.That(decoder.TotalFrames, Is.EqualTo(decoded.Length / 2), "the length covers every link");
        Assert.That(decoded, Has.Length.EqualTo(first.Length + second.Length));
        Assert.That(decoded[..first.Length], Is.EqualTo(first));
        Assert.That(decoded[first.Length..], Is.EqualTo(second));
    }

    // Mono samples as a decoder.
    private sealed class PcmSource(float[] samples, int rate) : IAudioDecoder
    {
        private int position;

        public int SampleRate => rate;

        public int Channels => 1;

        public long TotalFrames => samples.Length;

        public int Read(Span<float> destination, int frames)
        {
            int count = Math.Min(frames, samples.Length - position);
            samples.AsSpan(position, count).CopyTo(destination);
            position += count;
            return count;
        }

        public bool Seek(long frame)
        {
            position = (int)frame;
            return true;
        }

        public void Dispose()
        {
        }
    }

    // A fixture played at another rate, with the decoder's own resampler.
    private static float[] Resampled(string name, int rate) => VorbisFixtureTests.DecodeAll(new AudioResampler(OpenFixture(name), rate));

    private static float[] ToStereo(float[] pcm, int channels)
    {
        float[] stereo = new float[pcm.Length / channels * 2];
        new ChannelMixer(channels).ToStereo(pcm, stereo, pcm.Length / channels);
        return stereo;
    }

    [Test]
    public void ChainedStreams_OfAnotherFormat_AreConvertedToTheFirstLinksFormat()
    {
        float[] first = VorbisFixtureTests.DecodeAll(OpenFixture("stereo_44k_q3.ogg"));
        float[] third = VorbisFixtureTests.DecodeAll(OpenFixture("stereo_44k_clicks_q5.ogg"));
        // The mono 22,050 Hz link: doubled to stereo, then resampled to 44,100 Hz.
        float[] second = ToStereo(Resampled("mono_22k_q4.ogg", 44100), 1);
        byte[] chained = [.. Bytes("stereo_44k_q3.ogg"), .. Bytes("mono_22k_q4.ogg"), .. Bytes("stereo_44k_clicks_q5.ogg")];
        using VorbisDecoder decoder = VorbisDecoder.Open(new MemoryStream(chained));
        Assert.That((decoder.SampleRate, decoder.Channels), Is.EqualTo((44100, 2)));
        float[] decoded = VorbisFixtureTests.DecodeAll(decoder);
        Assert.That(decoded, Has.Length.EqualTo(first.Length + second.Length + third.Length));
        Assert.That(decoded[..first.Length], Is.EqualTo(first));
        Assert.That(decoded[first.Length..^third.Length], Is.EqualTo(second).Within(1e-6f));
        Assert.That(decoded[^third.Length..], Is.EqualTo(third), "the link after a converted one plays directly");

        // Seeking back to the start, and into the converted link, gives the same samples again.
        Assert.That(decoder.Seek(0), Is.True);
        Assert.That(VorbisFixtureTests.DecodeAll(decoder), Is.EqualTo(decoded));
        long target = first.Length / 2 + 1234;
        Assert.That(decoder.Seek(target), Is.True);
        float[] block = new float[2 * 3000];
        Assert.That(decoder.Read(block, 3000), Is.EqualTo(3000));
        Assert.That(block, Is.EqualTo(decoded.AsSpan((int)target * 2, 6000).ToArray()));
        // And into the link after the converted one, which plays directly again.
        target = (first.Length + second.Length) / 2 + 777;
        Assert.That(decoder.Seek(target), Is.True);
        Assert.That(decoder.Read(block, 3000), Is.EqualTo(3000));
        Assert.That(block, Is.EqualTo(decoded.AsSpan((int)target * 2, 6000).ToArray()));
    }

    [Test]
    public void ChainedStreams_SeekStraightIntoEveryLink()
    {
        string[] names = ["stereo_44k_q3.ogg", "mono_22k_q4.ogg", "stereo_44k_clicks_q5.ogg", "surround_48k_q4.ogg", "stereo_44k_q3.ogg"];
        // The last link repeats the first file under another serial number, as a chain must.
        byte[] last = Bytes(names[^1]);
        for (int at = 0; at + 27 < last.Length; at++)
        {
            if (!last.AsSpan(at).StartsWith("OggS"u8)) continue;
            last[at + 14] ^= 0x5A;
            int segments = last[at + 26];
            int body = 0;
            for (int i = 0; i < segments; i++) body += last[at + 27 + i];
            // The page checksum covers the serial number: recompute it.
            last[at + 22] = last[at + 23] = last[at + 24] = last[at + 25] = 0;
            uint crc = OggCrc(last.AsSpan(at, 27 + segments + body));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(last.AsSpan(at + 22), crc);
            at += 26 + segments + body;
        }
        byte[] chained = [.. names[..^1].SelectMany(Bytes), .. last];
        float[] all;
        using (VorbisDecoder reference = VorbisDecoder.Open(new MemoryStream(chained))) all = VorbisFixtureTests.DecodeAll(reference);
        using VorbisDecoder decoder = VorbisDecoder.Open(new MemoryStream(chained));
        Assert.That(decoder.TotalFrames, Is.EqualTo(all.Length / 2));
        long[] starts = new long[names.Length];
        long position = 0;
        for (int i = 0; i < names.Length; i++)
        {
            starts[i] = position;
            using VorbisDecoder link = OpenFixture(names[i]);
            position += link.SampleRate == 44100 ? link.TotalFrames : (link.TotalFrames * 44100 + link.SampleRate - 1) / link.SampleRate;
        }
        Assert.That(position, Is.EqualTo(all.Length / 2), "each converted link lasts its resampled length");
        float[] block = new float[2 * 2000];
        foreach (long start in starts)
        {
            foreach (long offset in new long[] { 0, 1, 999, 4321 })
            {
                long target = Math.Min(start + offset, all.Length / 2 - 1);
                Assert.That(decoder.Seek(target), Is.True);
                int count = (int)Math.Min(2000, all.Length / 2 - target);
                Assert.That(decoder.Read(block, count), Is.EqualTo(count), $"frame {target}");
                Assert.That(block.AsSpan(0, count * 2).ToArray(), Is.EqualTo(all.AsSpan((int)target * 2, count * 2).ToArray()), $"frame {target}");
            }
        }
        Assert.That(decoder.Seek(all.Length / 2), Is.True);
        Assert.That(decoder.Read(block, 10), Is.Zero);
    }

    [Test]
    public void ChainedStreams_FollowingFormatChanges_PlayEachLinkInItsOwnFormat()
    {
        string[] names = ["mono_22k_q4.ogg", "stereo_44k_q3.ogg", "stereo_44k_clicks_q5.ogg", "surround_48k_q4.ogg"];
        float[][] alone = [.. names.Select(name => VorbisFixtureTests.DecodeAll(OpenFixture(name)))];
        (int Rate, int Channels)[] formats = [(22050, 1), (44100, 2), (44100, 2), (48000, 6)];
        byte[] chained = [.. names.SelectMany(Bytes)];
        using VorbisDecoder decoder = VorbisDecoder.Open(new MemoryStream(chained));
        Assert.That(((IAudioDecoder)decoder).FollowFormatChanges(), Is.True);
        Assert.That(decoder.FollowFormatChanges(), Is.True, "asking again changes nothing");
        long[] starts = new long[names.Length + 1];
        for (int i = 0; i < names.Length; i++) starts[i + 1] = starts[i] + alone[i].Length / formats[i].Channels;
        Assert.That(decoder.TotalFrames, Is.EqualTo(starts[^1]), "each link counts in its own frames");

        // Played through, each format comes on its own, a change announced by a Read that returns nothing; the two links of the same
        // format play on without one.
        float[][] parts = [alone[0], [.. alone[1], .. alone[2]], alone[3]];
        (int, int)[] partFormats = [formats[0], formats[1], formats[3]];
        float[] buffer = new float[6 * 1000];
        int version = decoder.FormatVersion;
        for (int i = 0; i < parts.Length; i++)
        {
            Assert.That((decoder.SampleRate, decoder.Channels), Is.EqualTo(partFormats[i]), $"part {i}");
            Assert.That(decoder.FormatVersion, Is.EqualTo(version + i), $"part {i}");
            List<float> part = [];
            int frames;
            while ((frames = decoder.Read(buffer, 1000)) > 0) part.AddRange(buffer.AsSpan(0, frames * decoder.Channels).ToArray());
            Assert.That(part, Is.EqualTo(parts[i]), $"part {i}");
        }
        Assert.That(decoder.FormatVersion, Is.EqualTo(version + 2), "the end of the stream leaves the version alone");
        Assert.That(decoder.Read(buffer, 1000), Is.Zero);
        version += 2;

        // A seek may change the format too, and lands in each link's own frames.
        Assert.That(decoder.Seek(starts[2] + 1234), Is.True);
        Assert.That((decoder.SampleRate, decoder.Channels), Is.EqualTo(formats[2]));
        Assert.That(decoder.FormatVersion, Is.EqualTo(++version));
        Assert.That(decoder.Read(buffer, 500), Is.EqualTo(500));
        Assert.That(buffer.AsSpan(0, 1000).ToArray(), Is.EqualTo(alone[2].AsSpan(2468, 1000).ToArray()));
        Assert.That(decoder.Seek(starts[3] + 10), Is.True);
        Assert.That(decoder.FormatVersion, Is.EqualTo(++version));
        Assert.That(decoder.Read(buffer, 500), Is.EqualTo(500));
        Assert.That(buffer.AsSpan(0, 500 * 6).ToArray(), Is.EqualTo(alone[3].AsSpan(10 * 6, 500 * 6).ToArray()));
        Assert.That(decoder.Seek(5), Is.True);
        Assert.That((decoder.SampleRate, decoder.Channels), Is.EqualTo(formats[0]));
        Assert.That(decoder.FormatVersion, Is.EqualTo(++version));
        Assert.That(decoder.Read(buffer, 500), Is.EqualTo(500));
        Assert.That(buffer.AsSpan(0, 500).ToArray(), Is.EqualTo(alone[0].AsSpan(5, 500).ToArray()));
    }

    [Test]
    public void FollowingFormatChanges_MustStartBeforePlayback_AndOtherDecodersDecline()
    {
        using VorbisDecoder decoder = OpenFixture("stereo_44k_q3.ogg");
        decoder.Read(new float[20], 10);
        Assert.Throws<InvalidOperationException>(() => decoder.FollowFormatChanges());
        using IAudioDecoder resampled = new AudioResampler(OpenFixture("mono_22k_q4.ogg"), 44100);
        Assert.That(resampled.FollowFormatChanges(), Is.False);
        Assert.That(resampled.FormatVersion, Is.Zero);
    }

    // The Ogg page checksum (RFC 3533 section 6): CRC-32, polynomial 0x04C11DB7, no reflection, initial value 0.
    private static uint OggCrc(ReadOnlySpan<byte> page)
    {
        uint crc = 0;
        foreach (byte b in page)
        {
            crc ^= (uint)b << 24;
            for (int i = 0; i < 8; i++) crc = (crc & 0x80000000) != 0 ? crc << 1 ^ 0x04C11DB7 : crc << 1;
        }
        return crc;
    }

    [Test]
    public void ChainedStreams_FoldSurroundLinks_AndAverageThemForAMonoFirstLink()
    {
        // 5.1 at 48 kHz after mono at 22,050 Hz: folded to stereo, averaged to mono, then resampled.
        float[] first = VorbisFixtureTests.DecodeAll(OpenFixture("mono_22k_q4.ogg"));
        float[] stereo = ToStereo(VorbisFixtureTests.DecodeAll(OpenFixture("surround_48k_q4.ogg")), 6);
        float[] mono = new float[stereo.Length / 2];
        for (int i = 0; i < mono.Length; i++) mono[i] = 0.5f * (stereo[2 * i] + stereo[2 * i + 1]);
        float[] second = VorbisFixtureTests.DecodeAll(new AudioResampler(new PcmSource(mono, 48000), 22050));
        byte[] chained = [.. Bytes("mono_22k_q4.ogg"), .. Bytes("surround_48k_q4.ogg")];
        using VorbisDecoder decoder = VorbisDecoder.Open(new MemoryStream(chained));
        float[] decoded = VorbisFixtureTests.DecodeAll(decoder);
        Assert.That(decoded[..first.Length], Is.EqualTo(first));
        Assert.That(decoded[first.Length..], Is.EqualTo(second).Within(1e-6f));
    }

    [Test]
    public void ChainedStreams_PutAStereoLinkInTheFrontOfASurroundFirstLink()
    {
        float[] first = VorbisFixtureTests.DecodeAll(OpenFixture("surround_48k_q4.ogg"));
        float[] stereo = Resampled("stereo_8k_q2.ogg", 48000);
        byte[] chained = [.. Bytes("surround_48k_q4.ogg"), .. Bytes("stereo_8k_q2.ogg")];
        using VorbisDecoder decoder = VorbisDecoder.Open(new MemoryStream(chained));
        float[] decoded = VorbisFixtureTests.DecodeAll(decoder);
        Assert.That(decoded, Has.Length.EqualTo(first.Length + stereo.Length * 3));
        float[] tail = decoded[first.Length..];
        for (int i = 0; i < stereo.Length / 2; i++)
        {
            Assert.That(tail.AsSpan(i * 6, 6).ToArray(), Is.EqualTo(new[] { stereo[2 * i], stereo[2 * i + 1], 0f, 0f, 0f, 0f }), $"frame {i}");
        }
    }

    [Test]
    public void ForwardOnlyStreams_AreDecoded_ButCannotSeek()
    {
        float[] expected = VorbisFixtureTests.DecodeAll(OpenFixture("stereo_8k_q2.ogg"));
        using VorbisDecoder decoder = VorbisDecoder.Open(new Aibell.Audio.Wav.Tests.ForwardOnlyStream(Bytes("stereo_8k_q2.ogg")));
        Assert.That(decoder.TotalFrames, Is.EqualTo(-1));
        Assert.That(VorbisFixtureTests.DecodeAll(decoder), Is.EqualTo(expected));
        Assert.That(decoder.Seek(5), Is.False);
    }

    [Test]
    public void StreamsWithoutALength_AreTreatedAsForwardOnly()
    {
        float[] expected = VorbisFixtureTests.DecodeAll(OpenFixture("stereo_8k_q2.ogg"));
        using VorbisDecoder decoder = VorbisDecoder.Open(new Aibell.Audio.Wav.Tests.NoLengthStream(Bytes("stereo_8k_q2.ogg")));
        Assert.That(decoder.TotalFrames, Is.EqualTo(-1));
        Assert.That(VorbisFixtureTests.DecodeAll(decoder), Is.EqualTo(expected));
        Assert.That(decoder.Seek(5), Is.False);
    }

    [Test]
    public void Sniff_RecognizesVorbisInOgg()
    {
        Assert.That(VorbisDecoder.Sniff(Bytes("stereo_44k_q3.ogg").AsSpan(0, 64)), Is.True);
        Assert.That(VorbisDecoder.Sniff("OggS\0\x02\0\0\0\0\0\0\0\0"u8), Is.False);
        Assert.That(VorbisDecoder.Sniff("RIFF"u8), Is.False);
    }

    [Test]
    public void NonVorbisData_IsRefused()
    {
        Assert.Throws<InvalidDataException>(() => VorbisDecoder.Open(new MemoryStream("this is just text, not an ogg file at all"u8.ToArray())));
        byte[] good = Bytes("stereo_44k_q3.ogg");
        Assert.Throws<InvalidDataException>(() => VorbisDecoder.Open(new MemoryStream(good[..200])));
    }

    [Test]
    public void DamagedFiles_NeverEscapeWithAnotherException()
    {
        byte[] good = Bytes("surround_48k_q4.ogg");
        Random random = new(21);
        for (int round = 0; round < 400; round++)
        {
            byte[] bad = (byte[])good.Clone();
            int flips = 1 + random.Next(8);
            for (int f = 0; f < flips; f++) bad[random.Next(bad.Length)] ^= (byte)(1 << random.Next(8));
            if (round % 4 == 0) bad = bad[..random.Next(bad.Length)];
            try
            {
                using VorbisDecoder decoder = VorbisDecoder.Open(new MemoryStream(bad));
                float[] block = new float[decoder.Channels * 500];
                long total = 0;
                int got;
                while ((got = decoder.Read(block, 500)) > 0 && total < 3_000_000) total += got;
                decoder.Seek(random.Next(20_000));
                decoder.Read(block, 500);
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
            }
        }
    }

    [Test]
    public void RandomDamageInsideThePackets_IsSurvived()
    {
        // Pages carry a CRC, so damage that reaches the decoder is made by rewriting pages: here the audio packets themselves are corrupted and re-paged.
        byte[] good = Bytes("stereo_44k_clicks_q5.ogg");
        List<byte[]> packets = [];
        Ogg.OggPacketReader reader = new(new MemoryStream(good), VorbisIdentification.IsIdentification);
        while (reader.ReadPacket(out Ogg.OggPacket packet)) packets.Add(packet.Data.ToArray());
        Random random = new(8);
        for (int round = 0; round < 150; round++)
        {
            List<byte[]> damaged = [];
            for (int i = 0; i < packets.Count; i++)
            {
                byte[] copy = (byte[])packets[i].Clone();
                if (i >= 3 && random.Next(3) == 0 && copy.Length > 0) copy[random.Next(copy.Length)] ^= (byte)(1 << random.Next(8));
                if (i >= 3 && random.Next(15) == 0) copy = copy[..random.Next(copy.Length)];
                damaged.Add(copy);
            }
            Ogg.Tests.OggTestWriter writer = new(1);
            writer.Page([damaged[0]], 0, Ogg.OggPageKind.BeginOfStream);
            writer.Page([damaged[1], damaged[2]], 0);
            for (int i = 3; i < damaged.Count; i += 6) writer.Page([.. damaged.Skip(i).Take(6)], 2000L * (i + 6), i + 6 >= damaged.Count ? Ogg.OggPageKind.EndOfStream : Ogg.OggPageKind.None);
            try
            {
                using VorbisDecoder decoder = VorbisDecoder.Open(new MemoryStream(writer.ToArray()));
                float[] block = new float[2 * 500];
                while (decoder.Read(block, 500) > 0) { }
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
            }
        }
    }

    [Test]
    [Retry(3)]
    public void Decoding_AllocatesNothingOnceRunning()
    {
        using VorbisDecoder decoder = OpenFixture("long_44k_q1.ogg");
        float[] block = new float[2 * 1024];
        for (int i = 0; i < 20; i++) decoder.Read(block, 1024);
        long before = GC.GetAllocatedBytesForCurrentThread();
        while (decoder.Read(block, 1024) > 0) { }
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    [TestCase("long_44k_q1.ogg")]
    [TestCase("stereo_44k_clicks_q5.ogg")]
    [TestCase("surround_48k_q4.ogg")]
    [NonParallelizable]
    [Retry(3)]
    public void Decoding_IsFarFasterThanRealTime(string name)
    {
        byte[] file = Bytes(name);
        float[] block = new float[8 * 4096];
        double seconds = 0;
        double elapsed = 0;
        int rounds = name.StartsWith("long", StringComparison.Ordinal) ? 3 : 20;
        for (int round = 0; round < rounds; round++)
        {
            using VorbisDecoder decoder = VorbisDecoder.Open(new MemoryStream(file));
            if (round == 0) seconds = (double)decoder.TotalFrames / decoder.SampleRate;
            double start = TestMetrics.ThreadCpuSeconds();
            while (decoder.Read(block, 4096) > 0) { }
            elapsed += TestMetrics.ThreadCpuSeconds() - start;
        }
        double share = elapsed / (rounds * seconds);
        TestContext.Out.WriteLine($"{name}: {share * 100:F3} % of real time on one core");
        Assert.That(share, Is.LessThan(0.12));
    }
}
