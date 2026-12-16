namespace Aibell.Audio.Cdda;

/// <summary>The AccurateRip checksums of one track: the two whole-track checksums and the short offset checksum.</summary>
/// <param name="V1">The version 1 checksum: the sum, modulo 2³², of the low 32 bits of each frame's word times its position.</param>
/// <param name="V2">The version 2 checksum: like <paramref name="V1"/>, with the high 32 bits of each product added as well.</param>
/// <param name="OffsetChecksum">
/// The offset checksum: a version 1 sum over the 588 frames (one sector) that start 6 seconds into the track, weighted 1 to 588. It finds the
/// offset between two copies of a track; it does not verify the track.
/// </param>
/// <param name="OffsetWindowFrames">
/// How many of the offset checksum's 588 frames the track has: fewer when the track is shorter than 6 seconds and one sector. Only a full
/// window gives a usable offset checksum.
/// </param>
public readonly record struct AccurateRipTrackChecksums(uint V1, uint V2, uint OffsetChecksum, int OffsetWindowFrames)
{
    /// <summary>True when the track holds the whole offset window, so that <see cref="OffsetChecksum"/> can be compared.</summary>
    public bool HasOffsetChecksum => OffsetWindowFrames == AccurateRipChecksum.OffsetWindowLength;
}

/// <summary>
/// Computes the AccurateRip checksums of a track from its audio, fed in pieces of any size: the 16-bit little-endian stereo PCM of the
/// disc, before any processing (gain, de-emphasis, trimming).
/// </summary>
/// <remarks>
/// <para>
/// Each stereo frame is one 32-bit word, the left sample's bits in the low half and the right sample's in the high half, and is weighted by
/// its position in the track, counted from 1. The edges of the disc are left out, because drives read them differently: the first 2,939
/// frames of the first track and the last 2,940 frames of the last track. The frames left in keep their positions. The first and last track
/// are those of the disc's audio tracks, not of the tracks being ripped: an interior track ripped alone is still an interior track.
/// </para>
/// <para>
/// Agreement of these checksums with a database entry shows that the audio agrees with other copies of the disc, except in the edges left
/// out. They are 32-bit sums, made to catch read errors, not tampering: different audio can have the same checksums.
/// </para>
/// <para>Once created, <see cref="Append"/> allocates nothing.</para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// AccurateRipChecksum checksum = new(track.Frames, firstTrack: track == toc.AudioTracks.First(), lastTrack: track == toc.AudioTracks.Last());
/// checksum.Append(pcm);
/// AccurateRipTrackChecksums sums = checksum.Result;
/// Console.WriteLine($"v1 {sums.V1:x8}, v2 {sums.V2:x8}");
/// </code>
/// </example>
public sealed class AccurateRipChecksum
{
    /// <summary>The frames left out at the start of the first track, plus one: the first position included there.</summary>
    internal const int FirstIncluded = 5 * CddaDecoder.FramesPerSector;

    /// <summary>The frames left out at the end of the last track.</summary>
    internal const int LastExcluded = 5 * CddaDecoder.FramesPerSector;

    /// <summary>The frames before the offset window: 450 sectors, 6 seconds.</summary>
    internal const int OffsetWindowStart = 450 * CddaDecoder.FramesPerSector;

    /// <summary>The offset window's length: one sector.</summary>
    internal const int OffsetWindowLength = CddaDecoder.FramesPerSector;

    private readonly long frames;
    private readonly long low;
    private readonly long high;
    private long position;
    private uint v1;
    private uint v2;
    private uint offset;
    private int window;
    private uint pending;
    private int pendingBytes;

