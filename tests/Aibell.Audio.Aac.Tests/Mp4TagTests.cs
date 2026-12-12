namespace Aibell.Audio.Aac.Tests;

/// <summary>iTunes-style tags of AAC in MP4: tests/fixtures/generated/variants/tags-cover-aac.m4a, written by FFmpeg (generate-variants.sh).</summary>
public class Mp4TagTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "variants", name);

    [Test]
    public void FfmpegTagsAndCover()
    {
        using Mp4AacDecoder decoder = Mp4AacDecoder.Open(File.OpenRead(Fixture("tags-cover-aac.m4a")));
        AudioTags tags = decoder.Tags;
        Assert.That((tags.Title, tags.Artist, tags.Album, tags.AlbumArtist, tags.Composer), Is.EqualTo(("MP4 Tags", "Atom Artist", "Box Album", "Box Band", "Box Writer")));
        Assert.That((tags.Genre, tags.Comment, tags.Copyright, tags.Year), Is.EqualTo(("Ambient", "In a box", "2003 Nobody", 2003)));
        Assert.That((tags.TrackNumber, tags.TrackTotal, tags.DiscNumber, tags.DiscTotal), Is.EqualTo((7, 11, 1, 2)));
        Assert.That(tags.Pictures, Has.Count.EqualTo(1));
        AudioPicture cover = tags.FrontCover!;
        Assert.That((cover.Type, cover.MediaType), Is.EqualTo((PictureType.FrontCover, "image/png")));
        Assert.That(cover.Data.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }));
    }

    [Test]
    public void FileWithOnlyAnEncoderItem_HasEmptyTags()
    {
        using Mp4AacDecoder decoder = Mp4AacDecoder.Open(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "aac-mp4", Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "fixtures", "aac-mp4"), "*.m4a").Select(Path.GetFileName).Order().First()!)));
        Assert.That(decoder.Tags.Title, Is.Null);
    }
}
