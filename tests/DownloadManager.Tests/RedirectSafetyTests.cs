using System.Net;
using System.Net.Http.Headers;
using DownloadManager.Networking;

namespace DownloadManager.Tests;

/// <summary>
/// Browser cookies are captured for one site. They must follow redirects within that host only; SocketsHttpHandler
/// alone would hand them to any redirect target.
/// </summary>
public class RedirectSafetyTests
{
    private sealed class Origin : IDisposable
    {
        private readonly HttpListener _listener = new();
        public Dictionary<string, (string? Cookie, string? Auth, string? Referer)> Seen { get; } = new();
        public int Port { get; }

        public Origin(string host, Func<string, string?> redirectFor)
        {
            Port = FreePort();
            _listener.Prefixes.Add($"http://{host}:{Port}/");
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _listener.GetContextAsync(); } catch { return; }
                    lock (Seen) Seen[c.Request.Url!.AbsolutePath] =
                        (c.Request.Headers["Cookie"], c.Request.Headers["Authorization"], c.Request.Headers["Referer"]);
                    var target = redirectFor(c.Request.Url!.AbsolutePath);
                    c.Response.StatusCode = target is null ? 200 : 302;
                    if (target is not null) c.Response.Headers["Location"] = target;
                    c.Response.Close();
                }
            });
        }

        private static int FreePort()
        {
            var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        public void Dispose() => _listener.Close();
    }

    private static HttpRequestMessage Request(string url)
    {
        var r = new HttpRequestMessage(HttpMethod.Get, url);
        r.Headers.TryAddWithoutValidation("Cookie", "session=SECRET");
        r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "token");
        r.Headers.Referrer = new Uri("http://origin.example/page");
        return r;
    }

    [Fact]
    public async Task Cookie_is_not_sent_to_a_different_host_after_a_redirect()
    {
        using var cdn = new Origin("127.0.0.1", _ => null);
        using var site = new Origin("localhost", p => p == "/start" ? $"http://127.0.0.1:{cdn.Port}/file.bin" : null);
        using var http = DownloadHttpClientFactory.Create();

        using var response = await http.SendAsync(Request($"http://localhost:{site.Port}/start"), HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/file.bin", response.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Equal("session=SECRET", site.Seen["/start"].Cookie);
        Assert.True(string.IsNullOrEmpty(cdn.Seen["/file.bin"].Cookie));
        Assert.True(string.IsNullOrEmpty(cdn.Seen["/file.bin"].Auth));
        Assert.Equal("http://origin.example/page", cdn.Seen["/file.bin"].Referer);
    }

    [Fact]
    public async Task Cookie_survives_a_redirect_within_the_same_host()
    {
        using var site = new Origin("localhost", p => p == "/start" ? "/final.bin" : null);
        using var http = DownloadHttpClientFactory.Create();

        using var response = await http.SendAsync(Request($"http://localhost:{site.Port}/start"), HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal("/final.bin", response.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Equal("session=SECRET", site.Seen["/final.bin"].Cookie);
    }

    [Fact]
    public async Task Redirect_loops_end_with_an_error()
    {
        using var site = new Origin("localhost", _ => "/loop");
        using var http = DownloadHttpClientFactory.Create();

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            http.SendAsync(Request($"http://localhost:{site.Port}/loop"), HttpCompletionOption.ResponseHeadersRead));
    }
}
