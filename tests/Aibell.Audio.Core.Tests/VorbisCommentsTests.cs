using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Core.Tests;

public class VorbisCommentsTests
{
    internal static byte[] Block(string vendor, params string[] fields)
    {
        using MemoryStream block = new();
        void Text(byte[] bytes)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)bytes.Length);
            block.Write(length);
            block.Write(bytes);
        }
        Text(Encoding.UTF8.GetBytes(vendor));
        Span<byte> count = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(count, (uint)fields.Length);
        block.Write(count);
        foreach (string field in fields) Text(Encoding.UTF8.GetBytes(field));
        return block.ToArray();
    }

    internal static byte[] Picture(PictureType type, string mediaType, string description, int width, int height, byte[] data)
    {
        using MemoryStream picture = new();
        void UInt(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            picture.Write(bytes);
        }
        void Bytes(byte[] bytes)
        {
            UInt((uint)bytes.Length);
            picture.Write(bytes);
        }
        UInt((uint)type);
        Bytes(Encoding.ASCII.GetBytes(mediaType));
        Bytes(Encoding.UTF8.GetBytes(description));
        UInt((uint)width);
        UInt((uint)height);
        UInt(24);
        UInt(0);
        Bytes(data);
        return picture.ToArray();
    }

    [Test]
    public void Parse_ReadsTheVendorAndTheFieldsInOrder()
    {
        VorbisComments comments = VorbisComments.Parse(Block("Encoder 1.0", "TITLE=Song", "ARTIST=One", "artist=Two", "Album=Zażółć — 日本"));
        Assert.That(comments.Vendor, Is.EqualTo("Encoder 1.0"));
        Assert.That(comments.Fields, Has.Count.EqualTo(4));
        Assert.That(comments.Fields[2], Is.EqualTo(new VorbisCommentField("artist", "Two")));
        Assert.That(comments["title"], Is.EqualTo("Song"));
        Assert.That(comments["ALBUM"], Is.EqualTo("Zażółć — 日本"));
        Assert.That(comments.GetValues("Artist"), Is.EqualTo(new[] { "One", "Two" }));
        Assert.That(comments["GENRE"], Is.Null);
        Assert.That(comments.GetValues("GENRE"), Is.Empty);
    }

    [Test]
    public void Parse_KeepsEqualsSignsAndEmptyValues()
    {
        VorbisComments comments = VorbisComments.Parse(Block("", "COMMENT=a=b", "EMPTY="));
        Assert.That(comments["COMMENT"], Is.EqualTo("a=b"));
        Assert.That(comments["EMPTY"], Is.EqualTo(""));
    }

    [Test]
    public void Parse_SkipsFieldsWithoutANameOrWithAnInvalidOne()
    {
        VorbisComments comments = VorbisComments.Parse(Block("v", "no equals sign", "=value", "BAD\u007FNAME=x", "GOOD=yes"));
        Assert.That(comments.Fields, Is.EqualTo(new[] { new VorbisCommentField("GOOD", "yes") }));
    }

    [Test]
    public void Parse_KeepsTheFieldsBeforeTruncation()
    {
        byte[] block = Block("v", "A=1", "B=2", "C=3");
        VorbisComments comments = VorbisComments.Parse(block.AsSpan(0, block.Length - 2));
        Assert.That(comments.Fields.Select(f => f.Name), Is.EqualTo(new[] { "A", "B" }));
    }

    [Test]
    public void Parse_ToleratesLengthsLargerThanTheData()
    {
        byte[] block = Block("v", "A=1");
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(5), uint.MaxValue);
        Assert.That(VorbisComments.Parse(block).Fields, Has.Count.EqualTo(1));
        BinaryPrimitives.WriteUInt32LittleEndian(block, uint.MaxValue);
        VorbisComments empty = VorbisComments.Parse(block);
        Assert.That((empty.Vendor, empty.Fields.Count), Is.EqualTo(("", 0)));
        Assert.That(VorbisComments.Parse([]).Fields, Is.Empty);
    }

    [Test]
    public void Parse_DecodesMetadataBlockPictureFields()
    {
        byte[] image = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3];
        string encoded = Convert.ToBase64String(Picture(PictureType.FrontCover, "image/png", "Cover", 300, 200, image));
        VorbisComments comments = VorbisComments.Parse(Block("v", "TITLE=x", "METADATA_BLOCK_PICTURE=" + encoded, "metadata_block_picture=not base64!"));
        Assert.That(comments.Pictures, Has.Count.EqualTo(1));
        AudioPicture picture = comments.Pictures[0];
        Assert.That((picture.Type, picture.MediaType, picture.Description, picture.Width, picture.Height, picture.ColorDepth), Is.EqualTo((PictureType.FrontCover, "image/png", "Cover", 300, 200, 24)));
        Assert.That(picture.Data, Is.EqualTo(image));
        Assert.That(picture.IsLink, Is.False);
        Assert.That(comments.Fields, Has.Count.EqualTo(3));
    }

    [Test]
    public void AudioPicture_RefusesTruncatedOrInconsistentData()
    {
        byte[] picture = Picture(PictureType.BackCover, "-->", "", 0, 0, Encoding.ASCII.GetBytes("https://example.org/a.png"));
        Assert.That(AudioPicture.TryParse(picture)!.IsLink, Is.True);
        for (int length = 0; length < picture.Length; length += 5) Assert.That(AudioPicture.TryParse(picture.AsSpan(0, length)), Is.Null, $"length {length}");
        BinaryPrimitives.WriteUInt32BigEndian(picture.AsSpan(4), uint.MaxValue);
        Assert.That(AudioPicture.TryParse(picture), Is.Null);
    }

    [Test]
    public void AudioPicture_KeepsReservedTypes()
    {
        Assert.That(AudioPicture.TryParse(Picture((PictureType)42, "image/jpeg", "", 1, 1, [1]))!.Type, Is.EqualTo((PictureType)42));
    }
}
