using System.Security.Cryptography;

namespace Aibell.Audio;

/// <summary>
/// Decrypts the samples of a Common Encryption MP4 track in place (ISO/IEC 23001-7), with keys the caller supplied
/// (<see cref="Mp4TrackEncryption.CreateDecryptor"/>). A sample is a sequence of subsamples, each a run of clear bytes then a run of protected
/// bytes; without subsamples the whole sample is protected.
/// <list type="bullet">
/// <item><c>cenc</c>: the protected bytes of the sample, taken together, are AES-128 CTR encrypted. The counter block starts as the sample's IV
/// (an 8-byte IV is followed by eight zero bytes) and its low 64 bits count the 16-byte blocks.</item>
/// <item><c>cbcs</c>: each subsample's protected bytes are AES-128 CBC encrypted from the sample's IV (the constant IV, usually) in a pattern of
/// <see cref="Mp4Protection.CryptByteBlock"/> encrypted and <see cref="Mp4Protection.SkipByteBlock"/> clear blocks (every block when both are 0);
/// the chain runs on across the pattern's encrypted blocks, and a final partial block is clear.</item>
/// </list>
/// Decrypting allocates nothing.
/// </summary>
public sealed class Mp4SampleDecryptor : IPacketDecryptor, IDisposable
{
    private const int ChunkBlocks = 64;
    private const int BlockSize = 16;

    private readonly Mp4Protection?[] protections;
    // Per sample entry: the counter-mode cipher (cenc) or the AES block decryptor and its cipher (cbcs).
    private readonly AesCtrCipher?[] counters;
    private readonly ICryptoTransform?[] transforms;
    private readonly Aes?[] ciphers;
    private readonly int[] descriptions;
    private readonly bool[] present;
    private readonly byte[] ivLengths;
    private readonly byte[] ivs;
    private readonly int[] subsampleStarts;
    private readonly int[] subsampleCounts;
    private readonly int[] clearBytes;
    private readonly int[] protectedBytes;
    private readonly byte[] input = new byte[ChunkBlocks * BlockSize];
    private readonly byte[] output = new byte[ChunkBlocks * BlockSize];
    private readonly byte[] chain = new byte[BlockSize];
    private bool disposed;

    internal Mp4SampleDecryptor(Mp4Protection?[] protections, int[] descriptions, AudioDecryptionKeys keys, bool[] present, byte[] ivLengths, byte[] ivs,
        int[] subsampleStarts, int[] subsampleCounts, int[] clearBytes, int[] protectedBytes)
    {
        this.protections = protections;
        this.descriptions = descriptions;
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
        foreach (int used in Mp4SampleDescriptions.Used(descriptions))
        {
            if (used < 1 || used > protections.Length || protections[used - 1] is not { IsProtected: true } protection) continue;
            if (!keys.TryGetKey(protection.KeyId.Span, out byte[]? key)) throw new AudioKeyException(protection.KeyId.Span);
            if (protection.Scheme == Mp4Protection.Cenc)
            {
                counters[used - 1] = new AesCtrCipher(key);
                continue;
            }
            Aes aes = Aes.Create();
            aes.Key = key;
            // ECB is the block primitive CBC is built on here, so that decrypting allocates nothing.
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            ciphers[used - 1] = aes;
            transforms[used - 1] = aes.CreateDecryptor();
        }
    }

    /// <inheritdoc />
    public bool TryDecrypt(int packet, Span<byte> data)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if ((uint)packet >= (uint)descriptions.Length) return false;
        int entry = descriptions[packet] - 1;
        if ((uint)entry >= (uint)protections.Length || protections[entry] is not { IsProtected: true } protection) return true;
        AesCtrCipher? ctr = counters[entry];
        ICryptoTransform? transform = transforms[entry];
        Span<byte> iv = stackalloc byte[BlockSize];
        // An 8-byte IV (per sample or constant) is followed by eight zero bytes.
        iv.Clear();
        bool found = present[packet];
        if (found && ivLengths[packet] > 0) ivs.AsSpan(packet * BlockSize, BlockSize).CopyTo(iv);
        else if (!protection.ConstantIv.IsEmpty) protection.ConstantIv.Span.CopyTo(iv);
        else return false;

        int first = subsampleStarts[packet], count = found ? subsampleCounts[packet] : 0;
        long total = 0;
        for (int i = first; i < first + count; i++) total += (long)clearBytes[i] + protectedBytes[i];
        if (total > data.Length) return false;

        ctr?.Reset(iv);
        if (count == 0)
        {
            if (ctr is not null) ctr.Apply(data);
            else Cbc(transform!, data, iv, protection);
            return true;
        }
        int at = 0;
        for (int i = first; i < first + count; i++)
        {
            at += clearBytes[i];
            Span<byte> run = data.Slice(at, protectedBytes[i]);
            if (ctr is not null) ctr.Apply(run);
            else Cbc(transform!, run, iv, protection);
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

    // AES-CBC with a pattern, from the IV: runs of `crypt` encrypted blocks chained together, each followed by `skip` clear blocks.
    private void Cbc(ICryptoTransform transform, Span<byte> data, ReadOnlySpan<byte> iv, Mp4Protection protection)
    {
        int crypt = protection.CryptByteBlock, skip = protection.SkipByteBlock;
        if (crypt == 0 && skip == 0) crypt = int.MaxValue;
        if (crypt == 0) return;
        iv.CopyTo(chain);
        int blocks = data.Length / BlockSize;
        int block = 0;
        while (block < blocks)
        {
            int run = Math.Min(crypt, blocks - block);
            DecryptChained(transform, data.Slice(block * BlockSize, run * BlockSize));
            block += run;
            block = (int)Math.Min((long)block + skip, blocks);
        }
    }

    private void DecryptChained(ICryptoTransform transform, Span<byte> data)
    {
        for (int done = 0; done < data.Length;)
        {
            int length = Math.Min(input.Length, data.Length - done);
            Span<byte> part = data.Slice(done, length);
            part.CopyTo(input);
            transform.TransformBlock(input, 0, length, output, 0);
            for (int i = 0; i < length; i++)
            {
                byte previous = i < BlockSize ? chain[i] : input[i - BlockSize];
                part[i] = (byte)(output[i] ^ previous);
            }
            input.AsSpan(length - BlockSize, BlockSize).CopyTo(chain);
            done += length;
        }
    }
}
