using System.Buffers.Binary;

namespace Aibell.Audio;

/// <summary>
/// The protection of an encrypted MP4 audio sample entry (ISO/IEC 14496-12 8.12 and ISO/IEC 23001-7, Common Encryption): an <c>enca</c> entry
/// whose protection scheme information box (<c>sinf</c>) names the original format (<c>frma</c>), the scheme (<c>schm</c>) and, in the track
/// encryption box (<c>tenc</c>), the default key ID, whether samples are protected, the size of their initialization vectors (or a constant
/// one) and the encryption pattern. All four schemes of ISO/IEC 23001-7 are decrypted: <c>cenc</c> and <c>cens</c> (AES-128 CTR, the latter
/// with a pattern), <c>cbc1</c> and <c>cbcs</c> (AES-128 CBC, the latter with a pattern and a constant IV); others are refused. A sample
/// mapped to an encryption sample group (<c>seig</c>) takes its key, IV and pattern from the group instead (<see cref="WithGroup"/>).
/// </summary>
public sealed class Mp4Protection
{
    /// <summary>The <c>cenc</c> scheme: AES-128 in counter mode over the protected bytes of each sample (ISO/IEC 23001-7 10.1).</summary>
    public static readonly uint Cenc = Mp4AudioTrack.Tag("cenc");

    /// <summary>The <c>cens</c> scheme: AES-128 in counter mode with pattern encryption (ISO/IEC 23001-7 10.2).</summary>
    public static readonly uint Cens = Mp4AudioTrack.Tag("cens");

    /// <summary>The <c>cbc1</c> scheme: AES-128 CBC over the protected bytes of each sample, chained across its subsamples (ISO/IEC 23001-7 10.3).</summary>
    public static readonly uint Cbc1 = Mp4AudioTrack.Tag("cbc1");

    /// <summary>The <c>cbcs</c> scheme: AES-128 CBC with pattern encryption and a constant IV per subsample (ISO/IEC 23001-7 10.4).</summary>
    public static readonly uint Cbcs = Mp4AudioTrack.Tag("cbcs");

    private static readonly uint Enca = Mp4AudioTrack.Tag("enca"), Sinf = Mp4AudioTrack.Tag("sinf"), Frma = Mp4AudioTrack.Tag("frma"),
        Schm = Mp4AudioTrack.Tag("schm"), Schi = Mp4AudioTrack.Tag("schi"), Tenc = Mp4AudioTrack.Tag("tenc");

    private readonly byte[] keyId;
    private readonly byte[] constantIv;

    private Mp4Protection(uint originalFormat, uint scheme, bool isProtected, int perSampleIvSize, byte[] keyId, byte[] constantIv, int crypt, int skip)
    {
        OriginalFormat = originalFormat;
        Scheme = scheme;
        IsProtected = isProtected;
        PerSampleIvSize = perSampleIvSize;
        this.keyId = keyId;
        this.constantIv = constantIv;
        CryptByteBlock = crypt;
        SkipByteBlock = skip;
    }

    /// <summary>The four-character type of the sample entry before it was encrypted (<c>mp4a</c>, <c>alac</c>, <c>Opus</c>...).</summary>
    public uint OriginalFormat { get; }

    /// <summary>The protection scheme: <see cref="Cenc"/>, <see cref="Cens"/>, <see cref="Cbc1"/> or <see cref="Cbcs"/>.</summary>
    public uint Scheme { get; }

    /// <summary>Whether the samples of the entry are encrypted (tenc's default_isProtected); false leaves them clear.</summary>
    public bool IsProtected { get; }

    /// <summary>The size of each sample's initialization vector in the auxiliary information: 8 or 16; 0 when <see cref="ConstantIv"/> is used.</summary>
    public int PerSampleIvSize { get; }

    /// <summary>The key ID of the samples (tenc's default_KID).</summary>
    public ReadOnlyMemory<byte> KeyId => keyId;

    /// <summary>The initialization vector every sample uses when <see cref="PerSampleIvSize"/> is 0; empty otherwise.</summary>
    public ReadOnlyMemory<byte> ConstantIv => constantIv;

