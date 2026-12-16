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

    /// <summary>
    /// Reads the disc's media catalog number (its UPC/EAN bar code, 13 digits) from the Q sub-channel. The readers <see cref="CdAudioReader.Open"/>
    /// returns implement it; a reader of your own need not.
    /// </summary>
    /// <returns>The 13 digits, or null when the disc has none (most discs).</returns>
    /// <exception cref="NotSupportedException">This reader cannot read sub-channel data.</exception>
    /// <exception cref="IOException">The drive could not be asked, or there is no disc in the drive.</exception>
    string? ReadMediaCatalogNumber() => throw new NotSupportedException("This reader cannot read the media catalog number.");

    /// <summary>
    /// Reads a track's ISRC (International Standard Recording Code, 12 letters and digits such as <c>USRC17607839</c>) from the Q sub-channel.
    /// The readers <see cref="CdAudioReader.Open"/> returns implement it; a reader of your own need not. Drives find the code by scanning the
    /// sub-channel, and some now and then answer with the previous track's ISRC, so those readers ask until two answers in a row agree.
    /// </summary>
    /// <param name="track">The track number, 1 to 99.</param>
    /// <returns>The ISRC, or null when the track has none (or the drive's answers never agreed).</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="track"/> is outside 1 to 99.</exception>
    /// <exception cref="NotSupportedException">This reader cannot read sub-channel data.</exception>
    /// <exception cref="IOException">The drive could not be asked, or there is no disc in the drive.</exception>
    string? ReadIsrc(int track) => throw new NotSupportedException("This reader cannot read ISRCs.");

    /// <summary>
    /// Reads the disc's CD-Text: album, track titles and performers, written in the lead-in by many discs made since the late 1990s. The readers
    /// <see cref="CdAudioReader.Open"/> returns implement it; a reader of your own need not.
    /// </summary>
    /// <returns>The CD-Text, or null when the disc (or the drive) gives none.</returns>
    /// <exception cref="NotSupportedException">This reader cannot read CD-Text.</exception>
    /// <exception cref="IOException">The drive could not be asked, or there is no disc in the drive.</exception>
    CdText? ReadCdText() => throw new NotSupportedException("This reader cannot read CD-Text.");
}
