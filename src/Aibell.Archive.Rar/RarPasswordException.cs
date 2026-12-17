namespace Aibell.Archive.Rar;

/// <summary>
/// An encrypted RAR entry was extracted, or an archive with encrypted headers opened, without a password or with a wrong one. It is
/// deliberately not a <see cref="NotSupportedException"/>: the entry or archive can be read with the right password.
/// </summary>
public sealed class RarPasswordException : Exception
{
    /// <summary>Creates the exception with a default message.</summary>
    public RarPasswordException()
        : base("The RAR entry needs a password.")
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/>.</summary>
    /// <param name="message">What went wrong.</param>
    public RarPasswordException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with <paramref name="message"/> and the error that revealed it.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The error that revealed it, such as data that does not decode.</param>
    public RarPasswordException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
