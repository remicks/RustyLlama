using System.Net;
namespace RustyLlama;

/// <summary>
/// The one set of rules every download follows (app updates, runtimes, models and the WebView2 installer).
/// Redirects are followed by hand, at most <see cref="MaxRedirects"/> times, and every address on the way must be plain
/// HTTPS on the default port with no user name and pass the caller's own host check. Waiting for the response headers and
/// each read of the body have their own time limits, so a stalled connection fails without capping a slow but working download.
/// </summary>
public static class SafeDownload
{
    public const int MaxRedirects = 5;
    public static readonly TimeSpan HeadersTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Absolute HTTPS on the default port without user info. Each caller adds its own host and path rules.</summary>
    public static bool IsPlainHttps(Uri uri) => uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo);
    public static bool IsRedirect(HttpStatusCode status) => (int)status is 301 or 302 or 303 or 307 or 308;

    /// <summary>
    /// Sends GET requests (built by <paramref name="request"/>, or a plain GET) and follows redirects until a response that isn't one.
    /// The caller checks that response's status. Throws <paramref name="untrusted"/>'s exception before any request to an address
    /// that fails the rules, and <see cref="IOException"/> for a redirect without a location or too many redirects.
    /// </summary>
    public static async Task<HttpResponseMessage> OpenAsync(HttpClient http, Uri address, Func<Uri, bool> trusted, Func<Exception> untrusted, string what,
        CancellationToken token, Func<Uri, HttpRequestMessage>? request = null)
    {
        for (int redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            if (!IsPlainHttps(address) || !trusted(address)) throw untrusted();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(HeadersTimeout);
            using var message = request?.Invoke(address) ?? new HttpRequestMessage(HttpMethod.Get, address);
            var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode)) return response;
            var next = response.Headers.Location;
            response.Dispose();
            if (next is null) throw new IOException("The " + what + " download sent a redirect without a location.");
            address = next.IsAbsoluteUri ? next : new Uri(address, next);
        }
        throw new IOException("Too many " + what + " download redirects.");
    }

    /// <summary>One read of a response body that fails (as a cancellation) when nothing arrives for <see cref="ReadTimeout"/>.</summary>
    public static async ValueTask<int> ReadAsync(Stream input, Memory<byte> buffer, CancellationToken token)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(ReadTimeout);
        return await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
    }
}
