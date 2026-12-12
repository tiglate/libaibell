namespace Aibell.Audio.Flac.Tests;

public class FlacMetadataTests
{
    private static string Generated(string name) => System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "generated", name);

    [Test]
    public void Comments_AreReadFromTheVorbisCommentBlock()
    {
        using FlacDecoder decoder = FlacDecoder.Open(File.OpenRead(Generated("fixture.flac")));
        Assert.That(decoder.Comments.Vendor, Is.Not.Empty);
        Assert.That(decoder.Comments["TITLE"], Is.EqualTo("Fixture Tone"));
        Assert.That(decoder.Comments["artist"], Is.EqualTo("Aibell Test Runner"));
        Assert.That(decoder.Comments["ALBUM"], Is.EqualTo("Synthetic Fixtures"));
        Assert.That(decoder.Pictures, Is.Empty);
    }

    [Test]
    public void Comments_KeepEveryField()
    {
        using FlacDecoder decoder = FlacDecoder.Open(File.OpenRead(Generated("variants/flac-24bit-tags.flac")));
        Assert.That(decoder.Comments["TITLE"], Is.EqualTo("Deep FLAC"));
        Assert.That(decoder.Comments["ALBUMARTIST"], Is.EqualTo("Album Artist"));
        Assert.That(decoder.Comments["DISCNUMBER"], Is.EqualTo("2/3"));
        Assert.That(decoder.Comments["COMPOSER"], Is.EqualTo("A. Composer"));
    }

    [Test]
    public void Pictures_AreReadFromThePictureBlocks()
    {
        using FlacDecoder decoder = FlacDecoder.Open(File.OpenRead(Generated("variants/two-pictures.flac")));
        Assert.That(decoder.Comments["TITLE"], Is.EqualTo("Two Pictures"));
        Assert.That(decoder.Pictures, Has.Count.EqualTo(2));
        Assert.That(decoder.Pictures.Select(p => p.Description), Is.EqualTo(new[] { "Front", "Back" }));
        Assert.That(decoder.Pictures.Select(p => p.MediaType), Is.All.EqualTo("image/png"));
        // FFmpeg re-encodes the artwork when it embeds it, so only the PNG signature is checked.
        byte[] signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        Assert.That(decoder.Pictures.Select(p => p.Data.Take(8).ToArray()), Is.All.EqualTo(signature));
        Assert.That(decoder.Pictures[0].Width, Is.GreaterThan(0));
        Assert.That(decoder.Tags.Pictures, Has.Count.EqualTo(2));
        Assert.That(decoder.Tags.Title, Is.EqualTo("Two Pictures"));
    }

    [Test]
    public void Tags_MapTheVorbisComments()
    {
        using FlacDecoder decoder = FlacDecoder.Open(File.OpenRead(Generated("fixture.flac")));
        AudioTags tags = decoder.Tags;
        Assert.That((tags.Title, tags.Artist, tags.Album, tags.TrackNumber, tags.Year), Is.EqualTo(("Fixture Tone", "Aibell Test Runner", "Synthetic Fixtures", 1, 2026)));
        using FlacDecoder deep = FlacDecoder.Open(File.OpenRead(Generated("variants/flac-24bit-tags.flac")));
        Assert.That((deep.Tags.AlbumArtist, deep.Tags.DiscNumber, deep.Tags.DiscTotal, deep.Tags.Composer), Is.EqualTo(("Album Artist", 2, 3, "A. Composer")));
    }

    [Test]
    public void AFileWithoutTags_HasEmptyComments()
    {
        int[][] signal = [Enumerable.Range(0, 3000).Select(i => (i * 37 % 2000) - 1000).ToArray()];
        using FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(FlacTestEncoder.Encode(signal, new FlacEncodeOptions())));
        Assert.That(decoder.Comments, Is.SameAs(VorbisComments.Empty));
        Assert.That(decoder.Tags, Is.SameAs(AudioTags.Empty));
        Assert.That(decoder.Pictures, Is.Empty);
    }

    [Test]
    public void OggFlac_ReadsTheVorbisCommentBlock()
    {
        using OggFlacDecoder decoder = OggFlacDecoder.Open(File.OpenRead(FlacFixtureTests.Path("s16_mono_8k.oga")));
        Assert.That(decoder.Comments.Vendor, Is.Not.Empty);
        Assert.That(decoder.Pictures, Is.Empty);
    }
}
