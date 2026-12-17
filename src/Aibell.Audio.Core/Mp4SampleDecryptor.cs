using System.Security.Cryptography;

namespace Aibell.Audio;

/// <summary>
/// Decrypts the samples of a Common Encryption MP4 track in place (ISO/IEC 23001-7), with keys the caller supplied
/// (<see cref="Mp4TrackEncryption.CreateDecryptor"/>). A sample is a sequence of subsamples, each a run of clear bytes then a run of protected
/// bytes; without subsamples the whole sample is protected. Each sample has the protection of its sample entry, or of the encryption sample
/// group it is mapped to.
/// <list type="bullet">
/// <item><c>cenc</c>: the protected bytes of the sample, taken together, are AES-128 CTR encrypted. The counter block starts as the sample's IV
/// (an 8-byte IV is followed by eight zero bytes) and its low 64 bits count the 16-byte blocks.</item>
/// <item><c>cens</c>: as <c>cenc</c>, but within each subsample's protected bytes only the encrypted blocks of the pattern
/// (<see cref="Mp4Protection.CryptByteBlock"/> encrypted then <see cref="Mp4Protection.SkipByteBlock"/> clear 16-byte blocks, starting again
/// at each subsample) take keystream, and a final partial block is clear. Without a pattern (both 0) it is <c>cenc</c>.</item>
/// <item><c>cbc1</c>: the protected bytes of the sample are AES-128 CBC encrypted from the sample's IV, the chain running on from one subsample
/// to the next; a final partial block of each subsample is clear.</item>
/// <item><c>cbcs</c>: each subsample's protected bytes are AES-128 CBC encrypted from the sample's IV (the constant IV, usually) in the
/// pattern (every block when both counts are 0); the chain runs on across the pattern's encrypted blocks and starts again from the IV at each
/// subsample, and a final partial block is clear.</item>
/// </list>
/// Decrypting allocates nothing. An instance is not safe to use from two threads at once: make one per thread
/// (<see cref="Mp4TrackEncryption.CreateDecryptor"/> can be called again).
/// </summary>
public sealed class Mp4SampleDecryptor : IPacketDecryptor, IDisposable
{
    private const int ChunkBlocks = 64;
    private const int BlockSize = 16;

    private readonly Mp4Protection?[] protections;
    // Per protection: the counter-mode cipher (cenc, cens) or the AES block decryptor and its cipher (cbc1, cbcs).
    private readonly AesCtrCipher?[] counters;
    private readonly ICryptoTransform?[] transforms;
    private readonly Aes?[] ciphers;
    // Per sample: the index of its protection in `protections`, or -1 for a clear sample.
    private readonly int[] protectionOf;
    private readonly bool[] present;
    private readonly byte[] ivLengths;
    private readonly byte[] ivs;
    private readonly int[] subsampleStarts;
    private readonly int[] subsampleCounts;
    private readonly int[] clearBytes;
    private readonly int[] protectedBytes;
    // One block more than a chunk: the chaining block goes first.
    private readonly byte[] input = new byte[(ChunkBlocks + 1) * BlockSize];
    private readonly byte[] output = new byte[(ChunkBlocks + 1) * BlockSize];
    private readonly byte[] chain = new byte[BlockSize];
    private bool disposed;

