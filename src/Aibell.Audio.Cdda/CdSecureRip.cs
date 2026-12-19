namespace Aibell.Audio.Cdda;

/// <summary>How <see cref="CdSecureRip"/> reads a track.</summary>
public sealed record CdRipOptions
{
    /// <summary>
    /// The drive's read offset correction, in stereo frames (samples per channel): frame <c>n</c> of the track is taken from the frame the drive
    /// returns at <c>n + ReadOffset</c>. Drives return audio a fixed number of frames early or late: a drive whose audio starts 6 frames
    /// early (the drive's frame <c>k</c> holds the disc's frame <c>k − 6</c>) needs +6. Check the sign with a disc whose correct audio is known
    /// before relying on a value from elsewhere. 0 (the default) takes the data as the drive returns it. At most ±5 sectors (2,940 frames).
    /// </summary>
    public int ReadOffset { get; init; }

    /// <summary>
    /// How many identical copies of a sector are needed before it is accepted, 1 to 8 (default 2). 1 accepts the first copy read, with no
    /// verification.
    /// </summary>
    public int MinimumMatches { get; init; } = 2;

    /// <summary>
    /// The most reads of one sector before it is given up as suspect (default 16), at least <see cref="MinimumMatches"/>. A suspect sector
    /// keeps the copy read most often, or silence when it was never read.
    /// </summary>
    public int MaximumReads { get; init; } = 16;

    /// <summary>
    /// The sectors read far from the track before the second pass and before every round of re-reads, so that a drive's cache cannot answer
    /// them with the copies it already gave (default 2,048, about 4.8 MB, more than the caches of common drives). 0 reads nothing else, for a
    /// drive without a read cache or one known to bypass it.
    /// </summary>
    public int CacheDefeatSectors { get; init; } = 2048;

    /// <summary>The sectors read in one pass before they are read again and compared (default 1,024, about 2.4 MB of audio held at once).</summary>
    public int WindowSectors { get; init; } = 1024;

    /// <summary>
    /// Trusts the drive's C2 error pointers (<see cref="ICdAudioReader.ReadSectorsWithErrorPointers"/>) instead of comparing copies: a sector is
    /// accepted from one read the drive reports free of C2 errors, so a clean disc is read once rather than twice. A sector the drive flags is
    /// read again, after the cache is emptied, until a read comes back clean, up to <see cref="MaximumReads"/> reads; one that never does is
    /// suspect and keeps the copy read most often. <see cref="MinimumMatches"/> does not apply. Default false.
    /// </summary>
    /// <remarks>
    /// This is only as good as the drive's C2 reporting, which varies between drives: on a drive tested, every read it reported clean gave
    /// the same bytes as every other clean read of that sector. Check a drive's rips against AccurateRip before relying on it.
    /// </remarks>
    public bool UseErrorPointers { get; init; }
}

/// <summary>What <see cref="CdSecureRip.Rip(ICdAudioReader, CdTableOfContents, CdTrack, Stream, CdRipOptions?)"/> read.</summary>
/// <param name="Frames">The stereo frames written: the track's whole length.</param>
/// <param name="SuspectSectors">
/// The disc sectors (LBAs) whose copies never agreed <see cref="CdRipOptions.MinimumMatches"/> times within
/// <see cref="CdRipOptions.MaximumReads"/> reads; the audio of these sectors may be wrong. Empty for a secure copy.
/// </param>
/// <param name="UnreadableSectors">The suspect sectors the drive never read at all, played as silence.</param>
/// <param name="EdgeFrames">
/// The frames that the read offset moved before the start of the disc or into its lead-out, which drives cannot read: they are written as
/// silence. Only the first and last tracks can have them. On a disc with a second (data) session, the gap after the last audio track is not
/// the lead-out of the table of contents: frames moved into it come back unreadable and are reported as suspect instead.
/// </param>
/// <param name="Rereads">The sector reads made beyond the two passes (one with <see cref="CdRipOptions.UseErrorPointers"/>), cache-defeat reads not counted.</param>
/// <param name="Crc32">
/// The CRC-32 (ISO-HDLC, the one of zip and PNG) of the bytes written. Two rips of the same track that give the same value most likely read the
/// same audio.
/// </param>
public sealed record CdRipReport(long Frames, IReadOnlyList<int> SuspectSectors, IReadOnlyList<int> UnreadableSectors, int EdgeFrames, int Rereads, uint Crc32)
{
    /// <summary>True when every sector was read the required number of times with the same result.</summary>
    public bool IsSecure => SuspectSectors.Count == 0;

