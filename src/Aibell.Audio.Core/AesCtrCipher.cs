using System.Security.Cryptography;

namespace Aibell.Audio;

/// <summary>
/// AES-128 in counter mode, as Common Encryption (<c>cenc</c>, ISO/IEC 23001-7) and WebM encryption use it: the keystream is the encryption of a
/// 16-byte counter block whose low 64 bits, big-endian, count the blocks (wrapping without carrying into the high half). <see cref="Apply"/>
/// runs the keystream on from where the last call stopped, so separate protected runs of one sample or frame share one keystream. Encrypting
/// and decrypting are the same operation. Allocates nothing once made.
/// </summary>
public sealed class AesCtrCipher : IDisposable
{
    private const int BlockSize = 16;
    private const int ChunkBlocks = 64;

    private readonly Aes aes;
    private readonly ICryptoTransform transform;
    private readonly byte[] counter = new byte[BlockSize];
    private readonly byte[] input = new byte[ChunkBlocks * BlockSize];
    private readonly byte[] keystream = new byte[ChunkBlocks * BlockSize];
    private int position;
    private int length;
    private bool disposed;

    /// <summary>Creates the cipher for a key.</summary>
    /// <param name="key">The 16-byte AES-128 key.</param>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not 16 bytes long.</exception>
    public AesCtrCipher(ReadOnlySpan<byte> key)
    {
        if (key.Length != BlockSize) throw new ArgumentException("An AES-128 key is 16 bytes long.", nameof(key));
        aes = Aes.Create();
        aes.Key = key.ToArray();
        // ECB is the block primitive the counter mode is built on, so that the keystream allocates nothing.
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.None;
        transform = aes.CreateEncryptor();
    }

    /// <summary>Starts a new keystream at an initialization vector: 8 bytes (followed by eight zero bytes) or 16 bytes.</summary>
    /// <param name="iv">The initialization vector: the first counter block.</param>
    /// <exception cref="ArgumentException"><paramref name="iv"/> is neither 8 nor 16 bytes long.</exception>
    public void Reset(ReadOnlySpan<byte> iv)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (iv.Length is not (8 or BlockSize)) throw new ArgumentException("A counter-mode IV is 8 or 16 bytes long.", nameof(iv));
        Array.Clear(counter);
        iv.CopyTo(counter);
        position = length = 0;
    }

    /// <summary>Combines <paramref name="data"/> with the next bytes of the keystream, in place.</summary>
    /// <param name="data">The bytes to encrypt or decrypt.</param>
    public void Apply(Span<byte> data)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int done = 0;
        while (done < data.Length)
        {
            if (position == length)
            {
                int blocks = Math.Min(ChunkBlocks, (data.Length - done + BlockSize - 1) / BlockSize);
                for (int b = 0; b < blocks; b++)
                {
                    counter.CopyTo(input, b * BlockSize);
                    for (int i = BlockSize - 1; i >= BlockSize - 8; i--)
                    {
                        if (++counter[i] != 0) break;
                    }
                }
                transform.TransformBlock(input, 0, blocks * BlockSize, keystream, 0);
                position = 0;
                length = blocks * BlockSize;
            }
            int take = Math.Min(length - position, data.Length - done);
            for (int i = 0; i < take; i++) data[done + i] ^= keystream[position + i];
            position += take;
            done += take;
        }
    }

    /// <summary>Releases the cipher.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        transform.Dispose();
        aes.Dispose();
    }
}
