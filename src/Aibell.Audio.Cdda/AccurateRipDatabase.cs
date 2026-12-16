using System.Buffers.Binary;

namespace Aibell.Audio.Cdda;

/// <summary>One track's entry in an AccurateRip record.</summary>
/// <param name="Confidence">
/// How much support the database holds for this checksum, as the record stores it (0 to 255). It grows with the copies that agree; it is
/// not a probability or an exact count of people.
/// </param>
/// <param name="Checksum">The track's whole-track checksum. The record does not say whether it is a version 1 or a version 2 checksum.</param>
/// <param name="OffsetChecksum">The track's offset checksum, for finding an offset; 0 when there is none (or when it really is 0).</param>
public readonly record struct AccurateRipEntry(byte Confidence, uint Checksum, uint OffsetChecksum)
{
    /// <summary>True when the entry can verify a track: its checksum is not 0 and its confidence is positive.</summary>
    public bool IsUsable => Checksum != 0 && Confidence > 0;
}

/// <summary>One record of an AccurateRip database file: one entry per audio track, in track order.</summary>
/// <param name="Tracks">The entries, the first one for audio track 1.</param>
public sealed record AccurateRipRecord(IReadOnlyList<AccurateRipEntry> Tracks);

/// <summary>
/// The reference checksums of one disc, read from its AccurateRip database file (the file <see cref="AccurateRipDiscId.LookupPath"/> names).
/// </summary>
/// <remarks>
/// <para>
/// The file is a sequence of records with no header or padding. Each record is the track count (1 byte), the disc's two sums and CDDB-style
/// identifier (4 bytes each, little-endian), then 9 bytes per track: the confidence (1 byte), the whole-track checksum and the offset
/// checksum (4 bytes each). A disc read in different pressings or by drives with different offsets has several records.
/// </para>
/// <para>
/// Only records whose key equals the disc's are kept; others are skipped by their own length. The file is untrusted input and is checked
/// whole: one incomplete record makes it invalid, so that a damaged file never verifies anything.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// AccurateRipDiscId disc = AccurateRipDiscId.FromTableOfContents(toc);
/// byte[] file = File.ReadAllBytes(savedCopyOfTheDiscsFile);   // or AccurateRipLookup.LookupAsync, which fetches and parses it
/// AccurateRipDatabase database = AccurateRipDatabase.Parse(file, disc);
/// AccurateRipTrackResult result = AccurateRipVerifier.VerifyTrack(database, 1, report.AccurateRip!.Value);
/// </code>
/// </example>
public sealed class AccurateRipDatabase
{
    /// <summary>The largest file accepted, 16 MiB: far more than any disc's records.</summary>
    public const int MaxBytes = 16 << 20;

    private const int HeaderBytes = 13;
    private const int EntryBytes = 9;

    private AccurateRipDatabase(AccurateRipDiscId disc, IReadOnlyList<AccurateRipRecord> records, int skipped)
    {
        Disc = disc;
        Records = records;
        SkippedRecords = skipped;
    }

    /// <summary>The disc the records are for.</summary>
    public AccurateRipDiscId Disc { get; }

    /// <summary>The records for <see cref="Disc"/>, in file order.</summary>
    public IReadOnlyList<AccurateRipRecord> Records { get; }

    /// <summary>The complete records skipped because their key differs from <see cref="Disc"/>'s.</summary>
    public int SkippedRecords { get; }

    /// <summary>Reads the records of a database file.</summary>
    /// <param name="data">The file's bytes. Empty is valid: a disc with no records.</param>
    /// <param name="disc">The disc whose records to keep.</param>
    /// <returns>The disc's records.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="disc"/> is null.</exception>
    /// <exception cref="InvalidDataException">The file is larger than <see cref="MaxBytes"/> or ends inside a record.</exception>
    public static AccurateRipDatabase Parse(ReadOnlySpan<byte> data, AccurateRipDiscId disc)
    {
        ArgumentNullException.ThrowIfNull(disc);
        if (data.Length > MaxBytes) throw new InvalidDataException("The AccurateRip file is too large.");
        List<AccurateRipRecord> records = [];
        int skipped = 0;
        for (int at = 0; at < data.Length;)
        {
            if (data.Length - at < HeaderBytes) throw new InvalidDataException("The AccurateRip file ends inside a record header.");
            int count = data[at];
            int length = HeaderBytes + EntryBytes * count;
            if (data.Length - at < length) throw new InvalidDataException("The AccurateRip file ends inside a record.");
            ReadOnlySpan<byte> record = data.Slice(at, length);
            at += length;
            if (count != disc.TrackCount || BinaryPrimitives.ReadUInt32LittleEndian(record[1..]) != disc.Id1
                || BinaryPrimitives.ReadUInt32LittleEndian(record[5..]) != disc.Id2 || BinaryPrimitives.ReadUInt32LittleEndian(record[9..]) != disc.CddbId)
            {
                skipped++;
                continue;
            }
            AccurateRipEntry[] entries = new AccurateRipEntry[count];
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> entry = record[(HeaderBytes + EntryBytes * i)..];
                entries[i] = new AccurateRipEntry(entry[0], BinaryPrimitives.ReadUInt32LittleEndian(entry[1..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[5..]));
            }
            records.Add(new AccurateRipRecord(entries));
        }
        return new AccurateRipDatabase(disc, records, skipped);
    }
}
