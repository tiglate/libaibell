using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Aibell.Archive.Rar;

/// <summary>The encryption parameters of an entry or of the headers of a RAR 5 volume.</summary>
internal sealed class RarCryptInfo
{
    /// <summary>The key derivation salt: 16 bytes in RAR 5, 8 in RAR 3.x/4.x (null when a RAR 3.x/4.x file has none).</summary>
    public byte[]? Salt { get; init; }

    /// <summary>The AES initialization vector of a RAR 5 file (RAR 3.x/4.x derive it from the password).</summary>
    public byte[]? Iv { get; init; }

    /// <summary>The base-2 logarithm of the RAR 5 key derivation iteration count.</summary>
    public int Exponent { get; init; }

    /// <summary>The 12-byte RAR 5 password check value, or null when there is none.</summary>
    public byte[]? Check { get; init; }

    /// <summary>True when the RAR 5 checksums are keyed with the password (so that they reveal nothing of the plain data).</summary>
    public bool KeyedChecksums { get; init; }

    /// <summary>Why the encryption cannot be decrypted (an unknown version, too many key derivation rounds); null when it can.</summary>
    public string? Unsupported { get; init; }
}

/// <summary>The keys a RAR 5 password and salt give: the AES-256 key, the checksum key and the password check value.</summary>
internal sealed record Rar5Keys(byte[] Key, byte[] HashKey, byte[] PasswordCheck);

/// <summary>The ciphers and key derivations of RAR encryption.</summary>
internal static class RarCrypto
{
    /// <summary>The largest RAR 5 key derivation exponent accepted (2^24 iterations, as RAR writes at most).</summary>
    public const int MaxRar5Exponent = 24;

    /// <summary>
    /// Derives the RAR 5 keys: PBKDF2 with HMAC-SHA256 over the UTF-8 password and the salt, taken after 2^<paramref name="exponent"/>
    /// iterations (the AES key), 16 more (the checksum key) and 16 more again (the password check, folded to 8 bytes).
    /// </summary>
    public static Rar5Keys DeriveRar5(string password, ReadOnlySpan<byte> salt, int exponent)
    {
        byte[] secret = Encoding.UTF8.GetBytes(password);
        Span<byte> block = stackalloc byte[salt.Length + 4];
        salt.CopyTo(block);
        BinaryPrimitives.WriteInt32BigEndian(block[salt.Length..], 1);
        Span<byte> u = stackalloc byte[32];
        Span<byte> next = stackalloc byte[32];
        Span<byte> sum = stackalloc byte[32];
        int count = 1 << exponent;
        byte[] key = [], hashKey = [], check = [];
        for (int i = 1; i <= count + 32; i++)
        {
            if (i == 1)
            {
                HMACSHA256.HashData(secret, block, u);
                u.CopyTo(sum);
            }
            else
            {
                HMACSHA256.HashData(secret, u, next);
                next.CopyTo(u);
                for (int j = 0; j < 32; j++) sum[j] ^= u[j];
            }
            if (i == count) key = sum.ToArray();
            else if (i == count + 16) hashKey = sum.ToArray();
            else if (i == count + 32) check = sum.ToArray();
        }
        var folded = new byte[8];
        for (int j = 0; j < 32; j++) folded[j & 7] ^= check[j];
        return new Rar5Keys(key, hashKey, folded);
    }

    /// <summary>
    /// Whether the password check stored with RAR 5 encryption rejects the keys: true only when the stored value is intact (its last four
    /// bytes are the start of the SHA-256 of its first eight) and differs from the keys' check.
    /// </summary>
    public static bool CheckRejects(byte[]? stored, Rar5Keys keys)
    {
        if (stored is not { Length: 12 }) return false;
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(stored.AsSpan(0, 8), digest);
        if (!digest[..4].SequenceEqual(stored.AsSpan(8, 4))) return false;
        return !stored.AsSpan(0, 8).SequenceEqual(keys.PasswordCheck);
    }

    /// <summary>The CRC-32 a RAR 5 header stores for data whose plain CRC-32 is <paramref name="crc"/>, when checksums are keyed.</summary>
    public static uint KeyedCrc(uint crc, byte[] hashKey)
    {
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(value, crc);
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(hashKey, value, mac);
        uint result = 0;
        for (int i = 0; i < 32; i += 4) result ^= BinaryPrimitives.ReadUInt32LittleEndian(mac[i..]);
        return result;
    }

