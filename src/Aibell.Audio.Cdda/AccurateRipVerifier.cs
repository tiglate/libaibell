namespace Aibell.Audio.Cdda;

/// <summary>The outcome of checking one track against AccurateRip records.</summary>
public enum AccurateRipStatus
{
    /// <summary>A usable entry has the track's checksum: the copy agrees with other copies of the disc.</summary>
    Verified,

    /// <summary>The records have usable entries for the track, but none has its checksum. The cause (a read error, another pressing, a wrong offset) is unknown.</summary>
    NoMatch,

    /// <summary>The records have no usable entry for the track (none, or only zero checksums or confidences), so nothing could be compared.</summary>
    NoReference,
}

/// <summary>The checksum versions an entry matched.</summary>
[Flags]
public enum AccurateRipVersions
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>The version 1 checksum.</summary>
    V1 = 1,

    /// <summary>The version 2 checksum.</summary>
    V2 = 2,
}

/// <summary>The result of checking one track against AccurateRip records.</summary>
/// <param name="Status">The outcome.</param>
/// <param name="Versions">
/// The checksum versions the matching entry has: <see cref="AccurateRipVersions.V2"/> or <see cref="AccurateRipVersions.V1"/>, both when the
/// two checksums of the track are equal; <see cref="AccurateRipVersions.None"/> unless <paramref name="Status"/> is
/// <see cref="AccurateRipStatus.Verified"/>.
/// </param>
/// <param name="Confidence">The matching entry's confidence; 0 when nothing matched.</param>
/// <param name="Record">The index of the matching record in <see cref="AccurateRipDatabase.Records"/>; −1 when nothing matched.</param>
/// <param name="Offset">
/// The offset, in stereo frames, at which the track matched: 0 for the audio as given, <c>d</c> when the track's frame <c>p</c> was taken from
/// the audio's frame <c>p + d</c>, the copy being <c>d</c> frames later than the reference.
/// </param>
public sealed record AccurateRipTrackResult(AccurateRipStatus Status, AccurateRipVersions Versions, int Confidence, int Record, int Offset)
{
    /// <summary>True when the track was verified.</summary>
    public bool IsVerified => Status == AccurateRipStatus.Verified;
}

/// <summary>What <see cref="AccurateRipVerifier.FindOffsets"/> found for one track.</summary>
/// <param name="Matches">The offsets at which the track matched, nearest to 0 first; empty when none did.</param>
/// <param name="Candidates">
/// The offsets the offset checksums proposed and that were checked. 0 when the track is shorter than the offset window (6 seconds and one
/// sector) or its records have no offset checksums.
/// </param>
/// <param name="UnavailableCandidates">
/// The proposed offsets that could not be checked because they need audio outside the PCM supplied: such an offset is neither confirmed nor
/// ruled out.
/// </param>
public sealed record AccurateRipOffsetSearch(IReadOnlyList<AccurateRipTrackResult> Matches, int Candidates, int UnavailableCandidates);

/// <summary>Checks ripped tracks against the reference checksums of an AccurateRip database file.</summary>
/// <remarks>
/// <para>
/// A track is verified when an entry for it, with a non-zero checksum and a positive confidence, equals the track's version 2 or version 1
/// checksum. Version 2 is tried first; the first record in file order that matches gives the confidence. Matches of both versions, or of
/// several records, are not added up.
/// </para>
/// <para>
/// The tracks of a disc can match at different offsets or in different records: each is reported on its own, and a disc whose tracks all
/// match was not necessarily matched by one pressing. A match says nothing about the edges left out of the checksums
/// (see <see cref="AccurateRipChecksum"/>).
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// AccurateRipTrackResult result = AccurateRipVerifier.VerifyTrack(database, 1, report.AccurateRip!.Value);
/// Console.WriteLine(result.IsVerified ? $"Accurate (confidence {result.Confidence}, {result.Versions})" : result.Status.ToString());
/// </code>
/// </example>
public static class AccurateRipVerifier
{
    /// <summary>The largest offset <see cref="FindOffsets"/> searches: ±10 sectors (5,880 frames).</summary>
    public const int MaxSearchOffset = 10 * CddaDecoder.FramesPerSector;

    /// <summary>Checks a track, as ripped, against the records.</summary>
    /// <param name="database">The disc's records.</param>
    /// <param name="track">The track's position among the disc's audio tracks, from 1 (on a disc that starts with a data track, its first audio track is 1).</param>
    /// <param name="checksums">The track's checksums.</param>
    /// <returns>The result, with an offset of 0.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="track"/> is not one of the disc's audio tracks.</exception>
    public static AccurateRipTrackResult VerifyTrack(AccurateRipDatabase database, int track, AccurateRipTrackChecksums checksums)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentOutOfRangeException.ThrowIfLessThan(track, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(track, database.Disc.TrackCount);
        return Match(database, track - 1, checksums.V1, checksums.V2, 0);
    }

