using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Aibell.Audio.Core.Tests;

/// <summary>ID3v1, ID3v2 and APEv2 tags built byte by byte, for the layouts encoders rarely write.</summary>
public class Id3TagsTests
{
    internal static byte[] Text(string value, byte encoding = 3) => [encoding, .. Encode(value, encoding)];

    private static byte[] Encode(string value, byte encoding) => encoding switch
    {
        0 => Encoding.Latin1.GetBytes(value),
        1 => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(value)],
        2 => Encoding.BigEndianUnicode.GetBytes(value),
        _ => Encoding.UTF8.GetBytes(value),
    };

    private static byte[] Syncsafe(int value) => [(byte)(value >> 21 & 0x7F), (byte)(value >> 14 & 0x7F), (byte)(value >> 7 & 0x7F), (byte)(value & 0x7F)];

    private static byte[] BigEndian(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>An ID3v2.3 or v2.4 frame.</summary>
    internal static byte[] Frame(string id, byte[] data, int major = 4, int flags = 0, bool plainSize = false) =>
        [.. Encoding.ASCII.GetBytes(id), .. major == 4 && !plainSize ? Syncsafe(data.Length) : BigEndian(data.Length), (byte)(flags >> 8), (byte)flags, .. data];

    /// <summary>A whole ID3v2 tag around frames.</summary>
    internal static byte[] Tag(int major, byte flags, params byte[][] frames)
    {
        byte[] body = [.. frames.SelectMany(f => f)];
        return [.. "ID3"u8, (byte)major, 0, flags, .. Syncsafe(body.Length), .. body];
    }

    [Test]
    public void V24_TextFramesInEveryEncoding()
    {
        byte[] tag = Tag(4, 0,
            Frame("TIT2", Text("Título", 0)),
            Frame("TPE1", [.. Text("One", 3), 0, .. Encoding.UTF8.GetBytes("Two")]),
            Frame("TALB", Text("Álbum", 1)),
            Frame("TPE2", Text("Band", 2)),
            Frame("TCOM", Text("Writer")),
            Frame("TRCK", Text("5/9")),
            Frame("TPOS", Text("1/2")),
            Frame("TDRC", Text("2004-05-06")));
        AudioTags tags = Id3Tags.ReadV2(tag);
        Assert.That((tags.Title, tags.Album, tags.AlbumArtist, tags.Composer), Is.EqualTo(("Título", "Álbum", "Band", "Writer")));
        Assert.That(tags.Artists, Is.EqualTo(new[] { "One", "Two" }));
        Assert.That((tags.TrackNumber, tags.TrackTotal, tags.DiscNumber, tags.DiscTotal, tags.Year), Is.EqualTo((5, 9, 1, 2, 2004)));
    }

    [TestCase("(17)", "Rock")]
    [TestCase("17", "Rock")]
    [TestCase("(17)Heavy", "Heavy")]
    [TestCase("(RX)", "Remix")]
    [TestCase("((Bracketed)", "(Bracketed)")]
    [TestCase("Shoegaze", "Shoegaze")]
    public void Tcon_ReadsCodesAndNames(string value, string genre)
    {
        Assert.That(Id3Tags.ReadV2(Tag(3, 0, Frame("TCON", Text(value, 0), major: 3))).Genres, Is.EqualTo(new[] { genre }));
    }

    [Test]
    public void V23_DateFromYearAndDay_CommentLyricsAndUserFrames()
    {
        byte[] comm = [0, .. "eng"u8, .. "iTunNORM"u8, 0, .. " 0000"u8];
        byte[] comment = [1, .. "eng"u8, 0xFF, 0xFE, 0, 0, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Hello")];
        byte[] uslt = [3, .. "eng"u8, 0, .. "Line one\nLine two"u8];
        byte[] tag = Tag(3, 0,
            Frame("TYER", Text("1999", 0), major: 3),
            Frame("TDAT", Text("1403", 0), major: 3),
            Frame("COMM", comm, major: 3),
            Frame("COMM", comment, major: 3),
            Frame("USLT", uslt, major: 3),
            Frame("TXXX", [0, .. "REPLAYGAIN_TRACK_GAIN"u8, 0, .. "-7.10 dB"u8], major: 3),
            Frame("TXXX", [0, .. "replaygain_track_peak"u8, 0, .. "0.95"u8], major: 3),
            Frame("TXXX", [0, .. "ALBUM ARTIST"u8, 0, .. "Various"u8], major: 3));
        AudioTags tags = Id3Tags.ReadV2(tag);
        Assert.That((tags.Date, tags.Year), Is.EqualTo(("1999-03-14", 1999)));
        Assert.That((tags.Comment, tags.Lyrics, tags.AlbumArtist), Is.EqualTo(("Hello", "Line one\nLine two", "Various")));
        Assert.That(tags.ReplayGain, Is.EqualTo(new ReplayGain(-7.1, 0.95, null, null)));
    }

    [Test]
    public void V22_ThreeCharacterFramesAndPic()
    {
        byte[] png = [0x89, .. "PNG"u8, 1, 2, 3];
        byte[] Frame22(string id, byte[] data) => [.. Encoding.ASCII.GetBytes(id), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, .. data];
        byte[] tag = Tag(2, 0, Frame22("TT2", Text("Old", 0)), Frame22("TP1", Text("Artist", 0)), Frame22("PIC", [0, .. "PNG"u8, 3, .. "cover"u8, 0, .. png]));
        AudioTags tags = Id3Tags.ReadV2(tag);
        Assert.That((tags.Title, tags.Artist), Is.EqualTo(("Old", "Artist")));
        Assert.That(tags.Pictures, Has.Count.EqualTo(1));
        Assert.That((tags.FrontCover!.MediaType, tags.FrontCover.Description, tags.FrontCover.Data), Is.EqualTo(("image/png", "cover", png)));
    }

    [Test]
    public void Apic_WithAndWithoutAMediaType()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 9];
        byte[] tag = Tag(4, 0,
            Frame("APIC", [3, .. "image/jpeg"u8, 0, 4, .. "Back"u8, 0, .. jpeg]),
            Frame("APIC", [0, 0, 3, 0, .. jpeg]));
        AudioTags tags = Id3Tags.ReadV2(tag);
        Assert.That(tags.Pictures.Select(p => (p.Type, p.MediaType)), Is.EqualTo(new[] { (PictureType.BackCover, "image/jpeg"), (PictureType.FrontCover, "image/jpeg") }));
        Assert.That(tags.FrontCover!.Description, Is.Empty);
    }

    [Test]
    public void V23_WholeTagUnsynchronisation()
    {
        // "ÿ" in Latin-1 is 0xFF: unsynchronisation follows it with a zero.
        byte[] frame = Frame("TIT2", Text("aÿb", 0), major: 3);
        List<byte> body = [];
        foreach (byte b in frame)
        {
            body.Add(b);
            if (b == 0xFF) body.Add(0);
        }
        byte[] tag = [.. "ID3"u8, 3, 0, 0x80, .. Syncsafe(body.Count), .. body];
        Assert.That(Id3Tags.ReadV2(tag).Title, Is.EqualTo("aÿb"));
    }

    [Test]
    public void V24_PerFrameUnsynchronisationAndDataLength()
    {
        byte[] data = Text("xÿy", 0);
        byte[] unsynchronised = [.. data[..2], 0xFF, 0, .. data[3..]];
        byte[] frame = Frame("TIT2", [.. Syncsafe(data.Length), .. unsynchronised], flags: 0x03);
        Assert.That(Id3Tags.ReadV2(Tag(4, 0, frame)).Title, Is.EqualTo("xÿy"));
    }

    [TestCase(3)]
    [TestCase(4)]
    public void CompressedFrames(int major)
    {
        byte[] data = Text("Squeezed");
        using MemoryStream packed = new();
        using (ZLibStream zlib = new(packed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
        byte[] frame = major == 3
            ? Frame("TIT2", [.. BigEndian(data.Length), .. packed.ToArray()], major: 3, flags: 0x80)
            : Frame("TIT2", [.. Syncsafe(data.Length), .. packed.ToArray()], flags: 0x09);
        Assert.That(Id3Tags.ReadV2(Tag(major, 0, frame)).Title, Is.EqualTo("Squeezed"));
    }

    [Test]
    public void EncryptedAndDamagedFrames_AreSkipped()
    {
        byte[] tag = Tag(4, 0,
            Frame("TPE1", Text("Kept")),
            Frame("TIT2", [0x80, .. Text("Secret")], flags: 0x04),
            Frame("TALB", [.. Syncsafe(4), 1, 2, 3, 4, 5], flags: 0x09));
        AudioTags tags = Id3Tags.ReadV2(tag);
        Assert.That((tags.Artist, tags.Title, tags.Album), Is.EqualTo(("Kept", (string?)null, (string?)null)));
    }

    [Test]
    public void V24_WithPlainFrameSizes_IsReadToo()
    {
        // 200 bytes: syncsafe reading gives 0x148 = 328 bytes, past the tag; plain reading fits.
        string title = new('t', 199);
        byte[] tag = Tag(4, 0, Frame("TIT2", Text(title, 0), plainSize: true), Frame("TPE1", Text("After", 0), plainSize: true));
        AudioTags tags = Id3Tags.ReadV2(tag);
        Assert.That((tags.Title, tags.Artist), Is.EqualTo((title, "After")));
    }

    [Test]
    public void ExtendedHeaderAndPadding_AreSkipped()
    {
        byte[] v3 = [.. "ID3"u8, 3, 0, 0x40, .. Syncsafe(10 + 15 + 8), 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, .. Frame("TIT2", Text("Three", 0), major: 3), .. new byte[8]];
        Assert.That(Id3Tags.ReadV2(v3).Title, Is.EqualTo("Three"));
        byte[] v4 = [.. "ID3"u8, 4, 0, 0x40, .. Syncsafe(6 + 15), 0, 0, 0, 6, 1, 0, .. Frame("TIT2", Text("Four", 0))];
        Assert.That(Id3Tags.ReadV2(v4).Title, Is.EqualTo("Four"));
    }

    [Test]
    public void Truncated_KeepsTheFramesBefore()
    {
        byte[] tag = Tag(4, 0, Frame("TIT2", Text("Whole")), Frame("TPE1", Text("Cut off here")));
        AudioTags tags = Id3Tags.ReadV2(tag.AsSpan(0, tag.Length - 4));
        Assert.That((tags.Title, tags.Artist), Is.EqualTo(("Whole", (string?)null)));
    }

    [TestCase(new byte[] { 0x49, 0x44, 0x33 })]
    [TestCase(new byte[] { 0x49, 0x44, 0x33, 5, 0, 0, 0, 0, 0, 0 })]
    [TestCase(new byte[] { 0x49, 0x44, 0x33, 2, 0, 0x40, 0, 0, 0, 0 })]
    [TestCase(new byte[] { 0x49, 0x44, 0x33, 4, 0, 0, 0x80, 0, 0, 0 })]
    [TestCase(new byte[] { 0x54, 0x41, 0x47, 4, 0, 0, 0, 0, 0, 0 })]
    public void NotATag_IsEmpty(byte[] bytes)
    {
        Assert.That(Id3Tags.ReadV2(bytes), Is.SameAs(AudioTags.Empty));
    }

    internal static byte[] V1(string title, string artist, string album, string year, string comment, int track, byte genre)
    {
        byte[] tag = new byte[128];
        "TAG"u8.CopyTo(tag);
        void Put(string text, int offset, int length) => Encoding.Latin1.GetBytes(text).AsSpan(0, Math.Min(text.Length, length)).CopyTo(tag.AsSpan(offset));
        Put(title, 3, 30);
        Put(artist, 33, 30);
        Put(album, 63, 30);
        Put(year, 93, 4);
        Put(comment, 97, track > 0 ? 28 : 30);
        if (track > 0) tag[126] = (byte)track;
        tag[127] = genre;
        return tag;
    }

    [Test]
    public void V1AndV11()
    {
        AudioTags v11 = Id3Tags.ReadV1(V1("Song", "Singer", "Disc", "1987", "Nice", 4, 17));
        Assert.That((v11.Title, v11.Artist, v11.Album, v11.Year, v11.Comment, v11.TrackNumber, v11.Genre), Is.EqualTo(("Song", "Singer", "Disc", 1987, "Nice", 4, "Rock")));
        AudioTags v1 = Id3Tags.ReadV1(V1("Song", "", "", "", new string('c', 30), 0, 255));
        Assert.That((v1.Comment!.Length, v1.TrackNumber, v1.Genre, v1.Artist), Is.EqualTo((30, 0, (string?)null, (string?)null)));
        Assert.That(Id3Tags.ReadV1(new byte[128]), Is.SameAs(AudioTags.Empty));
        Assert.That(Id3Tags.ReadV1(new byte[10]), Is.SameAs(AudioTags.Empty));
        Assert.That((Id3Tags.GenreName(0), Id3Tags.GenreName(125), Id3Tags.GenreName(126)), Is.EqualTo(("Blues", "Dance Hall", (string?)null)));
    }

    internal static byte[] Ape(params (string Key, byte[] Value, int Type)[] items)
    {
        byte[] body = [.. items.SelectMany(i => (byte[])[.. BitConverter.GetBytes(i.Value.Length), .. BitConverter.GetBytes(i.Type << 1), .. Encoding.ASCII.GetBytes(i.Key), 0, .. i.Value])];
        byte[] footer = [.. "APETAGEX"u8, .. BitConverter.GetBytes(2000), .. BitConverter.GetBytes(body.Length + 32), .. BitConverter.GetBytes(items.Length), .. BitConverter.GetBytes(0), .. new byte[8]];
        return [.. body, .. footer];
    }

    internal static (string, byte[], int) ApeText(string key, string value) => (key, Encoding.UTF8.GetBytes(value), 0);

    [Test]
    public void ApeV2_TextItemsAndCoverArt()
    {
        byte[] png = [0x89, .. "PNG"u8, 7];
        byte[] tag = Ape(ApeText("TITLE", "Ape Song"), ApeText("Artist", "A\0B"), ApeText("Album Artist", "Group"), ApeText("Track", "2/10"),
            ApeText("Disc", "1"), ApeText("Year", "2010"), ApeText("Genre", "Jazz"), ApeText("REPLAYGAIN_ALBUM_GAIN", "+2.00 dB"),
            ("Cover Art (Front)", [.. "front.png"u8, 0, .. png], 1), ("Cover Art (Wrong)", [.. "x.png"u8, 0, .. png], 1), ("Cover Art (Back)", [.. "nozero"u8], 1));
        AudioTags tags = ApeTags.Read(tag);
        Assert.That((tags.Title, tags.AlbumArtist, tags.TrackNumber, tags.TrackTotal, tags.DiscNumber, tags.Year, tags.Genre), Is.EqualTo(("Ape Song", "Group", 2, 10, 1, 2010, "Jazz")));
        Assert.That(tags.Artists, Is.EqualTo(new[] { "A", "B" }));
        Assert.That(tags.ReplayGain.AlbumGain, Is.EqualTo(2.0));
        Assert.That(tags.Pictures.Select(p => (p.Type, p.MediaType, p.Description)), Is.EqualTo(new[] { (PictureType.FrontCover, "image/png", "front.png"), (PictureType.Other, "image/png", "x.png") }));
    }

    [Test]
    public void ApeV2_DamagedItem_KeepsTheItemsBefore()
    {
        byte[] tag = Ape(ApeText("Title", "Fine"), ApeText("Album", "Lost"));
        // Make the second item's value length run past the tag.
        int second = 4 + 4 + 6 + 4;
        BitConverter.GetBytes(1000).CopyTo(tag, second);
        AudioTags tags = ApeTags.Read(tag);
        Assert.That((tags.Title, tags.Album), Is.EqualTo(("Fine", (string?)null)));
        Assert.That(ApeTags.Read(new byte[40]), Is.SameAs(AudioTags.Empty));
        Assert.That(ApeTags.TagSize(new byte[5]), Is.Zero);
    }

    [Test]
    public void ReadFileEnd_MergesApeOverId3v1AndRestoresThePosition()
    {
        byte[] audio = new byte[300];
        byte[] file = [.. audio, .. Ape(ApeText("Title", "From APE")), .. V1("From v1", "V1 Artist", "", "", "", 0, 255)];
        using MemoryStream stream = new(file) { Position = 17 };
        AudioTags tags = Id3Tags.ReadFileEnd(stream);
        Assert.That((tags.Title, tags.Artist), Is.EqualTo(("From APE", "V1 Artist")));
        Assert.That(stream.Position, Is.EqualTo(17));
        Assert.That(Id3Tags.ReadFileEnd(new MemoryStream(audio)), Is.SameAs(AudioTags.Empty));
        Assert.That(Id3Tags.ReadFileEnd(new MemoryStream([1, 2])), Is.SameAs(AudioTags.Empty));
    }

    private static byte[] Chap(string id, int start, int end, uint startOffset, uint endOffset, int major, params byte[][] frames) =>
        [.. Encoding.Latin1.GetBytes(id), 0, .. BigEndian(start), .. BigEndian(end), .. BigEndian((int)startOffset), .. BigEndian((int)endOffset), .. frames.SelectMany(f => f)];

    [TestCase(3)]
    [TestCase(4)]
    public void Chapters_AndTablesOfContents(int major)
    {
        byte[] ctoc = [.. "toc"u8, 0, 0x03, 2, .. "ch1"u8, 0, .. "ch2"u8, 0, .. Frame("TIT2", Text("Contents"), major)];
        byte[] tag = Tag(major, 0,
            Frame("TIT2", Text("Episode"), major),
            Frame("CHAP", Chap("ch1", 0, 1500, 0xFFFFFFFF, 0xFFFFFFFF, major, Frame("TIT2", Text("Intro"), major)), major),
            Frame("CHAP", Chap("ch2", 1500, 4000, 1234, 5678, major, Frame("TIT2", Text("Interview"), major), Frame("TPE1", Text("Guest"), major)), major),
            Frame("CTOC", ctoc, major));
        Id3ChapterIndex index = Id3Tags.ReadChapters(tag);
        Assert.That(index.Chapters.Select(c => (c.ElementId, c.Start, c.End, c.StartOffset, c.EndOffset, c.Title)), Is.EqualTo(new[]
        {
            ("ch1", TimeSpan.Zero, TimeSpan.FromMilliseconds(1500), -1L, -1L, (string?)"Intro"),
            ("ch2", TimeSpan.FromMilliseconds(1500), TimeSpan.FromSeconds(4), 1234L, 5678L, "Interview"),
        }));
        Assert.That(index.Chapters[1].Tags.Artist, Is.EqualTo("Guest"));
        Id3TableOfContents toc = index.TablesOfContents.Single();
        Assert.That((toc.ElementId, toc.IsTopLevel, toc.IsOrdered, toc.Title), Is.EqualTo(("toc", true, true, "Contents")));
        Assert.That(toc.ChildElementIds, Is.EqualTo(new[] { "ch1", "ch2" }));
        Assert.That(Id3Tags.ReadV2(tag).Title, Is.EqualTo("Episode"), "chapter titles are not the file's");
    }

    [Test]
    public void Chapters_DamagedOrAbsent()
    {
        Assert.That(Id3Tags.ReadChapters(Tag(4, 0, Frame("TIT2", Text("x")))), Is.SameAs(Id3ChapterIndex.Empty));
        Assert.That(Id3Tags.ReadChapters([1, 2, 3]), Is.SameAs(Id3ChapterIndex.Empty));
        byte[] tag = Tag(4, 0, Frame("CHAP", [.. "c"u8, 0, 1, 2]), Frame("CTOC", [.. "t"u8, 0]), Frame("CTOC", [.. "u"u8, 0, 1, 9, .. "only"u8]));
        Id3ChapterIndex index = Id3Tags.ReadChapters(tag);
        Assert.That(index.Chapters, Is.Empty);
        Assert.That(index.TablesOfContents.Single().ChildElementIds, Is.EqualTo(new[] { "only" }));
    }

    private static byte[] Lyrics3V2(params (string Id, string Text)[] fields)
    {
        byte[] body = [.. "LYRICSBEGIN"u8, .. fields.SelectMany(f => Encoding.Latin1.GetBytes($"{f.Id}{Encoding.Latin1.GetByteCount(f.Text):D5}{f.Text}"))];
        return [.. body, .. Encoding.ASCII.GetBytes($"{body.Length:D6}LYRICS200")];
    }

    [Test]
    public void ReadFileEnd_Lyrics3V2_FillsGapsBetweenApeAndId3v1()
    {
        byte[] lyrics = Lyrics3V2(("IND", "10"), ("LYR", "[00:01]First line\r\nSecond"), ("ETT", "A Title Longer Than Thirty Characters"), ("EAR", "Ext Artist"), ("INF", "Info"));
        byte[] file = [.. new byte[300], .. Ape(ApeText("Album", "APE Album")), .. lyrics, .. V1("Short", "V1 Artist", "V1 Album", "1999", "", 0, 255)];
        AudioTags tags = Id3Tags.ReadFileEnd(new MemoryStream(file));
        Assert.That((tags.Title, tags.Artist, tags.Album, tags.Comment, tags.Year), Is.EqualTo(("A Title Longer Than Thirty Characters", "Ext Artist", "APE Album", "Info", 1999)));
        Assert.That(tags.Lyrics, Is.EqualTo("[00:01]First line\r\nSecond"));
    }

    [Test]
    public void ReadFileEnd_Lyrics3V1()
    {
        byte[] file = [.. new byte[50], .. "LYRICSBEGIN"u8, .. "La la la"u8, .. "LYRICSEND"u8, .. V1("T", "", "", "", "", 0, 255)];
        AudioTags tags = Id3Tags.ReadFileEnd(new MemoryStream(file));
        Assert.That((tags.Title, tags.Lyrics), Is.EqualTo(("T", "La la la")));
        byte[] damaged = [.. new byte[50], .. "LYRICSBEGIX"u8, .. "La"u8, .. "LYRICSEND"u8];
        Assert.That(Id3Tags.ReadFileEnd(new MemoryStream(damaged)), Is.SameAs(AudioTags.Empty));
        byte[] badSize = [.. new byte[50], .. "LYRICSBEGIN"u8, .. "99x999LYRICS200"u8];
        Assert.That(Id3Tags.ReadFileEnd(new MemoryStream(badSize)), Is.SameAs(AudioTags.Empty));
    }

    private static byte[] Appended(params byte[][] frames)
    {
        byte[] tag = Tag(4, 0x10, frames);
        return [.. tag, .. "3DI"u8, .. tag.AsSpan(3, 7)];
    }

    [Test]
    public void ReadFileEnd_AppendedId3v24TagWithAFooter_ComesFirst()
    {
        byte[] appended = Appended(Frame("TIT2", Text("Appended")), Frame("TCOM", Text("Composer")));
        byte[] file = [.. new byte[300], .. appended, .. Ape(ApeText("Title", "From APE"), ApeText("Album", "APE Album")), .. V1("V1", "", "", "", "", 0, 255)];
        AudioTags tags = Id3Tags.ReadFileEnd(new MemoryStream(file));
        Assert.That((tags.Title, tags.Composer, tags.Album), Is.EqualTo(("Appended", "Composer", "APE Album")));
        byte[] afterApe = [.. new byte[300], .. Ape(ApeText("Album", "APE Album")), .. appended];
        Assert.That((Id3Tags.ReadFileEnd(new MemoryStream(afterApe)).Title, Id3Tags.ReadFileEnd(new MemoryStream(afterApe)).Album), Is.EqualTo(("Appended", "APE Album")));
        byte[] noHeader = [.. new byte[300], .. appended.AsSpan(1)];
        Assert.That(Id3Tags.ReadFileEnd(new MemoryStream(noHeader)), Is.SameAs(AudioTags.Empty));
    }

    [Test]
    public void MergeWith_FillsOnlyTheGaps()
    {
        AudioTags first = new() { Title = "A", ReplayGain = new ReplayGain(-1, null, null, null) };
        AudioTags second = new() { Title = "B", Album = "C", TrackNumber = 3, ReplayGain = new ReplayGain(-9, 0.5, null, null) };
        AudioTags merged = first.MergeWith(second);
        Assert.That((merged.Title, merged.Album, merged.TrackNumber), Is.EqualTo(("A", "C", 3)));
        Assert.That(merged.ReplayGain, Is.EqualTo(new ReplayGain(-1, 0.5, null, null)));
        Assert.That(AudioTags.Empty.MergeWith(second), Is.SameAs(second));
        Assert.That(first.MergeWith(AudioTags.Empty), Is.SameAs(first));
    }

    [Test]
    public void SoundCheck_GivesTheGainOnlyWithoutReplayGainFrames()
    {
        byte[] norm = [0, .. "eng"u8, .. "iTunNORM"u8, 0, .. " 000003E8 000003E8 00000000 00000000 00000000 00000000 00004000 00004000 00000000 00000000"u8];
        AudioTags alone = Id3Tags.ReadV2(Tag(3, 0, Frame("COMM", norm, major: 3)));
        Assert.That(alone.ReplayGain, Is.EqualTo(new ReplayGain(0, 0.5, null, null)));
        Assert.That(alone.Comment, Is.Null);
        AudioTags both = Id3Tags.ReadV2(Tag(3, 0, Frame("COMM", norm, major: 3), Frame("TXXX", [0, .. "REPLAYGAIN_ALBUM_GAIN"u8, 0, .. "-2 dB"u8], major: 3)));
        Assert.That(both.ReplayGain, Is.EqualTo(new ReplayGain(null, null, -2, null)));
    }
}
