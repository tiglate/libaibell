using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Alac.Tests;

/// <summary>ALAC in Core Audio Format files (Apple, Core Audio Format Specification 1.0).</summary>
public class CafTests
{
    [TestCase("s16_stereo_44k_deep", 2, 16)]
    [TestCase("s16_mono_8k", 1, 16)]
    [TestCase("s24_stereo_96k", 2, 24)]
    [TestCase("s16_6ch_48k", 6, 16)]
    public void FfmpegCafFiles_DecodeBitForBit(string name, int channels, int bits)
    {
        int[] reference = AlacFixtureTests.Reference(name);
        using AlacDecoder decoder = AlacDecoder.Open(File.OpenRead(AlacFixtureTests.Path(name + ".caf")));
        Assert.That(decoder.Channels, Is.EqualTo(channels));
        // FFmpeg's packet table counts the partial last packet as whole: the length comes from that packet's own header.
        Assert.That(decoder.TotalFrames, Is.EqualTo(reference.Length / channels));
        int[] decoded = AlacFixtureTests.ToInteger(AlacFixtureTests.DecodeAll(decoder), bits);
        Assert.That(decoded, Is.EqualTo(reference.Select(s => s >> (32 - bits)).ToArray()));
    }

    // A CAF file built here from the packets of an MP4 fixture.
    private sealed record Caf(bool BareCookie = true, int Priming = 0, int Remainder = 0, bool UnknownDataSize = false, bool FramesInTable = false,
        byte[]? Info = null, int TableCut = 0, string Format = "alac", bool DescFirst = true, bool Cookie = true);

