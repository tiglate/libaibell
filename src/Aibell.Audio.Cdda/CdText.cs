namespace Aibell.Audio.Cdda;

/// <summary>The CD-Text fields of the disc (track 0) or of one track.</summary>
/// <param name="Title">The album title for the disc, the track title for a track (pack type 0x80); null when absent.</param>
/// <param name="Performer">The performer (0x81), or null.</param>
/// <param name="Songwriter">The songwriter (0x82), or null.</param>
/// <param name="Composer">The composer (0x83), or null.</param>
/// <param name="Arranger">The arranger (0x84), or null.</param>
/// <param name="Message">The message (0x85), or null.</param>
/// <param name="Code">The UPC/EAN of the disc, or the ISRC of a track (0x8E); null when absent.</param>
public sealed record CdTextEntry(string? Title, string? Performer, string? Songwriter, string? Composer, string? Arranger, string? Message, string? Code)
{
    internal static CdTextEntry Empty { get; } = new(null, null, null, null, null, null, null);
}

/// <summary>
/// The CD-Text of a disc, read from the R–W sub-channel of its lead-in with <see cref="ICdAudioReader.ReadCdText"/>: the album's fields and those of
/// each track. The text is that of the first block (the first language) when it is written in ISO 8859-1 or ASCII; double-byte blocks
/// (MS-JIS) are not read.
/// </summary>
/// <remarks>
/// Each 18-byte pack (SCSI MMC, CD-Text annex) holds a pack type, the track of its first character, a sequence number, the block and character
/// position, 12 bytes of text and a CRC. Strings end with a NUL and the next one belongs to the next track; a string of a single TAB means
/// "the same as the track before". The CRC is not checked (its algorithm is not in a document this library is written from), so a damaged pack
/// gives damaged text rather than none.
/// </remarks>
public sealed class CdText
{
    private const int PackBytes = 18;
    private const int TextBytes = 12;
    private const byte SizeInformation = 0x8F;
    private const byte FirstTextType = 0x80, LastTextType = 0x85, UpcIsrc = 0x8E;

    private readonly Dictionary<int, CdTextEntry> tracks;

    private CdText(CdTextEntry disc, Dictionary<int, CdTextEntry> tracks)
    {
        Disc = disc;
        this.tracks = tracks;
    }

    /// <summary>The disc's fields: the album title, its performer and so on.</summary>
    public CdTextEntry Disc { get; }

    /// <summary>The numbers of the tracks that have CD-Text, in order.</summary>
    public IEnumerable<int> TrackNumbers => tracks.Keys.Order();

    /// <summary>The fields of one track; every field is null when the track has none.</summary>
    /// <param name="number">The track number, 1 to 99.</param>
    /// <returns>The track's fields.</returns>
    public CdTextEntry Track(int number) => tracks.GetValueOrDefault(number, CdTextEntry.Empty);

    /// <summary>
    /// A track's CD-Text as the library-wide <see cref="AudioTags"/>: its title, performer (as the artist), composer (else songwriter) and
    /// message (as the comment), the disc title as the album and the disc performer as the album artist; a track without a performer takes
    /// the disc's. The track number is <paramref name="number"/> and the total is <paramref name="trackTotal"/>.
    /// </summary>
    /// <param name="number">The track number.</param>
    /// <param name="trackTotal">The number of tracks of the disc, or 0 when unknown.</param>
    /// <returns>The tags.</returns>
    public AudioTags ToAudioTags(int number, int trackTotal = 0)
    {
        CdTextEntry track = Track(number);
        string? artist = track.Performer ?? Disc.Performer;
        return new AudioTags
        {
            Title = track.Title,
            Artists = artist is null ? [] : [artist],
            Album = Disc.Title,
            AlbumArtist = Disc.Performer,
            Composer = track.Composer ?? track.Songwriter,
            Comment = track.Message,
            TrackNumber = number,
            TrackTotal = trackTotal,
        };
    }

    /// <summary>
    /// Parses the response of READ TOC/PMA/ATIP format 5 (and of Windows' <c>CDROM_READ_TOC_EX_FORMAT_CDTEXT</c>, which has the same layout): a
    /// two-byte big-endian length of what follows it, two reserved bytes, then the packs. Null when there is no text to read.
    /// </summary>
    internal static CdText? Parse(ReadOnlySpan<byte> response)
    {
        if (response.Length < 4) return null;
        int length = Math.Min(response.Length, 2 + (response[0] << 8 | response[1]));
        return ParsePacks(response[4..Math.Max(4, length)]);
    }

    internal static CdText? ParsePacks(ReadOnlySpan<byte> packs)
    {
        int count = packs.Length / PackBytes;
        // The character code of block 0, from its first size-information pack; ISO 8859-1 when there is none.
        int characterCode = 0;
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> pack = packs.Slice(i * PackBytes, PackBytes);
            if (pack[0] == SizeInformation && Block(pack) == 0 && (pack[1] & 0x7F) == 0)
            {
                characterCode = pack[4];
                break;
            }
        }
        if (characterCode is not (0x00 or 0x01)) return null;

