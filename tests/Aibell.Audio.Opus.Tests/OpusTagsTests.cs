namespace Aibell.Audio.Opus.Tests;

public class OpusTagsTests
{
    [Test]
    public void Comments_AreReadFromTheOpusTagsHeader()
    {
        string path = System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "generated", "fixture.opus");
        using OggOpusDecoder decoder = OggOpusDecoder.Open(File.OpenRead(path));
        Assert.That(decoder.Comments.Vendor, Is.Not.Empty);
        Assert.That(decoder.Comments["TITLE"], Is.EqualTo("Fixture Tone"));
        Assert.That(decoder.Comments["ALBUM"], Is.EqualTo("Synthetic Fixtures"));
        Assert.That((decoder.Tags.Title, decoder.Tags.Album, decoder.Tags.Year), Is.EqualTo(("Fixture Tone", "Synthetic Fixtures", 2026)));
        Assert.That(decoder.Tags.ReplayGain.IsEmpty, Is.True);
        Assert.That(decoder.OutputGainDecibels, Is.EqualTo(0).Within(1e-9));
    }

    [Test]
    public void Tags_TakeReplayGainFromR128Fields()
    {
        VorbisComments comments = VorbisComments.Parse(Block("v", "TITLE=x", "R128_TRACK_GAIN=-1280", "REPLAYGAIN_TRACK_GAIN=+9 dB"));
        AudioTags tags = OggOpusDecoder.OpusTags(comments);
        Assert.That(tags.ReplayGain.TrackGain, Is.EqualTo(0.0));
        Assert.That(OggOpusDecoder.OpusTags(VorbisComments.Parse(Block("v", "REPLAYGAIN_TRACK_GAIN=+9 dB"))).ReplayGain.TrackGain, Is.EqualTo(9.0));
    }

    private static byte[] Block(string vendor, params string[] fields)
    {
        using MemoryStream block = new();
        void Text(string text)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(text);
            block.Write(BitConverter.GetBytes(bytes.Length));
            block.Write(bytes);
        }
        Text(vendor);
        block.Write(BitConverter.GetBytes(fields.Length));
        foreach (string field in fields) Text(field);
        return block.ToArray();
    }
}
