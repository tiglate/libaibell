namespace Aibell.Audio.Aac;

/// <summary>
/// A read-only view of a LOAS file in which its access units, which LATM places at any bit, lie one after another on byte boundaries: packet
/// <c>i</c> starts at <see cref="Starts"/>[i]. The MP4 packet decoder reads them from here as from an MP4 file. Reads allocate nothing.
/// </summary>
internal sealed class LatmPayloadStream(Stream inner, long[] sourceBits, int[] sizes) : Stream
{
    private const int MaxPacketBytes = 8192;

    private readonly byte[] scratch = new byte[MaxPacketBytes + 1];
    private readonly long[] starts = StartsOf(sizes);
    private long position;
    private int lastPacket;

    /// <summary>Where each packet starts in this stream.</summary>
    public long[] Starts => starts;

    private static long[] StartsOf(int[] sizes)
    {
        long[] result = new long[sizes.Length + 1];
        for (int i = 0; i < sizes.Length; i++) result[i + 1] = result[i] + sizes[i];
        return result;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => starts[^1];

    public override long Position
    {
        get => position;
        set => position = Math.Clamp(value, 0, Length);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int done = 0;
        while (done < buffer.Length && position < Length)
        {
            int packet = Locate(position);
            int within = (int)(position - starts[packet]);
            int take = Math.Min(buffer.Length - done, sizes[packet] - within);
            long bit = sourceBits[packet] + within * 8L;
            // The bytes that hold the bits, one more when they do not start on a byte.
            int need = take + ((bit & 7) == 0 ? 0 : 1);
            long byteStart = bit >> 3;
            if (inner.Position != byteStart) inner.Seek(byteStart, SeekOrigin.Begin);
            int got = inner.ReadAtLeast(scratch.AsSpan(0, need), need, throwOnEndOfStream: false);
            scratch.AsSpan(got, need - got).Clear();
            LatmParser.CopyBits(scratch.AsSpan(0, need), bit & 7, buffer.Slice(done, take));
            done += take;
            position += take;
        }
        return done;
    }

    // The packet holding `at`: the last one found or the next, else a binary search.
    private int Locate(long at)
    {
        if (at >= starts[lastPacket] && at < starts[lastPacket + 1]) return lastPacket;
        if (lastPacket + 2 < starts.Length && at >= starts[lastPacket + 1] && at < starts[lastPacket + 2]) return ++lastPacket;
        int index = Array.BinarySearch(starts, at);
        lastPacket = index >= 0 ? index : ~index - 1;
        while (lastPacket + 1 < sizes.Length && starts[lastPacket + 1] <= at) lastPacket++;
        return lastPacket;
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
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
