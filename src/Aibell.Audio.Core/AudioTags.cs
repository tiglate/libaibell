using System.Globalization;

namespace Aibell.Audio;

/// <summary>Implemented by decoders that read the tags of their file; test for it on an <see cref="IAudioDecoder"/> of unknown type.</summary>
/// <example>
/// <code language="csharp">
/// using IAudioDecoder decoder = AudioDecoders.Open(path);
/// if (decoder is IAudioTagSource { Tags: { IsEmpty: false } tags }) Console.WriteLine($"{tags.Artist} – {tags.Title}");
/// </code>
/// </example>
public interface IAudioTagSource
{
    /// <summary>The file's tags; <see cref="AudioTags.Empty"/> when it has none, never null.</summary>
    AudioTags Tags { get; }
}

/// <summary>
/// The library fields of a file, whatever tag format they came from (Vorbis comments, ID3, APE, MP4 <c>ilst</c>, Matroska tags, ID666). Text
/// fields are null and numbers 0 when the file does not say. Fields that may repeat (artists, genres) keep every value in order.
/// </summary>
public sealed record AudioTags
{
    /// <summary>No fields at all.</summary>
    public static AudioTags Empty { get; } = new();

    /// <summary>The track title.</summary>
    public string? Title { get; init; }

    /// <summary>The track artists, in order; empty when none.</summary>
    public IReadOnlyList<string> Artists { get; init; } = [];

    /// <summary>The first of <see cref="Artists"/>, or null.</summary>
    public string? Artist => Artists.Count > 0 ? Artists[0] : null;

    /// <summary>The album title.</summary>
    public string? Album { get; init; }

    /// <summary>The album artist.</summary>
    public string? AlbumArtist { get; init; }

    /// <summary>The composer.</summary>
    public string? Composer { get; init; }

    /// <summary>The genres, in order; empty when none.</summary>
    public IReadOnlyList<string> Genres { get; init; } = [];

    /// <summary>The first of <see cref="Genres"/>, or null.</summary>
    public string? Genre => Genres.Count > 0 ? Genres[0] : null;

    /// <summary>A free comment.</summary>
    public string? Comment { get; init; }

    /// <summary>The copyright notice.</summary>
    public string? Copyright { get; init; }

    /// <summary>Unsynchronised lyrics.</summary>
    public string? Lyrics { get; init; }

    /// <summary>The track number, or 0.</summary>
    public int TrackNumber { get; init; }

    /// <summary>The number of tracks on the disc or album, or 0.</summary>
    public int TrackTotal { get; init; }

    /// <summary>The disc number, or 0.</summary>
    public int DiscNumber { get; init; }

    /// <summary>The number of discs, or 0.</summary>
    public int DiscTotal { get; init; }

    /// <summary>The date as written (for example <c>1999</c> or <c>1999-03-14</c>), or null.</summary>
    public string? Date { get; init; }

    /// <summary>The year of <see cref="Date"/>, or 0.</summary>
    public int Year { get; init; }

    /// <summary>The embedded pictures, in storage order; empty when none.</summary>
    public IReadOnlyList<AudioPicture> Pictures { get; init; } = [];

    /// <summary>The ReplayGain values the file carries; <see cref="Audio.ReplayGain.None"/> when it carries none.</summary>
    public ReplayGain ReplayGain { get; init; } = ReplayGain.None;

    /// <summary>True when no field is set.</summary>
    public bool IsEmpty => Title is null && Artists.Count == 0 && Album is null && AlbumArtist is null && Composer is null && Genres.Count == 0
        && Comment is null && Copyright is null && Lyrics is null && TrackNumber == 0 && TrackTotal == 0 && DiscNumber == 0 && DiscTotal == 0 && Date is null
        && Pictures.Count == 0 && ReplayGain.IsEmpty;

    /// <summary>The front cover: the first picture of type <see cref="PictureType.FrontCover"/>, else the first picture that is not a link; null when none.</summary>
    public AudioPicture? FrontCover => Pictures.FirstOrDefault(p => p.Type == PictureType.FrontCover && !p.IsLink) ?? Pictures.FirstOrDefault(p => !p.IsLink);

