using System.Buffers.Binary;

namespace Aibell.Audio.Matroska;

/// <summary>
/// A read-only, seekable view of an encrypted track's frames, decrypted and one after another (the WebM encryption specification, the frame
/// format of ContentEncAlgo 5 with AES-CTR). Each stored frame starts with a signal byte: bit 0 set says it is encrypted, bit 1 that it is
/// partitioned, and the other bits are reserved (zero). An unencrypted frame is the signal byte and the frame. An encrypted one follows the signal
/// byte with an 8-byte IV, the counter block being the IV and eight zero bytes; a partitioned one then has a partition count (one byte) and as
/// many 4-byte big-endian offsets into the frame (after the table), which cut it into sections that are clear and encrypted in turn, the first
/// clear (no offsets: the frame is clear). The encrypted sections are one keystream, as Common Encryption subsamples are. The specification
/// does not allow lacing; a laced frame is read here like any other, with a signal byte of its own. A frame whose header is damaged is an empty frame. Reads allocate nothing; disposing the view
/// disposes the file.
/// </summary>
internal sealed class MatroskaEncryptedStream : Stream, IReopenable
{
    private const int MaxPartitions = 255;

    private readonly Stream file;
    private readonly Layout layout;
    private readonly AesCtrCipher cipher;
    private readonly byte[] frame;
    private int loaded = -1;
    private long position;

    // What the frame headers say: per frame where its data starts in the file, its length (the plaintext length; 0 for a damaged frame), its
    // flags (bit 0 encrypted), its IV, and its partition offsets (Partitions[PartitionStart[i]..+PartitionCount[i]]); and where each frame starts
    // in this view (one more entry: the length).
    private sealed record Layout(byte[] Key, long[] DataOffsets, int[] Lengths, bool[] Encrypted, bool[] Partitioned, byte[] Ivs,
        int[] PartitionStarts, int[] PartitionCounts, int[] Partitions, long[] Starts, int MaxLength);

    private MatroskaEncryptedStream(Stream file, Layout layout)
    {
        this.file = file;
        this.layout = layout;
        cipher = new AesCtrCipher(layout.Key);
        frame = new byte[layout.MaxLength];
    }

    /// <summary>Reads the header of every frame (the file's frames at <paramref name="offsets"/>, <paramref name="sizes"/> bytes long).</summary>
    public static MatroskaEncryptedStream Create(Stream file, byte[] key, long[] offsets, int[] sizes)
    {
        int count = offsets.Length;
        long[] dataOffsets = new long[count];
        int[] lengths = new int[count];
        bool[] encrypted = new bool[count], partitioned = new bool[count];
        byte[] ivs = new byte[count * 8];
        int[] partitionStarts = new int[count], partitionCounts = new int[count];
        List<int> partitions = [];
        long[] starts = new long[count + 1];
        byte[] head = new byte[10];
        byte[] table = new byte[MaxPartitions * 4];
        int maxLength = 0;
        for (int i = 0; i < count; i++)
        {
            partitionStarts[i] = partitions.Count;
            file.Position = offsets[i];
            int want = Math.Min(head.Length, sizes[i]);
            int got = file.ReadAtLeast(head.AsSpan(0, want), want, throwOnEndOfStream: false);
            int header = Header(file, head.AsSpan(0, got), sizes[i], table, partitions, out bool isEncrypted);
            if (header >= 0)
            {
                dataOffsets[i] = offsets[i] + header;
                lengths[i] = sizes[i] - header;
                encrypted[i] = isEncrypted;
                partitioned[i] = header > 9;
                if (isEncrypted) head.AsSpan(1, 8).CopyTo(ivs.AsSpan(i * 8));
                partitionCounts[i] = partitions.Count - partitionStarts[i];
                // A partition offset past the frame is damage.
                if (partitionCounts[i] > 0 && partitions[^1] > lengths[i])
                {
                    lengths[i] = 0;
                    partitions.RemoveRange(partitionStarts[i], partitionCounts[i]);
                    partitionCounts[i] = 0;
                }
            }
            else
            {
                partitions.RemoveRange(partitionStarts[i], partitions.Count - partitionStarts[i]);
            }
            maxLength = Math.Max(maxLength, lengths[i]);
            starts[i + 1] = starts[i] + lengths[i];
        }
        return new MatroskaEncryptedStream(file, new Layout(key, dataOffsets, lengths, encrypted, partitioned, ivs, partitionStarts, partitionCounts, [.. partitions],
            starts, maxLength));
    }

