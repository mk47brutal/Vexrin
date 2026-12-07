using System.Runtime.Versioning;
using DownloadManager.Core;
using DownloadManager.Core.Ipc;

namespace DownloadManager.Tests;

/// <summary>IDM-style "Refresh download address": an expired link gets a new one and the download continues.</summary>
[SupportedOSPlatform("windows")]
public class RefreshAddressTests
{
    /// <summary>A download that broke half way with 403 (expired link), with its partial data kept.</summary>
    private static async Task<(Rig Rig, DownloadItem Item)> BrokenHalfWayAsync()
    {
        var rig = new Rig(600_000);
        await rig.Manager.InitializeAsync();
        rig.Server.FailAfterBytes = 300_000;              // connection drops half way...
        var item = await rig.Manager.AddAsync(rig.Url);
        await rig.Manager.WaitAsync(item.Id);
        rig.Server.FailStatus = 403;                      // ...and the link has expired by the time we try again
        rig.Server.FailStatusTimes = 1000;
        await rig.Manager.StartAsync(item.Id);
        await rig.Manager.WaitAsync(item.Id);
        Assert.Equal(DownloadStatus.Failed, rig.Manager.Get(item.Id).Status);
        Assert.True(rig.Manager.Get(item.Id).DownloadedBytes > 0);
        return (rig, item);
    }

    [Fact]
    public async Task New_link_to_the_same_file_resumes_and_keeps_the_downloaded_part()
    {
        var (rig, item) = await BrokenHalfWayAsync();
        await using var _ = rig;
        var before = rig.Manager.Get(item.Id).DownloadedBytes;
        rig.Server.FailStatusTimes = 0;                                   // the fresh link works
        var newUrl = new Uri(rig.Server.BaseUri, "file.bin?sig=fresh").AbsoluteUri;

        await rig.Manager.RefreshAddressAsync(item.Id, newUrl, cookieHeader: "sid=2", userAgent: "UA/2");
        await rig.Manager.WaitAsync(item.Id);

        var done = rig.Manager.Get(item.Id);
        Assert.Equal(DownloadStatus.Completed, done.Status);
        Assert.Equal(newUrl, done.Url);
        Assert.Equal(rig.Server.Content, await File.ReadAllBytesAsync(done.FinalPath));
        Assert.Contains(rig.Server.RangeRequests, r => r == $"bytes={before}-");   // resumed, not restarted
        Assert.Equal("sid=2", rig.Server.Cookies[^1]);
    }

    [Fact]
    public async Task A_link_to_a_different_file_is_refused_and_nothing_changes()
    {
        var (rig, item) = await BrokenHalfWayAsync();
        await using var _ = rig;
        using var other = new TestServer(123_456);
        var oldUrl = rig.Manager.Get(item.Id).Url;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            rig.Manager.RefreshAddressAsync(item.Id, new Uri(other.BaseUri, "file.bin").AbsoluteUri));
        Assert.Contains("different file", ex.Message);
        Assert.Equal(oldUrl, rig.Manager.Get(item.Id).Url);
        Assert.Equal(DownloadStatus.Failed, rig.Manager.Get(item.Id).Status);
    }

    [Fact]
    public async Task Re_clicking_the_link_in_the_browser_refreshes_the_waiting_download()
    {
        var (rig, item) = await BrokenHalfWayAsync();
        await using var _ = rig;
        rig.Server.FailStatusTimes = 0;
        var handler = new IpcCommandHandler(rig.Manager, new DownloadManagerOptions { DefaultDirectory = rig.OutDir });
        rig.Manager.BeginAddressRefresh(item.Id);

        var count = rig.Manager.Items.Count;
        var newUrl = new Uri(rig.Server.BaseUri, "file.bin?token=new").AbsoluteUri;
        var reply = IpcTestUtil.Parse(await handler.HandleAsync(IpcTestUtil.Req("add_download",
            new { url = newUrl, fileName = "file.bin", source = "browser", cookieHeader = "sid=9" })));

        Assert.True(reply.GetProperty("data").GetProperty("refreshed").GetBoolean());
        Assert.Equal(item.Id.ToString("D"), reply.GetProperty("data").GetProperty("id").GetString());
        Assert.Equal(count, rig.Manager.Items.Count);                    // no second download
        Assert.False(rig.Manager.IsAwaitingAddress(item.Id));
        await rig.Manager.WaitAsync(item.Id);
        Assert.Equal(DownloadStatus.Completed, rig.Manager.Get(item.Id).Status);
    }

    [Fact]
    public async Task Waiting_for_a_new_address_expires_and_needs_a_matching_name()
    {
        var (rig, item) = await BrokenHalfWayAsync();
        await using var _ = rig;
        var t0 = DateTimeOffset.UtcNow;
        rig.Manager.BeginAddressRefresh(item.Id, t0);
        var url = new Uri(rig.Server.BaseUri, "file.bin?x=1");

        Assert.Null(rig.Manager.FindAwaitingAddress("other.zip", new Uri(rig.Server.BaseUri, "other.zip"), t0));
        Assert.Equal(item.Id, rig.Manager.FindAwaitingAddress("FILE.BIN", url, t0)!.Id);        // case-insensitive
        Assert.Equal(item.Id, rig.Manager.FindAwaitingAddress(null, url, t0)!.Id);              // name from the URL
        Assert.Null(rig.Manager.FindAwaitingAddress("file.bin", url, t0 + DownloadManagerService.AddressRefreshWindow + TimeSpan.FromSeconds(1)));
        Assert.False(rig.Manager.IsAwaitingAddress(item.Id));
    }

    [Fact]
    public async Task Finished_and_video_page_downloads_cannot_get_a_new_address()
    {
        await using var rig = new Rig(10_000);
        await rig.Manager.InitializeAsync();
        var done = await rig.Manager.AddAsync(rig.Url);
        await rig.Manager.WaitAsync(done.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Manager.RefreshAddressAsync(done.Id, rig.Url));

        var video = await rig.Manager.AddAsync("https://videos.example.com/watch/1", mediaFormat: "best", startNow: false);
        Assert.Throws<InvalidOperationException>(() => rig.Manager.BeginAddressRefresh(video.Id));
    }
}
