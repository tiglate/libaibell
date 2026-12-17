using System.Buffers.Binary;
using Aibell.Audio.Flac;
using Aibell.Audio.Opus;

namespace Aibell.Audio.Caf.Tests;

public class CafFlacOpusTests
{
    private static string Path(string name) => System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "caf", name);

    private static float[] DecodeAll(IAudioDecoder decoder)
    {
        List<float> all = [];
        float[] block = new float[decoder.Channels * 1000];
        int got;
        while ((got = decoder.Read(block, 1000)) > 0) all.AddRange(block.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    private static byte[] Replace(byte[] caf, string type, Func<byte[], byte[]?> change) =>
        CafBuilder.Join(CafBuilder.Chunks(caf).Select(c => c.Type == type ? (c.Type, change(c.Body)) : (c.Type, (byte[]?)c.Body))
            .Where(c => c.Item2 is not null).Select(c => (c.Type, c.Item2!)));

    private static byte[] Insert(byte[] caf, string after, string type, byte[] body) =>
        CafBuilder.Join(CafBuilder.Chunks(caf).SelectMany(c => c.Type == after ? new[] { c, (type, body) } : [c]));

    // ---- FLAC ---------------------------------------------------------------------------------------------------------------------------

    private static float[] FlacReference(out long frames)
    {
        using FlacDecoder flac = FlacDecoder.Open(File.OpenRead(Path("flac_stereo_44k.flac")));
        frames = flac.TotalFrames;
        return DecodeAll(flac);
    }

    [Test]
    public void Flac_DecodesAsTheFlacFile()
    {
        float[] expected = FlacReference(out long frames);
        using CafTrack caf = CafDecoder.Open(File.OpenRead(Path("flac_stereo_44k.caf")));
        Assert.Multiple(() =>
        {
            Assert.That((caf.SampleRate, caf.Channels, caf.TotalFrames), Is.EqualTo((44100, 2, frames)));
            Assert.That(DecodeAll(caf), Is.EqualTo(expected));
        });
        Assert.That(caf.Seek(frames / 2), Is.True);
        float[] tail = DecodeAll(caf);
        Assert.That(tail, Is.EqualTo(expected[(int)(frames / 2 * 2)..]));
    }

    [Test]
    public void FlacCookie_IsTakenAsABox_ItsContents_OrANativeHeader()
    {
        float[] expected = FlacReference(out _);
        byte[] file = File.ReadAllBytes(Path("flac_stereo_44k.caf"));
        byte[] box = CafBuilder.Chunks(file).Single(c => c.Type == "kuki").Body;
        byte[] contents = box[8..];
        byte[] native = [.. "fLaC"u8, .. contents[4..]];
        foreach (byte[] cookie in new[] { contents, native })
        {
            using CafTrack caf = CafDecoder.Open(new MemoryStream(Replace(file, "kuki", _ => cookie)));
            Assert.That(DecodeAll(caf), Is.EqualTo(expected));
        }
    }

    [Test]
    public void FlacCookie_WithMoreBlocks_KeepsTheWholeOnes_AndMarksTheLast()
    {
        byte[] streamInfo = [0, 0, 0, 34, .. new byte[34]];
        byte[] padding = [1, 0, 0, 4, 0, 0, 0, 0];
        byte[] header = CafDecoder.FlacHeader([0, 0, 0, 0, .. streamInfo, .. padding, 1, 0, 0, 9, 0]);
        Assert.That(header, Is.EqualTo((byte[])[.. "fLaC"u8, .. streamInfo, 0x81, 0, 0, 4, 0, 0, 0, 0]));
    }

    [Test]
    public void FlacWithoutAUsableCookie_IsRefused()
    {
        byte[] file = File.ReadAllBytes(Path("flac_stereo_44k.caf"));
        Assert.Throws<InvalidDataException>(() => CafDecoder.Open(new MemoryStream(Replace(file, "kuki", _ => null))));
        Assert.Throws<InvalidDataException>(() => CafDecoder.FlacHeader([1, 0, 0, 0, 0, 0, 0, 34, .. new byte[34]]));
        Assert.Throws<InvalidDataException>(() => CafDecoder.FlacHeader([0, 0, 0, 0, 4, 0, 0, 34, .. new byte[34]]));
        Assert.Throws<InvalidDataException>(() => CafDecoder.FlacHeader([0, 0, 0, 0, 0, 0, 0, 34, 0]));
    }

    // ---- Opus ---------------------------------------------------------------------------------------------------------------------------

    private static float[] OpusReference(out long frames, out int preSkip)
    {
        byte[] ogg = File.ReadAllBytes(Path("opus_stereo_48k.opus"));
        int head = ogg.AsSpan().IndexOf("OpusHead"u8);
        preSkip = BinaryPrimitives.ReadUInt16LittleEndian(ogg.AsSpan(head + 10));
        using OggOpusDecoder opus = OggOpusDecoder.Open(new MemoryStream(ogg));
        frames = opus.TotalFrames;
        return DecodeAll(opus);
    }

    [Test]
    public void Opus_AsFFmpegWritesIt_PlaysEveryDecodedFrame()
    {
        // FFmpeg writes no pre-skip (no priming frames) and a packet table whose frame count exceeds the packets'.
        float[] expected = OpusReference(out long frames, out int preSkip);
        using CafTrack caf = CafDecoder.Open(File.OpenRead(Path("opus_stereo_48k.caf")));
        Assert.That((caf.SampleRate, caf.Channels), Is.EqualTo((48000, 2)));
        float[] all = DecodeAll(caf);
        Assert.That(all.Length / 2, Is.EqualTo(caf.TotalFrames));
        Assert.That(all[(preSkip * 2)..(int)((preSkip + frames) * 2)], Is.EqualTo(expected));
    }

    [Test]
    public void Opus_WithItsPacketTable_IsTrimmedAsTheOggFile()
    {
        float[] expected = OpusReference(out long frames, out int preSkip);
        byte[] file = File.ReadAllBytes(Path("opus_stereo_48k.caf"));
        file = Replace(file, "desc", desc =>
        {
            BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(20), 960);
            return desc;
        });
        file = Replace(file, "pakt", pakt =>
        {
            long packets = BinaryPrimitives.ReadInt64BigEndian(pakt);
            BinaryPrimitives.WriteInt64BigEndian(pakt.AsSpan(8), frames);
            BinaryPrimitives.WriteInt32BigEndian(pakt.AsSpan(16), preSkip);
            BinaryPrimitives.WriteInt32BigEndian(pakt.AsSpan(20), (int)(packets * 960 - preSkip - frames));
            return pakt;
        });
        using CafTrack caf = CafDecoder.Open(new MemoryStream(file));
        Assert.That(caf.TotalFrames, Is.EqualTo(frames));
        Assert.That(DecodeAll(caf), Is.EqualTo(expected));
    }

    [Test]
    public void Opus_WithAnIdentificationHeaderCookie_TakesItsPreSkip()
    {
        float[] expected = OpusReference(out long frames, out int preSkip);
        byte[] ogg = File.ReadAllBytes(Path("opus_stereo_48k.opus"));
        byte[] head = ogg.AsSpan(ogg.AsSpan().IndexOf("OpusHead"u8), 19).ToArray();
        byte[] file = Insert(File.ReadAllBytes(Path("opus_stereo_48k.caf")), "desc", "kuki", head);
        using CafTrack caf = CafDecoder.Open(new MemoryStream(file));
        float[] all = DecodeAll(caf);
        Assert.That(all[..(int)(frames * 2)], Is.EqualTo(expected));
        Assert.That(caf.TotalFrames, Is.GreaterThanOrEqualTo(frames));
    }

    [Test]
    public void Opus_OfMoreThanTwoChannels_NeedsAnIdentificationHeader()
    {
        byte[] file = Replace(File.ReadAllBytes(Path("opus_stereo_48k.caf")), "desc", desc =>
        {
            BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(24), 6);
            return desc;
        });
        Assert.Throws<NotSupportedException>(() => CafDecoder.Open(new MemoryStream(file)));
        byte[] mono = [.. "OpusHead"u8, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        byte[] mismatched = Insert(File.ReadAllBytes(Path("opus_stereo_48k.caf")), "desc", "kuki", mono);
        Assert.Throws<InvalidDataException>(() => CafDecoder.Open(new MemoryStream(mismatched)));
    }

    [Test]
    public void Opus_AtAnotherDescriptionRate_ScalesThePacketTable()
    {
        // The packet table counts frames at the description's rate (24 kHz here); the decoder plays at 48 kHz.
        float[] expected = OpusReference(out long frames, out int preSkip);
        byte[] file = File.ReadAllBytes(Path("opus_stereo_48k.caf"));
        file = Replace(file, "desc", desc =>
        {
            BinaryPrimitives.WriteDoubleBigEndian(desc, 24000);
            return desc;
        });
        file = Replace(file, "pakt", pakt =>
        {
            BinaryPrimitives.WriteInt64BigEndian(pakt.AsSpan(8), frames / 2);
            BinaryPrimitives.WriteInt32BigEndian(pakt.AsSpan(16), preSkip / 2);
            return pakt;
        });
        using CafTrack caf = CafDecoder.Open(new MemoryStream(file));
        Assert.That(caf.SampleRate, Is.EqualTo(48000));
        Assert.That(caf.TotalFrames, Is.EqualTo(frames / 2 * 2));
        Assert.That(DecodeAll(caf), Is.EqualTo(expected[..(int)(frames / 2 * 2 * 2)]));
    }

    [Test]
    public void ADamagedPacketTable_TrimsNothing_AndAFailedOpenLeavesTheStreamOpen()
    {
        // A packet of 0 bytes is invalid: the FLAC stream still plays whole.
        float[] expected = FlacReference(out long frames);
        byte[] file = Replace(File.ReadAllBytes(Path("flac_stereo_44k.caf")), "pakt", pakt => [.. pakt[..24], 0]);
        using (CafTrack caf = CafDecoder.Open(new MemoryStream(file)))
        {
            Assert.That(caf.TotalFrames, Is.EqualTo(frames));
            Assert.That(DecodeAll(caf), Is.EqualTo(expected));
        }

        // A data chunk that holds no FLAC frames fails the open; the caller still owns the stream.
        byte[] empty = Replace(File.ReadAllBytes(Path("flac_stereo_44k.caf")), "data", _ => [0, 0, 0, 0, 1, 2, 3]);
        using MemoryStream stream = new(empty);
        try
        {
            CafDecoder.Open(stream).Dispose();
        }
        catch (InvalidDataException)
        {
        }
        Assert.That(stream.CanRead, Is.True);
    }

    [TestCase("flac_stereo_44k.caf")]
    [TestCase("opus_stereo_48k.caf")]
    [Retry(3)]
    public void Decoding_AllocatesNothingOnceRunning(string name)
    {
        using CafTrack caf = CafDecoder.Open(File.OpenRead(Path(name)));
        float[] buffer = new float[caf.Channels * 1024];
        caf.Read(buffer, 1024);
        long before = GC.GetAllocatedBytesForCurrentThread();
        while (caf.Read(buffer, 1024) > 0)
        {
        }
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }
}