    internal Mp4SampleDecryptor(Mp4Protection?[] protections, int[] protectionOf, AudioDecryptionKeys keys, bool[] present, byte[] ivLengths, byte[] ivs,
        int[] subsampleStarts, int[] subsampleCounts, int[] clearBytes, int[] protectedBytes)
    {
        this.protections = protections;
        this.protectionOf = protectionOf;
        this.present = present;
        this.ivLengths = ivLengths;
        this.ivs = ivs;
        this.subsampleStarts = subsampleStarts;
        this.subsampleCounts = subsampleCounts;
        this.clearBytes = clearBytes;
        this.protectedBytes = protectedBytes;
        counters = new AesCtrCipher?[protections.Length];
        transforms = new ICryptoTransform?[protections.Length];
        ciphers = new Aes?[protections.Length];
        try
        {
            foreach (int used in protectionOf.Distinct())
            {
                if ((uint)used >= (uint)protections.Length || protections[used] is not { IsProtected: true } protection) continue;
                if (!keys.TryGetKey(protection.KeyId.Span, out byte[]? key)) throw new AudioKeyException(protection.KeyId.Span);
                if (protection.IsCounterMode)
                {
                    counters[used] = new AesCtrCipher(key);
                    continue;
                }
                Aes aes = Aes.Create();
                ciphers[used] = aes;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.None;
                // The IV is set per sample by DecryptChained, which feeds the chaining block in first.
                transforms[used] = aes.CreateDecryptor(key, new byte[BlockSize]);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public bool TryDecrypt(int packet, Span<byte> data)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if ((uint)packet >= (uint)protectionOf.Length) return false;
        int index = protectionOf[packet];
        if ((uint)index >= (uint)protections.Length || protections[index] is not { IsProtected: true } protection) return true;
        AesCtrCipher? ctr = counters[index];
        ICryptoTransform? transform = transforms[index];
        Span<byte> iv = stackalloc byte[BlockSize];
        // An 8-byte IV (per sample or constant) is followed by eight zero bytes.
        iv.Clear();
        bool found = packet < present.Length && present[packet];
        if (found && ivLengths[packet] > 0) ivs.AsSpan(packet * BlockSize, BlockSize).CopyTo(iv);
        else if (!protection.ConstantIv.IsEmpty) protection.ConstantIv.Span.CopyTo(iv);
        else return false;

        int first = found ? subsampleStarts[packet] : 0, count = found ? subsampleCounts[packet] : 0;
        long total = 0;
        for (int i = first; i < first + count; i++) total += (long)clearBytes[i] + protectedBytes[i];
        if (total > data.Length) return false;

        ctr?.Reset(iv);
        iv.CopyTo(chain);
        if (count == 0)
        {
            Protected(protection, ctr, transform, data, iv);
            return true;
        }
        int at = 0;
        for (int i = first; i < first + count; i++)
        {
            at += clearBytes[i];
            Protected(protection, ctr, transform, data.Slice(at, protectedBytes[i]), iv);
            at += protectedBytes[i];
        }
        return true;
    }

    /// <summary>Releases the ciphers.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (AesCtrCipher? counter in counters) counter?.Dispose();
        foreach (ICryptoTransform? transform in transforms) transform?.Dispose();
        foreach (Aes? cipher in ciphers) cipher?.Dispose();
    }

    // The protected bytes of one subsample (or of a whole sample without subsamples).
    private void Protected(Mp4Protection protection, AesCtrCipher? ctr, ICryptoTransform? transform, Span<byte> run, ReadOnlySpan<byte> iv)
    {
        int crypt = protection.UsesPattern ? protection.CryptByteBlock : 0, skip = protection.UsesPattern ? protection.SkipByteBlock : 0;
        if (ctr is not null && crypt == 0 && skip == 0)
        {
            ctr.Apply(run);
            return;
        }
        // cbcs starts each subsample from the IV; cbc1 chains on from the last block of the subsample before.
        if (protection.Scheme == Mp4Protection.Cbcs) iv.CopyTo(chain);
        if (crypt == 0 && skip == 0) crypt = int.MaxValue;
        if (crypt == 0) return;
        // Runs of `crypt` whole blocks, each followed by `skip` clear blocks; a final partial block is left alone.
        int blocks = run.Length / BlockSize;
        int block = 0;
        while (block < blocks)
        {
            int count = Math.Min(crypt, blocks - block);
            Span<byte> encrypted = run.Slice(block * BlockSize, count * BlockSize);
            if (ctr is not null) ctr.Apply(encrypted);
            else DecryptChained(transform!, encrypted);
            block += count;
            block = (int)Math.Min((long)block + skip, blocks);
        }
    }

    // CBC from `chain`, which ends as the last ciphertext block. The CBC transform carries its own chaining state, so the chaining block
    // is decrypted first (its output thrown away) to make it the previous block: any IV, with no new transform and no allocation.
    private void DecryptChained(ICryptoTransform transform, Span<byte> data)
    {
        for (int done = 0; done < data.Length;)
        {
            int length = Math.Min(input.Length - BlockSize, data.Length - done);
            Span<byte> part = data.Slice(done, length);
            chain.CopyTo(input, 0);
            part.CopyTo(input.AsSpan(BlockSize));
            transform.TransformBlock(input, 0, BlockSize + length, output, 0);
            output.AsSpan(BlockSize, length).CopyTo(part);
            input.AsSpan(length, BlockSize).CopyTo(chain);
            done += length;
        }
    }
}