    /// <summary>True for the schemes that use AES in counter mode, <see cref="Cenc"/> and <see cref="Cens"/>; false for the CBC schemes.</summary>
    public bool IsCounterMode => Scheme == Cenc || Scheme == Cens;

    /// <summary>True when the scheme encrypts in a pattern of encrypted and clear blocks (<see cref="Cens"/> and <see cref="Cbcs"/>).</summary>
    public bool UsesPattern => Scheme == Cens || Scheme == Cbcs;

    /// <summary>Encrypted 16-byte blocks in each period of the pattern (0 with <see cref="SkipByteBlock"/> 0: every block is encrypted).</summary>
    public int CryptByteBlock { get; }

    /// <summary>Clear 16-byte blocks in each period of the pattern.</summary>
    public int SkipByteBlock { get; }

    /// <summary>
    /// The type a sample entry stands for: for an encrypted entry (<c>enca</c>) the original format its <c>frma</c> box names, 0 when it names
    /// none; any other type as it is.
    /// </summary>
    /// <param name="type">The sample entry's four-character type.</param>
    /// <param name="entry">The sample entry's content after its box header.</param>
    /// <returns>The original type.</returns>
    public static uint FormatOf(uint type, ReadOnlySpan<byte> entry)
    {
        if (type != Enca) return type;
        if (FindSinf(entry) is not { } sinf) return 0;
        foreach ((uint child, int start, int end) in Children(entry[sinf.Start..sinf.End]))
        {
            if (child == Frma && end - start >= 4) return BinaryPrimitives.ReadUInt32BigEndian(entry[(sinf.Start + start)..]);
        }
        return 0;
    }

    /// <summary>
    /// The protection of a sample entry: null for an entry that is not encrypted. Throws <see cref="NotSupportedException"/> for a scheme other than
    /// <c>cenc</c>, <c>cens</c>, <c>cbc1</c> and <c>cbcs</c>, and <see cref="InvalidDataException"/> for a damaged <c>sinf</c> box.
    /// </summary>
    /// <param name="type">The sample entry's four-character type.</param>
    /// <param name="entry">The sample entry's content after its box header (an audio sample entry: its fields, then its child boxes).</param>
    /// <returns>The protection, or null.</returns>
    /// <exception cref="NotSupportedException">The scheme is not one this library decrypts.</exception>
    /// <exception cref="InvalidDataException">The protection boxes are missing or damaged.</exception>
    public static Mp4Protection? Read(uint type, ReadOnlySpan<byte> entry)
    {
        if (type != Enca) return null;
        if (FindSinf(entry) is not { } box) throw new InvalidDataException("The encrypted sample entry has no protection scheme information.");
        ReadOnlySpan<byte> sinf = entry[box.Start..box.End];
        uint format = 0, scheme = 0;
        (int Start, int End)? tenc = null;
        ReadOnlySpan<byte> schi = default;
        foreach ((uint child, int start, int end) in Children(sinf))
        {
            if (child == Frma && end - start >= 4) format = BinaryPrimitives.ReadUInt32BigEndian(sinf[start..]);
            else if (child == Schm && end - start >= 12) scheme = BinaryPrimitives.ReadUInt32BigEndian(sinf[(start + 4)..]);
            else if (child == Schi) schi = sinf[start..end];
        }
        foreach ((uint child, int start, int end) in Children(schi))
        {
            if (child == Tenc) tenc = (start, end);
        }
        if (format == 0) throw new InvalidDataException("The encrypted sample entry does not name its original format.");
        if (!IsSupportedScheme(scheme)) throw new NotSupportedException($"The MP4 audio is encrypted with the scheme '{Name(scheme)}', which is not supported.");
        if (tenc is not { } t) throw new InvalidDataException("The encrypted sample entry has no track encryption box.");
        ReadOnlySpan<byte> data = schi[t.Start..t.End];
        if (data.Length < 24) throw new InvalidDataException("The track encryption box is truncated.");
        // Version 0 has a reserved byte where version 1 gives the pattern.
        return Parse(format, scheme, data[4..], data[0] != 0) ?? throw new InvalidDataException("The track encryption box is damaged.");
    }