    /// <summary>
    /// The track's AccurateRip checksums, of the bytes written, to check with <see cref="AccurateRipVerifier.VerifyTrack"/>. Computed by the
    /// overload that takes the table of contents, which knows whether the track is the disc's first or last audio track; null otherwise.
    /// </summary>
    public AccurateRipTrackChecksums? AccurateRip { get; init; }
}

/// <summary>
/// Copies a track of an audio CD as exactly as a drive allows: every sector is read at least twice, with enough other reads in between to empty
/// the drive's cache, and a sector is accepted only when its copies agree (<see cref="CdRipOptions.MinimumMatches"/>); a sector that differs or
/// fails is read again, up to <see cref="CdRipOptions.MaximumReads"/> times, and reported when its copies never agree. Re-reads go in rounds: the
/// cache is emptied once per round, then every sector of the window still in doubt is read again. The read offset
/// correction moves the copy by a fixed number of frames, so that copies made with different drives match. Agreeing copies show that the drive
/// returned the same audio each time; only a comparison with other copies of the disc can show that the audio is the disc's: the report holds
/// the track's AccurateRip checksums for that (see <see cref="AccurateRipVerifier"/>). With <see cref="CdRipOptions.UseErrorPointers"/>, the drive's
/// C2 error pointers take the place of the comparison: a sector it reports clean is read once.
/// </summary>
/// <remarks>
/// Whether the cache-defeat reads actually empty a drive's cache depends on the drive: they are reads of other parts of the disc, larger than
/// the caches common drives have, and a drive that keeps more, or prefetches around them, can still answer a re-read from its cache.
/// </remarks>
/// <example>
/// <code language="csharp">
/// using ICdAudioReader drive = CdAudioReader.Open("/dev/sr0");
/// CdTableOfContents toc = drive.ReadTableOfContents();
/// using FileStream pcm = File.Create("track01.pcm");
/// CdRipReport report = CdSecureRip.Rip(drive, toc, toc.AudioTracks.First(), pcm, new CdRipOptions { ReadOffset = 6 });
/// Console.WriteLine(report.IsSecure ? $"Secure, CRC {report.Crc32:X8}" : $"{report.SuspectSectors.Count} suspect sectors");
/// </code>
/// </example>
public static class CdSecureRip
{
    private const int MaxOffsetFrames = 5 * CddaDecoder.FramesPerSector;
    private const int MaxCopies = 8;
    private const int ReadChunk = 16;