    /// <summary>These tags with each unset field taken from <paramref name="fallback"/>, as when a file carries both ID3v2 and ID3v1 tags.</summary>
    /// <param name="fallback">The tags that fill the gaps.</param>
    /// <returns>The merged tags.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fallback"/> is null.</exception>
    public AudioTags MergeWith(AudioTags fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        if (fallback.IsEmpty) return this;
        if (IsEmpty) return fallback;
        ReplayGain gain = ReplayGain.FromValues(ReplayGain.TrackGain ?? fallback.ReplayGain.TrackGain, ReplayGain.TrackPeak ?? fallback.ReplayGain.TrackPeak,
            ReplayGain.AlbumGain ?? fallback.ReplayGain.AlbumGain, ReplayGain.AlbumPeak ?? fallback.ReplayGain.AlbumPeak);
        return this with
        {
            Title = Title ?? fallback.Title,
            Artists = Artists.Count > 0 ? Artists : fallback.Artists,
            Album = Album ?? fallback.Album,
            AlbumArtist = AlbumArtist ?? fallback.AlbumArtist,
            Composer = Composer ?? fallback.Composer,
            Genres = Genres.Count > 0 ? Genres : fallback.Genres,
            Comment = Comment ?? fallback.Comment,
            Copyright = Copyright ?? fallback.Copyright,
            Lyrics = Lyrics ?? fallback.Lyrics,
            TrackNumber = TrackNumber != 0 ? TrackNumber : fallback.TrackNumber,
            TrackTotal = TrackTotal != 0 ? TrackTotal : fallback.TrackTotal,
            DiscNumber = DiscNumber != 0 ? DiscNumber : fallback.DiscNumber,
            DiscTotal = DiscTotal != 0 ? DiscTotal : fallback.DiscTotal,
            Date = Date ?? fallback.Date,
            Year = Year != 0 ? Year : fallback.Year,
            Pictures = Pictures.Count > 0 ? Pictures : fallback.Pictures,
            ReplayGain = gain,
        };
    }

    /// <summary>
    /// The tags of Vorbis comments (the field names of the Vorbis comment and Xiph recommendations): <c>TITLE</c>, <c>ARTIST</c>, <c>ALBUM</c>,
    /// <c>ALBUMARTIST</c> (or <c>ALBUM ARTIST</c>), <c>COMPOSER</c>, <c>GENRE</c>, <c>COMMENT</c> (or <c>DESCRIPTION</c>), <c>COPYRIGHT</c>, <c>LYRICS</c>,
    /// <c>TRACKNUMBER</c> (<c>3</c> or <c>3/12</c>), <c>TRACKTOTAL</c> (or <c>TOTALTRACKS</c>), <c>DISCNUMBER</c>, <c>DISCTOTAL</c> (or
    /// <c>TOTALDISCS</c>), <c>DATE</c> (or <c>YEAR</c>), the <c>METADATA_BLOCK_PICTURE</c> pictures and the <c>REPLAYGAIN_*</c> values.
    /// </summary>
    /// <param name="comments">The comments.</param>
    /// <returns>The tags; <see cref="Empty"/> when the comments hold none of these fields.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="comments"/> is null.</exception>
    public static AudioTags FromVorbisComments(VorbisComments comments)
    {
        ArgumentNullException.ThrowIfNull(comments);
        (int track, int trackTotal) = ParseNumberPair(comments["TRACKNUMBER"]);
        (int disc, int discTotal) = ParseNumberPair(comments["DISCNUMBER"]);
        string? date = NonEmpty(comments["DATE"]) ?? NonEmpty(comments["YEAR"]);
        AudioTags tags = new()
        {
            Title = NonEmpty(comments["TITLE"]),
            Artists = Values(comments.GetValues("ARTIST")),
            Album = NonEmpty(comments["ALBUM"]),
            AlbumArtist = NonEmpty(comments["ALBUMARTIST"]) ?? NonEmpty(comments["ALBUM ARTIST"]) ?? NonEmpty(comments["ALBUM_ARTIST"]),
            Composer = NonEmpty(comments["COMPOSER"]),
            Genres = Values(comments.GetValues("GENRE")),
            Comment = NonEmpty(comments["COMMENT"]) ?? NonEmpty(comments["DESCRIPTION"]),
            Copyright = NonEmpty(comments["COPYRIGHT"]),
            Lyrics = NonEmpty(comments["LYRICS"]) ?? NonEmpty(comments["UNSYNCEDLYRICS"]),
            TrackNumber = track,
            TrackTotal = trackTotal > 0 ? trackTotal : ParseNumber(comments["TRACKTOTAL"] ?? comments["TOTALTRACKS"]),
            DiscNumber = disc,
            DiscTotal = discTotal > 0 ? discTotal : ParseNumber(comments["DISCTOTAL"] ?? comments["TOTALDISCS"]),
            Date = date,
            Year = ParseYear(date),
            Pictures = comments.Pictures,
            ReplayGain = ReplayGain.FromFields(comments["REPLAYGAIN_TRACK_GAIN"], comments["REPLAYGAIN_TRACK_PEAK"],
                comments["REPLAYGAIN_ALBUM_GAIN"], comments["REPLAYGAIN_ALBUM_PEAK"]),
        };
        return tags.IsEmpty ? Empty : tags;
    }

