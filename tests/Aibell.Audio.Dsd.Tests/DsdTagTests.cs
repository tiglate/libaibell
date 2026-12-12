using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Dsd.Tests;

/// <summary>Tags of DSD files: the DSF metadata chunk (an ID3v2 tag the header points at) and the DSDIFF ID3, DIIN and COMT chunks.</summary>
public class DsdTagTests
{
    private const int Rate = 64 * 44100;

    private static byte[][] Bits() => DsdTestFiles.Modulate(Rate, 2, 65536, (c, t) => 0.25 * Math.Sin(2 * Math.PI * 1000 * t));

    private static byte[] Id3v2(string title, string artist)
    {
        static byte[] Frame(string id, string value)
        {
            byte[] text = [3, .. Encoding.UTF8.GetBytes(value)];
            return [.. Encoding.ASCII.GetBytes(id), 0, 0, 0, (byte)text.Length, 0, 0, .. text];
        }
        byte[] body = [.. Frame("TIT2", title), .. Frame("TPE1", artist)];
        return [.. "ID3"u8, 4, 0, 0, 0, 0, 0, (byte)body.Length, .. body];
    }

    private static byte[] Chunk(string id, byte[] data)
    {
        byte[] header = new byte[12];
        Encoding.ASCII.GetBytes(id).CopyTo(header, 0);
        BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(4), data.Length);
        return [.. header, .. data, .. data.Length % 2 == 1 ? new byte[1] : []];
    }

    private static byte[] Counted(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        byte[] count = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(count, (uint)bytes.Length);
        return [.. count, .. bytes];
    }

    // Appends chunks inside the FRM8 form and fixes its size.
    private static byte[] WithChunks(byte[] dff, params byte[][] chunks)
    {
        byte[] file = [.. dff, .. chunks.SelectMany(c => c)];
        BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(4), file.Length - 12);
        return file;
    }

    private static byte[] Comments(params (int Type, string Text)[] comments)
    {
        List<byte> data = [(byte)(comments.Length >> 8), (byte)comments.Length];
        foreach ((int type, string text) in comments)
        {
            data.AddRange([0x07, 0xE9, 1, 2, 3, 4, (byte)(type >> 8), (byte)type, 0, 0]);
            byte[] counted = Counted(text);
            data.AddRange(counted);
            if ((counted.Length - 4) % 2 == 1) data.Add(0);
        }
        return [.. data];
    }

    [Test]
    public void Dsf_MetadataChunk()
    {
        byte[] dsf = DsdTestFiles.Dsf(Rate, Bits());
        byte[] file = [.. dsf, .. Id3v2("DSF Title", "DSF Artist")];
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(12), file.Length);
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(20), dsf.Length);

        using DsfDecoder decoder = DsfDecoder.Open(new MemoryStream(file));
        using DsfDecoder plain = DsfDecoder.Open(new MemoryStream(dsf));

        Assert.That((decoder.Tags.Title, decoder.Tags.Artist), Is.EqualTo(("DSF Title", "DSF Artist")));
        Assert.That(plain.Tags, Is.SameAs(AudioTags.Empty));
        Assert.That(decoder.TotalFrames, Is.EqualTo(plain.TotalFrames));
    }

    [Test]
    public void Dsf_PointerPastTheEnd_GivesNoTags()
    {
        byte[] file = DsdTestFiles.Dsf(Rate, Bits());
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(20), file.Length + 100);
        using DsfDecoder decoder = DsfDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.Tags, Is.SameAs(AudioTags.Empty));
    }

    [Test]
    public void Dff_Id3ChunkFilledFromDiinAndComt_AndAudioIsUnchanged()
    {
        byte[] dff = DsdTestFiles.Dff(Rate, Bits());
        byte[] diin = Chunk("DIIN", [.. Chunk("EMID", "id"u8.ToArray()), .. Chunk("DITI", Counted("Master Title")), .. Chunk("DIAR", Counted("Master Artist"))]);
        byte[] comt = Chunk("COMT", Comments((3, "History"), (0, "General note")));
        byte[] file = WithChunks(dff, diin, comt, Chunk("ID3 ", Id3v2("ID3 Title", "")));

        using DffDecoder decoder = DffDecoder.Open(new MemoryStream(file));
        using DffDecoder plain = DffDecoder.Open(new MemoryStream(dff));

        Assert.That((decoder.Tags.Title, decoder.Tags.Artist, decoder.Tags.Comment), Is.EqualTo(("ID3 Title", "Master Artist", "General note")));
        float[] expected = new float[4096 * 2], actual = new float[4096 * 2];
        plain.Read(expected, 4096);
        decoder.Read(actual, 4096);
        Assert.That(actual, Is.EqualTo(expected));
    }

    [Test]
    public void Dff_DiinAlone_AndDamagedChunks()
    {
        byte[] dff = DsdTestFiles.Dff(Rate, Bits());
        byte[] file = WithChunks(dff, Chunk("DIIN", Chunk("DITI", Counted("Only Title"))), Chunk("COMT", [0, 1, 0, 0]));
        using DffDecoder decoder = DffDecoder.Open(new MemoryStream(file));
        Assert.That((decoder.Tags.Title, decoder.Tags.Comment), Is.EqualTo(("Only Title", (string?)null)));
        using DffDecoder plain = DffDecoder.Open(new MemoryStream(dff));
        Assert.That(plain.Tags, Is.SameAs(AudioTags.Empty));
    }
}
