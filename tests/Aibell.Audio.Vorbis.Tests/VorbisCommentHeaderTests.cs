namespace Aibell.Audio.Vorbis.Tests;

public class VorbisCommentHeaderTests
{
    private static string Fixture(string name) => System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", name);

    [Test]
    public void Comments_AreReadFromTheCommentHeader()
    {
        using VorbisDecoder decoder = VorbisDecoder.Open(File.OpenRead(Fixture("fixture.ogg")));
        Assert.That(decoder.Comments.Vendor, Is.Not.Empty);
        Assert.That(decoder.Comments["TITLE"], Is.EqualTo("Fixture Tone"));
        Assert.That(decoder.Comments["ARTIST"], Is.EqualTo("Aibell Test Runner"));
        Assert.That(decoder.Comments["TRACKNUMBER"] ?? decoder.Comments["TRACK"], Is.EqualTo("1"));
    }

    [Test]
    public void Comments_OfAnotherFile()
    {
        using VorbisDecoder decoder = VorbisDecoder.Open(File.OpenRead(Fixture("mono-22k.ogg")));
        Assert.That(decoder.Comments["title"], Is.EqualTo("Mono Vorbis"));
        Assert.That(decoder.Comments.GetValues("ARTIST"), Does.Contain("Two"));
    }
}
