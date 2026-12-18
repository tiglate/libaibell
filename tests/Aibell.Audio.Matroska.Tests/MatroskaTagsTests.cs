namespace Aibell.Audio.Matroska.Tests;

public class MatroskaTagsTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    [Test]
    public void FfmpegTags_AreRead()
    {
        MatroskaTags tags = MatroskaTags.Read(File.OpenRead(Fixture("xiph-containers/tagged_vorbis.mka")));

        Assert.That(tags, Is.EqualTo(new MatroskaTags(
            "Tagged Title", "Tagged Artist", "Tagged Album", "Tagged Album Artist", "Tagged Genre", "Tagged Composer", "Tagged Comment",
            3, 2, 2001, TimeSpan.FromSeconds(0.5), 44100, 2)));
    }

    [Test]
    public void UntaggedFile_GivesTheFormatAndExactDuration()
    {
        MatroskaTags tags = MatroskaTags.Read(File.OpenRead(Fixture("xiph-containers/opus_6ch.mka")));

        Assert.That((tags.Title, tags.Artist, tags.TrackNumber), Is.EqualTo(((string?)null, (string?)null, 0)));
        Assert.That((tags.SampleRate, tags.Channels), Is.EqualTo((48000, 6)));
        using IAudioDecoder decoder = MatroskaDecoder.Open(File.OpenRead(Fixture("xiph-containers/opus_6ch.mka")));
        Assert.That(tags.Duration, Is.EqualTo(TimeSpan.FromSeconds((double)decoder.TotalFrames / 48000)));
    }

    private static byte[] Build(List<(int, long, (string, string)[])> tags, string? segmentTitle = null)
    {
        byte[] file = File.ReadAllBytes(Fixture("xiph-containers/opus_stereo.webm"));
        MatroskaTrack track = MatroskaTrack.Read(new MemoryStream(file));
        List<byte[]> frames = [.. track.Offsets.Select((offset, i) => file.AsSpan((int)offset, track.Sizes[i]).ToArray())];
        return new MatroskaBuilder { CodecId = track.CodecId, CodecPrivate = track.Private, Frames = frames, Tags = tags, SegmentTitle = segmentTitle }.Build();
    }

    [Test]
    public void TargetLevels_SeparateTheTrackFromTheAlbum()
    {
        byte[] file = Build(
        [
            (50, 0, [("TITLE", "The Album"), ("ARTIST", "Album Band"), ("DATE_RELEASED", "1999"), ("PART_NUMBER", "2")]),
            (30, 77, [("TITLE", "The Song"), ("ARTIST", "Song Singer"), ("PART_NUMBER", "7")]),
            // A tag aimed at another track, and one at a chapter level, change nothing.
            (30, 99, [("TITLE", "Another Track")]),
            (10, 0, [("TITLE", "A Shot")])
        ], segmentTitle: "Segment Title");

        MatroskaTags tags = MatroskaTags.Read(new MemoryStream(file));

        Assert.That((tags.Title, tags.Artist, tags.Album, tags.AlbumArtist), Is.EqualTo(("The Song", "Song Singer", "The Album", "Album Band")));
        Assert.That((tags.TrackNumber, tags.DiscNumber, tags.Year), Is.EqualTo((7, 2, 1999)));
    }

    [Test]
    public void ReplayGain_IsReadAtTheTrackAndAlbumLevels()
    {
        byte[] file = Build(
        [
            (50, 0, [("TITLE", "The Album"), ("REPLAYGAIN_GAIN", "-4.5 dB"), ("REPLAYGAIN_PEAK", "0.9")]),
            (30, 77, [("TITLE", "The Song"), ("REPLAYGAIN_GAIN", "-6.25 dB"), ("REPLAYGAIN_PEAK", "0.75")]),
        ]);

        MatroskaTags tags = MatroskaTags.Read(new MemoryStream(file));

        Assert.That(tags.ReplayGain, Is.EqualTo(new ReplayGain(-6.25, 0.75, -4.5, 0.9)));
        Assert.That(tags.ToAudioTags().ReplayGain, Is.EqualTo(tags.ReplayGain));
    }

    [Test]
    public void ToAudioTags_CarriesTheFieldsAndPictures()
    {
        MatroskaTags tags = MatroskaTags.Read(File.OpenRead(Fixture("xiph-containers/tagged_vorbis.mka")));
        MatroskaPicture cover = new("cover.png", "image/png", "Cover", [1, 2, 3]);
        AudioTags audio = tags.ToAudioTags([cover, cover with { FileName = "small_cover.png" }]);
        Assert.That((audio.Title, audio.Artist, audio.Album, audio.AlbumArtist, audio.Genre), Is.EqualTo(("Tagged Title", "Tagged Artist", "Tagged Album", "Tagged Album Artist", "Tagged Genre")));
        Assert.That((audio.TrackNumber, audio.DiscNumber, audio.Year, audio.Date), Is.EqualTo((3, 2, 2001, "2001")));
        Assert.That(audio.Pictures.Select(p => p.Type), Is.EqualTo(new[] { PictureType.FrontCover, PictureType.Other }));
        Assert.That(audio.FrontCover!.Description, Is.EqualTo("Cover"));
        MatroskaTags untagged = MatroskaTags.Read(File.OpenRead(Fixture("xiph-containers/opus_6ch.mka")));
        Assert.That(untagged.ToAudioTags(), Is.SameAs(AudioTags.Empty));
    }

    [Test]
    public void Decoder_CarriesTheTagsOfTheFile()
    {
        using IAudioDecoder decoder = MatroskaDecoder.Open(File.OpenRead(Fixture("xiph-containers/tagged_vorbis.mka")));
        AudioTags tags = ((IAudioTagSource)decoder).Tags;
        Assert.That((tags.Title, tags.Artist, tags.TrackNumber, tags.Year), Is.EqualTo(("Tagged Title", "Tagged Artist", 3, 2001)));

        using IAudioDecoder covered = MatroskaDecoder.Open(File.OpenRead(Fixture("matroska-codecs/cover_vorbis.mka")));
        Assert.That(((IAudioTagSource)covered).Tags.FrontCover, Is.Not.Null);

        using IAudioDecoder untagged = MatroskaDecoder.Open(File.OpenRead(Fixture("xiph-containers/opus_6ch.mka")));
        Assert.That(((IAudioTagSource)untagged).Tags, Is.SameAs(AudioTags.Empty));
    }

    [Test]
    public void Decoder_TakesTheTagsAimedAtItsTrack()
    {
        byte[] file = Build([(30, 99, [("TITLE", "Another Track")]), (30, 77, [("TITLE", "The Song")])]);
        using IAudioDecoder decoder = MatroskaDecoder.Open(new MemoryStream(file));
        Assert.That(((IAudioTagSource)decoder).Tags.Title, Is.EqualTo("The Song"));
    }

    [Test]
    public void Decoder_FillsGapsFromTheCodecsOwnTags()
    {
        // Track 3 of multitrack.mka is generated/fixture.flac copied unchanged: its Vorbis comments are in the FLAC private data.
        using IAudioDecoder decoder = MatroskaDecoder.Open(File.OpenRead(Fixture("matroska-codecs/multitrack.mka")), 3);
        Assert.That(((IAudioTagSource)decoder).Tags.Title, Is.EqualTo("Fixture Tone"));
    }

    [Test]
    public void Decoder_IgnoresDamagedTags()
    {
        byte[] file = Build([(30, 77, [("TITLE", "The Song")])]);
        // Cut the file inside its Tags element, which comes after the clusters.
        int tags = file.AsSpan().LastIndexOf(new byte[] { 0x12, 0x54, 0xC3, 0x67 });
        using IAudioDecoder decoder = MatroskaDecoder.Open(new MemoryStream(file[..(tags + 8)]));
        Assert.That(((IAudioTagSource)decoder).Tags.Title, Is.Null);
        Assert.That(decoder.TotalFrames, Is.GreaterThan(0));
    }

    [Test]
    public void WithoutATitleTag_TheSegmentTitleIsUsed()
    {
        // The Tags element comes after the clusters and there is no SeekHead: the walk over the top level finds it.
        byte[] file = Build([(0, 0, [("ARTIST", "Somebody")])], segmentTitle: "Segment Title");

        MatroskaTags tags = MatroskaTags.Read(new MemoryStream(file));

        Assert.That((tags.Title, tags.Artist), Is.EqualTo(("Segment Title", "Somebody")));
    }

    [Test]
    public void TrackNumber_ChoosesTheTrackTheTagsAndFormatDescribe()
    {
        byte[] bytes = File.ReadAllBytes(Fixture("xiph-containers/opus_stereo.webm"));
        MatroskaTrack track = MatroskaTrack.Read(new MemoryStream(bytes));
        List<byte[]> frames = [.. track.Offsets.Select((offset, i) => bytes.AsSpan((int)offset, track.Sizes[i]).ToArray())];
        byte[] file = new MatroskaBuilder
        {
            CodecId = track.CodecId,
            CodecPrivate = track.Private,
            Frames = frames,
            SecondTrackCodec = "A_AC3",
            Tags = [(50, 0, [("TITLE", "The Album")]), (30, 77, [("TITLE", "First")]), (30, 88, [("TITLE", "Second"), ("ARTIST", "Dubber")])],
        }.Build();
        using MemoryStream stream = new(file);
        MatroskaTags first = MatroskaTags.Read(stream, 1);
        Assert.That(stream.Position, Is.Zero);
        Assert.That((first.Title, first.Artist, first.Album, first.SampleRate, first.Channels), Is.EqualTo(("First", (string?)null, "The Album", 48000, 2)));
        Assert.That(MatroskaTags.Read(stream), Is.EqualTo(first));
        // AC-3 is not decoded: its tags are read, its format is not.
        MatroskaTags second = MatroskaTags.Read(stream, 2);
        Assert.That((second.Title, second.Artist, second.Album, second.SampleRate, second.Channels), Is.EqualTo(("Second", "Dubber", "The Album", 0, 0)));
    }

    [Test]
    public void TrackNumber_OfAMultitrackFile_GivesThatTracksFormat()
    {
        using FileStream file = File.OpenRead(Fixture("matroska-codecs/multitrack.mka"));
        MatroskaTags flac = MatroskaTags.Read(file, 3);
        Assert.That((flac.SampleRate, flac.Channels, flac.Duration), Is.EqualTo((48000, 1, TimeSpan.FromSeconds(1))));
    }

    [Test]
    public void TrackNumber_ThatIsNoAudioTrack_IsRefused()
    {
        using FileStream file = File.OpenRead(Fixture("matroska-codecs/multitrack.mka"));
        Assert.Throws<ArgumentException>(() => MatroskaTags.Read(file, 9));
        Assert.Throws<ArgumentOutOfRangeException>(() => MatroskaTags.Read(file, 0));
    }

    [Test]
    public void OpusR128Gains_AreReadFromTheSimpleTags()
    {
        // Remuxing Ogg Opus to Matroska turns its OpusTags comments into SimpleTags, R128 gains included.
        byte[] file = Build([(30, 77, [("R128_TRACK_GAIN", "-512"), ("R128_ALBUM_GAIN", "256"), ("REPLAYGAIN_GAIN", "-1 dB")])]);
        MatroskaTags tags = MatroskaTags.Read(new MemoryStream(file));
        Assert.That(tags.ReplayGain, Is.EqualTo(ReplayGain.FromR128("-512", "256")));
        using IAudioDecoder decoder = MatroskaDecoder.Open(new MemoryStream(file));
        Assert.That(((IAudioTagSource)decoder).Tags.ReplayGain, Is.EqualTo(ReplayGain.FromR128("-512", "256")));
    }

    [Test]
    public void NotMatroska_IsRefused()
    {
        Assert.Throws<NotSupportedException>(() => MatroskaTags.Read(File.OpenRead(Fixture("opus/long_48k.opus"))));
    }
}
