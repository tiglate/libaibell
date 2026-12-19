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
    /// <remarks>Drives find the number by scanning the sub-channel and do not always have it, so those readers ask several times.</remarks>
    string? ReadMediaCatalogNumber() => throw new NotSupportedException("This reader cannot read the media catalog number.");

    /// <summary>
    /// Reads a track's ISRC (International Standard Recording Code, 12 letters and digits such as <c>USRC17607839</c>) from the Q sub-channel.
    /// The readers <see cref="CdAudioReader.Open"/> returns implement it; a reader of your own need not. Drives find the code by scanning the
    /// sub-channel, and some now and then answer with the previous track's ISRC or with none, so those readers ask several times, keep the
    /// answer most of them give, and leave out answers that repeat the previous track's ISRC (two tracks in a row cannot share one recording's
    /// code, so a disc that repeats one reads as having none on the second track).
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

    /// <summary>
    /// Reads sectors as <see cref="ReadSectors"/> does, with the drive's C2 error pointers: for each sector,
    /// <see cref="CdSector.ErrorPointerBytes"/> bytes whose set bits mark the bytes it could not correct (see <see cref="CdSector.HasErrors"/>).
    /// The Linux reader <see cref="CdAudioReader.Open"/> returns implements it, for drives that report C2 errors; a reader of your own need not.
    /// </summary>
    /// <param name="lba">The first sector.</param>
    /// <param name="count">The number of sectors.</param>
    /// <param name="destination">Receives the audio, <see cref="CddaDecoder.SectorBytes"/> bytes a sector.</param>
    /// <param name="errorPointers">Receives the error pointers, <see cref="CdSector.ErrorPointerBytes"/> bytes a sector.</param>
    /// <returns>False when the drive could not read the sectors.</returns>
    /// <exception cref="NotSupportedException">The reader, or the drive, cannot give C2 error pointers.</exception>
    /// <exception cref="ArgumentException">A buffer is too small.</exception>
    /// <exception cref="IOException">The drive or disc is gone.</exception>
    bool ReadSectorsWithErrorPointers(int lba, int count, Span<byte> destination, Span<byte> errorPointers) =>
        throw new NotSupportedException("This reader cannot read C2 error pointers.");

    /// <summary>
    /// Reads sectors as <see cref="ReadSectors"/> does, with their raw P–W sub-channel: <see cref="CdSector.SubChannelBytes"/> bytes for each
    /// sector (see <see cref="CdSector.ExtractChannel"/>), which hold CD+G graphics among others. The readers <see cref="CdAudioReader.Open"/>
    /// returns implement it; a reader of your own need not.
    /// </summary>
    /// <remarks>
    /// The sub-channel comes from the same command as the audio, but drives need not align the two exactly: the Q sub-channel's absolute time
    /// tells which sector a drive's sub-channel belongs to.
    /// </remarks>
    /// <param name="lba">The first sector.</param>
    /// <param name="count">The number of sectors.</param>
    /// <param name="destination">Receives the audio, <see cref="CddaDecoder.SectorBytes"/> bytes a sector.</param>
    /// <param name="subChannel">Receives the sub-channel, <see cref="CdSector.SubChannelBytes"/> bytes a sector.</param>
    /// <returns>False when the drive could not read the sectors.</returns>
    /// <exception cref="NotSupportedException">The reader cannot read the sub-channel.</exception>
    /// <exception cref="ArgumentException">A buffer is too small.</exception>
    /// <exception cref="IOException">The drive or disc is gone.</exception>
    bool ReadSectorsWithSubChannel(int lba, int count, Span<byte> destination, Span<byte> subChannel) =>
        throw new NotSupportedException("This reader cannot read the sub-channel.");
}