    /// <summary>Reads a number and an optional total written <c>3</c> or <c>3/12</c>, as track and disc fields are.</summary>
    /// <param name="text">The text, or null.</param>
    /// <returns>The number and the total; 0 for a part that is missing or not a positive number.</returns>
    public static (int Number, int Total) ParseNumberPair(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (0, 0);
        int slash = text.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? (ParseNumber(text), 0) : (ParseNumber(text[..slash]), ParseNumber(text[(slash + 1)..]));
    }

    /// <summary>The year at the start of a date such as <c>1999</c>, <c>1999-03-14</c> or <c>1999-03-14T20:00</c>.</summary>
    /// <param name="date">The date, or null.</param>
    /// <returns>The year, or 0 when the text does not start with four digits.</returns>
    public static int ParseYear(string? date)
    {
        if (date is null) return 0;
        ReadOnlySpan<char> text = date.AsSpan().Trim();
        if (text.Length < 4) return 0;
        for (int i = 0; i < 4; i++)
        {
            if (!char.IsAsciiDigit(text[i])) return 0;
        }
        if (text.Length > 4 && char.IsAsciiDigit(text[4])) return 0;
        return int.Parse(text[..4], NumberStyles.None, CultureInfo.InvariantCulture);
    }

    private static int ParseNumber(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value > 0 ? value : 0;

    private static string? NonEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string[] Values(IReadOnlyList<string> values) => [.. values.Select(v => v.Trim()).Where(v => v.Length > 0)];
}

/// <summary>
/// ReplayGain values as the file states them. A gain is in decibels relative to the ReplayGain 2.0 reference loudness, −18 LUFS: add it to
/// play the track (or album) at that loudness. A peak is the largest sample magnitude, 1.0 being full scale. Nothing is applied by the
/// decoders; null means the file does not give the value.
/// </summary>
/// <remarks>
/// Opus <c>R128_TRACK_GAIN</c> and <c>R128_ALBUM_GAIN</c> (RFC 7845 section 5.2.1) target −23 LUFS and are relative to the output gain the
/// decoder already applies, so they are converted by adding 5 dB; Opus states no peaks.
/// </remarks>
/// <param name="TrackGain">The track gain in dB.</param>
/// <param name="TrackPeak">The track peak (1.0 = full scale).</param>
/// <param name="AlbumGain">The album gain in dB.</param>
/// <param name="AlbumPeak">The album peak (1.0 = full scale).</param>
public sealed record ReplayGain(double? TrackGain, double? TrackPeak, double? AlbumGain, double? AlbumPeak)
{
    /// <summary>The largest gain magnitude accepted, in dB; anything beyond is taken as damage.</summary>
    public const double MaxGainDecibels = 64;

    /// <summary>No values.</summary>
    public static ReplayGain None { get; } = new(null, null, null, null);

    /// <summary>True when no value is set.</summary>
    public bool IsEmpty => TrackGain is null && TrackPeak is null && AlbumGain is null && AlbumPeak is null;

    /// <summary>
    /// Reads the four <c>REPLAYGAIN_*</c> texts, as Vorbis comments, ID3 <c>TXXX</c> frames, APE items and MP4 freeform items write them:
    /// gains such as <c>-6.48 dB</c> or <c>+1.2dB</c>, peaks such as <c>0.988</c>. Unreadable values are left out.
    /// </summary>
    /// <param name="trackGain">The track gain text, or null.</param>
    /// <param name="trackPeak">The track peak text, or null.</param>
    /// <param name="albumGain">The album gain text, or null.</param>
    /// <param name="albumPeak">The album peak text, or null.</param>
    /// <returns>The values; <see cref="None"/> when none can be read.</returns>
    public static ReplayGain FromFields(string? trackGain, string? trackPeak, string? albumGain, string? albumPeak)
    {
        ReplayGain gain = new(Gain(trackGain), Peak(trackPeak), Gain(albumGain), Peak(albumPeak));
        return gain.IsEmpty ? None : gain;
    }

    /// <summary>Makes values from numbers already read.</summary>
    /// <param name="trackGain">The track gain in dB, or null.</param>
    /// <param name="trackPeak">The track peak, or null.</param>
    /// <param name="albumGain">The album gain in dB, or null.</param>
    /// <param name="albumPeak">The album peak, or null.</param>
    /// <returns>The values; <see cref="None"/> when all are null.</returns>
    public static ReplayGain FromValues(double? trackGain, double? trackPeak, double? albumGain, double? albumPeak)
    {
        ReplayGain gain = new(trackGain, trackPeak, albumGain, albumPeak);
        return gain.IsEmpty ? None : gain;
    }

