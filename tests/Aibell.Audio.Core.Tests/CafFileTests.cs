using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Core.Tests;

public class CafFileTests
{
    [Test]
    public void Varints_FollowTable2_9()
    {
        byte[] table = [0x81, 0x00, 0x81, 0x02, 0x82, 0x01, 0x81, 0x80, 0x00, 0x7F, 0x80];
        int at = 0;
        Assert.That(new[] { CafFile.Varint(table, ref at), CafFile.Varint(table, ref at), CafFile.Varint(table, ref at),
            CafFile.Varint(table, ref at), CafFile.Varint(table, ref at), CafFile.Varint(table, ref at) },
            Is.EqualTo(new long[] { 128, 130, 257, 16384, 127, -1 }));
        at = 0;
        Assert.Throws<InvalidDataException>(() => CafFile.Varint(Enumerable.Repeat((byte)0xFF, 9).ToArray(), ref at));
    }

    private static byte[] Chunk(string type, byte[] data, long? size = null)
    {
        byte[] chunk = new byte[12 + data.Length];
        Encoding.ASCII.GetBytes(type).CopyTo(chunk, 0);
        BinaryPrimitives.WriteInt64BigEndian(chunk.AsSpan(4), size ?? data.Length);
        data.CopyTo(chunk, 12);
        return chunk;
    }

    private static byte[] Desc(string format, int bytesPerPacket, int framesPerPacket, int channels = 2)
    {
        byte[] desc = new byte[32];
        BinaryPrimitives.WriteDoubleBigEndian(desc, 44100);
        Encoding.ASCII.GetBytes(format).CopyTo(desc, 8);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(16), (uint)bytesPerPacket);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(20), (uint)framesPerPacket);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(24), (uint)channels);
        return desc;
    }

    private static byte[] Pakt(long packets, long valid, int priming, int remainder, params byte[] entries)
    {
        byte[] pakt = new byte[24 + entries.Length];
        BinaryPrimitives.WriteInt64BigEndian(pakt, packets);
        BinaryPrimitives.WriteInt64BigEndian(pakt.AsSpan(8), valid);
        BinaryPrimitives.WriteInt32BigEndian(pakt.AsSpan(16), priming);
        BinaryPrimitives.WriteInt32BigEndian(pakt.AsSpan(20), remainder);
        entries.CopyTo(pakt, 24);
        return pakt;
    }

    private static CafFile Read(params byte[][] chunks) => CafFile.Read(new MemoryStream([.. "caff\0\x01\0\0"u8.ToArray(), .. chunks.SelectMany(c => c)]));

    [Test]
    public void ConstantPackets_ComeFromTheDescription_AndTheDataChunk()
    {
        CafFile file = Read(Chunk("desc", Desc("ima4", 68, 64)), Chunk("free", new byte[7]), Chunk("data", new byte[4 + 68 * 3 + 10]));
        (long[] offsets, int[] sizes, long[] starts) = file.Packets(0);
        Assert.Multiple(() =>
        {
            Assert.That(file.SampleRate, Is.EqualTo(44100));
            Assert.That(CafFile.Name(file.FormatId), Is.EqualTo("ima4"));
            Assert.That(file.Channels, Is.EqualTo(2));
            Assert.That(offsets, Is.EqualTo(new long[] { file.DataStart, file.DataStart + 68, file.DataStart + 136 }));
            Assert.That(sizes, Is.EqualTo(new[] { 68, 68, 68 }));
            Assert.That(starts, Is.EqualTo(new long[] { 0, 64, 128, 192 }));
            Assert.That(file.Presentation(192), Is.Null);
        });
    }

    [Test]
    public void PacketTable_GivesVariableSizes_AndTheTrim()
    {
        // Three AAC-like packets of 1024 frames: 5, 130 and 7 bytes.
        byte[] pakt = Pakt(3, 1000, 1024, 1024 * 3 - 1024 - 1000, 5, 0x81, 0x02, 7);
        CafFile file = Read(Chunk("desc", Desc("aac ", 0, 1024)), Chunk("pakt", pakt), Chunk("data", new byte[4 + 142], size: -1));
        (long[] offsets, int[] sizes, long[] starts) = file.Packets(0);
        Assert.Multiple(() =>
        {
            Assert.That(sizes, Is.EqualTo(new[] { 5, 130, 7 }));
            Assert.That(offsets[1] - offsets[0], Is.EqualTo(5));
            Assert.That(starts[^1], Is.EqualTo(3072));
            Assert.That(file.Presentation(3072), Is.EqualTo(((long)1024, (long)1000)));
            // A table that claims more frames than there are is set aside.
            Assert.That(file.Presentation(1500), Is.Null);
        });
    }

    [Test]
    public void ChannelLayout_AndInfo_AreKept()
    {
        byte[] chan = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(chan, 121u << 16 | 6);
        byte[] info = [0, 0, 0, 2, .. "title\0Song\0artist\0Someone\0"u8.ToArray()];
        CafFile file = Read(Chunk("desc", Desc("lpcm", 12, 1, 6)), Chunk("chan", chan), Chunk("info", info), Chunk("data", new byte[4 + 24]));
        Assert.Multiple(() =>
        {
            Assert.That(file.ChannelLayout, Is.EqualTo(chan));
            Assert.That(file.Tags.Title, Is.EqualTo("Song"));
            Assert.That(file.Tags.Artists, Is.EqualTo(new[] { "Someone" }));
        });
    }

    [Test]
    public void DamagedFiles_AreRefused()
    {
        Assert.Throws<InvalidDataException>(() => CafFile.Read(new MemoryStream("caff"u8.ToArray())));
        Assert.Throws<NotSupportedException>(() => CafFile.Read(new MemoryStream("caff\0\x02\0\0"u8.ToArray())));
        Assert.Throws<InvalidDataException>(() => Read(Chunk("data", new byte[8]), Chunk("desc", Desc("lpcm", 4, 1))));
        Assert.Throws<InvalidDataException>(() => Read(Chunk("desc", Desc("lpcm", 4, 1))));
        Assert.Throws<InvalidDataException>(() => Read(Chunk("desc", Desc("lpcm", 4, 1, 0)), Chunk("data", new byte[8])));
        Assert.Throws<InvalidDataException>(() => Read(Chunk("desc", Desc("aac ", 0, 1024)), Chunk("data", new byte[8])).Packets(0));
    }
}