    /// <summary>
    /// Looks for the offsets at which a track matches the records: for copies from another pressing of the disc, or read with a wrong offset
    /// correction. The offset checksums of the records propose offsets within ±<paramref name="maxOffset"/> frames; each is confirmed only when
    /// the whole-track checksum taken at that offset matches.
    /// </summary>
    /// <param name="database">The disc's records.</param>
    /// <param name="track">The track's position among the disc's audio tracks, from 1.</param>
    /// <param name="pcm">
    /// The audio around the track, 16-bit little-endian stereo: ideally the whole disc in order, so that the frames an offset moves into the
    /// track come from the tracks next to it. The search never treats frames outside it as silence.
    /// </param>
    /// <param name="trackStart">The frame of <paramref name="pcm"/> where the track starts.</param>
    /// <param name="trackFrames">The track's length in stereo frames.</param>
    /// <param name="firstTrack">True when the track is the disc's first audio track.</param>
    /// <param name="lastTrack">True when the track is the disc's last audio track.</param>
    /// <param name="maxOffset">The largest offset to try, in frames, 0 to <see cref="MaxSearchOffset"/>.</param>
    /// <returns>The matching offsets, and how many proposals were checked or could not be.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An argument is out of range, or the track does not lie inside <paramref name="pcm"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="pcm"/> is not a whole number of stereo frames.</exception>
    public static AccurateRipOffsetSearch FindOffsets(AccurateRipDatabase database, int track, ReadOnlySpan<byte> pcm, long trackStart, long trackFrames,
        bool firstTrack, bool lastTrack, int maxOffset)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentOutOfRangeException.ThrowIfLessThan(track, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(track, database.Disc.TrackCount);
        ArgumentOutOfRangeException.ThrowIfNegative(maxOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxOffset, MaxSearchOffset);
        if (pcm.Length % 4 != 0) throw new ArgumentException("The audio is not a whole number of stereo frames.", nameof(pcm));
        long frames = pcm.Length / 4;
        ArgumentOutOfRangeException.ThrowIfNegative(trackStart);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(trackFrames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trackStart + trackFrames, frames, nameof(trackFrames));

        HashSet<uint> signatures = [];
        foreach (AccurateRipRecord record in database.Records)
        {
            AccurateRipEntry entry = record.Tracks[track - 1];
            if (entry.OffsetChecksum != 0) signatures.Add(entry.OffsetChecksum);
        }
        List<int> proposed = [];
        const int Window = AccurateRipChecksum.OffsetWindowLength;
        if (signatures.Count > 0 && trackFrames >= AccurateRipChecksum.OffsetWindowStart + Window)
        {
            // Slide the window over the offsets: W is its weighted sum, S its plain sum, both modulo 2³².
            long nominal = trackStart + AccurateRipChecksum.OffsetWindowStart;
            long from = Math.Max(nominal - maxOffset, 0), to = Math.Min(nominal + maxOffset, frames - Window);
            if (from <= to)
            {
                uint weighted = 0, plain = 0;
                for (int j = 0; j < Window; j++)
                {
                    uint word = Word(pcm, from + j);
                    weighted += (uint)(j + 1) * word;
                    plain += word;
                }
                for (long s = from; ; s++)
                {
                    if (signatures.Contains(weighted)) proposed.Add((int)(s - nominal));
                    if (s == to) break;
                    uint leaving = Word(pcm, s), entering = Word(pcm, s + Window);
                    weighted = weighted - plain + Window * entering;
                    plain = plain - leaving + entering;
                }
            }
        }
        proposed.Sort((a, b) => Math.Abs(a) != Math.Abs(b) ? Math.Abs(a).CompareTo(Math.Abs(b)) : b.CompareTo(a));

        (long low, long high) = AccurateRipChecksum.IncludedRange(trackFrames, firstTrack, lastTrack);
        List<AccurateRipTrackResult> matches = [];
        int unavailable = 0;
        foreach (int offset in proposed)
        {
            long start = trackStart + offset;
            if (low <= high && (start + low - 1 < 0 || start + high > frames))
            {
                unavailable++;
                continue;
            }
            (uint v1, uint v2) = low <= high ? AccurateRipChecksum.Sum(pcm, start, low, high) : (0u, 0u);
            AccurateRipTrackResult result = Match(database, track - 1, v1, v2, offset);
            if (result.IsVerified) matches.Add(result);
        }
        return new AccurateRipOffsetSearch(matches, proposed.Count, unavailable);
    }

    private static AccurateRipTrackResult Match(AccurateRipDatabase database, int index, uint v1, uint v2, int offset)
    {
        bool usable = false;
        foreach (uint wanted in (ReadOnlySpan<uint>)[v2, v1])
        {
            if (wanted == 0) continue;
            for (int r = 0; r < database.Records.Count; r++)
            {
                AccurateRipEntry entry = database.Records[r].Tracks[index];
                if (!entry.IsUsable) continue;
                usable = true;
                if (entry.Checksum != wanted) continue;
                AccurateRipVersions versions = (entry.Checksum == v2 ? AccurateRipVersions.V2 : 0) | (entry.Checksum == v1 ? AccurateRipVersions.V1 : 0);
                return new AccurateRipTrackResult(AccurateRipStatus.Verified, versions, entry.Confidence, r, offset);
            }
        }
        if (!usable) usable = database.Records.Any(r => r.Tracks[index].IsUsable);
        return new AccurateRipTrackResult(usable ? AccurateRipStatus.NoMatch : AccurateRipStatus.NoReference, AccurateRipVersions.None, 0, -1, offset);
    }

    private static uint Word(ReadOnlySpan<byte> pcm, long frame) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(pcm[(int)(frame * 4)..]);
}