    /// <summary>
    /// Derives the RAR 3.x/4.x AES-128 key and IV: 2^18 rounds of SHA-1 over the UTF-16LE password, the salt and a 24-bit round counter,
    /// with one IV byte taken from the hash every 2^14 rounds. RAR's SHA-1 writes the end of its message schedule back over the input it
    /// reads directly (only when the password and salt are long enough to fill a whole block on their own), and the later rounds hash
    /// the changed input: <see cref="Rar3Sha1"/> reproduces it.
    /// </summary>
    public static (byte[] Key, byte[] Iv) DeriveRar3(string password, ReadOnlySpan<byte> salt)
    {
        byte[] input = [.. Encoding.Unicode.GetBytes(password), .. salt];
        const int Rounds = 1 << 18, IvStep = Rounds / 16;
        var sha = new Rar3Sha1();
        var iv = new byte[16];
        Span<byte> counter = stackalloc byte[3];
        Span<byte> digest = stackalloc byte[20];
        for (int i = 0; i < Rounds; i++)
        {
            sha.Update(input, mutate: true);
            counter[0] = (byte)i;
            counter[1] = (byte)(i >> 8);
            counter[2] = (byte)(i >> 16);
            sha.Update(counter, mutate: false);
            if (i % IvStep == 0)
            {
                sha.Clone().Final(digest);
                iv[i / IvStep] = digest[19];
            }
        }
        sha.Final(digest);
        var key = new byte[16];
        for (int word = 0; word < 4; word++)
        {
            for (int b = 0; b < 4; b++) key[word * 4 + b] = digest[word * 4 + 3 - b];
        }
        return (key, iv);
    }

    /// <summary>
    /// Decrypts data in place with the RAR 1.5 cipher: four 16-bit registers set from the password and its CRC-32, stepped once per byte,
    /// whose high byte is XORed into the data. The password is taken one byte per character (Latin-1).
    /// </summary>
    public static void DecryptRar15(Span<byte> data, string password)
    {
        byte[] secret = Encoding.Latin1.GetBytes(password);
        uint crc = ~RarCrc32.Update(0, secret);
        ushort a = (ushort)crc, b = (ushort)(crc >> 16), c = 0, d = 0;
        foreach (byte p in secret)
        {
            uint q = RarCrc32.Entry(p);
            c ^= (ushort)(p ^ q);
            d += (ushort)(p + (q >> 16));
        }
        for (int i = 0; i < data.Length; i++)
        {
            a += 0x1234;
            uint t = RarCrc32.Entry((a & 0x01FE) >> 1);
            b ^= (ushort)t;
            c -= (ushort)(t >> 16);
            a ^= c;
            d = ushort.RotateRight((ushort)(ushort.RotateRight(d, 1) ^ b), 1);
            a ^= d;
            data[i] ^= (byte)(a >> 8);
        }
    }

    /// <summary>Decrypts AES-CBC data in place; its length must be a multiple of 16.</summary>
    public static void DecryptCbc(Span<byte> data, byte[] key, ReadOnlySpan<byte> iv)
    {
        if (data.Length % 16 != 0) throw new InvalidDataException("RAR encrypted data is not a whole number of AES blocks.");
        if (data.IsEmpty) return;
        using Aes aes = Aes.Create();
        aes.Key = key;
        aes.DecryptCbc(data, iv, data, PaddingMode.None);
    }
}

/// <summary>
/// SHA-1 (FIPS 180-4) as the RAR 3.x/4.x key derivation uses it: a whole 64-byte block hashed straight from the input of an update, rather
/// than through the partial-block buffer, has message schedule words 64 to 79 written back over it (little-endian) when the update asks
/// for it.
/// </summary>
internal sealed class Rar3Sha1
{
    private readonly uint[] state = [0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476, 0xC3D2E1F0];
    private readonly byte[] buffer = new byte[64];
    private readonly uint[] schedule = new uint[80];
    private long length;

    /// <summary>A copy of the hash in its current state.</summary>
    public Rar3Sha1 Clone()
    {
        var copy = new Rar3Sha1 { length = length };
        state.CopyTo(copy.state, 0);
        buffer.CopyTo(copy.buffer, 0);
        return copy;
    }