    /// <summary>
    /// Copies <paramref name="track"/> into <paramref name="output"/> as 16-bit little-endian stereo PCM (the bytes of the disc), securely (see the
    /// class summary).
    /// </summary>
    /// <param name="reader">The drive; not disposed.</param>
    /// <param name="toc">The disc's table of contents, for where the disc ends.</param>
    /// <param name="track">An audio track of <paramref name="toc"/>.</param>
    /// <param name="output">Where the audio is written, from its current position.</param>
    /// <param name="options">How to read; null for the defaults.</param>
    /// <returns>What was read, which sectors are suspect, and the track's AccurateRip checksums.</returns>
    /// <exception cref="ArgumentNullException">An argument other than <paramref name="options"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="track"/> is a data track, or <paramref name="options"/> holds a value out of range.</exception>
    /// <exception cref="IOException">The drive or disc is gone, or <paramref name="output"/> cannot be written.</exception>
    /// <exception cref="NotSupportedException"><see cref="CdRipOptions.UseErrorPointers"/> is set and the reader or drive gives no C2 error pointers.</exception>
    public static CdRipReport Rip(ICdAudioReader reader, CdTableOfContents toc, CdTrack track, Stream output, CdRipOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(toc);
        ArgumentNullException.ThrowIfNull(track);
        if (!track.IsAudio) throw new ArgumentException($"Track {track.Number} is a data track.", nameof(track));
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(track.StartLba, nameof(track));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(track.EndLba, track.StartLba, nameof(track));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(track.EndLba, toc.LeadOutLba, nameof(track));
        options ??= new CdRipOptions();
        Validate(options);
        int first = toc.AudioTracks.First().Number, last = toc.AudioTracks.Last().Number;
        AccurateRipChecksum checksum = new(track.Frames, track.Number == first, track.Number == last);
        CdRipReport report = new Ripper(reader, toc.LeadOutLba, options).Run(track.StartLba, track.EndLba, output, checksum);
        return report with { AccurateRip = checksum.Result };
    }

    /// <summary>Copies the sectors [<paramref name="startLba"/>, <paramref name="endLba"/>) of a disc whose lead-out starts at <paramref name="leadOutLba"/>.</summary>
    /// <param name="reader">The drive; not disposed.</param>
    /// <param name="startLba">First sector of the track.</param>
    /// <param name="endLba">Sector after its last one.</param>
    /// <param name="leadOutLba">The first sector of the lead-out: the end of the readable disc.</param>
    /// <param name="output">Where the audio is written, from its current position.</param>
    /// <param name="options">How to read; null for the defaults.</param>
    /// <returns>What was read, and which sectors are suspect.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> or <paramref name="output"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The sectors are not a range inside the disc.</exception>
    /// <exception cref="ArgumentException"><paramref name="options"/> holds a value out of range.</exception>
    /// <exception cref="IOException">The drive or disc is gone, or <paramref name="output"/> cannot be written.</exception>
    /// <exception cref="NotSupportedException"><see cref="CdRipOptions.UseErrorPointers"/> is set and the reader or drive gives no C2 error pointers.</exception>
    public static CdRipReport Rip(ICdAudioReader reader, int startLba, int endLba, int leadOutLba, Stream output, CdRipOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegative(startLba);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(endLba, startLba);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(endLba, leadOutLba);
        options ??= new CdRipOptions();
        Validate(options);
        return new Ripper(reader, leadOutLba, options).Run(startLba, endLba, output, null);
    }

    private static void Validate(CdRipOptions options)
    {
        if (Math.Abs(options.ReadOffset) > MaxOffsetFrames) throw new ArgumentException("The read offset is more than 5 sectors.", nameof(options));
        if (options.MinimumMatches is < 1 or > MaxCopies) throw new ArgumentException("MinimumMatches must be 1 to 8.", nameof(options));
        if (options.MaximumReads < options.MinimumMatches || options.MaximumReads > 1000)
            throw new ArgumentException("MaximumReads must be at least MinimumMatches, and at most 1000.", nameof(options));
        if (options.CacheDefeatSectors is < 0 or > 1 << 16) throw new ArgumentException("CacheDefeatSectors must be 0 to 65,536.", nameof(options));
        if (options.WindowSectors is < 1 or > 1 << 16) throw new ArgumentException("WindowSectors must be 1 to 65,536.", nameof(options));
    }

    private sealed class Ripper(ICdAudioReader reader, int leadOutLba, CdRipOptions options)
    {
        private const int Bytes = CddaDecoder.SectorBytes;
        private const int PointerBytes = CdSector.ErrorPointerBytes;
        private readonly byte[] scratch = new byte[ReadChunk * Bytes];
        private readonly byte[] pointers = new byte[ReadChunk * PointerBytes];
        private readonly List<int> suspect = [];
        private readonly List<int> unreadable = [];
        private int rereads;