    // The length of a frame's header, its partition offsets added to `partitions`; −1 when the header is damaged.
    private static int Header(Stream file, ReadOnlySpan<byte> head, int size, byte[] table, List<int> partitions, out bool encrypted)
    {
        encrypted = false;
        if (head.Length < 1 || (head[0] & ~3) != 0) return -1;
        encrypted = (head[0] & 1) != 0;
        bool partitioned = (head[0] & 2) != 0;
        if (!encrypted) return partitioned ? -1 : 1;
        if (!partitioned) return head.Length >= 9 ? 9 : -1;
        if (head.Length < 10) return -1;
        int count = head[9];
        int header = 10 + count * 4;
        if (header > size) return -1;
        if (file.ReadAtLeast(table.AsSpan(0, count * 4), count * 4, throwOnEndOfStream: false) < count * 4) return -1;
        int previous = 0;
        for (int p = 0; p < count; p++)
        {
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(p * 4));
            if (offset < previous || offset > int.MaxValue) return -1;
            partitions.Add((int)offset);
            previous = (int)offset;
        }
        return header;
    }

    /// <summary>Where each frame starts in this view, and its length.</summary>
    public (long[] Offsets, int[] Sizes) Frames => (layout.Starts[..^1], layout.Lengths);

    /// <summary>
    /// Another view of the same frames for a background reader, with its own cipher: over a new handle to a local file, another view of a view,
    /// or a copy of a file in memory (up to 32 MB); null otherwise.
    /// </summary>
    public Stream? Reopen()
    {
        Stream? copy = file switch
        {
            FileStream { Name: { } name } when File.Exists(name) =>
                new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan),
            IReopenable reopenable => reopenable.Reopen(),
            MemoryStream memory when memory.Length <= 32 << 20 => new MemoryStream(memory.ToArray(), writable: false),
            _ => null
        };
        return copy is null ? null : new MatroskaEncryptedStream(copy, layout);
    }

    /// <summary>
    /// The first bytes of a frame, decrypted, without reading the rest of it (the frame read last stays loaded); fewer when the frame is
    /// shorter.
    /// </summary>
    public int Peek(int index, Span<byte> destination)
    {
        int length = Math.Min(destination.Length, layout.Lengths[index]);
        Span<byte> data = destination[..length];
        file.Seek(layout.DataOffsets[index], SeekOrigin.Begin);
        int got = file.ReadAtLeast(data, length, throwOnEndOfStream: false);
        data[got..].Clear();
        Decrypt(index, data, layout.Lengths[index]);
        return length;
    }

    /// <summary>Releases the cipher but leaves the file open, for an open that failed (the caller still owns the file).</summary>
    public void Abandon() => cipher.Dispose();

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => layout.Starts[^1];

    public override long Position
    {
        get => position;
        set => position = Math.Clamp(value, 0, Length);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        long[] starts = layout.Starts;
        int done = 0;
        while (done < buffer.Length && position < Length)
        {
            int index = Array.BinarySearch(starts, position);
            if (index < 0) index = ~index - 1;
            // Skip empty frames that start where this one does.
            while (index + 1 < starts.Length - 1 && starts[index + 1] <= position) index++;
            Load(index);
            int within = (int)(position - starts[index]);
            int got = Math.Min(buffer.Length - done, layout.Lengths[index] - within);
            frame.AsSpan(within, got).CopyTo(buffer[done..]);
            position += got;
            done += got;
        }
        return done;
    }

    // Reads and decrypts a frame into the buffer (a frame cut short by the end of the file keeps zeros past it).
    private void Load(int index)
    {
        if (loaded == index) return;
        loaded = -1;
        int length = layout.Lengths[index];
        Span<byte> data = frame.AsSpan(0, length);
        if (file.Position != layout.DataOffsets[index]) file.Seek(layout.DataOffsets[index], SeekOrigin.Begin);
        int got = file.ReadAtLeast(data, length, throwOnEndOfStream: false);
        data[got..].Clear();
        Decrypt(index, data, length);
        loaded = index;
    }

    // Decrypts the first bytes of a frame (`data`, of a frame `length` bytes long) in place.
    private void Decrypt(int index, Span<byte> data, int length)
    {
        if (!layout.Encrypted[index]) return;
        cipher.Reset(layout.Ivs.AsSpan(index * 8, 8));
        if (!layout.Partitioned[index])
        {
            cipher.Apply(data);
            return;
        }
        // Sections between the offsets alternate clear and encrypted, the first clear; the last runs to the end of the frame.
        int count = layout.PartitionCounts[index];
        ReadOnlySpan<int> offsets = layout.Partitions.AsSpan(layout.PartitionStarts[index], count);
        for (int p = 1; p <= count; p += 2)
        {
            int start = offsets[p - 1], end = p < count ? offsets[p] : length;
            if (start >= data.Length) break;
            cipher.Apply(data[start..Math.Min(end, data.Length)]);
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => position + offset,
            _ => Length + offset
        };
        return position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            cipher.Dispose();
            file.Dispose();
        }
        base.Dispose(disposing);
    }
}
