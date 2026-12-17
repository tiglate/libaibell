using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Flac;

/// <summary>
/// A CUESHEET metadata block (RFC 9639 section 8.7): the track and index layout of the medium the audio came from, usually an audio CD. The last
/// track is always the lead-out (number 170 on a CD, 255 otherwise), which marks where the audio ends and has no index points.
/// </summary>
/// <param name="MediaCatalogNumber">The media catalog number (for a CD, its 13-digit UPC/EAN), or null when the block holds none.</param>
/// <param name="LeadInSamples">The samples from the start of the medium to the first index point of the first track; meaningful only on a CD.</param>
/// <param name="IsCompactDisc">True when the cue sheet describes a CD-DA (audio CD).</param>
/// <param name="Tracks">The tracks in storage order, the lead-out last.</param>
public sealed record FlacCueSheet(string? MediaCatalogNumber, long LeadInSamples, bool IsCompactDisc, IReadOnlyList<FlacCueSheetTrack> Tracks)
{
    private const int HeaderLength = 128 + 8 + 259 + 1;
    private const int TrackLength = 8 + 1 + 12 + 1 + 13 + 1;
    private const int IndexLength = 12;

    /// <summary>The lead-out track: the last one, which marks the end of the audio; null only for a sheet built with no tracks.</summary>
    public FlacCueSheetTrack? LeadOut => Tracks.Count > 0 ? Tracks[^1] : null;

    // Parses the body of a CUESHEET block. The block is untrusted: a truncated block, or one without the lead-out track, gives null.
    internal static FlacCueSheet? TryParse(ReadOnlySpan<byte> block)
    {
        if (block.Length < HeaderLength) return null;
        string? catalog = Ascii(block[..128]);
        long leadIn = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(block[128..]), long.MaxValue);
        bool compactDisc = (block[136] & 0x80) != 0;
        int trackCount = block[395];
        // Every cue sheet ends with its lead-out track, so it has at least one.
        if (trackCount == 0) return null;
        FlacCueSheetTrack[] tracks = new FlacCueSheetTrack[trackCount];
        int at = HeaderLength;
        for (int t = 0; t < trackCount; t++)
        {
            if (block.Length - at < TrackLength) return null;
            ReadOnlySpan<byte> track = block.Slice(at, TrackLength);
            long offset = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(track), long.MaxValue);
            int number = track[8];
            string? isrc = Ascii(track.Slice(9, 12));
            bool audio = (track[21] & 0x80) == 0;
            bool preEmphasis = (track[21] & 0x40) != 0;
            int indexCount = track[35];
            at += TrackLength;
            if (block.Length - at < indexCount * IndexLength) return null;
            FlacCueSheetIndex[] indexes = new FlacCueSheetIndex[indexCount];
            for (int i = 0; i < indexCount; i++)
            {
                ReadOnlySpan<byte> index = block.Slice(at, IndexLength);
                indexes[i] = new FlacCueSheetIndex((long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(index), long.MaxValue), index[8]);
                at += IndexLength;
            }
            tracks[t] = new FlacCueSheetTrack(offset, number, isrc, audio, preEmphasis, indexes);
        }
        return new FlacCueSheet(catalog, leadIn, compactDisc, tracks);
    }

    // A NUL-padded ASCII field; null when it is empty.
    private static string? Ascii(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        if (end >= 0) field = field[..end];
        return field.IsEmpty ? null : Encoding.ASCII.GetString(field);
    }
}

/// <summary>A track of a <see cref="FlacCueSheet"/> (RFC 9639 section 8.7.1).</summary>
/// <param name="Offset">The sample of the audio stream where the track's first index point lies.</param>
/// <param name="Number">The track number: 1 to 99 on a CD; the lead-out is 170 on a CD and 255 otherwise.</param>
/// <param name="Isrc">The track's 12-character ISRC, or null when it has none.</param>
/// <param name="IsAudio">True for an audio track, false for a data track.</param>
/// <param name="PreEmphasis">True when the track was recorded with pre-emphasis, which the player is expected to undo; the decoder does not.</param>
/// <param name="Indexes">The track's index points; empty for the lead-out.</param>
public sealed record FlacCueSheetTrack(long Offset, int Number, string? Isrc, bool IsAudio, bool PreEmphasis, IReadOnlyList<FlacCueSheetIndex> Indexes);

/// <summary>An index point of a <see cref="FlacCueSheetTrack"/> (RFC 9639 section 8.7.1.1).</summary>
/// <param name="Offset">The index point's position in samples, counted from the track's <see cref="FlacCueSheetTrack.Offset"/>, not from the start of the audio.</param>
/// <param name="Number">The index point number; on a CD, 0 is the pre-gap and 1 the start of the track proper.</param>
public sealed record FlacCueSheetIndex(long Offset, int Number);
