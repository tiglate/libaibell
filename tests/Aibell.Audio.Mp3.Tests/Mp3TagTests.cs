using System.Text;

namespace Aibell.Audio.Mp3.Tests;

/// <summary>Tags of MP3 files: the FFmpeg-written fixtures in tests/fixtures/generated/variants, and an APEv2 tag appended to one of them.</summary>
public class Mp3TagTests
{
    private static string Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "variants", name);

    [Test]
    public void Id3v24_UnicodeFields()
    {
        using Mp3Decoder decoder = Mp3Decoder.Open(File.OpenRead(Fixture("unicode-id3v24.mp3")));
        AudioTags tags = decoder.Tags;
        Assert.That(tags.Title, Is.EqualTo("Zażółć gęślą jaźń — 日本語 — Привет"));
        Assert.That((tags.Artist, tags.Album, tags.Genre), Is.EqualTo(("Björk & Sigur Rós", "Ünïcödé Álbum", "Électronique")));
        Assert.That((tags.Year, tags.TrackNumber, tags.TrackTotal), Is.EqualTo((1999, 3, 12)));
    }

    [Test]
    public void Id3v23_TakesPrecedenceOverId3v1()
    {
        using Mp3Decoder decoder = Mp3Decoder.Open(File.OpenRead(Fixture("id3v23-and-v1.mp3")));
        AudioTags tags = decoder.Tags;
        Assert.That((tags.Title, tags.Artist, tags.Album, tags.Year), Is.EqualTo(("Both Tags", "Tag Duo", "Two Versions", 2001)));
    }

    [Test]
    public void Id3v1Alone_IsRead()
    {
        // Drop the leading ID3v2 tag: only the ID3v1 footer is left.
        byte[] file = File.ReadAllBytes(Fixture("id3v23-and-v1.mp3"));
        int skip = AudioSniffer.Id3v2Length(file);
        using Mp3Decoder decoder = Mp3Decoder.Open(new MemoryStream(file[skip..]));
        Assert.That((decoder.Tags.Title, decoder.Tags.Artist, decoder.Tags.Year), Is.EqualTo(("Both Tags", "Tag Duo", 2001)));
    }

    [Test]
    public void LyricsAndComment()
    {
        using Mp3Decoder decoder = Mp3Decoder.Open(File.OpenRead(Fixture("lyrics.mp3")));
        Assert.That((decoder.Tags.Lyrics, decoder.Tags.Comment), Is.EqualTo(("First line\nSecond line", "A short comment")));
    }

    [Test]
    public void ForwardOnlyStream_ReadsTheId3v2TagOnly()
    {
        byte[] file = File.ReadAllBytes(Fixture("id3v23-and-v1.mp3"));
        using Mp3Decoder decoder = Mp3Decoder.Open(new Aibell.Audio.Wav.Tests.ForwardOnlyStream(file));
        Assert.That(decoder.Tags.Title, Is.EqualTo("Both Tags"));
        float[] buffer = new float[1152 * decoder.Channels];
        Assert.That(decoder.Read(buffer, 1152), Is.GreaterThan(0));
        using Mp3Decoder v1Only = Mp3Decoder.Open(new Aibell.Audio.Wav.Tests.ForwardOnlyStream(file[AudioSniffer.Id3v2Length(file)..]));
        Assert.That(v1Only.Tags, Is.SameAs(AudioTags.Empty));
    }

    [Test]
    public void ApeTagBeforeId3v1_FillsTheGaps_AndAudioIsUnchanged()
    {
        byte[] file = File.ReadAllBytes(Fixture("id3v23-and-v1.mp3"));
        byte[] value = Encoding.UTF8.GetBytes("-4.00 dB");
        byte[] key = Encoding.ASCII.GetBytes("REPLAYGAIN_TRACK_GAIN");
        byte[] item = [.. BitConverter.GetBytes(value.Length), 0, 0, 0, 0, .. key, 0, .. value];
        byte[] footer = [.. "APETAGEX"u8, .. BitConverter.GetBytes(2000), .. BitConverter.GetBytes(item.Length + 32), .. BitConverter.GetBytes(1), 0, 0, 0, 0, .. new byte[8]];
        byte[] tagged = [.. file[..^128], .. item, .. footer, .. file[^128..]];

        using Mp3Decoder plain = Mp3Decoder.Open(new MemoryStream(file));
        using Mp3Decoder decoder = Mp3Decoder.Open(new MemoryStream(tagged));
        Assert.That(decoder.Tags.ReplayGain.TrackGain, Is.EqualTo(-4.0));
        Assert.That(decoder.Tags.Title, Is.EqualTo("Both Tags"));
        Assert.That(decoder.TotalFrames, Is.EqualTo(plain.TotalFrames));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TagLargerThanTheReadAhead_IsReadWhole(bool forwardOnly)
    {
        // A 100 KB picture: the tag is far larger than the decoder's 16 KB window.
        byte[] file = File.ReadAllBytes(Fixture("id3v23-and-v1.mp3"));
        byte[] audio = file[AudioSniffer.Id3v2Length(file)..];
        byte[] image = [0xFF, 0xD8, 0xFF, .. new byte[100_000]];
        byte[] apic = [0, .. "image/jpeg"u8, 0, 3, 0, .. image];
        byte[] title = [3, .. "Big Tag"u8];
        byte[] Frame(string id, byte[] data) => [.. Encoding.ASCII.GetBytes(id), (byte)(data.Length >> 21 & 0x7F), (byte)(data.Length >> 14 & 0x7F), (byte)(data.Length >> 7 & 0x7F), (byte)(data.Length & 0x7F), 0, 0, .. data];
        byte[] body = [.. Frame("APIC", apic), .. Frame("TIT2", title)];
        byte[] tag = [.. "ID3"u8, 4, 0, 0, (byte)(body.Length >> 21 & 0x7F), (byte)(body.Length >> 14 & 0x7F), (byte)(body.Length >> 7 & 0x7F), (byte)(body.Length & 0x7F), .. body];
        byte[] tagged = [.. tag, .. audio];

        using Mp3Decoder plain = Mp3Decoder.Open(new MemoryStream(audio));
        using Mp3Decoder decoder = Mp3Decoder.Open(forwardOnly ? new Aibell.Audio.Wav.Tests.ForwardOnlyStream(tagged) : new MemoryStream(tagged));
        Assert.That(decoder.Tags.Title, Is.EqualTo("Big Tag"));
        Assert.That(decoder.Tags.FrontCover!.Data, Has.Length.EqualTo(image.Length));
        float[] expected = new float[4608 * plain.Channels], actual = new float[expected.Length];
        Assert.That(decoder.Read(actual, 4608), Is.EqualTo(plain.Read(expected, 4608)));
        Assert.That(actual, Is.EqualTo(expected));
    }

    [Test]
    public void UntaggedFile_HasEmptyTags()
    {
        byte[] file = File.ReadAllBytes(Fixture("id3v23-and-v1.mp3"));
        using Mp3Decoder decoder = Mp3Decoder.Open(new MemoryStream(file[AudioSniffer.Id3v2Length(file)..^128]));
        Assert.That(decoder.Tags, Is.SameAs(AudioTags.Empty));
        Assert.That(decoder, Is.InstanceOf<IAudioTagSource>());
    }

    [Test]
    public void LameReplayGain_FillsWhatTheTagsLeaveOut()
    {
        // The untagged audio of a fixture, its Info frame given FFmpeg's Replay Gain fields (track -6.5 dB, peak 0.75, album +2.3 dB).
        byte[] file = File.ReadAllBytes(Fixture("id3v23-and-v1.mp3"));
        byte[] audio = file[AudioSniffer.Id3v2Length(file)..^128];
        int lame = audio.AsSpan().IndexOf("Lavc"u8);
        if (lame < 0) lame = audio.AsSpan().IndexOf("LAME"u8);
        Assert.That(lame, Is.GreaterThan(0));
        byte[] fields = [0x00, 0x60, 0x00, 0x00, 0x22, 0x41, 0x40, 0x17];
        fields.CopyTo(audio, lame + 11);

        using (Mp3Decoder decoder = Mp3Decoder.Open(new MemoryStream(audio)))
            Assert.That(decoder.Tags.ReplayGain, Is.EqualTo(new ReplayGain(-6.5, 0.75, 2.3, null)));

        byte[] tag = [.. "ID3"u8, 3, 0, 0, 0, 0, 0, 35, .. "TXXX"u8, 0, 0, 0, 25, 0, 0, 0, .. "REPLAYGAIN_TRACK_GAIN"u8, 0, .. "-1"u8];
        using (Mp3Decoder decoder = Mp3Decoder.Open(new MemoryStream([.. tag, .. audio])))
            Assert.That(decoder.Tags.ReplayGain, Is.EqualTo(new ReplayGain(-1, 0.75, 2.3, null)));
    }

    [Test]
    public void Id3v2Chapters_WrittenByFFmpeg()
    {
        using Mp3Decoder decoder = Mp3Decoder.Open(File.OpenRead(Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "mp3", "chapters.mp3")));
        Assert.That(decoder.Tags.Title, Is.EqualTo("Chaptered"));
        Assert.That(decoder.Chapters.Chapters.Select(c => (c.Title, c.Start, c.End)), Is.EqualTo(new[]
        {
            ((string?)"Opening", TimeSpan.Zero, TimeSpan.FromMilliseconds(200)),
            ("Second part", TimeSpan.FromMilliseconds(200), TimeSpan.FromMilliseconds(500)),
        }));
        Id3TableOfContents toc = decoder.Chapters.TablesOfContents.Single();
        Assert.That((toc.IsTopLevel, toc.ChildElementIds.Count), Is.EqualTo((true, 2)));
        Assert.That(toc.ChildElementIds, Is.EqualTo(decoder.Chapters.Chapters.Select(c => c.ElementId)));
    }

    [Test]
    public void Lyrics3AndAnAppendedId3v2Tag_FillGaps()
    {
        byte[] file = File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "mp3", "mpeg1_44k_no_tag.mp3"));
        byte[] frame = [.. "TCOM"u8, 0, 0, 0, 9, 0, 0, 3, .. "Appended"u8];
        byte[] tag = [.. "ID3"u8, 4, 0, 0x10, 0, 0, 0, (byte)frame.Length, .. frame];
        byte[] appended = [.. tag, .. "3DI"u8, .. tag.AsSpan(3, 7)];
        byte[] lyricsBody = [.. "LYRICSBEGIN"u8, .. "LYR00005Hello"u8];
        byte[] lyrics = [.. lyricsBody, .. Encoding.ASCII.GetBytes($"{lyricsBody.Length:D6}LYRICS200")];
        using Mp3Decoder decoder = Mp3Decoder.Open(new MemoryStream([.. file, .. appended, .. lyrics]));
        Assert.That((decoder.Tags.Composer, decoder.Tags.Lyrics), Is.EqualTo(("Appended", "Hello")));
        using Mp3Decoder plain = Mp3Decoder.Open(new MemoryStream(file));
        Assert.That(decoder.TotalFrames, Is.EqualTo(plain.TotalFrames));
        Assert.That(plain.Chapters, Is.SameAs(Id3ChapterIndex.Empty));
    }
}
