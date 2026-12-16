using System.Net;

namespace Aibell.Audio.Cdda;

/// <summary>Fetches a disc's records from the AccurateRip database over HTTP.</summary>
/// <remarks>
/// <para>
/// Each disc has one file, at <see cref="AccurateRipDiscId.LookupPath"/> on the server: an HTTP GET returns its records, or 404 when the
/// database has none for the disc. The file holds checksums and confidences, not audio. It is served over plain HTTP, with no signature, so
/// its content proves only that it was received, not where it came from.
/// </para>
/// <para>
/// AccurateRip's operator, Illustrate, requires its prior agreement for third-party applications that query the database, and a commercial
/// licence for commercial use. This library only provides the means: an application that calls <see cref="LookupAsync"/> must obtain that
/// permission itself, and should identify itself in the requests (a <c>User-Agent</c> header on the <see cref="HttpClient"/> it passes).
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// using HttpClient http = new();
/// http.DefaultRequestHeaders.UserAgent.ParseAdd("MyRipper/1.0");
/// AccurateRipDiscId disc = AccurateRipDiscId.FromTableOfContents(toc);
/// AccurateRipDatabase? database = await AccurateRipLookup.LookupAsync(http, disc);
/// if (database is null) Console.WriteLine("The disc is not in the database.");
/// else Console.WriteLine(AccurateRipVerifier.VerifyTrack(database, 1, report.AccurateRip!.Value));
/// </code>
/// </example>
public static class AccurateRipLookup
{
    /// <summary>The database's server: <c>http://www.accuraterip.com</c>.</summary>
    public static Uri DefaultServer { get; } = new("http://www.accuraterip.com");

    /// <summary>The address of a disc's file: <paramref name="server"/> (default <see cref="DefaultServer"/>) followed by its lookup path.</summary>
    /// <param name="disc">The disc.</param>
    /// <param name="server">The server; null for <see cref="DefaultServer"/>.</param>
    /// <returns>The address.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="disc"/> is null.</exception>
    public static Uri AddressOf(AccurateRipDiscId disc, Uri? server = null)
    {
        ArgumentNullException.ThrowIfNull(disc);
        return new Uri(server ?? DefaultServer, disc.LookupPath);
    }

    /// <summary>Fetches and reads the records of a disc.</summary>
    /// <param name="http">The client to send the request with; not disposed. Set its <c>User-Agent</c> to name the application.</param>
    /// <param name="disc">The disc.</param>
    /// <param name="server">The server; null for <see cref="DefaultServer"/> (another server must serve the same paths).</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The disc's records; null when the server has no file for the disc (HTTP 404).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="http"/> or <paramref name="disc"/> is null.</exception>
    /// <exception cref="HttpRequestException">The request failed, or the server answered with an error other than 404.</exception>
    /// <exception cref="InvalidDataException">The file is larger than <see cref="AccurateRipDatabase.MaxBytes"/> or ends inside a record.</exception>
    /// <exception cref="OperationCanceledException">The request was cancelled or timed out.</exception>
    public static async Task<AccurateRipDatabase?> LookupAsync(HttpClient http, AccurateRipDiscId disc, Uri? server = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(disc);
        using HttpRequestMessage request = new(HttpMethod.Get, AddressOf(disc, server));
        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > AccurateRipDatabase.MaxBytes) throw new InvalidDataException("The AccurateRip file is too large.");
        Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            // Stop as soon as the file passes the limit, so that a larger one is refused without being held whole.
            using MemoryStream data = new();
            byte[] buffer = new byte[16 * 1024];
            int got;
            while ((got = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (data.Length + got > AccurateRipDatabase.MaxBytes) throw new InvalidDataException("The AccurateRip file is too large.");
                data.Write(buffer, 0, got);
            }
            return AccurateRipDatabase.Parse(data.GetBuffer().AsSpan(0, (int)data.Length), disc);
        }
    }
}