        public CdRipReport Run(int startLba, int endLba, Stream output, AccurateRipChecksum? checksum)
        {
            // The track's frames on the drive's frame scale, and the sectors that hold them.
            long firstFrame = (long)startLba * CddaDecoder.FramesPerSector + options.ReadOffset;
            long endFrame = (long)endLba * CddaDecoder.FramesPerSector + options.ReadOffset;
            int firstSector = (int)Math.Floor(firstFrame / (double)CddaDecoder.FramesPerSector);
            int endSector = (int)Math.Ceiling(endFrame / (double)CddaDecoder.FramesPerSector);
            long discEndFrame = (long)leadOutLba * CddaDecoder.FramesPerSector;
            int edge = (int)(Math.Max(0, -firstFrame) + Math.Max(0, endFrame - discEndFrame));
            uint crc = 0xFFFFFFFF;
            int window = options.WindowSectors;
            byte[] data = new byte[window * Bytes];
            for (int at = firstSector; at < endSector; at += window)
            {
                int count = Math.Min(window, endSector - at);
                ReadWindow(at, count, data);
                // The part of these sectors that belongs to the track.
                long from = Math.Max(firstFrame, (long)at * CddaDecoder.FramesPerSector);
                long to = Math.Min(endFrame, (long)(at + count) * CddaDecoder.FramesPerSector);
                ReadOnlySpan<byte> part = data.AsSpan((int)(from - (long)at * CddaDecoder.FramesPerSector) * 4, (int)(to - from) * 4);
                output.Write(part);
                crc = Crc32(crc, part);
                checksum?.Append(part);
            }
            return new CdRipReport(endFrame - firstFrame, suspect, unreadable, edge, rereads, ~crc);
        }

        // Reads `count` sectors from `first` into `data`: twice, then again sector by sector where the two passes differ.
        private void ReadWindow(int first, int count, byte[] data)
        {
            // Sectors outside the disc are silence (they count as edge frames, not as suspect).
            int readFirst = Math.Max(first, 0), readEnd = Math.Min(first + count, leadOutLba);
            data.AsSpan(0, count * Bytes).Clear();
            if (readEnd <= readFirst) return;
            Span<byte> window = data.AsSpan((readFirst - first) * Bytes, (readEnd - readFirst) * Bytes);
            if (options.UseErrorPointers)
            {
                (bool[] read, bool[] clean) = PassWithPointers(readFirst, readEnd - readFirst, window);
                ResolveWithPointers(readFirst, readEnd, window, read, clean);
                return;
            }
            bool[] good = Pass(readFirst, readEnd - readFirst, window);
            if (options.MinimumMatches == 1)
            {
                Resolve(readFirst, readEnd, window, good, null, null);
                return;
            }
            DefeatCache(readFirst, readEnd);
            byte[] second = new byte[window.Length];
            bool[] secondGood = Pass(readFirst, readEnd - readFirst, second);
            Resolve(readFirst, readEnd, window, good, second, secondGood);
        }