        // Field strings per pack type and track; the packs of a type are read in sequence-number order.
        var fields = new Dictionary<(int Type, int Track), string>();
        var text = new List<byte>(160);
        for (int type = FirstTextType; type <= UpcIsrc; type++)
        {
            if (type is > LastTextType and < UpcIsrc) continue;
            List<(int Sequence, int Index)> ofType = [];
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> pack = packs.Slice(i * PackBytes, PackBytes);
                if (pack[0] == type && Block(pack) == 0 && (pack[3] & 0x80) == 0) ofType.Add((pack[2], i));
            }
            ofType.Sort();
            text.Clear();
            int track = -1;
            foreach ((_, int index) in ofType)
            {
                ReadOnlySpan<byte> pack = packs.Slice(index * PackBytes, PackBytes);
                // The pack's track number is that of its first character, so it also places a string continued from the pack before.
                if (text.Count == 0) track = pack[1] & 0x7F;
                foreach (byte b in pack.Slice(4, TextBytes))
                {
                    if (b != 0)
                    {
                        if (text.Count < 160) text.Add(b);
                        continue;
                    }
                    if (track is >= 0 and <= 99)
                    {
                        string? value = text is [0x09]
                            ? fields.GetValueOrDefault((type, track - 1))
                            : System.Text.Encoding.Latin1.GetString([.. text]).Trim();
                        if (!string.IsNullOrEmpty(value)) fields[(type, track)] = value;
                    }
                    text.Clear();
                    track++;
                }
            }
        }
        if (fields.Count == 0) return null;

        CdTextEntry Entry(int track)
        {
            string? Field(int type) => fields.GetValueOrDefault((type, track));
            return new CdTextEntry(Field(0x80), Field(0x81), Field(0x82), Field(0x83), Field(0x84), Field(0x85), Field(UpcIsrc));
        }
        var tracks = new Dictionary<int, CdTextEntry>();
        foreach (int track in fields.Keys.Select(k => k.Track).Where(t => t > 0).Distinct()) tracks[track] = Entry(track);
        return new CdText(Entry(0), tracks);
    }

    private static int Block(ReadOnlySpan<byte> pack) => (pack[3] >> 4) & 0x07;

    /// <summary>The most reads <see cref="ReadAgreed"/> makes.</summary>
    internal const int MaxSubChannelReads = 16;

    /// <summary>The answers a value needs before <see cref="ReadAgreed"/> trusts it.</summary>
    internal const int RequiredVotes = 3;

    /// <summary>
    /// Asks the drive for a sub-channel code until one value has been given <see cref="RequiredVotes"/> times and at least twice as often as
    /// any other, at most <see cref="MaxSubChannelReads"/> times; null when none does. Drives find the code by scanning the Q sub-channel, so
    /// an answer alone cannot be trusted: on a drive tested, about one answer in four said that a disc with a media catalog number had none,
    /// sometimes twice in a row, and the ISRC of the track before came back now and then, also twice in a row and in the middle of runs of
    /// right answers. An absent answer is therefore no vote: null means that no value was given often enough. Answers equal to
    /// <paramref name="ignore"/> are no votes either (see <see cref="ReadIsrc"/>).
    /// </summary>
    internal static string? ReadAgreed(Func<string?> read, string? ignore = null)
    {
        Dictionary<string, int> votes = [];
        for (int i = 0; i < MaxSubChannelReads; i++)
        {
            string? value = read();
            if (value is null || value == ignore) continue;
            int count = votes[value] = votes.GetValueOrDefault(value) + 1;
            if (count >= RequiredVotes && votes.All(v => v.Key == value || 2 * v.Value <= count)) return value;
        }
        return null;
    }

    /// <summary>
    /// A track's ISRC from a drive that is asked for it with <paramref name="read"/>. On a drive tested, the stale answers were always the ISRC
    /// of the track before, often enough on some tracks to outvote the right one; one recording has one ISRC, so two tracks in a row do not
    /// share one, and the answers that repeat the previous track's ISRC are left out. Each answer takes the drive a scan (30–300 ms on that
    /// drive), so <paramref name="last"/> keeps the last track read: reading the tracks in order asks for each only once.
    /// </summary>
    internal static string? ReadIsrc(Func<int, string?> read, int track, ref (int Track, string? Isrc) last)
    {
        string? previous = track <= 1 ? null : last.Track == track - 1 ? last.Isrc : ReadAgreed(() => read(track - 1));
        string? isrc = ReadAgreed(() => read(track), previous);
        last = (track, isrc);
        return isrc;
    }

    /// <summary>
    /// The media catalog number (format 2) or an ISRC (format 3) from the response of READ SUB-CHANNEL (SCSI MMC; Windows'
    /// <c>SUB_Q_MEDIA_CATALOG_NUMBER</c> and <c>SUB_Q_TRACK_ISRC</c> have the same layout): a four-byte header, the format code, then at byte 8
    /// the MCVAL / TCVAL bit (0x80) that says the value is present and at byte 9 its 13 digits or 12 characters. Null when it is absent or is not
    /// made of the characters it must be.
    /// </summary>
    internal static string? ParseSubChannel(ReadOnlySpan<byte> response, bool isrc)
    {
        int length = isrc ? 12 : 13;
        if (response.Length < 9 + length || (response[8] & 0x80) == 0) return null;
        ReadOnlySpan<byte> value = response.Slice(9, length);
        return Validate(value, isrc);
    }

    /// <summary>The characters of an MCN (13 digits, not all zero) or an ISRC (12 letters and digits), or null when they are not that.</summary>
    internal static string? Validate(ReadOnlySpan<byte> value, bool isrc)
    {
        foreach (byte b in value)
        {
            bool ok = b is >= (byte)'0' and <= (byte)'9' || isrc && b is >= (byte)'A' and <= (byte)'Z';
            if (!ok) return null;
        }
        if (!isrc && !value.ContainsAnyExcept((byte)'0')) return null;
        return System.Text.Encoding.ASCII.GetString(value);
    }
}
