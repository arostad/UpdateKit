using System.Net;
using System.Net.Http.Headers;

namespace UpdateKit;

/// <summary>
/// GET with automatic redirects disabled. Each hop is checked against the allowlist. At most five redirects.
/// </summary>
public sealed class RedirectFollower : IDisposable
{
    public const int MaxRedirects = 5;

    private readonly HttpClient _client;
    private readonly HostAllowlist _allowlist;

    public RedirectFollower(HttpMessageHandler handler, HostAllowlist allowlist, bool disposeHandler = false)
    {
        ArgumentNullException.ThrowIfNull(handler);
        ArgumentNullException.ThrowIfNull(allowlist);
        if (handler is HttpClientHandler httpHandler)
        {
            httpHandler.AllowAutoRedirect = false;
        }
        else if (handler is SocketsHttpHandler socketsHandler)
        {
            socketsHandler.AllowAutoRedirect = false;
        }

        _client = new HttpClient(handler, disposeHandler)
        {
            Timeout = TimeSpan.FromMinutes(15),
        };
        _allowlist = allowlist;
    }

    public async Task<HttpResponseMessage> GetAsync(Uri uri, string? userAgent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var current = uri;
        var followed = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_allowlist.IsAllowed(current))
            {
                throw new HttpRequestException("The download URL is not allowed.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            if (!string.IsNullOrEmpty(userAgent))
            {
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            }

            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode))
            {
                return response;
            }

            var location = response.Headers.Location;
            response.Dispose();
            followed++;
            if (followed > MaxRedirects)
            {
                throw new HttpRequestException("The download used too many redirects.");
            }

            if (location is null)
            {
                throw new HttpRequestException("The download redirect had no destination.");
            }

            current = location.IsAbsoluteUri ? location : new Uri(current, location);
        }
    }

    public void Dispose() => _client.Dispose();

    private static bool IsRedirect(HttpStatusCode status) =>
        (int)status is 301 or 302 or 303 or 307 or 308;
}
