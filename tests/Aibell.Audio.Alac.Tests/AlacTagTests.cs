namespace Aibell.Audio.Alac.Tests;

/// <summary>iTunes-style tags of ALAC in MP4: tests/fixtures/generated/variants/tags-cover-alac.m4a, written by FFmpeg (generate-variants.sh).</summary>
public class AlacTagTests
{
    [Test]
    public void FfmpegTagsAndCover()
    {
        using AlacDecoder decoder = AlacDecoder.Open(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "variants", "tags-cover-alac.m4a")));
        AudioTags tags = decoder.Tags;
        Assert.That((tags.Title, tags.Artist, tags.TrackNumber, tags.TrackTotal, tags.Year), Is.EqualTo(("MP4 Tags", "Atom Artist", 7, 11, 2003)));
        Assert.That(tags.FrontCover!.MediaType, Is.EqualTo("image/png"));
        Assert.That(decoder, Is.InstanceOf<IAudioTagSource>());
    }
}