    private static (byte[] File, int[] Reference, int Channels) Build(string name, Caf options)
    {
        using FileStream m4a = File.OpenRead(AlacFixtureTests.Path(name + ".m4a"));
        Mp4AlacTrack track = Mp4AlacTrack.Read(m4a);
        int channels = AlacConfig.Parse(track.Cookie).Channels;
        List<byte> table = [];
        List<byte> audio = [0, 0, 0, 0]; // mEditCount
        for (int p = 0; p < track.PacketCount; p++)
        {
            byte[] packet = new byte[track.Sizes[p]];
            m4a.Position = track.Offsets[p];
            m4a.ReadExactly(packet);
            audio.AddRange(packet);
            table.AddRange(Varint(packet.Length));
            if (options.FramesInTable) table.AddRange(Varint(track.StartFrames[p + 1] - track.StartFrames[p]));
        }
        long total = track.TotalFrames;
        long valid = total - options.Priming - options.Remainder;

        byte[] desc = new byte[32];
        BinaryPrimitives.WriteDoubleBigEndian(desc, AlacConfig.Parse(track.Cookie).SampleRate);
        Encoding.ASCII.GetBytes(options.Format).CopyTo(desc, 8);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(20), options.FramesInTable ? 0u : 4096u);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(24), (uint)channels);
        byte[] cookie = options.BareCookie ? track.Cookie[^24..] : track.Cookie;
        byte[] pakt = new byte[24 + table.Count - options.TableCut];
        BinaryPrimitives.WriteInt64BigEndian(pakt, track.PacketCount);
        BinaryPrimitives.WriteInt64BigEndian(pakt.AsSpan(8), valid);
        BinaryPrimitives.WriteInt32BigEndian(pakt.AsSpan(16), options.Priming);
        BinaryPrimitives.WriteInt32BigEndian(pakt.AsSpan(20), options.Remainder);
        table.Take(table.Count - options.TableCut).ToArray().CopyTo(pakt, 24);

        List<byte> file = [.. "caff"u8, 0, 1, 0, 0];
        List<byte[]> chunks = [];
        if (options.DescFirst) chunks.Add(Chunk("desc", desc));
        chunks.Add(Chunk("free", new byte[7]));
        if (!options.DescFirst) chunks.Add(Chunk("desc", desc));
        if (options.Cookie) chunks.Add(Chunk("kuki", cookie));
        chunks.Add(Chunk("pakt", pakt));
        if (options.Info is not null) chunks.Add(Chunk("info", options.Info));
        chunks.Add(Chunk("data", [.. audio], options.UnknownDataSize ? -1 : audio.Count));
        foreach (byte[] chunk in chunks) file.AddRange(chunk);

        int[] whole = AlacFixtureTests.Reference(name);
        int[] reference = whole.AsSpan(options.Priming * channels, (int)Math.Min(valid, whole.Length / channels - options.Priming) * channels).ToArray();
        return ([.. file], reference, channels);
    }

    private static byte[] Chunk(string type, byte[] data, long? size = null)
    {
        byte[] chunk = new byte[12 + data.Length];
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 0);
        BinaryPrimitives.WriteInt64BigEndian(chunk.AsSpan(4), size ?? data.Length);
        data.CopyTo(chunk, 12);
        return chunk;
    }

    // Table 2-9's encoding: 7 bits a byte, most significant first, the high bit on every byte but the last.
    private static byte[] Varint(long value)
    {
        List<byte> bytes = [(byte)(value & 0x7F)];
        for (value >>= 7; value > 0; value >>= 7) bytes.Insert(0, (byte)(0x80 | value & 0x7F));
        return [.. bytes];
    }

    private static int[] Decode(byte[] file, out AlacDecoder decoder)
    {
        decoder = AlacDecoder.Open(new MemoryStream(file));
        return AlacFixtureTests.ToInteger(AlacFixtureTests.DecodeAll(decoder), 16);
    }

    private static int[] Shifted(int[] reference) => [.. reference.Select(s => s >> 16)];

    [TestCase(false, false, false)]
    [TestCase(true, true, false)]
    [TestCase(true, false, true)]
    public void BuiltCafFiles_TrimPrimingAndRemainder(bool bareCookie, bool unknownDataSize, bool framesInTable)
    {
        (byte[] file, int[] reference, int channels) = Build("s16_stereo_44k", new Caf(bareCookie, Priming: 2112, Remainder: 1000,
            UnknownDataSize: unknownDataSize, FramesInTable: framesInTable));
        int[] decoded = Decode(file, out AlacDecoder decoder);
        using (decoder)
        {
            Assert.That(decoder.TotalFrames, Is.EqualTo(reference.Length / channels));
            Assert.That(decoded, Is.EqualTo(Shifted(reference)));
        }
    }

    [Test]
    public void Seek_LandsOnTheExactFrame_AfterThePriming()
    {
        (byte[] file, int[] reference, int channels) = Build("s16_stereo_44k", new Caf(Priming: 2112, Remainder: 500));
        using AlacDecoder decoder = AlacDecoder.Open(new MemoryStream(file));
        float[] block = new float[channels * 300];
        foreach (int target in new[] { 0, 1, 1983, 1984, 5000, reference.Length / channels - 300 })
        {
            Assert.That(decoder.Seek(target), Is.True);
            Assert.That(decoder.Read(block, 300), Is.EqualTo(300));
            Assert.That(AlacFixtureTests.ToInteger(block, 16), Is.EqualTo(Shifted(reference.AsSpan(target * channels, 300 * channels).ToArray())), $"frame {target}");
        }
    }

    [Test]
    public void InfoStrings_BecomeTags_AndDamagedOnesGivePartialTags()
    {
        static byte[] Info(int count, params string[] strings) =>
            [.. BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness((uint)count)), .. strings.SelectMany(s => Encoding.UTF8.GetBytes(s + "\0"))];
        byte[] info = Info(7, "title", "Caf Song", "artist", "One, Two", "album", "Records", "track number", "3/12", "year", "2024", "genre", "Jazz",
            "Custom Key", "ignored");
        (byte[] file, _, _) = Build("s16_mono_8k", new Caf(Info: info));
        using (AlacDecoder decoder = AlacDecoder.Open(new MemoryStream(file)))
        {
            AudioTags tags = decoder.Tags;
            Assert.That((tags.Title, tags.Album, tags.TrackNumber, tags.TrackTotal, tags.Year), Is.EqualTo(("Caf Song", "Records", 3, 12, 2024)));
            Assert.That(tags.Artists, Is.EqualTo(new[] { "One, Two" }));
            Assert.That(tags.Genres, Is.EqualTo(new[] { "Jazz" }));
        }
        // A count larger than the strings, and a value without its terminator: the pairs before the damage are kept.
        byte[] damaged = [.. Info(9, "title", "Kept", "album"), .. "No end"u8];
        (file, _, _) = Build("s16_mono_8k", new Caf(Info: damaged));
        using AlacDecoder partial = AlacDecoder.Open(new MemoryStream(file));
        Assert.That((partial.Tags.Title, partial.Tags.Album), Is.EqualTo(("Kept", (string?)null)));
    }

    [Test]
    public void ACutOffPacketTable_PlaysThePacketsItDescribes()
    {
        (byte[] file, int[] reference, int channels) = Build("s16_stereo_44k", new Caf(TableCut: 1));
        int[] decoded = Decode(file, out AlacDecoder decoder);
        decoder.Dispose();
        Assert.That(decoded.Length, Is.LessThan(reference.Length).And.GreaterThan(0));
        Assert.That(decoded, Is.EqualTo(Shifted(reference)[..decoded.Length]));
    }

    [Test]
    public void OtherFormatsAndDamagedHeaders_AreRefused()
    {
        Assert.Throws<NotSupportedException>(() => AlacDecoder.Open(new MemoryStream(Build("s16_mono_8k", new Caf(Format: "aac ")).File)));
        Assert.Throws<InvalidDataException>(() => AlacDecoder.Open(new MemoryStream(Build("s16_mono_8k", new Caf(DescFirst: false)).File)));
        Assert.Throws<InvalidDataException>(() => AlacDecoder.Open(new MemoryStream(Build("s16_mono_8k", new Caf(Cookie: false)).File)));
        byte[] file = Build("s16_mono_8k", new Caf()).File;
        file[5] = 2; // version 2
        Assert.Throws<NotSupportedException>(() => AlacDecoder.Open(new MemoryStream(file)));
    }

    [Test]
    public void HugeChunkSizes_AndACutOffDescription_AreInvalidData()
    {
        byte[] file = Build("s16_mono_8k", new Caf()).File;
        // The 'free' chunk after the description (at 8 + 12 + 32) given a size near Int64.MaxValue: nothing after it can be found.
        byte[] huge = [.. file];
        BinaryPrimitives.WriteInt64BigEndian(huge.AsSpan(56), long.MaxValue - 10);
        Assert.Throws<InvalidDataException>(() => AlacDecoder.Open(new MemoryStream(huge)));
        // The file cut inside its description.
        Assert.Throws<InvalidDataException>(() => AlacDecoder.Open(new MemoryStream(file[..30])));
    }

    [Test]
    public void Varints_FollowTable2_9()
    {
        byte[] table = [0x81, 0x00, 0x81, 0x02, 0x82, 0x01, 0x81, 0x80, 0x00, 0x7F, 0x80];
        int at = 0;
        Assert.That(new[] { CafAlacTrack.Varint(table, ref at), CafAlacTrack.Varint(table, ref at), CafAlacTrack.Varint(table, ref at),
            CafAlacTrack.Varint(table, ref at), CafAlacTrack.Varint(table, ref at), CafAlacTrack.Varint(table, ref at) },
            Is.EqualTo(new long[] { 128, 130, 257, 16384, 127, -1 }));
        at = 0;
        Assert.Throws<InvalidDataException>(() => CafAlacTrack.Varint(Enumerable.Repeat((byte)0xFF, 9).ToArray(), ref at));
    }

    [Test]
    public void Sniff_RecognizesCaf()
    {
        Assert.That(AlacDecoder.Sniff("caff\0\x01\0\0desc"u8), Is.True);
        Assert.That(AudioSniffer.Detect("caff\0\x01\0\0desc"u8), Is.EqualTo(AudioContainer.Caf));
    }
}