    /// <summary>Reads a gain written <c>-6.48 dB</c>, <c>+1.2dB</c> or <c>3</c>, with a dot as the decimal separator whatever the culture.</summary>
    /// <param name="text">The text.</param>
    /// <param name="decibels">The gain.</param>
    /// <returns>True when the text is a finite gain within ±<see cref="MaxGainDecibels"/> dB.</returns>
    public static bool TryParseGain(string? text, out double decibels)
    {
        decibels = 0;
        if (text is null) return false;
        ReadOnlySpan<char> value = text.AsSpan().Trim();
        if (value.EndsWith("dB", StringComparison.OrdinalIgnoreCase)) value = value[..^2].TrimEnd();
        if (!double.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double parsed)
            || !double.IsFinite(parsed) || Math.Abs(parsed) > MaxGainDecibels) return false;
        decibels = parsed;
        return true;
    }

    /// <summary>Reads a peak such as <c>0.988</c>, with a dot as the decimal separator whatever the culture.</summary>
    /// <param name="text">The text.</param>
    /// <param name="peak">The peak.</param>
    /// <returns>True when the text is a finite peak from 0 to 100 (well-formed peaks are near 1; clipped files exceed it slightly).</returns>
    public static bool TryParsePeak(string? text, out double peak)
    {
        peak = 0;
        if (text is null) return false;
        if (!double.TryParse(text.AsSpan().Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double parsed)
            || !double.IsFinite(parsed) || parsed > 100) return false;
        peak = parsed;
        return true;
    }

    /// <summary>
    /// Converts Opus <c>R128_TRACK_GAIN</c> and <c>R128_ALBUM_GAIN</c> texts (signed Q7.8 integers relative to −23 LUFS, RFC 7845 section
    /// 5.2.1) into ReplayGain values at −18 LUFS.
    /// </summary>
    /// <param name="trackGain">The <c>R128_TRACK_GAIN</c> text, or null.</param>
    /// <param name="albumGain">The <c>R128_ALBUM_GAIN</c> text, or null.</param>
    /// <returns>The values; <see cref="None"/> when neither can be read.</returns>
    public static ReplayGain FromR128(string? trackGain, string? albumGain)
    {
        ReplayGain gain = new(R128(trackGain), null, R128(albumGain), null);
        return gain.IsEmpty ? None : gain;
    }

    /// <summary>
    /// Reads iTunes Sound Check (<c>iTunNORM</c>, kept by iTunes in an ID3 <c>COMM</c> frame or an MP4 freeform <c>com.apple.iTunes</c> item) as a
    /// track gain and peak. Apple publishes no description of it: this follows the layout taggers have worked out, ten 32-bit hexadecimal
    /// words of which the first two are the left and right channels' adjustment as a power ratio in thousandths (1000 is 0 dB, larger is louder
    /// than the target, so the gain is −10·log10(max/1000) dB), and the seventh and eighth the channels' peak samples (32,768 is full scale).
    /// The two schemes measure loudness differently, so the gain is an approximation of a ReplayGain track gain; callers that read both should
    /// prefer ReplayGain values.
    /// </summary>
    /// <param name="text">The <c>iTunNORM</c> text, or null.</param>
    /// <returns>The track gain and, when given, the track peak; <see cref="None"/> when the text cannot be read.</returns>
    public static ReplayGain FromSoundCheck(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return None;
        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 2) return None;
        Span<uint> values = stackalloc uint[Math.Min(words.Length, 10)];
        for (int i = 0; i < values.Length; i++)
        {
            if (!uint.TryParse(words[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out values[i])) return None;
        }
        uint adjustment = Math.Max(values[0], values[1]);
        if (adjustment == 0) return None;
        double gain = -10 * Math.Log10(adjustment / 1000.0);
        if (Math.Abs(gain) > MaxGainDecibels) return None;
        double? peak = null;
        if (values.Length >= 8 && Math.Max(values[6], values[7]) is uint top and > 0 and <= 32768 * 100) peak = top / 32768.0;
        return new ReplayGain(gain, peak, null, null);
    }

    // The R128 reference is 5 LU quieter than ReplayGain 2.0's (−23 against −18 LUFS).
    private const double R128Offset = 5;

    private static double? R128(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int q78) && q78 is >= short.MinValue and <= short.MaxValue
            ? q78 / 256.0 + R128Offset
            : null;

    private static double? Gain(string? text) => TryParseGain(text, out double value) ? value : null;

    private static double? Peak(string? text) => TryParsePeak(text, out double value) ? value : null;
}
