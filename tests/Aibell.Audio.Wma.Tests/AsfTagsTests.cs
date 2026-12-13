using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Wma.Tests;

public class AsfTagsTests
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1, 2, 3];

    private static byte[] Utf16(string s) => Encoding.Unicode.GetBytes(s + "\0");

    private static byte[] Word(int value)
    {
        byte[] b = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)value);
        return b;
    }

    private static byte[] Dword(uint value)
    {
        byte[] b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        return b;
    }

    private static byte[] AsfObject(Guid id, byte[] body)
    {
        byte[] o = new byte[24 + body.Length];
        id.TryWriteBytes(o);
        BinaryPrimitives.WriteUInt64LittleEndian(o.AsSpan(16), (ulong)o.Length);
        body.CopyTo(o, 24);
        return o;
    }

    // Clause 3.11: count, then name length, name, value type, value length, value.
    private static byte[] Extended(params (string Name, int Type, byte[] Value)[] items)
    {
        List<byte> b = [.. Word(items.Length)];
        foreach ((string name, int type, byte[] value) in items)
        {
            byte[] n = Utf16(name);
            b.AddRange(Word(n.Length));
            b.AddRange(n);
            b.AddRange(Word(type));
            b.AddRange(Word(value.Length));
            b.AddRange(value);
        }
        return [.. b];
    }

    private static byte[] Picture(byte type, string mime, string description, byte[] data) =>
        [type, .. Dword((uint)data.Length), .. Utf16(mime), .. Utf16(description), .. data];

    // Clause 3.4 around clause 4.8: reserved GUID and WORD, data size, then a Metadata Library Object with the given records.
    private static byte[] HeaderExtension(params (int Stream, string Name, int Type, byte[] Data)[] records)
    {
        List<byte> library = [.. Word(records.Length)];
        foreach ((int stream, string name, int type, byte[] data) in records)
        {
            byte[] n = Utf16(name);
            library.AddRange([.. Word(0), .. Word(stream), .. Word(n.Length), .. Word(type), .. Dword((uint)data.Length)]);
            library.AddRange(n);
            library.AddRange(data);
        }
        byte[] inner = AsfObject(AsfTags.MetadataLibraryObject, [.. library]);
        return [.. new byte[16], .. Word(6), .. Dword((uint)inner.Length), .. inner];
    }

    private static AudioTags OpenTags(byte[] file)
    {
        using WmaDecoder decoder = WmaDecoder.Open(new MemoryStream(file));
        return decoder.Tags;
    }

    private static byte[] Fixture() => File.ReadAllBytes(SpecVectorTests.FixturePath("wma", "tags.wma"));

    // Inserts an object at the start of the header's children, fixing the header's size and child count.
    private static byte[] WithHeaderObject(byte[] file, byte[] obj)
    {
        byte[] result = [.. file.AsSpan(0, 30), .. obj, .. file.AsSpan(30)];
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(16), BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(16)) + (ulong)obj.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(24), BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(24)) + 1);
        return result;
    }

    [Test]
    public void Tags_ComeFromTheFFmpegContentDescriptions()
    {
        AudioTags tags = OpenTags(Fixture());
        Assert.Multiple(() =>
        {
            Assert.That(tags.Title, Is.EqualTo("Fixture Tone"));
            Assert.That(tags.Artists, Is.EqualTo(new[] { "Aibell" }));
            Assert.That(tags.Album, Is.EqualTo("Fixtures"));
            Assert.That(tags.AlbumArtist, Is.EqualTo("Aibell Tests"));
            Assert.That(tags.Composer, Is.EqualTo("Generator"));
            Assert.That(tags.Genres, Is.EqualTo(new[] { "Electronic" }));
            Assert.That((tags.TrackNumber, tags.TrackTotal), Is.EqualTo((3, 12)));
            Assert.That((tags.DiscNumber, tags.DiscTotal), Is.EqualTo((1, 2)));
            Assert.That(tags.Year, Is.EqualTo(2024));
            Assert.That(tags.Comment, Is.EqualTo("Synthetic"));
            Assert.That(tags.Copyright, Is.EqualTo("CC0"));
            Assert.That(tags.ReplayGain.TrackGain, Is.EqualTo(-6.5).Within(1e-9));
            Assert.That(tags.ReplayGain.TrackPeak, Is.EqualTo(0.5).Within(1e-9));
        });
    }

    [Test]
    public void FilesWithoutTags_GiveEmptyTags()
    {
        using WmaDecoder decoder = WmaDecoder.Open(File.OpenRead(SpecVectorTests.FixturePath("wma", "v2_stereo_44k_128.wma")));
        Assert.That(decoder.Tags, Is.SameAs(AudioTags.Empty));
    }

    [Test]
    public void MetadataLibraryPictures_AreRead()
    {
        byte[] extension = AsfObject(AsfTags.HeaderExtensionObject,
            HeaderExtension((0, "WM/Picture", 1, Picture(3, "image/png", "Front", Png)), (1, "WM/Lyrics", 0, Utf16("per-stream, not a tag"))));
        AudioTags tags = OpenTags(WithHeaderObject(Fixture(), extension));
        Assert.That(tags.Title, Is.EqualTo("Fixture Tone"));
        Assert.That(tags.Pictures, Has.Count.EqualTo(1));
        Assert.That(tags.FrontCover!.MediaType, Is.EqualTo("image/png"));
        Assert.That(tags.FrontCover.Description, Is.EqualTo("Front"));
        Assert.That(tags.FrontCover.Data, Is.EqualTo(Png));
        Assert.That(tags.Lyrics, Is.Null);
    }

    [Test]
    public void ExtendedDescriptors_MapEveryValueType()
    {
        AsfTags reader = new();
        reader.ReadExtendedContentDescription(Extended(
            ("WM/Picture", 1, Picture(4, "", "", Png)),
            ("WM/Track", 3, Dword(4)),
            ("WM/PartOfSet", 5, Word(2)),
            ("WM/Year", 4, [.. Dword(1999), .. Dword(0)]),
            ("WM/Genre", 0, Utf16("Rock")),
            ("WM/Genre", 0, Utf16("Pop")),
            ("WM/Lyrics", 0, Utf16("la la")),
            ("IsVBR", 2, Dword(1)),
            ("Odd", 9, [1, 2])));
        AudioTags tags = reader.ToAudioTags();
        Assert.Multiple(() =>
        {
            Assert.That(tags.TrackNumber, Is.EqualTo(5), "WM/Track counts from 0");
            Assert.That(tags.DiscNumber, Is.EqualTo(2));
            Assert.That(tags.Year, Is.EqualTo(1999));
            Assert.That(tags.Genres, Is.EqualTo(new[] { "Rock", "Pop" }));
            Assert.That(tags.Lyrics, Is.EqualTo("la la"));
            Assert.That(tags.Pictures.Single().Type, Is.EqualTo(PictureType.BackCover));
            Assert.That(tags.Pictures.Single().MediaType, Is.EqualTo("image/png"), "an empty MIME type is guessed from the data");
            Assert.That(tags.FrontCover, Is.SameAs(tags.Pictures[0]), "without a front cover the first picture stands in");
        });
    }

    [Test]
    public void TrackNumber_IsPreferredToTheZeroBasedTrack()
    {
        AsfTags reader = new();
        reader.ReadExtendedContentDescription(Extended(("WM/Track", 3, Dword(0)), ("WM/TrackNumber", 0, Utf16("7"))));
        Assert.That(reader.ToAudioTags().TrackNumber, Is.EqualTo(7));
    }

    [Test]
    public void ContentDescription_FillsTheCoreFields()
    {
        byte[][] strings = [Utf16("T"), Utf16("A"), Utf16("C"), Utf16("D"), Utf16("R")];
        byte[] body = [.. strings.SelectMany(s => Word(s.Length)), .. strings.SelectMany(s => s)];
        AsfTags reader = new();
        reader.ReadContentDescription(body);
        AudioTags tags = reader.ToAudioTags();
        Assert.That((tags.Title, tags.Artist, tags.Copyright, tags.Comment), Is.EqualTo(("T", "A", "C", "D")));
    }

    [Test]
    public void DamagedObjects_GiveWhatCameBeforeTheDamage()
    {
        byte[] extended = Extended(("WM/AlbumTitle", 0, Utf16("Kept")), ("WM/Composer", 0, Utf16("Lost")));
        AsfTags reader = new();
        reader.ReadExtendedContentDescription(extended.AsSpan(0, extended.Length - 3));
        reader.ReadContentDescription([200, 0, 0, 0, 0, 0, 0, 0, 0, 0, 65, 0]);
        reader.ReadContentDescription([1]);
        reader.ReadExtendedContentDescription([5]);
        reader.ReadHeaderExtension(new byte[10]);
        byte[] extension = HeaderExtension((0, "WM/Picture", 1, Picture(3, "image/png", "", Png)));
        BinaryPrimitives.WriteUInt64LittleEndian(extension.AsSpan(22 + 16), 1 << 30);
        reader.ReadHeaderExtension(extension);
        byte[] library = HeaderExtension((0, "WM/Genre", 0, Utf16("Jazz")));
        reader.ReadHeaderExtension(library.AsSpan(0, library.Length - 4));
        reader.ReadExtendedContentDescription(Extended(
            ("WM/Picture", 1, [3, .. Dword(100), .. Utf16("image/png"), .. Utf16(""), .. Png]),
            ("WM/Picture", 1, [3, 1, 0, 0, 0, (byte)'x']),
            ("WM/Picture", 0, Utf16("not bytes")),
            ("WM/Picture", 1, [3])));
        AudioTags tags = reader.ToAudioTags();
        Assert.That(tags.Album, Is.EqualTo("Kept"));
        Assert.That(tags.Composer, Is.Null);
        Assert.That(tags.Title, Is.Null);
        Assert.That(tags.Genres, Is.Empty);
        Assert.That(tags.Pictures, Is.Empty);
    }

    [Test]
    public void BlankValues_AreDropped()
    {
        AsfTags reader = new();
        reader.ReadExtendedContentDescription(Extended(("WM/AlbumTitle", 0, Utf16("  ")), ("", 0, Utf16("nameless")), ("WM/Year", 3, [1])));
        Assert.That(reader.ToAudioTags(), Is.SameAs(AudioTags.Empty));
    }
}
