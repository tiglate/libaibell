namespace Aibell.Audio.Cdda;

/// <summary>Raw access to the audio sectors of a disc in a drive (digital audio extraction).</summary>
public interface ICdAudioReader : IDisposable
{
    /// <summary>
    /// Reads <paramref name="count"/> consecutive sectors starting at <paramref name="lba"/> (0 is the first sector after the 2 second lead-in,
    /// the position of "00:02:00") into <paramref name="destination"/>, <see cref="CddaDecoder.SectorBytes"/> bytes each. Returns false when the
    /// drive could not read them (a scratch, a busy drive); throws <see cref="IOException"/> when the drive or disc is gone.
    /// </summary>
    bool ReadSectors(int lba, int count, Span<byte> destination);

    /// <summary>
    /// Reads the disc's table of contents: its tracks, which are audio, and where each starts and ends. The readers
    /// <see cref="CdAudioReader.Open"/> returns implement it; a reader of your own need not, and then throws <see cref="NotSupportedException"/>.
    /// </summary>
    /// <returns>The table of contents.</returns>
    /// <exception cref="NotSupportedException">This reader cannot read tables of contents.</exception>
    /// <exception cref="IOException">The drive could not read it, or there is no disc in the drive.</exception>
    /// <exception cref="InvalidDataException">The drive reported a table that does not describe a disc.</exception>
    CdTableOfContents ReadTableOfContents() => throw new NotSupportedException("This reader cannot read the table of contents.");
}
