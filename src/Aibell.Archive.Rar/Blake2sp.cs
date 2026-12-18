using System.Buffers.Binary;

namespace Aibell.Archive.Rar;

/// <summary>
/// BLAKE2sp, the checksum RAR 5 stores instead of CRC-32 when asked to (<c>rar -htb</c>): eight BLAKE2s leaves (RFC 7693) in a tree of
/// fanout 8 and depth 2, leaf <c>i</c> hashing the 64-byte blocks <c>i</c>, <c>i + 8</c>, <c>i + 16</c>, … of the data, and a root hashing
/// the eight 32-byte leaf digests (as the BLAKE2 paper, "BLAKE2: simpler, smaller, fast as MD5", defines the parallel modes).
/// </summary>
internal static class Blake2sp
{
    /// <summary>The digest size in bytes.</summary>
    public const int Size = 32;

    private const int Leaves = 8, Block = 64;

    /// <summary>Hashes <paramref name="data"/> into <paramref name="digest"/> (32 bytes).</summary>
    public static void Hash(ReadOnlySpan<byte> data, Span<byte> digest)
    {
        Span<byte> leaves = stackalloc byte[Leaves * Size];
        for (int leaf = 0; leaf < Leaves; leaf++)
        {
            var state = new Blake2s(nodeOffset: leaf, nodeDepth: 0, lastNode: leaf == Leaves - 1);
            for (int offset = leaf * Block; offset < data.Length; offset += Leaves * Block)
            {
                state.Update(data.Slice(offset, Math.Min(Block, data.Length - offset)));
            }
            state.Final(leaves.Slice(leaf * Size, Size));
        }
        var root = new Blake2s(nodeOffset: 0, nodeDepth: 1, lastNode: true);
        root.Update(leaves);
        root.Final(digest);
    }
}

/// <summary>BLAKE2s (RFC 7693) with a 32-byte digest, no key, and the tree parameters of a BLAKE2sp node.</summary>
internal sealed class Blake2s
{
    private static readonly uint[] Iv = [0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19];

    private static readonly byte[] Sigma =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3,
        11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4,
        7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8,
        9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13,
        2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9,
        12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11,
        13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10,
        6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5,
        10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0,
    ];

    private readonly uint[] h = new uint[8];
    private readonly uint[] v = new uint[16];
    private readonly uint[] m = new uint[16];
    private readonly byte[] buffer = new byte[64];
    private readonly bool lastNode;
    private int buffered;
    private ulong counter;

    /// <summary>Starts a hash; <paramref name="nodeOffset"/>, <paramref name="nodeDepth"/> and <paramref name="lastNode"/> place it in a BLAKE2sp tree.</summary>
    public Blake2s(int nodeOffset, int nodeDepth, bool lastNode)
    {
        const uint DigestLength = 32, Fanout = 8, Depth = 2, InnerLength = 32;
        Iv.CopyTo(h, 0);
        h[0] ^= DigestLength | Fanout << 16 | Depth << 24;
        h[2] ^= (uint)nodeOffset;
        h[3] ^= (uint)nodeDepth << 16 | InnerLength << 24;
        this.lastNode = lastNode;
    }

    /// <summary>Hashes more data. The last block is kept until <see cref="Final"/>, which compresses it with the final flags.</summary>
    public void Update(ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty)
        {
            if (buffered == buffer.Length)
            {
                counter += (ulong)buffer.Length;
                Compress(final: false);
                buffered = 0;
            }
            int take = Math.Min(buffer.Length - buffered, data.Length);
            data[..take].CopyTo(buffer.AsSpan(buffered));
            buffered += take;
            data = data[take..];
        }
    }

    /// <summary>Finishes the hash into <paramref name="digest"/> (32 bytes).</summary>
    public void Final(Span<byte> digest)
    {
        counter += (ulong)buffered;
        buffer.AsSpan(buffered).Clear();
        Compress(final: true);
        for (int i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32LittleEndian(digest[(i * 4)..], h[i]);
    }

    private void Compress(bool final)
    {
        for (int i = 0; i < 16; i++) m[i] = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i * 4));
        h.CopyTo(v, 0);
        Iv.CopyTo(v, 8);
        v[12] ^= (uint)counter;
        v[13] ^= (uint)(counter >> 32);
        if (final)
        {
            v[14] = ~v[14];
            if (lastNode) v[15] = ~v[15];
        }
        for (int round = 0; round < 10; round++)
        {
            int s = round * 16;
            G(0, 4, 8, 12, m[Sigma[s]], m[Sigma[s + 1]]);
            G(1, 5, 9, 13, m[Sigma[s + 2]], m[Sigma[s + 3]]);
            G(2, 6, 10, 14, m[Sigma[s + 4]], m[Sigma[s + 5]]);
            G(3, 7, 11, 15, m[Sigma[s + 6]], m[Sigma[s + 7]]);
            G(0, 5, 10, 15, m[Sigma[s + 8]], m[Sigma[s + 9]]);
            G(1, 6, 11, 12, m[Sigma[s + 10]], m[Sigma[s + 11]]);
            G(2, 7, 8, 13, m[Sigma[s + 12]], m[Sigma[s + 13]]);
            G(3, 4, 9, 14, m[Sigma[s + 14]], m[Sigma[s + 15]]);
        }
        for (int i = 0; i < 8; i++) h[i] ^= v[i] ^ v[i + 8];
    }

    private void G(int a, int b, int c, int d, uint x, uint y)
    {
        v[a] += v[b] + x;
        v[d] = uint.RotateRight(v[d] ^ v[a], 16);
        v[c] += v[d];
        v[b] = uint.RotateRight(v[b] ^ v[c], 12);
        v[a] += v[b] + y;
        v[d] = uint.RotateRight(v[d] ^ v[a], 8);
        v[c] += v[d];
        v[b] = uint.RotateRight(v[b] ^ v[c], 7);
    }
}

/// <summary>BLAKE2sp over data that arrives in pieces: each 64-byte block goes to leaf <c>block % 8</c>, whatever the size of the pieces.</summary>
internal sealed class Blake2spHasher
{
    private const int Leaves = 8, Block = 64;

    private readonly Blake2s[] leaves = new Blake2s[Leaves];
    private long position;

    /// <summary>Starts a hash.</summary>
    public Blake2spHasher()
    {
        for (int leaf = 0; leaf < Leaves; leaf++) leaves[leaf] = new Blake2s(nodeOffset: leaf, nodeDepth: 0, lastNode: leaf == Leaves - 1);
    }

    /// <summary>Hashes more data.</summary>
    public void Update(ReadOnlySpan<byte> data)
    {
        while (!data.IsEmpty)
        {
            int inBlock = (int)(position % Block);
            int take = Math.Min(Block - inBlock, data.Length);
            leaves[(int)(position / Block % Leaves)].Update(data[..take]);
            position += take;
            data = data[take..];
        }
    }

    /// <summary>Finishes the hash into <paramref name="digest"/> (32 bytes).</summary>
    public void Final(Span<byte> digest)
    {
        Span<byte> digests = stackalloc byte[Leaves * Blake2sp.Size];
        for (int leaf = 0; leaf < Leaves; leaf++) leaves[leaf].Final(digests.Slice(leaf * Blake2sp.Size, Blake2sp.Size));
        var root = new Blake2s(nodeOffset: 0, nodeDepth: 1, lastNode: true);
        root.Update(digests);
        root.Final(digest);
    }
}
