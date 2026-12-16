using System.Globalization;

namespace Aibell.Audio.Cdda;

/// <summary>
/// The key of a disc in the AccurateRip database: two sums over its track starts and the CDDB-style disc identifier. They name the file
/// (<see cref="FileName"/>, <see cref="LookupPath"/>) that holds the disc's reference checksums.
/// </summary>
/// <remarks>
/// <para>
/// The key describes the layout of the disc, not its audio: discs with the same track starts share it. Data tracks are left out of the
/// AccurateRip part (the track count and both sums count the audio tracks only, numbered from 1) but stay in the CDDB-style identifier.
/// </para>
/// <para>
/// <see cref="AccurateRipLookup"/> fetches the file; a caller that gets it some other way hands its bytes to
/// <see cref="AccurateRipDatabase.Parse"/>. AccurateRip's operator requires its agreement for third-party applications that query the
/// database: see <see cref="AccurateRipLookup"/>.
/// </para>
/// </remarks>
/// <param name="TrackCount">The number of audio tracks, 1 to 99.</param>
/// <param name="Id1">The sum of the audio tracks' start sectors and the lead-out, modulo 2³².</param>
/// <param name="Id2">The sum of each of those sectors times its position from 1 (a start at sector 0 counts as 1), modulo 2³².</param>
/// <param name="CddbId">The CDDB-style identifier of every track, data tracks included.</param>
public sealed record AccurateRipDiscId(int TrackCount, uint Id1, uint Id2, uint CddbId)
{
    /// <summary>The name of the disc's file in the database, for example <c>dBAR-003-00015f90-000493e1-0c025803.bin</c>.</summary>
    public string FileName => string.Create(CultureInfo.InvariantCulture, $"dBAR-{TrackCount:D3}-{Id1:x8}-{Id2:x8}-{CddbId:x8}.bin");

    /// <summary>
    /// The file's path in the database: <c>/accuraterip/</c>, then the last three hexadecimal digits of <see cref="Id1"/> as three directories,
    /// last digit first, then <see cref="FileName"/>.
    /// </summary>
    public string LookupPath => string.Create(CultureInfo.InvariantCulture, $"/accuraterip/{Id1 & 0xF:x}/{Id1 >> 4 & 0xF:x}/{Id1 >> 8 & 0xF:x}/{FileName}");

    /// <summary>The key as <c>NNN-xxxxxxxx-xxxxxxxx-xxxxxxxx</c>: track count, <see cref="Id1"/>, <see cref="Id2"/>, <see cref="CddbId"/>.</summary>
    /// <returns>The key as text.</returns>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{TrackCount:D3}-{Id1:x8}-{Id2:x8}-{CddbId:x8}");

    /// <summary>Computes the key of a disc from its table of contents.</summary>
    /// <remarks>
    /// On an Enhanced CD (audio, then a data track in a second session) the lead-out of the audio is taken as the end of the last audio track
    /// (<see cref="CdTrack.EndLba"/>, 11,400 sectors before the data track), not the disc's lead-out, which follows the data. This is the end
    /// of the audio the checksums are taken over; the database's convention for these discs has not been confirmed, so their key can differ
    /// from the one it uses. <see cref="Compute"/> computes the key of any other layout.
    /// </remarks>
    /// <param name="toc">The table of contents.</param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="toc"/> is null.</exception>
    /// <exception cref="ArgumentException">The disc has no audio track, or its layout is not one a key can be computed for.</exception>
    public static AccurateRipDiscId FromTableOfContents(CdTableOfContents toc)
    {
        ArgumentNullException.ThrowIfNull(toc);
        IReadOnlyList<CdTrack> tracks = toc.Tracks;
        if (tracks.Count == 0 || !tracks.Any(t => t.IsAudio)) throw new ArgumentException("The disc has no audio track.", nameof(toc));
        int leadOut = tracks[^1].IsAudio ? toc.LeadOutLba : tracks.Last(t => t.IsAudio).EndLba;
        return Compute([.. tracks.Select(t => (t.StartLba, t.IsAudio))], leadOut);
    }

    /// <summary>Computes the key of a disc from its tracks' start sectors and the end of its audio.</summary>
    /// <param name="tracks">Every track in order, data tracks included: its first sector (0 is 00:02:00) and whether it holds audio.</param>
    /// <param name="leadOutLba">
    /// The lead-out used for the key: the sector after the last audio track. It ends the sums and the CDDB-style length, so a data track can
    /// start after it.
    /// </param>
    /// <returns>The key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tracks"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// There are no tracks, more than 99, or no audio track; the starts are negative or do not increase; an audio track starts at or after the
    /// lead-out; or the disc is too long for the identifier.
    /// </exception>
    public static AccurateRipDiscId Compute(IReadOnlyList<(int StartLba, bool IsAudio)> tracks, int leadOutLba)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        if (tracks.Count is < 1 or > 99) throw new ArgumentException("A disc has 1 to 99 tracks.", nameof(tracks));
        int audio = 0;
        uint id1 = 0, id2 = 0;
        int digits = 0;
        for (int i = 0; i < tracks.Count; i++)
        {
            (int start, bool isAudio) = tracks[i];
            if (start < 0 || (i > 0 && start <= tracks[i - 1].StartLba)) throw new ArgumentException("The track starts must be positive and increase.", nameof(tracks));
            digits += DigitSum((start + 150) / 75);
            if (!isAudio) continue;
            if (start >= leadOutLba) throw new ArgumentException("An audio track starts at or after the lead-out.", nameof(leadOutLba));
            audio++;
            id1 += (uint)start;
            id2 += (uint)audio * (uint)Math.Max(start, 1);
        }
        if (audio == 0) throw new ArgumentException("The disc has no audio track.", nameof(tracks));
        id1 += (uint)leadOutLba;
        id2 += (uint)(audio + 1) * (uint)leadOutLba;
        int seconds = (leadOutLba + 150) / 75 - (tracks[0].StartLba + 150) / 75;
        if (seconds is < 0 or > 0xFFFF) throw new ArgumentException("The disc is too long for the identifier.", nameof(leadOutLba));
        uint cddb = (uint)(digits % 255) << 24 | (uint)seconds << 8 | (uint)tracks.Count;
        return new AccurateRipDiscId(audio, id1, id2, cddb);
    }

    private static int DigitSum(int value)
    {
        int sum = 0;
        for (; value > 0; value /= 10) sum += value % 10;
        return sum;
    }
}
