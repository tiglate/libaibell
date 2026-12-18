namespace Aibell.Archive.Rar;

/// <summary>
/// A write-only stream that forwards to another (or to nowhere) and computes, over what passes through, the checksums a RAR header can
/// store: CRC-32, the RAR 1.3/1.4 16-bit sum (add each byte, rotate left by one) and BLAKE2sp.
/// </summary>
internal sealed class RarChecksumWriter : Stream
{
    private readonly Stream? inner;
    private readonly Blake2spHasher? blake;
    private readonly bool wantCrc, wantSum;

    public RarChecksumWriter(Stream? inner, bool crc, bool sum16, bool blake2)
    {
        this.inner = inner;
        wantCrc = crc;
        wantSum = sum16;
        if (blake2) blake = new Blake2spHasher();
    }

    /// <summary>The CRC-32 of the bytes written (when asked for).</summary>
    public uint Crc { get; private set; }

    /// <summary>The 16-bit sum of the bytes written (when asked for).</summary>
    public ushort Sum16 { get; private set; }

    /// <summary>The BLAKE2sp digest of the bytes written (when asked for); finishes the hash.</summary>
    public byte[] Digest()
    {
        var digest = new byte[Blake2sp.Size];
        blake?.Final(digest);
        return digest;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (wantCrc) Crc = RarCrc32.Update(Crc, buffer);
        if (wantSum)
        {
            ushort sum = Sum16;
            foreach (byte value in buffer) sum = ushort.RotateLeft((ushort)(sum + value), 1);
            Sum16 = sum;
        }
        blake?.Update(buffer);
        inner?.Write(buffer);
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
