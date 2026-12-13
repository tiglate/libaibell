namespace Aibell.Audio.Cdda;

/// <summary>One track of a disc's table of contents.</summary>
/// <param name="Number">The track number, 1 to 99.</param>
/// <param name="StartLba">The track's first sector (0 is the position of 00:02:00, as <see cref="ICdAudioReader.ReadSectors"/> counts).</param>
/// <param name="EndLba">The sector after the track's last one: the next track's start, or the lead-out for the last track (see <see cref="CdTableOfContents"/>).</param>
/// <param name="IsAudio">True for an audio track; false for a data track, which <see cref="CddaDecoder"/> cannot play.</param>
/// <param name="HasPreEmphasis">True when the audio was recorded with 50/15 µs pre-emphasis (control bit 0x01), which a player should undo; <see cref="CddaDecoder"/> does not.</param>
public sealed record CdTrack(int Number, int StartLba, int EndLba, bool IsAudio, bool HasPreEmphasis)
{
    /// <summary>The track's length in sectors.</summary>
    public int Sectors => EndLba - StartLba;

    /// <summary>The track's length in stereo frames at 44.1 kHz.</summary>
    public long Frames => (long)Sectors * CddaDecoder.FramesPerSector;

    /// <summary>The track's length.</summary>
    public TimeSpan Duration => TimeSpan.FromSeconds(Sectors / 75.0);
}

/// <summary>
/// The table of contents of a disc: its tracks and where the program area ends (the lead-out). Read it with
/// <see cref="ICdAudioReader.ReadTableOfContents"/>.
/// </summary>
/// <remarks>
/// A track ends where the next one starts, so the pause before a track (its index 0) belongs to the track before it, as CD players play it. On an
/// Enhanced CD (Blue Book: audio in the first session, a data track in the second), the last audio track ends 11,400 sectors before the data
/// track: the first session's lead-out (6,750 sectors), the second session's lead-in (4,500) and the data track's pregap (150) lie between them.
/// </remarks>
/// <param name="Tracks">The tracks in order.</param>
/// <param name="LeadOutLba">The first sector of the lead-out: the end of the last track.</param>
public sealed record CdTableOfContents(IReadOnlyList<CdTrack> Tracks, int LeadOutLba)
{
    // Lead-out of the first session, lead-in of the second, pregap of its first track.
    internal const int SessionGapSectors = 6750 + 4500 + 150;

    /// <summary>The audio tracks, in order.</summary>
    public IEnumerable<CdTrack> AudioTracks => Tracks.Where(t => t.IsAudio);

    /// <summary>
    /// Builds the table from the entries a drive reports, in any order: each track's number, control nibble and start sector, and the lead-out's
    /// start. Throws <see cref="InvalidDataException"/> when they do not describe a disc.
    /// </summary>
    internal static CdTableOfContents Build(IEnumerable<(int Number, int Control, int StartLba)> entries, int leadOutLba)
    {
        List<(int Number, int Control, int StartLba)> sorted = [.. entries.OrderBy(e => e.Number)];
        if (sorted.Count == 0) throw new InvalidDataException("The disc has no tracks.");
        for (int i = 0; i < sorted.Count; i++)
        {
            (int number, _, int start) = sorted[i];
            if (number is < 1 or > 99) throw new InvalidDataException($"Track number {number} is out of range.");
            if (i > 0 && number == sorted[i - 1].Number) throw new InvalidDataException($"Track {number} appears twice.");
            if (start < 0 || start >= leadOutLba) throw new InvalidDataException($"Track {number} starts outside the program area.");
            if (i > 0 && start <= sorted[i - 1].StartLba) throw new InvalidDataException($"Track {number} does not start after the track before it.");
        }
        List<CdTrack> tracks = new(sorted.Count);
        for (int i = 0; i < sorted.Count; i++)
        {
            (int number, int control, int start) = sorted[i];
            bool audio = (control & 0x04) == 0;
            int end = i + 1 < sorted.Count ? sorted[i + 1].StartLba : leadOutLba;
            bool nextIsData = i + 1 < sorted.Count && (sorted[i + 1].Control & 0x04) != 0;
            if (audio && nextIsData && end - SessionGapSectors > start) end -= SessionGapSectors;
            tracks.Add(new CdTrack(number, start, end, audio, audio && (control & 0x01) != 0));
        }
        return new CdTableOfContents(tracks, leadOutLba);
    }
}
