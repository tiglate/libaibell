namespace Aibell.Audio.Caf;

/// <summary>
/// A read-only view of the audio data of a CAF file, for decoders that read an elementary stream (MPEG audio, FLAC), after the bytes of
/// <paramref name="prefix"/> (FLAC's stream header). Disposes the file.
/// </summary>
internal sealed class CafDataStream(Stream file, long start, long dataLength, byte[]? prefix = null) : Stream
{
    private readonly byte[] head = prefix ?? [];
    private readonly long length = (prefix?.Length ?? 0) + dataLength;

    private long position;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position
    {
        get => position;
        set => position = Math.Clamp(value, 0, length);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int count = (int)Math.Min(buffer.Length, length - position);
        if (count <= 0) return 0;
        if (position < head.Length)
        {
            int copied = Math.Min(count, head.Length - (int)position);
            head.AsSpan((int)position, copied).CopyTo(buffer);
            position += copied;
            return copied;
        }
        file.Position = start + position - head.Length;
        int read = file.Read(buffer[..count]);
        position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => position + offset,
            _ => length + offset,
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
        if (disposing) file.Dispose();
        base.Dispose(disposing);
    }
}
