using static Aibell.Audio.Matroska.Tests.MatroskaBuilder;

namespace Aibell.Audio.Matroska.Tests;

[TestFixture]
public class MatroskaChaptersTests
{
    private static string Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "matroska-codecs", name);

    private sealed class ForwardOnlyStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    private static byte[] UInt(ulong value) => [.. Enumerable.Range(0, 8).Select(i => (byte)(value >> (8 * (7 - i))))];

    private static byte[] Text(string value) => System.Text.Encoding.UTF8.GetBytes(value);

    private static byte[] Atom(ulong uid, ulong startNs, ulong? endNs, string? title, bool hidden = false, string? language = null, params byte[][] nested)
    {
        List<byte[]> body = [Element(0x73C4, UInt(uid)), Element(0x91, UInt(startNs))];
        if (endNs is { } end) body.Add(Element(0x92, UInt(end)));
        if (hidden) body.Add(Element(0x98, [1]));
        if (title is not null)
        {
            body.Add(language is null
                ? Element(0x80, Element(0x85, Text(title)))
                : Element(0x80, Element(0x85, Text(title)), Element(0x437C, Text(language))));
        }
        body.AddRange(nested);
        return Element(0xB6, [.. body]);
    }

    private static byte[] Edition(bool isDefault, params byte[][] atoms) => Element(0x45B9, [Element(0x45DB, [(byte)(isDefault ? 1 : 0)]), .. atoms]);

    // A Matroska file with nothing in its Segment but the given elements.
    private static MemoryStream File(params byte[][] segment) => new([
        .. Element(0x1A45DFA3, Element(0x4282, Text("matroska"))),
        .. Element(0x18538067, segment)]);

    [Test]
    public void Read_FfmpegChapters()
    {
        using FileStream file = System.IO.File.OpenRead(Fixture("chapters.mka"));
        IReadOnlyList<MatroskaChapter> chapters = MatroskaChapters.Read(file);
        Assert.That(chapters, Has.Count.EqualTo(2));
        Assert.That(chapters[0].Title, Is.EqualTo("Opening"));
        Assert.That(chapters[0].Start, Is.EqualTo(TimeSpan.Zero));
        Assert.That(chapters[0].End, Is.EqualTo(TimeSpan.FromMilliseconds(150)));
        Assert.That(chapters[1].Title, Is.EqualTo("Second part"));
        Assert.That(chapters[1].Start, Is.EqualTo(TimeSpan.FromMilliseconds(150)));
        Assert.That(chapters[1].End, Is.EqualTo(TimeSpan.FromMilliseconds(400)));
        // FFmpeg writes ChapLanguage "und" (undetermined).
        Assert.That(chapters.Select(c => c.Language), Is.All.EqualTo("und"));
        Assert.That(chapters.Select(c => c.Depth), Is.All.Zero);
        Assert.That(chapters[0].Uid, Is.Not.EqualTo(chapters[1].Uid));
    }

    [Test]
    public void Read_FileWithoutChapters_IsEmpty()
    {
        using FileStream file = System.IO.File.OpenRead(Fixture("flac_stereo.mka"));
        Assert.That(MatroskaChapters.Read(file), Is.Empty);
    }

    [Test]
    public void Read_TakesTheDefaultEdition()
    {
        using MemoryStream file = File(Element(0x1043A770,
            Edition(false, Atom(1, 0, null, "Other")),
            Edition(true, Atom(2, 5_000_000_000, null, "Default", language: "ger"))));
        MatroskaChapter chapter = MatroskaChapters.Read(file).Single();
        Assert.That(chapter.Title, Is.EqualTo("Default"));
        Assert.That(chapter.Start, Is.EqualTo(TimeSpan.FromSeconds(5)));
        Assert.That(chapter.End, Is.Null);
        Assert.That(chapter.Language, Is.EqualTo("ger"));
    }

    [Test]
    public void Read_WithoutADefaultEdition_TakesTheFirst()
    {
        using MemoryStream file = File(Element(0x1043A770, Edition(false, Atom(1, 0, null, "First")), Edition(false, Atom(2, 0, null, "Second"))));
        Assert.That(MatroskaChapters.Read(file).Single().Title, Is.EqualTo("First"));
    }

    [Test]
    public void Read_NestedChapters_FollowTheirParent_AndHiddenOnesAreLeftOut()
    {
        using MemoryStream file = File(Element(0x1043A770, Edition(true,
            Atom(1, 0, 60_000_000_000, "Act 1", false, null,
                Atom(11, 0, 30_000_000_000, "Scene 1"),
                Atom(12, 30_000_000_000, 60_000_000_000, "Scene 2", hidden: true),
                Atom(13, 45_000_000_000, null, "Scene 3")),
            Atom(2, 60_000_000_000, null, "Act 2", true, null,
                Atom(21, 60_000_000_000, null, "Scene 4")))));
        IReadOnlyList<MatroskaChapter> chapters = MatroskaChapters.Read(file);
        Assert.That(chapters.Select(c => (c.Title, c.Depth)), Is.EqualTo(new[] { ("Act 1", 0), ("Scene 1", 1), ("Scene 3", 1), ("Scene 4", 1) }));
    }

    [Test]
    public void Read_DamagedOrStrangeAtoms_GiveWhatCanBeRead()
    {
        byte[] good = Atom(1, 1_000_000, 500_000, null);
        byte[] noStart = Element(0xB6, Element(0x73C4, UInt(2)));
        // An atom that claims 16 bytes and has 3: the list of the edition ends there.
        byte[] cut = [0xB6, 0x90, 0x73, 0xC4, 0x81];
        using MemoryStream file = File(Element(0x1043A770, Edition(true, good, noStart, cut, Atom(3, 0, null, "After"))));
        MatroskaChapter chapter = MatroskaChapters.Read(file).Single();
        Assert.That(chapter.Title, Is.Null);
        Assert.That(chapter.Language, Is.Null);
        // An end before the start is dropped.
        Assert.That(chapter.End, Is.Null);
    }

    [Test]
    public void Read_DeepNesting_IsCapped()
    {
        byte[] atom = Atom(100, 0, null, "Deepest");
        for (ulong depth = 99; depth > 0; depth--) atom = Atom(depth, 0, null, null, false, null, atom);
        using MemoryStream file = File(Element(0x1043A770, Edition(true, atom)));
        Assert.That(MatroskaChapters.Read(file), Has.Count.EqualTo(16));
    }

    [Test]
    public void Read_RejectsOtherFilesAndForwardOnlyStreams()
    {
        Assert.Throws<ArgumentNullException>(() => MatroskaChapters.Read(null!));
        Assert.Throws<NotSupportedException>(() => MatroskaChapters.Read(new MemoryStream("RIFF\0\0\0\0WAVEfmt "u8.ToArray())));
        // An MP4 file starts with a zero byte, which no EBML ID does.
        Assert.Throws<InvalidDataException>(() => MatroskaChapters.Read(new MemoryStream([0, 0, 0, 0x20, .. "ftypM4A "u8])));
        Assert.Throws<NotSupportedException>(() => MatroskaChapters.Read(new ForwardOnlyStream(System.IO.File.ReadAllBytes(Fixture("chapters.mka")))));
    }
}