        // Settles every sector of the window: accepted when its reads agree often enough. The others are read again in rounds: each round
        // empties the drive's cache once and then re-reads every sector still unsettled, in runs, until they agree or their reads run out.
        private void Resolve(int readFirst, int readEnd, Span<byte> window, bool[] good, byte[]? second, bool[]? secondGood)
        {
            int count = readEnd - readFirst;
            List<(byte[] Data, int Count)>[] copies = new List<(byte[] Data, int Count)>[count];
            int[] reads = new int[count];
            List<int> open = [];
            for (int i = 0; i < count; i++)
            {
                Span<byte> sector = window.Slice(i * Bytes, Bytes);
                List<(byte[] Data, int Count)> tally = [];
                if (good[i]) Tally(tally, sector);
                reads[i] = 1;
                if (second is not null)
                {
                    if (secondGood![i]) Tally(tally, second.AsSpan(i * Bytes, Bytes));
                    reads[i]++;
                }
                copies[i] = tally;
                if (Best(tally) < options.MinimumMatches && reads[i] < options.MaximumReads) open.Add(i);
                else Settle(readFirst, i, tally, window);
            }
            byte[] run = new byte[ReadChunk * Bytes];
            while (open.Count > 0)
            {
                DefeatCache(readFirst + open[0], readFirst + open[^1] + 1);
                for (int k = 0; k < open.Count;)
                {
                    // A run of consecutive unsettled sectors, read in one command.
                    int first = open[k], n = 1;
                    while (k + n < open.Count && open[k + n] == first + n && n < ReadChunk) n++;
                    bool[] ok = Pass(readFirst + first, n, run);
                    for (int j = 0; j < n; j++)
                    {
                        int i = first + j;
                        reads[i]++;
                        rereads++;
                        if (ok[j]) Tally(copies[i], run.AsSpan(j * Bytes, Bytes));
                    }
                    k += n;
                }
                List<int> still = [];
                foreach (int i in open)
                {
                    if (Best(copies[i]) < options.MinimumMatches && reads[i] < options.MaximumReads) still.Add(i);
                    else Settle(readFirst, i, copies[i], window);
                }
                open = still;
            }
        }

        // Settles a window read with error pointers: clean sectors are kept; flagged ones are read again in rounds, as Resolve does, until a
        // read is clean or their reads run out.
        private void ResolveWithPointers(int readFirst, int readEnd, Span<byte> window, bool[] good, bool[] clean)
        {
            int count = readEnd - readFirst;
            List<(byte[] Data, int Count)>[] copies = new List<(byte[] Data, int Count)>[count];
            int[] reads = new int[count];
            List<int> open = [];
            for (int i = 0; i < count; i++)
            {
                reads[i] = 1;
                if (clean[i]) continue;
                copies[i] = [];
                if (good[i]) Tally(copies[i], window.Slice(i * Bytes, Bytes));
                if (reads[i] < options.MaximumReads) open.Add(i);
                else SettleFlagged(readFirst, i, copies[i], window);
            }
            byte[] run = new byte[ReadChunk * Bytes];
            while (open.Count > 0)
            {
                DefeatCache(readFirst + open[0], readFirst + open[^1] + 1);
                List<int> still = [];
                for (int k = 0; k < open.Count;)
                {
                    int first = open[k], n = 1;
                    while (k + n < open.Count && open[k + n] == first + n && n < ReadChunk) n++;
                    (bool[] ok, bool[] okClean) = PassWithPointers(readFirst + first, n, run);
                    for (int j = 0; j < n; j++)
                    {
                        int i = first + j;
                        reads[i]++;
                        rereads++;
                        if (okClean[j]) run.AsSpan(j * Bytes, Bytes).CopyTo(window.Slice(i * Bytes, Bytes));
                        else if (ok[j]) Tally(copies[i], run.AsSpan(j * Bytes, Bytes));
                        if (okClean[j]) continue;
                        if (reads[i] < options.MaximumReads) still.Add(i);
                        else SettleFlagged(readFirst, i, copies[i], window);
                    }
                    k += n;
                }
                open = still;
            }
        }

        // A sector that was never read clean: suspect, with the copy read most often.
        private void SettleFlagged(int readFirst, int i, List<(byte[] Data, int Count)> copies, Span<byte> window)
        {
            suspect.Add(readFirst + i);
            if (copies.Count == 0) unreadable.Add(readFirst + i);
            Choose(copies, window.Slice(i * Bytes, Bytes));
        }

