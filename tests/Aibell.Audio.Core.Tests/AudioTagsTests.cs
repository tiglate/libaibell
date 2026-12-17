using System.Globalization;

namespace Aibell.Audio.Core.Tests;

public class AudioTagsTests
{
    private static VorbisComments Comments(params string[] fields) => VorbisComments.Parse(VorbisCommentsTests.Block("v", fields));

    [Test]
    public void FromVorbisComments_MapsTheCommonFields()
    {
        AudioTags tags = AudioTags.FromVorbisComments(Comments("TITLE=Song", "ARTIST=One", "ARTIST=Two", "ALBUM=Record", "ALBUM ARTIST=Band",
            "COMPOSER=Writer", "GENRE=Rock", "GENRE=Pop", "DESCRIPTION=Notes", "TRACKNUMBER=3/12", "DISCNUMBER=2", "TOTALDISCS=3",
            "DATE=1999-03-14", "LYRICS=La la"));
        Assert.That(tags.Title, Is.EqualTo("Song"));
        Assert.That(tags.Artists, Is.EqualTo(new[] { "One", "Two" }));
        Assert.That(tags.Artist, Is.EqualTo("One"));
        Assert.That((tags.Album, tags.AlbumArtist, tags.Composer), Is.EqualTo(("Record", "Band", "Writer")));
        Assert.That(tags.Genres, Is.EqualTo(new[] { "Rock", "Pop" }));
        Assert.That((tags.Comment, tags.Lyrics), Is.EqualTo(("Notes", "La la")));
        Assert.That((tags.TrackNumber, tags.TrackTotal, tags.DiscNumber, tags.DiscTotal), Is.EqualTo((3, 12, 2, 3)));
        Assert.That((tags.Date, tags.Year), Is.EqualTo(("1999-03-14", 1999)));
        Assert.That(tags.IsEmpty, Is.False);
    }

    [Test]
    public void FromVorbisComments_ReadsSeparateTotals()
    {
        AudioTags tags = AudioTags.FromVorbisComments(Comments("TRACKNUMBER=4", "TRACKTOTAL=10", "DISCTOTAL=2", "YEAR=2001"));
        Assert.That((tags.TrackNumber, tags.TrackTotal, tags.DiscTotal, tags.Year), Is.EqualTo((4, 10, 2, 2001)));
    }

    [Test]
    public void FromVorbisComments_WithoutKnownFieldsIsEmpty()
    {
        Assert.That(AudioTags.FromVorbisComments(Comments("ENCODER=x", "TITLE=  ")), Is.SameAs(AudioTags.Empty));
        Assert.That(AudioTags.Empty.IsEmpty, Is.True);
        Assert.That(AudioTags.Empty.Artist, Is.Null);
        Assert.That(AudioTags.Empty.FrontCover, Is.Null);
    }

    [TestCase("3", 3, 0)]
    [TestCase("3/12", 3, 12)]
    [TestCase(" 07 / 9 ", 7, 9)]
    [TestCase("/9", 0, 9)]
    [TestCase("x/y", 0, 0)]
    [TestCase("-1", 0, 0)]
    [TestCase(null, 0, 0)]
    public void ParseNumberPair_ReadsNumberAndTotal(string? text, int number, int total)
    {
        Assert.That(AudioTags.ParseNumberPair(text), Is.EqualTo((number, total)));
    }

    [TestCase("1999", 1999)]
    [TestCase("1999-03-14T20:00", 1999)]
    [TestCase("19990", 0)]
    [TestCase("99", 0)]
    [TestCase("abcd", 0)]
    [TestCase(null, 0)]
    public void ParseYear_ReadsTheLeadingYear(string? date, int year)
    {
        Assert.That(AudioTags.ParseYear(date), Is.EqualTo(year));
    }

