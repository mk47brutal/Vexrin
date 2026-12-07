using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace DownloadManager.Tests;

/// <summary>
/// Local HTTP server used by integration tests. Simulates range support (open and closed ranges), validators
/// (ETag/Last-Modified), If-Range, redirects, 404s, slow transfers, one-shot mid-transfer connection drops,
/// injected HTTP failures (with Retry-After), servers that stall mid-transfer, and servers that report wrong Content-Range values.
/// Routes: /file.bin, /redirect (302 to /file.bin), /missing (404).
/// </summary>
public sealed class TestServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private int _fileRequests;

    public Uri BaseUri { get; }
    public byte[] Content { get; set; }
    public bool SupportRanges { get; set; } = true;
    public string? ETag { get; set; } = "\"v1\"";
    public DateTimeOffset LastModified { get; set; } = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public string? ContentDisposition { get; set; }
    public int ChunkDelayMs { get; set; }
    /// <summary>When >= 0: after this many body bytes the server stops sending (without closing) for StallMs, then drops the connection.</summary>
    public int StallAfterBytes { get; set; } = -1;
    public int StallMs { get; set; } = 60_000;
    /// <summary>How many responses stall before the server behaves again.</summary>
    public int StallTimes { get; set; } = 1;
    /// <summary>When >= 0, response bodies are aborted after this many bytes; resets to -1 as soon as one request trips it.</summary>
    public int FailAfterBytes { get; set; } = -1;
    /// <summary>The next <see cref="FailStatusTimes"/> file requests (after skipping <see cref="FailStatusSkip"/>) get this status.</summary>
    public int FailStatus { get; set; } = 503;
    public int FailStatusTimes { get; set; }
    public int FailStatusSkip { get; set; }
    public int? RetryAfterSeconds { get; set; }
    /// <summary>Report a Content-Range whose start is off by one for every range that does not start at 0.</summary>
    public bool BadContentRange { get; set; }
    public List<string> RangeRequests { get; } = new();
    /// <summary>When set, the file is served with this Content-Type (e.g. text/html to simulate a landing page).</summary>
    public string? ContentType { get; set; }
    public List<string?> Referers { get; } = new();
    public List<string?> Cookies { get; } = new();
    public List<string?> UserAgents { get; } = new();

    public TestServer(int size = 1_000_000)
    {
        Content = MakeContent(size, seed: 1);
        BaseUri = new Uri($"http://127.0.0.1:{GetFreePort()}/");
        _listener.Prefixes.Add(BaseUri.AbsoluteUri);
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
    }

    public static byte[] MakeContent(int size, int seed)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private async Task AcceptLoopAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        try
        {
            switch (ctx.Request.Url!.AbsolutePath)
            {
                case "/file.bin":
                    await ServeFileAsync(ctx);
                    break;
                case "/redirect":
                    ctx.Response.StatusCode = 302;
                    ctx.Response.RedirectLocation = new Uri(BaseUri, "file.bin").AbsoluteUri;
                    ctx.Response.Close();
                    break;
                default:
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                    break;
            }
        }
        catch
        {
            try { ctx.Response.Abort(); } catch { /* client already gone */ }
        }
    }

    private async Task ServeFileAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;

        byte[] content;
        string? etag, disposition;
        DateTimeOffset modified;
        bool ranges, badRange;
        int failAfter;
        int? failStatus = null;
        lock (_lock)
        {
            content = Content; etag = ETag; disposition = ContentDisposition;
            modified = LastModified; ranges = SupportRanges; failAfter = FailAfterBytes; badRange = BadContentRange;

            _fileRequests++;
            if (FailStatusTimes > 0 && _fileRequests > FailStatusSkip)
            {
                FailStatusTimes--;
                failStatus = FailStatus;
            }
        }
        var modifiedText = modified.ToString("R", CultureInfo.InvariantCulture);

        lock (_lock)
        {
            Referers.Add(req.Headers["Referer"]);
            Cookies.Add(req.Headers["Cookie"]);
            UserAgents.Add(req.Headers["User-Agent"]);
        }
        if (ContentType is not null) res.ContentType = ContentType;

        var rangeHeader = req.Headers["Range"];
        if (rangeHeader != null) lock (_lock) RangeRequests.Add(rangeHeader);

        if (failStatus is int status)
        {
            res.StatusCode = status;
            if (RetryAfterSeconds is int retryAfter) res.AddHeader("Retry-After", retryAfter.ToString(CultureInfo.InvariantCulture));
            res.Close();
            return;
        }

        long start = 0;
        long end = content.Length - 1;
        var partial = false;
        if (rangeHeader != null && ranges && TryParseRange(rangeHeader, content.Length, out var rangeStart, out var rangeEnd))
        {
            var ifRange = req.Headers["If-Range"];
            var valid = ifRange == null || ifRange == etag || ifRange == modifiedText;
            if (valid)
            {
                if (rangeStart >= content.Length)
                {
                    res.StatusCode = 416;
                    res.AddHeader("Content-Range", $"bytes */{content.Length}");
                    res.Close();
                    return;
                }
                start = rangeStart;
                end = Math.Min(rangeEnd, content.Length - 1);
                partial = true;
            }
        }

        res.StatusCode = partial ? 206 : 200;
        if (ranges) res.AddHeader("Accept-Ranges", "bytes");
        if (etag != null) res.AddHeader("ETag", etag);
        res.AddHeader("Last-Modified", modifiedText);
        if (disposition != null) res.AddHeader("Content-Disposition", disposition);
        if (partial)
        {
            var reportedStart = badRange && start > 0 ? start + 1 : start;
            res.AddHeader("Content-Range", $"bytes {reportedStart}-{end}/{content.Length}");
        }
        res.ContentLength64 = end - start + 1;

        var stream = res.OutputStream;
        var pos = (int)start;
        var stop = (int)end + 1;
        var sent = 0;
        int stallAfter;
        lock (_lock)
        {
            // Only bodies longer than the stall point can stall (so a 1-byte range probe does not use it up).
            stallAfter = StallTimes > 0 && StallAfterBytes >= 0 && end - start + 1 > StallAfterBytes ? StallAfterBytes : -1;
            if (stallAfter >= 0) StallTimes--;
        }

        while (pos < stop)
        {
            if (stallAfter >= 0 && sent >= stallAfter)
            {
                await stream.FlushAsync();
                try { await Task.Delay(StallMs, _cts.Token); } catch (OperationCanceledException) { }
                res.Abort();
                return;
            }
            var n = Math.Min(16 * 1024, stop - pos);
            if (stallAfter >= 0) n = Math.Min(n, Math.Max(1, stallAfter - sent));
            if (failAfter >= 0 && sent + n > failAfter)
            {
                n = failAfter - sent;
                if (n > 0)
                {
                    await stream.WriteAsync(content.AsMemory(pos, n));
                    await stream.FlushAsync();
                }
                lock (_lock) FailAfterBytes = -1;
                res.Abort();
                return;
            }

            await stream.WriteAsync(content.AsMemory(pos, n));
            pos += n;
            sent += n;
            if (ChunkDelayMs > 0) await Task.Delay(ChunkDelayMs);
        }
        res.Close();
    }

    /// <summary>Parses "bytes=N-" and "bytes=N-M".</summary>
    private static bool TryParseRange(string header, int length, out long start, out long end)
    {
        start = 0;
        end = length - 1;
        const string prefix = "bytes=";
        if (!header.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var spec = header[prefix.Length..];
        var dash = spec.IndexOf('-');
        if (dash <= 0 || !long.TryParse(spec[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out start)) return false;

        var endText = spec[(dash + 1)..];
        if (endText.Length > 0)
            return long.TryParse(endText, NumberStyles.None, CultureInfo.InvariantCulture, out end);
        return true;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); _listener.Close(); } catch { }
    }
}