    /// <summary>Hashes more input; with <paramref name="mutate"/>, whole blocks read from it directly are overwritten as RAR does.</summary>
    public void Update(Span<byte> data, bool mutate)
    {
        int used = (int)(length & 63);
        length += data.Length;
        int i = 0;
        if (used + data.Length >= 64)
        {
            i = 64 - used;
            data[..i].CopyTo(buffer.AsSpan(used));
            Compress(buffer);
            for (; i + 64 <= data.Length; i += 64)
            {
                Span<byte> block = data.Slice(i, 64);
                Compress(block);
                if (mutate)
                {
                    for (int w = 0; w < 16; w++) BinaryPrimitives.WriteUInt32LittleEndian(block[(w * 4)..], schedule[64 + w]);
                }
            }
            used = 0;
        }
        data[i..].CopyTo(buffer.AsSpan(used));
    }

    /// <summary>Finishes the hash into <paramref name="digest"/> (20 bytes, big-endian words).</summary>
    public void Final(Span<byte> digest)
    {
        long bits = length * 8;
        Span<byte> pad = stackalloc byte[72];
        pad.Clear();
        pad[0] = 0x80;
        int padLength = (int)(((55 - length) & 63) + 1);
        BinaryPrimitives.WriteInt64BigEndian(pad[padLength..], bits);
        Update(pad[..(padLength + 8)], mutate: false);
        for (int w = 0; w < 5; w++) BinaryPrimitives.WriteUInt32BigEndian(digest[(w * 4)..], state[w]);
    }

    private void Compress(ReadOnlySpan<byte> block)
    {
        uint[] w = schedule;
        for (int t = 0; t < 16; t++) w[t] = BinaryPrimitives.ReadUInt32BigEndian(block[(t * 4)..]);
        for (int t = 16; t < 80; t++) w[t] = uint.RotateLeft(w[t - 3] ^ w[t - 8] ^ w[t - 14] ^ w[t - 16], 1);
        uint a = state[0], b = state[1], c = state[2], d = state[3], e = state[4];
        for (int t = 0; t < 80; t++)
        {
            uint f, k;
            if (t < 20) (f, k) = ((b & c) | (~b & d), 0x5A827999u);
            else if (t < 40) (f, k) = (b ^ c ^ d, 0x6ED9EBA1u);
            else if (t < 60) (f, k) = ((b & c) | (b & d) | (c & d), 0x8F1BBCDCu);
            else (f, k) = (b ^ c ^ d, 0xCA62C1D6u);
            uint temp = uint.RotateLeft(a, 5) + f + e + k + w[t];
            e = d;
            d = c;
            c = uint.RotateLeft(b, 30);
            b = a;
            a = temp;
        }
        state[0] += a;
        state[1] += b;
        state[2] += c;
        state[3] += d;
        state[4] += e;
    }
}

/// <summary>
/// The RAR 2.x block cipher: 16-byte blocks through 32 rounds of a network keyed by four 32-bit words and a byte permutation, both set
/// up from the password, with the key words changed by each block's ciphertext. The password is taken one byte per character (Latin-1).
/// </summary>
internal sealed class Rar20Cipher
{
    private static readonly byte[] InitialPermutation =
    [
        215, 19, 149, 35, 73, 197, 192, 205, 249, 28, 16, 119, 48, 221, 2, 42,
        232, 1, 177, 233, 14, 88, 219, 25, 223, 195, 244, 90, 87, 239, 153, 137,
        255, 199, 147, 70, 92, 66, 246, 13, 216, 40, 62, 29, 217, 230, 86, 6,
        71, 24, 171, 196, 101, 113, 218, 123, 93, 91, 163, 178, 202, 67, 44, 235,
        107, 250, 75, 234, 49, 167, 125, 211, 83, 114, 157, 144, 32, 193, 143, 36,
        158, 124, 247, 187, 89, 214, 141, 47, 121, 228, 61, 130, 213, 194, 174, 251,
        97, 110, 54, 229, 115, 57, 152, 94, 105, 243, 212, 55, 209, 245, 63, 11,
        164, 200, 31, 156, 81, 176, 227, 21, 76, 99, 139, 188, 127, 17, 248, 51,
        207, 120, 189, 210, 8, 226, 41, 72, 183, 203, 135, 165, 166, 60, 98, 7,
        122, 38, 155, 170, 69, 172, 252, 238, 39, 134, 59, 128, 236, 27, 240, 80,
        131, 3, 85, 206, 145, 79, 154, 142, 159, 220, 201, 133, 74, 64, 20, 129,
        224, 185, 138, 103, 173, 182, 43, 34, 254, 82, 198, 151, 231, 180, 58, 10,
        118, 26, 102, 12, 50, 132, 22, 191, 136, 111, 162, 179, 45, 4, 148, 108,
        161, 56, 78, 126, 242, 222, 15, 175, 146, 23, 33, 241, 181, 190, 77, 225,
        0, 46, 169, 186, 68, 95, 237, 65, 53, 208, 253, 168, 9, 18, 100, 52,
        116, 184, 160, 96, 109, 37, 30, 106, 140, 104, 150, 5, 204, 117, 112, 84,
    ];