    /// <summary>True for the schemes this library decrypts.</summary>
    /// <param name="scheme">The four-character scheme type.</param>
    /// <returns>True for <see cref="Cenc"/>, <see cref="Cens"/>, <see cref="Cbc1"/> and <see cref="Cbcs"/>.</returns>
    public static bool IsSupportedScheme(uint scheme) => scheme == Cenc || scheme == Cens || scheme == Cbc1 || scheme == Cbcs;

    /// <summary>
    /// The protection of the samples of this entry that are mapped to an encryption sample group: the fields of a
    /// <c>CencSampleEncryptionInformationGroupEntry</c> (<c>seig</c>, ISO/IEC 23001-7 6), which replace the key, IV and pattern of the entry.
    /// </summary>
    /// <param name="group">The group entry's bytes: a reserved byte, the pattern, isProtected, Per_Sample_IV_Size, the key ID, then the
    /// constant IV when there is one.</param>
    /// <returns>The protection, or null when the entry is damaged.</returns>
    public Mp4Protection? WithGroup(ReadOnlySpan<byte> group) => Parse(OriginalFormat, Scheme, group, patternGiven: true);

    // The fields tenc and seig share, from the byte after tenc's version and flags: reserved, pattern (or reserved), isProtected, IV size, KID,
    // and the constant IV when samples are protected with no per-sample IV. Null when they are damaged.
    private static Mp4Protection? Parse(uint format, uint scheme, ReadOnlySpan<byte> data, bool patternGiven)
    {
        if (data.Length < 20) return null;
        int crypt = patternGiven ? data[1] >> 4 : 0, skip = patternGiven ? data[1] & 0x0F : 0;
        bool isProtected = data[2] != 0;
        int ivSize = data[3];
        byte[] keyId = data.Slice(4, 16).ToArray();
        byte[] constantIv = [];
        if (isProtected && ivSize == 0)
        {
            if (data.Length < 21 || data[20] is not (8 or 16) || data.Length < 21 + data[20]) return null;
            constantIv = data.Slice(21, data[20]).ToArray();
        }
        else if (isProtected && ivSize is not (8 or 16))
        {
            return null;
        }
        return new Mp4Protection(format, scheme, isProtected, ivSize, keyId, constantIv, crypt, skip);
    }

    // An audio sample entry: 28 bytes of fields (QuickTime sound description versions 1 and 2 add 16 and 36), then its boxes.
    private static (int Start, int End)? FindSinf(ReadOnlySpan<byte> entry)
    {
        if (entry.Length < 28) return null;
        int version = BinaryPrimitives.ReadUInt16BigEndian(entry[8..]);
        int first = 28 + version switch { 1 => 16, 2 => 36, _ => 0 };
        if (first > entry.Length) return null;
        foreach ((uint child, int start, int end) in Children(entry[first..]))
        {
            if (child == Sinf) return (first + start, first + end);
        }
        return null;
    }

    private static string Name(uint type) =>
        string.Create(4, type, static (chars, t) =>
        {
            for (int i = 0; i < 4; i++)
            {
                char c = (char)(t >> (24 - 8 * i) & 0xFF);
                chars[i] = c is >= ' ' and <= '~' ? c : '?';
            }
        });

    internal static List<(uint Type, int Start, int End)> Children(ReadOnlySpan<byte> data)
    {
        List<(uint, int, int)> boxes = [];
        int position = 0;
        while (data.Length - position >= 8)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 4)..]);
            int header = 8;
            if (size == 1)
            {
                if (data.Length - position < 16) break;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data[(position + 8)..]);
                header = 16;
            }
            else if (size == 0)
            {
                size = data.Length - position;
            }
            if (size < header || size > data.Length - position) break;
            boxes.Add((type, position + header, position + (int)size));
            position += (int)size;
        }
        return boxes;
    }
}