    /// <summary>Starts the checksums of a track.</summary>
    /// <param name="trackFrames">The track's length in stereo frames (588 per sector).</param>
    /// <param name="firstTrack">True when the track is the disc's first audio track.</param>
    /// <param name="lastTrack">True when the track is the disc's last audio track. A disc with one audio track has both.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="trackFrames"/> is not positive.</exception>
    public AccurateRipChecksum(long trackFrames, bool firstTrack, bool lastTrack)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(trackFrames);
        frames = trackFrames;
        (low, high) = IncludedRange(trackFrames, firstTrack, lastTrack);
    }

    /// <summary>The track's length in stereo frames.</summary>
    public long TrackFrames => frames;

    /// <summary>The stereo frames fed so far.</summary>
    public long FramesAppended => position;

    /// <summary>True when the whole track has been fed.</summary>
    public bool IsComplete => position == frames && pendingBytes == 0;

    /// <summary>The checksums of the whole track.</summary>
    /// <exception cref="InvalidOperationException">The track has not been fed whole (see <see cref="IsComplete"/>).</exception>
    public AccurateRipTrackChecksums Result =>
        IsComplete ? new AccurateRipTrackChecksums(v1, v2, offset, window) : throw new InvalidOperationException("The track has not been fed whole.");

    /// <summary>Feeds the next bytes of the track: 16-bit little-endian stereo PCM, in pieces of any size (a frame may be split between calls).</summary>
    /// <param name="pcm">The next bytes.</param>
    /// <exception cref="ArgumentException">The bytes run past the end of the track.</exception>
    public void Append(ReadOnlySpan<byte> pcm)
    {
        if (position * 4 + pendingBytes + (long)pcm.Length > frames * 4)
            throw new ArgumentException("The audio runs past the end of the track.", nameof(pcm));
        int i = 0;
        while (pendingBytes > 0 && i < pcm.Length)
        {
            pending |= (uint)pcm[i++] << (8 * pendingBytes);
            if (++pendingBytes == 4)
            {
                Add(pending);
                pending = 0;
                pendingBytes = 0;
            }
        }
        for (; i + 4 <= pcm.Length; i += 4) Add(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(pcm[i..]));
        for (; i < pcm.Length; i++) pending |= (uint)pcm[i] << (8 * pendingBytes++);
    }

    /// <summary>Computes the checksums of a whole track.</summary>
    /// <param name="trackPcm">The track: 16-bit little-endian stereo PCM, 4 bytes a frame.</param>
    /// <param name="firstTrack">True when the track is the disc's first audio track.</param>
    /// <param name="lastTrack">True when the track is the disc's last audio track.</param>
    /// <returns>The checksums.</returns>
    /// <exception cref="ArgumentException"><paramref name="trackPcm"/> is empty or not a whole number of frames.</exception>
    public static AccurateRipTrackChecksums Compute(ReadOnlySpan<byte> trackPcm, bool firstTrack, bool lastTrack)
    {
        if (trackPcm.IsEmpty || trackPcm.Length % 4 != 0) throw new ArgumentException("The audio is not a whole number of stereo frames.", nameof(trackPcm));
        AccurateRipChecksum checksum = new(trackPcm.Length / 4, firstTrack, lastTrack);
        checksum.Append(trackPcm);
        return checksum.Result;
    }

    // The positions, from 1, whose frames enter the whole-track checksums; empty (low > high) for a track too short to have any.
    internal static (long Low, long High) IncludedRange(long trackFrames, bool firstTrack, bool lastTrack) =>
        (firstTrack ? FirstIncluded : 1, lastTrack ? trackFrames - LastExcluded : trackFrames);

    // The whole-track checksums of the frames image[start + p - 1] at positions p of the included range; every one of them must be in the image.
    internal static (uint V1, uint V2) Sum(ReadOnlySpan<byte> image, long start, long low, long high)
    {
        uint v1 = 0, v2 = 0;
        for (long p = low; p <= high; p++)
        {
            uint word = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(image[(int)((start + p - 1) * 4)..]);
            ulong product = (ulong)word * (ulong)p;
            v1 += (uint)product;
            v2 += (uint)product + (uint)(product >> 32);
        }
        return (v1, v2);
    }

    private void Add(uint word)
    {
        long p = ++position;
        if (p >= low && p <= high)
        {
            ulong product = (ulong)word * (ulong)p;
            v1 += (uint)product;
            v2 += (uint)product + (uint)(product >> 32);
        }
        long w = p - OffsetWindowStart;
        if (w is > 0 and <= OffsetWindowLength)
        {
            offset += (uint)w * word;
            window++;
        }
    }
}