    private const int Rounds = 32;
    private readonly uint[] key = [0xD3A3B879, 0x3F6D12F7, 0x7515A235, 0xA4E7F123];
    private readonly byte[] permutation = [.. InitialPermutation];

    /// <summary>Sets up the cipher for a password.</summary>
    public Rar20Cipher(string password)
    {
        byte[] secret = Encoding.Latin1.GetBytes(password);
        for (int j = 0; j < 256; j++)
        {
            for (int i = 0; i < secret.Length; i += 2)
            {
                int second = i + 1 < secret.Length ? secret[i + 1] : 0;
                int u = (byte)RarCrc32.Entry((secret[i] - j) & 0xFF);
                int v = (byte)RarCrc32.Entry((second + j) & 0xFF);
                for (int k = 1; u != v; k++)
                {
                    (permutation[u], permutation[(u + i + k) & 0xFF]) = (permutation[(u + i + k) & 0xFF], permutation[u]);
                    u = (u + 1) & 0xFF;
                }
            }
        }
        byte[] padded = new byte[(secret.Length + 15) & ~15];
        secret.CopyTo(padded, 0);
        for (int i = 0; i < padded.Length; i += 16) EncryptBlock(padded.AsSpan(i, 16));
    }

    /// <summary>Decrypts whole blocks in place; a tail shorter than a block is left as it is.</summary>
    public void Decrypt(Span<byte> data)
    {
        Span<byte> cipher = stackalloc byte[16];
        for (int i = 0; i + 16 <= data.Length; i += 16)
        {
            Span<byte> block = data.Slice(i, 16);
            block.CopyTo(cipher);
            Transform(block, decrypt: true);
            UpdateKey(cipher);
        }
    }

    private void EncryptBlock(Span<byte> block)
    {
        Transform(block, decrypt: false);
        UpdateKey(block);
    }

    private void Transform(Span<byte> block, bool decrypt)
    {
        uint a = BinaryPrimitives.ReadUInt32LittleEndian(block) ^ key[0];
        uint b = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]) ^ key[1];
        uint c = BinaryPrimitives.ReadUInt32LittleEndian(block[8..]) ^ key[2];
        uint d = BinaryPrimitives.ReadUInt32LittleEndian(block[12..]) ^ key[3];
        for (int n = 0; n < Rounds; n++)
        {
            int r = decrypt ? Rounds - 1 - n : n;
            uint k = key[r & 3];
            uint u = a ^ Substitute((c + uint.RotateLeft(d, 11)) ^ k);
            uint v = b ^ Substitute((d ^ uint.RotateLeft(c, 17)) + k);
            (a, b, c, d) = (c, d, u, v);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(block, c ^ key[0]);
        BinaryPrimitives.WriteUInt32LittleEndian(block[4..], d ^ key[1]);
        BinaryPrimitives.WriteUInt32LittleEndian(block[8..], a ^ key[2]);
        BinaryPrimitives.WriteUInt32LittleEndian(block[12..], b ^ key[3]);
    }

    // Key word j takes the CRC table entries of ciphertext bytes j, j + 4, j + 8 and j + 12.
    private void UpdateKey(ReadOnlySpan<byte> cipher)
    {
        for (int j = 0; j < 4; j++)
        {
            key[j] ^= RarCrc32.Entry(cipher[j]) ^ RarCrc32.Entry(cipher[j + 4]) ^ RarCrc32.Entry(cipher[j + 8]) ^ RarCrc32.Entry(cipher[j + 12]);
        }
    }

    private uint Substitute(uint value) =>
        permutation[(byte)value] | (uint)permutation[(byte)(value >> 8)] << 8 | (uint)permutation[(byte)(value >> 16)] << 16
        | (uint)permutation[(byte)(value >> 24)] << 24;
}
