namespace Aibell.Audio;

/// <summary>
/// Thrown when an encrypted file is opened without the key it needs (see <see cref="AudioDecryptionKeys"/>). It is not a
/// <see cref="NotSupportedException"/>, so callers that try one decoder after another let it through to whoever can supply the key.
/// </summary>
/// <example>
/// <code language="csharp">
/// try
/// {
///     using IAudioDecoder decoder = Mp4AacDecoder.Open(File.OpenRead("protected.m4a"));
/// }
/// catch (AudioKeyException e)
/// {
///     Console.WriteLine($"Needs the key for key ID {e.KeyId}.");
/// }
/// </code>
/// </example>
public sealed class AudioKeyException : Exception
{
    /// <summary>Creates the exception with the standard message and no key ID.</summary>
    public AudioKeyException()
        : base("This file is encrypted and no key for it was given.")
    {
        KeyId = "";
    }

    /// <summary>Creates the exception with a message of the caller's and no key ID.</summary>
    /// <param name="message">The message that describes the error.</param>
    public AudioKeyException(string message)
        : base(message)
    {
        KeyId = "";
    }

    /// <summary>Creates the exception with a message and the exception that caused it, and no key ID.</summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public AudioKeyException(string message, Exception innerException)
        : base(message, innerException)
    {
        KeyId = "";
    }

    /// <summary>Creates the exception for a file that needs the key of <paramref name="keyId"/>.</summary>
    /// <param name="keyId">The key ID the file names.</param>
    public AudioKeyException(ReadOnlySpan<byte> keyId)
        : base($"This file is encrypted; it needs the key for key ID {Convert.ToHexStringLower(keyId)}.")
    {
        KeyId = Convert.ToHexStringLower(keyId);
    }

    /// <summary>The key ID whose key is missing, in lower-case hexadecimal; empty when the file names none.</summary>
    public string KeyId { get; }
}
