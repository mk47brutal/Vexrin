using System.Net;

namespace DownloadManager.Networking;

/// <summary>
/// Follows HTTP redirects itself so the browser's <c>Cookie</c> header (captured for the original site) is only ever
/// sent back to that same host. <see cref="SocketsHttpHandler"/> copies a manually set Cookie header to every redirect
/// target, including other hosts, which would hand a site's session cookies to whatever it redirects to (a CDN, an
/// ad network, an attacker-controlled open redirect). <c>Authorization</c> is dropped on host changes as well.
/// Like the built-in handler it never follows an https -> http redirect.
/// </summary>
public sealed class SafeRedirectHandler : DelegatingHandler
{
    public const int MaxRedirects = 20;

    public SafeRedirectHandler(HttpMessageHandler inner) : base(inner) { }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var origin = request.RequestUri;
        var originalCookie = request.Headers.TryGetValues("Cookie", out var cookieValues) ? cookieValues.ToArray() : null;
        var current = request;

        for (var hop = 0; ; hop++)
        {
            var response = await base.SendAsync(current, cancellationToken).ConfigureAwait(false);

            var status = response.StatusCode;
            var location = response.Headers.Location;
            if (!IsRedirect(status) || location is null || current.RequestUri is null) return response;

            var target = location.IsAbsoluteUri ? location : new Uri(current.RequestUri, location);
            if (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) return response;
            if (current.RequestUri.Scheme == Uri.UriSchemeHttps && target.Scheme == Uri.UriSchemeHttp) return response;

            if (hop >= MaxRedirects)
            {
                response.Dispose();
                throw new HttpRequestException($"Too many redirects (more than {MaxRedirects}).");
            }

            response.Dispose();
            current = CloneForRedirect(current, target, origin, originalCookie);
        }
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static HttpRequestMessage CloneForRedirect(HttpRequestMessage previous, Uri target, Uri? origin, string[]? originalCookie)
    {
        // Downloads are always GET requests without a body, so every redirect status keeps the method.
        var next = new HttpRequestMessage(HttpMethod.Get, target) { Version = previous.Version, VersionPolicy = previous.VersionPolicy };

        var sameHost = origin is not null &&
            string.Equals(origin.Host, target.Host, StringComparison.OrdinalIgnoreCase) &&
            origin.Port == target.Port;

        foreach (var header in previous.Headers)
        {
            if (header.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)) continue;       // decided below
            if (!sameHost && header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) continue;
            next.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (sameHost && originalCookie is not null)
            next.Headers.TryAddWithoutValidation("Cookie", originalCookie);

        return next;
    }
}