    [Test]
    public void ReplayGain_IsReadWhateverTheCulture()
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pt-BR");
            ReplayGain gain = ReplayGain.FromFields("-6.48 dB", "0.988", "+1.2dB", "1.05");
            Assert.That(gain, Is.EqualTo(new ReplayGain(-6.48, 0.988, 1.2, 1.05)));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [TestCase("-6,48 dB")]
    [TestCase("NaN")]
    [TestCase("1e400")]
    [TestCase("-90 dB")]
    [TestCase("loud")]
    [TestCase("")]
    public void ReplayGain_RefusesUnreadableGains(string text)
    {
        Assert.That(ReplayGain.TryParseGain(text, out _), Is.False);
    }

    [Test]
    public void ReplayGain_RefusesUnreadablePeaks()
    {
        Assert.That(ReplayGain.TryParsePeak("-0.5", out _), Is.False);
        Assert.That(ReplayGain.TryParsePeak("1000", out _), Is.False);
        Assert.That(ReplayGain.TryParsePeak(null, out _), Is.False);
        Assert.That(ReplayGain.FromFields(null, "x", null, null), Is.SameAs(ReplayGain.None));
    }

    [Test]
    public void ReplayGain_FromR128_ConvertsToTheReplayGainReference()
    {
        // -512 in Q7.8 is -2 dB at -23 LUFS, so +3 dB at -18 LUFS.
        ReplayGain gain = ReplayGain.FromR128("-512", "256");
        Assert.That(gain, Is.EqualTo(new ReplayGain(3.0, null, 6.0, null)));
        Assert.That(ReplayGain.FromR128("70000", "x"), Is.SameAs(ReplayGain.None));
    }

    [Test]
    public void FromVorbisComments_ReadsReplayGainAndPictures()
    {
        byte[] picture = VorbisCommentsTests.Picture(PictureType.BackCover, "image/png", "", 1, 1, [1, 2]);
        byte[] front = VorbisCommentsTests.Picture(PictureType.FrontCover, "image/jpeg", "", 1, 1, [3]);
        AudioTags tags = AudioTags.FromVorbisComments(Comments("REPLAYGAIN_TRACK_GAIN=-3.00 dB", "REPLAYGAIN_ALBUM_PEAK=0.5",
            "METADATA_BLOCK_PICTURE=" + Convert.ToBase64String(picture), "METADATA_BLOCK_PICTURE=" + Convert.ToBase64String(front)));
        Assert.That(tags.ReplayGain, Is.EqualTo(new ReplayGain(-3.0, null, null, 0.5)));
        Assert.That(tags.Pictures, Has.Count.EqualTo(2));
        Assert.That(tags.FrontCover!.Type, Is.EqualTo(PictureType.FrontCover));
    }

    [Test]
    public void SoundCheck_GivesTheTrackGainAndPeak()
    {
        // 1000 is 0 dB; 2500 is 2.5 times louder than the target (-3.98 dB); the peaks are 16-bit sample values.
        ReplayGain unity = ReplayGain.FromSoundCheck(" 000003E8 000003E8 00000000 00000000 00000000 00000000 00004000 00002000 00000000 00000000");
        Assert.That(unity, Is.EqualTo(new ReplayGain(0, 0.5, null, null)));
        ReplayGain loud = ReplayGain.FromSoundCheck("000009C4 000003E8 00001000 00001000 00024CA8 00024CA8");
        Assert.That(loud.TrackGain, Is.EqualTo(-10 * Math.Log10(2.5)).Within(1e-12));
        Assert.That(loud.TrackPeak, Is.Null);
        Assert.That(ReplayGain.FromSoundCheck(null), Is.SameAs(ReplayGain.None));
        Assert.That(ReplayGain.FromSoundCheck(" 00000000"), Is.SameAs(ReplayGain.None));
        Assert.That(ReplayGain.FromSoundCheck("00000000 00000000"), Is.SameAs(ReplayGain.None));
        Assert.That(ReplayGain.FromSoundCheck("000003E8 zz"), Is.SameAs(ReplayGain.None));
        Assert.That(ReplayGain.FromSoundCheck("FFFFFFFF FFFFFFFF"), Is.SameAs(ReplayGain.None));
    }
}
