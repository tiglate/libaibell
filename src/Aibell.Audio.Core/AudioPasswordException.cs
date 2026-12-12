namespace Aibell.Audio;

/// <summary>
/// Thrown when a password-protected file is opened without its password (<see cref="WrongPassword"/> false) or with one that does not decode it
/// (true). It is not a <see cref="NotSupportedException"/>, so callers that try one decoder after another let it through to whoever can ask the
/// user.
/// </summary>
/// <example>
/// <code language="csharp">
/// try
/// {
///     using TtaDecoder decoder = TtaDecoder.Open(File.OpenRead("protected.tta"));
/// }
/// catch (AudioPasswordException e) when (!e.WrongPassword)
/// {
///     // Ask the user for the password and open the file again.
/// }
/// </code>
/// </example>
public sealed class AudioPasswordException : Exception
{
    /// <summary>Creates the exception for a file opened without its password (<see cref="WrongPassword"/> is false).</summary>
    public AudioPasswordException()
        : this(false)
    {
    }

    /// <summary>Creates the exception with a message of the caller's; <see cref="WrongPassword"/> is false.</summary>
    /// <param name="message">The message that describes the error.</param>
    public AudioPasswordException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the exception that caused it; <see cref="WrongPassword"/> is false.</summary>
    /// <param name="message">The message that describes the error.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public AudioPasswordException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception with the standard message for a missing or a wrong password.</summary>
    /// <param name="wrongPassword">True when a password was given but does not decode the file; false when none was given.</param>
    public AudioPasswordException(bool wrongPassword)
        : base(wrongPassword ? "The password does not decode this file." : "This file is password-protected.")
    {
        WrongPassword = wrongPassword;
    }

    /// <summary>True when a password was given but does not decode the file.</summary>
    public bool WrongPassword { get; }
}
