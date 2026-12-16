using System.Diagnostics.CodeAnalysis;

namespace Aibell.Audio;

/// <summary>
/// The content keys a caller holds for encrypted audio: 16-byte AES-128 keys, each for a key ID as the file names it (16 bytes in MP4, the KID;
/// any length up to <see cref="MaxKeyIdLength"/> in WebM). The library
/// does not obtain keys: they come from whoever is entitled to play the content (a key the caller generated, a licence the caller acquired).
/// A default key, when set, is used for any key ID that has no key of its own.
/// </summary>
/// <example>
/// <code language="csharp">
/// AudioDecryptionKeys keys = new();
/// keys.Add("0123456789abcdef0123456789abcdef", "00112233445566778899aabbccddeeff");
/// using IAudioDecoder decoder = Mp4AacDecoder.Open(File.OpenRead("protected.m4a"), keys);
/// </code>
/// </example>
public sealed class AudioDecryptionKeys
{
    /// <summary>The length of a key, and of an MP4 key ID, in bytes.</summary>
    public const int Length = 16;

    /// <summary>The longest key ID held, in bytes.</summary>
    public const int MaxKeyIdLength = 256;

    private readonly Dictionary<string, byte[]> keys = new(StringComparer.Ordinal);
    private byte[]? defaultKey;

    /// <summary>The number of keys held for specific key IDs (the default key not counted).</summary>
    public int Count => keys.Count;

    /// <summary>Adds (or replaces) the key for a key ID.</summary>
    /// <param name="keyId">The key ID: 16 bytes for MP4, 1 to <see cref="MaxKeyIdLength"/> bytes in general.</param>
    /// <param name="key">The 16-byte AES-128 key.</param>
    /// <returns>This instance, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="keyId"/> is empty or longer than <see cref="MaxKeyIdLength"/> bytes, or
    /// <paramref name="key"/> is not 16 bytes long.</exception>
    public AudioDecryptionKeys Add(ReadOnlySpan<byte> keyId, ReadOnlySpan<byte> key)
    {
        if (keyId.Length is 0 or > MaxKeyIdLength) throw new ArgumentException($"A key ID is 1 to {MaxKeyIdLength} bytes long.", nameof(keyId));
        if (key.Length != Length) throw new ArgumentException("A key is 16 bytes long (AES-128).", nameof(key));
        keys[Convert.ToHexStringLower(keyId)] = key.ToArray();
        return this;
    }

    /// <summary>Adds (or replaces) the key for a key ID, both written in hexadecimal (dashes, as in a GUID, are ignored).</summary>
    /// <param name="keyId">The key ID in hexadecimal: 32 digits for MP4.</param>
    /// <param name="key">The key: 32 hexadecimal digits.</param>
    /// <returns>This instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="keyId"/> or <paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException">The key ID is not 1 to <see cref="MaxKeyIdLength"/> bytes of hexadecimal, or the key not 16.</exception>
    public AudioDecryptionKeys Add(string keyId, string key)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        ArgumentNullException.ThrowIfNull(key);
        return Add(ParseHex(keyId, nameof(keyId), -1), ParseHex(key, nameof(key), Length));
    }

    /// <summary>Sets the key used for every key ID that has no key of its own.</summary>
    /// <param name="key">The 16-byte AES-128 key.</param>
    /// <returns>This instance, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not 16 bytes long.</exception>
    public AudioDecryptionKeys SetDefault(ReadOnlySpan<byte> key)
    {
        if (key.Length != Length) throw new ArgumentException("A key is 16 bytes long (AES-128).", nameof(key));
        defaultKey = key.ToArray();
        return this;
    }

    /// <summary>Sets the key used for every key ID that has no key of its own, written in hexadecimal.</summary>
    /// <param name="key">The key: 32 hexadecimal digits.</param>
    /// <returns>This instance, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not 16 bytes of hexadecimal.</exception>
    public AudioDecryptionKeys SetDefault(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return SetDefault(ParseHex(key, nameof(key), Length));
    }

    /// <summary>Finds the key for a key ID: its own key, else the default key.</summary>
    /// <param name="keyId">The key ID the file names (any length; an empty one has only the default key).</param>
    /// <param name="key">A copy of the key, when there is one.</param>
    /// <returns>True when a key was found.</returns>
    public bool TryGetKey(ReadOnlySpan<byte> keyId, [NotNullWhen(true)] out byte[]? key)
    {
        if (keyId.Length is > 0 and <= MaxKeyIdLength && keys.TryGetValue(Convert.ToHexStringLower(keyId), out byte[]? own)) key = (byte[])own.Clone();
        else key = (byte[]?)defaultKey?.Clone();
        return key is not null;
    }

    // Hexadecimal of `bytes` bytes (−1: any whole number of bytes; Add checks the range).
    private static byte[] ParseHex(string text, string name, int bytes)
    {
        string digits = text.Replace("-", "", StringComparison.Ordinal).Trim();
        string expected = bytes < 0 ? "Expected hexadecimal digits in pairs." : $"Expected {bytes * 2} hexadecimal digits.";
        if (bytes < 0 ? digits.Length % 2 != 0 : digits.Length != bytes * 2) throw new ArgumentException(expected, name);
        try
        {
            return Convert.FromHexString(digits);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException(expected, name, exception);
        }
    }
}
