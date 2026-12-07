using System.Diagnostics;
using DownloadManager.Core;
using DownloadManager.Networking;
using static DownloadManager.Tests.TestHelpers;

namespace DownloadManager.Tests;

/// <summary>A server that stops sending without closing the connection must not leave a download running forever.</summary>
public class StallTests
{
    private static EngineOptions Fast(int connections) => new()
    {
        MaxConnections = connections,
        MinSegmentBytes = 100_000,
        StallTimeout = TimeSpan.FromSeconds(1),
        HeaderTimeout = TimeSpan.FromSeconds(5),
    };

    [Fact]
    public async Task Single_stream_stall_fails_fast_as_a_retryable_error_and_the_next_run_resumes()
    {
        using var dir = new TempDir();
        using var server = new TestServer(600_000) { StallAfterBytes = 200_000, StallMs = 60_000 };
        using var http = DownloadHttpClientFactory.Create();
        var engine = new HttpDownloadEngine(http, Fast(1));
        var item = NewItem(server, dir);

        var clock = Stopwatch.StartNew();
        var ex = await Assert.ThrowsAsync<HttpDownloadEngine.StalledConnectionException>(
            () => engine.RunAsync(item, new InlineProgress<DownloadProgress>(_ => { }), default));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), $"took {clock.Elapsed}");
        Assert.True(RetryPolicy.IsRetryable(ex));
        Assert.True(item.DownloadedBytes >= 200_000);

        await engine.RunAsync(item, new InlineProgress<DownloadProgress>(_ => { }), default);
        Assert.Equal(server.Content, await File.ReadAllBytesAsync(item.FinalPath));
        Assert.Contains(server.RangeRequests, r => r.StartsWith("bytes=2", StringComparison.Ordinal)); // resumed, not restarted
    }

    [Fact]
    public async Task Stalled_segment_is_retried_in_place_and_the_download_completes()
    {
        using var dir = new TempDir();
        using var server = new TestServer(800_000) { StallAfterBytes = 50_000, StallMs = 60_000, StallTimes = 1 };
        using var http = DownloadHttpClientFactory.Create();
        var item = NewItem(server, dir);

        var clock = Stopwatch.StartNew();
        await new HttpDownloadEngine(http, Fast(4)).RunAsync(item, new InlineProgress<DownloadProgress>(_ => { }), default);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"took {clock.Elapsed}");
        Assert.Equal(server.Content, await File.ReadAllBytesAsync(item.FinalPath));
    }

    [Fact]
    public async Task User_cancellation_is_still_reported_as_cancellation_not_as_a_stall()
    {
        using var dir = new TempDir();
        using var server = new TestServer(600_000) { StallAfterBytes = 100_000, StallMs = 60_000 };
        using var http = DownloadHttpClientFactory.Create();
        var options = Fast(1);
        options.StallTimeout = TimeSpan.FromSeconds(30);
        var item = NewItem(server, dir);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new HttpDownloadEngine(http, options).RunAsync(item, new InlineProgress<DownloadProgress>(_ => { }), cts.Token));
    }
}