        // One pass with error pointers, in chunks (a failed chunk is read sector by sector): which sectors were read, and which of those the
        // drive reported free of C2 errors.
        private (bool[] Good, bool[] Clean) PassWithPointers(int first, int count, Span<byte> destination)
        {
            bool[] good = new bool[count], clean = new bool[count];
            for (int at = 0; at < count; at += ReadChunk)
            {
                int n = Math.Min(ReadChunk, count - at);
                Span<byte> chunk = destination.Slice(at * Bytes, n * Bytes);
                if (reader.ReadSectorsWithErrorPointers(first + at, n, chunk, pointers.AsSpan(0, n * PointerBytes))) good.AsSpan(at, n).Fill(true);
                else
                {
                    for (int s = 0; s < n; s++)
                    {
                        good[at + s] = reader.ReadSectorsWithErrorPointers(first + at + s, 1, chunk.Slice(s * Bytes, Bytes),
                            pointers.AsSpan(s * PointerBytes, PointerBytes));
                    }
                }
                for (int s = 0; s < n; s++) clean[at + s] = good[at + s] && !CdSector.HasErrors(pointers.AsSpan(s * PointerBytes, PointerBytes));
            }
            return (good, clean);
        }

        // Writes the sector's best copy into the window, and reports it when its copies never agreed often enough.
        private void Settle(int readFirst, int i, List<(byte[] Data, int Count)> copies, Span<byte> window)
        {
            if (Best(copies) < options.MinimumMatches)
            {
                suspect.Add(readFirst + i);
                if (copies.Count == 0) unreadable.Add(readFirst + i);
            }
            Choose(copies, window.Slice(i * Bytes, Bytes));
        }

        private static void Tally(List<(byte[] Data, int Count)> copies, ReadOnlySpan<byte> sector)
        {
            for (int c = 0; c < copies.Count; c++)
            {
                if (!copies[c].Data.AsSpan().SequenceEqual(sector)) continue;
                copies[c] = (copies[c].Data, copies[c].Count + 1);
                return;
            }
            if (copies.Count < MaxCopies) copies.Add((sector.ToArray(), 1));
        }

        private static int Best(List<(byte[] Data, int Count)> copies) => copies.Count == 0 ? 0 : copies.Max(c => c.Count);

        // The copy read most often (the first of those on a tie), or silence.
        private static void Choose(List<(byte[] Data, int Count)> copies, Span<byte> sector)
        {
            if (copies.Count == 0)
            {
                sector.Clear();
                return;
            }
            (byte[] best, int most) = copies[0];
            foreach ((byte[] copy, int count) in copies)
            {
                if (count > most) (best, most) = (copy, count);
            }
            best.CopyTo(sector);
        }

        // One pass over `count` sectors from `first`, in chunks; a failed chunk is read sector by sector. Returns which sectors were read.
        private bool[] Pass(int first, int count, Span<byte> destination)
        {
            bool[] good = new bool[count];
            for (int at = 0; at < count; at += ReadChunk)
            {
                int n = Math.Min(ReadChunk, count - at);
                Span<byte> chunk = destination.Slice(at * Bytes, n * Bytes);
                if (reader.ReadSectors(first + at, n, chunk))
                {
                    good.AsSpan(at, n).Fill(true);
                    continue;
                }
                for (int s = 0; s < n; s++) good[at + s] = reader.ReadSectors(first + at + s, 1, chunk.Slice(s * Bytes, Bytes));
            }
            return good;
        }

        // Reads CacheDefeatSectors sectors far from [first, end), results ignored.
        private void DefeatCache(int first, int end)
        {
            int total = Math.Min(options.CacheDefeatSectors, leadOutLba);
            if (total == 0) return;
            // The end of the disc farther from the sectors about to be read.
            int start = (long)first + end < leadOutLba ? leadOutLba - total : 0;
            for (int at = 0; at < total; at += ReadChunk)
            {
                int n = Math.Min(ReadChunk, total - at);
                reader.ReadSectors(start + at, n, scratch.AsSpan(0, n * Bytes));
            }
        }
    }

    // CRC-32 (ISO-HDLC: reflected polynomial 0xEDB88320), the register kept between calls.
    private static readonly uint[] CrcTable = MakeCrcTable();

    private static uint[] MakeCrcTable()
    {
        uint[] table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
            table[n] = c;
        }
        return table;
    }

    internal static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ crc >> 8;
        return crc;
    }
}
