namespace Aibell.Audio.Cdda.Tests;

/// <summary>An in-memory disc: the left sample of frame n (counted from sector 0) is <c>n % 30000</c>, the right one its negative.</summary>
internal sealed class FakeDisc(int sectors) : ICdAudioReader
{
    public List<(int Lba, int Count)> Requests { get; } = [];

    public HashSet<int> BadSectors { get; } = [];

    /// <summary>Sectors that fail this many times before they read fine.</summary>
    public Dictionary<int, int> FailuresLeft { get; } = [];

    /// <summary>Sectors that read with different wrong bytes this many times before they read right.</summary>
    public Dictionary<int, int> CorruptReadsLeft { get; } = [];

    /// <summary>Sectors that read wrong every time, then right once each <c>n</c> reads (0: never right).</summary>
    public Dictionary<int, int> AlwaysCorrupt { get; } = [];

    private int corruptions;

    public bool Gone { get; set; }

    public bool Disposed { get; private set; }

    public static short Left(long frame) => (short)(frame % 30000);

    public bool ReadSectors(int lba, int count, Span<byte> destination)
    {
        Requests.Add((lba, count));
        if (Gone) throw new IOException("There is no disc in the drive.");
        if (lba < 0 || lba + count > sectors) return false;
        for (int sector = 0; sector < count; sector++)
        {
            if (BadSectors.Contains(lba + sector)) return false;
            if (FailuresLeft.TryGetValue(lba + sector, out int left) && left > 0)
            {
                FailuresLeft[lba + sector] = left - 1;
                return false;
            }
        }
        for (int sector = 0; sector < count; sector++)
        {
            for (int frame = 0; frame < CddaDecoder.FramesPerSector; frame++)
            {
                long absolute = (long)(lba + sector) * CddaDecoder.FramesPerSector + frame;
                int at = sector * CddaDecoder.SectorBytes + frame * 4;
                BitConverter.TryWriteBytes(destination.Slice(at, 2), Left(absolute));
                BitConverter.TryWriteBytes(destination.Slice(at + 2, 2), (short)-Left(absolute));
            }
        }
        for (int sector = 0; sector < count; sector++)
        {
            bool corrupt = false;
            if (CorruptReadsLeft.TryGetValue(lba + sector, out int left) && left > 0)
            {
                CorruptReadsLeft[lba + sector] = left - 1;
                corrupt = true;
            }
            corrupt |= AlwaysCorrupt.ContainsKey(lba + sector);
            // A different wrong sample each time, as a drive's error concealment gives.
            if (corrupt) destination[sector * CddaDecoder.SectorBytes + 100] ^= (byte)(1 + corruptions++ % 255);
        }
        return true;
    }

    /// <summary>Whether the disc's drive gives C2 error pointers.</summary>
    public bool ErrorPointers { get; set; } = true;

    /// <summary>Sectors that read wrong, with their C2 error pointers set, this many times before they read right.</summary>
    public Dictionary<int, int> FlaggedReadsLeft { get; } = [];

    /// <summary>Sectors that always read wrong, with their C2 error pointers set.</summary>
    public HashSet<int> AlwaysFlagged { get; } = [];

    public bool ReadSectorsWithErrorPointers(int lba, int count, Span<byte> destination, Span<byte> errorPointers)
    {
        if (!ErrorPointers) throw new NotSupportedException("No C2 error pointers.");
        if (!ReadSectors(lba, count, destination)) return false;
        errorPointers[..(count * CdSector.ErrorPointerBytes)].Clear();
        for (int sector = 0; sector < count; sector++)
        {
            bool flagged = AlwaysFlagged.Contains(lba + sector);
            if (FlaggedReadsLeft.TryGetValue(lba + sector, out int left) && left > 0)
            {
                FlaggedReadsLeft[lba + sector] = left - 1;
                flagged = true;
            }
            if (!flagged) continue;
            // Bytes 200 and 201 (one sample) are wrong, and flagged: bits 0 and 1 of the 26th pointer byte, most significant bit first.
            destination[sector * CddaDecoder.SectorBytes + 200] ^= (byte)(1 + corruptions++ % 255);
            errorPointers[sector * CdSector.ErrorPointerBytes + 25] = 0xC0;
        }
        return true;
    }

    public void Dispose() => Disposed = true;
}
