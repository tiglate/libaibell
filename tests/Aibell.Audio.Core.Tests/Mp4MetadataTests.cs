using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Core.Tests;

/// <summary>MP4 item lists built box by box, for the layouts FFmpeg does not write.</summary>
public class Mp4MetadataTests
{
    private static byte[] Box(string type, params byte[][] children) => Box(Encoding.Latin1.GetBytes(type), [.. children.SelectMany(c => c)]);

    private static byte[] Box(byte[] type, byte[] content)
    {
        byte[] header = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(8 + content.Length));
        type.CopyTo(header, 4);
        return [.. header, .. content];
    }

    private static byte[] Data(int wellKnown, byte[] value) => Box("data", [0, (byte)(wellKnown >> 16), (byte)(wellKnown >> 8), (byte)wellKnown, 0, 0, 0, 0, .. value]);

    private static byte[] TextItem(string type, string value) => Box(type, Data(1, Encoding.UTF8.GetBytes(value)));

    private static byte[] Freeform(string name, string value) =>
        Box("----", Box("mean", [0, 0, 0, 0, .. "com.apple.iTunes"u8]), Box("name", [0, 0, 0, 0, .. Encoding.UTF8.GetBytes(name)]), Data(1, Encoding.UTF8.GetBytes(value)));

    private static byte[] Movie(byte[] ilst, bool quickTimeMeta = false, bool metaInMoov = false)
    {
        byte[] hdlr = Box("hdlr", new byte[25]);
        byte[] meta = quickTimeMeta ? Box("meta", hdlr, ilst) : Box("meta", [0, 0, 0, 0], hdlr, ilst);
        return metaInMoov ? [.. Box("mvhd", new byte[100]), .. meta] : [.. Box("mvhd", new byte[100]), .. Box("udta", meta)];
    }

    [Test]
    public void ItemsOfEveryKind()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 1];
        byte[] ilst = Box("ilst",
            TextItem("©nam", "Title"),
            Box("©ART", Data(2, Encoding.BigEndianUnicode.GetBytes("Wide Artist"))),
            Box("gnre", Data(0, [0, 18])),
            Box("trkn", Data(0, [0, 0, 0, 3, 0, 9, 0, 0])),
            Box("disk", Data(0, [0, 0, 0, 2, 0, 2])),
            TextItem("©lyr", "Words"),
            TextItem("©day", "2011-07-01T00:00:00Z"),
            Box("covr", Data(13, jpeg), Data(0, [0x89, .. "PNG"u8]), Data(14, [])),
            Freeform("replaygain_track_gain", "-8.50 dB"),
            Freeform("REPLAYGAIN_ALBUM_PEAK", "0.99"),
            Freeform("iTunNORM", " 00000000"),
            Box("----", Box("mean", [0, 0, 0, 0, .. "org.example"u8]), Box("name", [0, 0, 0, 0, .. "replaygain_album_gain"u8]), Data(1, "+5 dB"u8.ToArray())));
        AudioTags tags = Mp4Metadata.Read(Movie(ilst));
        Assert.That((tags.Title, tags.Artist, tags.Genre, tags.Lyrics, tags.Year), Is.EqualTo(("Title", "Wide Artist", "Rock", "Words", 2011)));
        Assert.That((tags.TrackNumber, tags.TrackTotal, tags.DiscNumber, tags.DiscTotal), Is.EqualTo((3, 9, 2, 2)));
        Assert.That(tags.Pictures.Select(p => (p.Type, p.MediaType)), Is.EqualTo(new[] { (PictureType.FrontCover, "image/jpeg"), (PictureType.Other, "image/png") }));
        Assert.That(tags.ReplayGain, Is.EqualTo(new ReplayGain(-8.5, null, null, 0.99)));
    }

    [Test]
    public void TextGenreWinsOverTheIndex_AndQuickTimeMeta()
    {
        byte[] ilst = Box("ilst", Box("gnre", Data(0, [0, 1])), TextItem("©gen", "Chiptune"));
        Assert.That(Mp4Metadata.Read(Movie(ilst, quickTimeMeta: true)).Genres, Is.EqualTo(new[] { "Chiptune" }));
        Assert.That(Mp4Metadata.Read(Movie(Box("ilst", Box("gnre", Data(0, [0, 1]))), metaInMoov: true)).Genre, Is.EqualTo("Blues"));
    }

    [Test]
    public void MissingOrDamagedBoxes()
    {
        Assert.That(Mp4Metadata.Read(Box("mvhd", new byte[100])), Is.SameAs(AudioTags.Empty));
        Assert.That(Mp4Metadata.Read(Movie(Box("ilst", Box("trkn", Data(0, [0, 1])), Box("©nam", [0, 0, 0, 99])))), Is.SameAs(AudioTags.Empty));
        byte[] cut = Movie(Box("ilst", TextItem("©alb", "Kept"), TextItem("©nam", "Lost")));
        Assert.That(Mp4Metadata.Read(cut.AsSpan(0, cut.Length - 3)).Album, Is.Null);
    }

    [Test]
    public void FromAStream_RestoresThePosition()
    {
        byte[] movie = Movie(Box("ilst", TextItem("©nam", "Streamed")));
        byte[] file = [.. Box("ftyp", "M4A "u8.ToArray()), .. Box(Encoding.ASCII.GetBytes("moov"), movie)];
        using MemoryStream stream = new(file) { Position = 5 };
        Assert.That(Mp4Metadata.Read(stream).Title, Is.EqualTo("Streamed"));
        Assert.That(stream.Position, Is.EqualTo(5));
        Assert.That(Mp4Metadata.Read(new MemoryStream(Box("ftyp", new byte[4]))), Is.SameAs(AudioTags.Empty));
    }

    [Test]
    public void SoundCheck_GivesTheGainWithoutReplayGainItems()
    {
        byte[] ilst = Box("ilst", Freeform("iTunNORM", " 000007D0 000007D0 00000000 00000000 00000000 00000000 00008000 00008000 00000000 00000000"));
        ReplayGain gain = Mp4Metadata.Read(Movie(ilst)).ReplayGain;
        Assert.That(gain.TrackGain, Is.EqualTo(-10 * Math.Log10(2)).Within(1e-12));
        Assert.That((gain.TrackPeak, gain.AlbumGain), Is.EqualTo(((double?)1.0, (double?)null)));
    }
}
