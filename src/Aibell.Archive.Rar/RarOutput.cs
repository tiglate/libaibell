namespace Aibell.Archive.Rar;

/// <summary>
/// Where a decoder puts the bytes of the file it unpacks. Without a sink the bytes stay in one array sized to the file (<see cref="Finish"/>
/// returns it). With a sink they are held in a buffer and written out in chunks as the file is decoded, so a file of any size takes a
/// bounded amount of memory. A filter (a transform over a range of the output) is applied once the range is complete; bytes from the start
/// of the earliest unfinished filter on are held back until then.
/// </summary>
internal sealed class RarOutput
{
    private readonly Stream? sink;
    private readonly List<(long Start, int Length, Action<Span<byte>> Apply)> pending = [];
    private byte[] buffer;
    private int count;
    private long flushed;

    /// <summary>Prepares the output of a file of <paramref name="total"/> bytes; <paramref name="sink"/> null keeps it all in memory.</summary>
    public RarOutput(long total, Stream? sink)
    {
        if (sink is null && total > Array.MaxLength) throw new NotSupportedException("The RAR file is too large to unpack in memory.");
        Total = total;
        this.sink = sink;
        buffer = new byte[sink is null ? total : Math.Min(total, ChunkSize)];
    }

    /// <summary>How many bytes are held before they are written out; a test sets it small to exercise the flushing.</summary>
    internal static int ChunkSize { get; set; } = 1 << 20;

    /// <summary>The size of the file.</summary>
    public long Total { get; }

    /// <summary>The bytes produced so far, written or not.</summary>
    public long Produced => flushed + count;

    /// <summary>True once the whole file has been produced.</summary>
    public bool IsFull => Produced >= Total;

    /// <summary>Appends a byte. The caller checks <see cref="IsFull"/> first.</summary>
    public void Put(byte value)
    {
        if (count == buffer.Length) MakeRoom();
        buffer[count++] = value;
    }

    /// <summary>
    /// Registers a filter over <paramref name="length"/> bytes starting at <paramref name="start"/> (counted from the start of the file); it
    /// is applied once those bytes are produced.
    /// </summary>
    public void AddFilter(long start, int length, Action<Span<byte>> apply)
    {
        if (start < flushed || start + length > Total) throw new InvalidDataException("A RAR filter lies outside the file.");
        pending.Add((start, length, apply));
    }

    /// <summary>Forgets the filters not applied yet.</summary>
    public void ClearFilters() => pending.Clear();

    /// <summary>Applies the filters left, writes what remains and returns the file when there is no sink (an empty array otherwise).</summary>
    public byte[] Finish()
    {
        if (Produced < Total) throw new InvalidDataException("The RAR data ended before the file did.");
        ApplyReady();
        if (sink is null) return buffer;
        sink.Write(buffer, 0, count);
        flushed += count;
        count = 0;
        return [];
    }

    private void MakeRoom()
    {
        if (sink is null) throw new InvalidDataException("The RAR data is longer than the file.");
        FlushReady();
        if (count == buffer.Length) Array.Resize(ref buffer, (int)Math.Min(Total - flushed, (long)buffer.Length * 2));
    }

    private void ApplyReady()
    {
        while (pending.Count > 0 && pending[0].Start + pending[0].Length <= Produced)
        {
            (long start, int length, Action<Span<byte>> apply) = pending[0];
            pending.RemoveAt(0);
            apply(buffer.AsSpan((int)(start - flushed), length));
        }
    }

    // Writes the bytes no unfinished filter reaches, and moves the rest to the front of the buffer.
    private void FlushReady()
    {
        ApplyReady();
        long boundary = Produced;
        foreach ((long start, _, _) in pending) boundary = Math.Min(boundary, start);
        int ready = (int)(boundary - flushed);
        if (ready <= 0) return;
        sink!.Write(buffer, 0, ready);
        Buffer.BlockCopy(buffer, ready, buffer, 0, count - ready);
        count -= ready;
        flushed += ready;
    }
}
