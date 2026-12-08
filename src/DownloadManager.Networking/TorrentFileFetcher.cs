using DownloadManager.Core;
using DownloadManager.Core.Net;

namespace DownloadManager.Networking;

/// <summary>
/// Fetches a .torrent file from the web with the browser's context (cookies, referrer, user agent), for links the
/// browser extension hands over. Torrent files are small: anything over the limit, or anything that is not a
/// bencoded dictionary (a login page, say), is refused.
/// </summary>
public static class TorrentFileFetcher
{
    public const int MaxBytes = 20 * 1024 * 1024;

    public static async Task<byte[]> FetchAsync(HttpClient http, DownloadRequestContext context, CancellationToken ct)
    {
        if (!UrlValidator.TryParse(context.EffectiveUrl, out _, out var error)) throw new DownloadException(error);

        using var request = BrowserRequest.Create(HttpMethod.Get, context);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new DownloadException($"The server answered {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode);
        if (response.Content.Headers.ContentLength is long length && length > MaxBytes)
            throw new DownloadException("The .torrent file is too large.");

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxBytes) throw new DownloadException("The .torrent file is too large.");
            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.ToArray();
        // A torrent file is a bencoded dictionary: it starts with 'd'. HTML (an error or login page) is not.
        if (bytes.Length < 2 || bytes[0] != (byte)'d')
            throw new DownloadException("The link did not return a .torrent file (the site may need you to sign in).");
        return bytes;
    }
}
