using DownloadManager.Core;
using DownloadManager.Core.Ipc;
using DownloadManager.NativeHost;

namespace DownloadManager.Tests;

public class ProbeIpcTests
{
    private static IpcCommandHandler Handler(Rig rig, Func<ProbeMediaRequest, CancellationToken, Task<MediaProbeResult>>? probe) =>
        new(rig.Manager, new DownloadManagerOptions { DefaultDirectory = rig.OutDir }, probeMedia: probe);

    [Fact]
    public async Task Probe_returns_qualities_and_passes_the_browser_context()
    {
        await using var rig = new Rig(10);
        await rig.Manager.InitializeAsync();
        ProbeMediaRequest? seen = null;
        var handler = Handler(rig, (p, _) =>
        {
            seen = p;
            return Task.FromResult(new MediaProbeResult("Clip", 61, [new("720", "720p", 123), new("audio-mp3", "Audio only (MP3)", null)]));
        });

        var reply = IpcTestUtil.Parse(await handler.HandleAsync(IpcTestUtil.Req("probe_media",
            new { url = "https://videos.example.com/watch/1", cookieHeader = "sid=1", userAgent = "UA", referrer = "https://videos.example.com/" })));

        Assert.True(reply.GetProperty("ok").GetBoolean());
        var data = reply.GetProperty("data");
        Assert.Equal("Clip", data.GetProperty("title").GetString());
        Assert.Equal("720", data.GetProperty("qualities")[0].GetProperty("id").GetString());
        Assert.Equal(123, data.GetProperty("qualities")[0].GetProperty("bytes").GetInt64());
        Assert.Equal("sid=1", seen!.CookieHeader);
        Assert.Equal("UA", seen.UserAgent);
    }

    [Fact]
    public async Task Probe_reports_tool_setup_and_failures_with_their_own_codes()
    {
        await using var rig = new Rig(10);
        await rig.Manager.InitializeAsync();
        var installing = Handler(rig, (_, _) => throw new MediaToolsNotReadyException("setting up"));
        Assert.Equal("tools_installing", IpcTestUtil.ErrorCode(await installing.HandleAsync(IpcTestUtil.Req("probe_media", new { url = "https://v.example/1" }))));

        var failing = Handler(rig, (_, _) => throw new DownloadException("No downloadable video was found on this page."));
        Assert.Equal("probe_failed", IpcTestUtil.ErrorCode(await failing.HandleAsync(IpcTestUtil.Req("probe_media", new { url = "https://v.example/1" }))));

        Assert.Equal("not_supported", IpcTestUtil.ErrorCode(await Handler(rig, null).HandleAsync(IpcTestUtil.Req("probe_media", new { url = "https://v.example/1" }))));
    }

    [Fact]
    public async Task Host_rejects_bad_probe_payloads_before_contacting_the_app()
    {
        var host = new HostMessageProcessor(new AppForwarder("Vexrin.Test." + Guid.NewGuid().ToString("N"), appPath: null));
        Assert.Equal("invalid_url", IpcTestUtil.ErrorCode(await host.ProcessAsync(IpcTestUtil.Req("probe_media", new { url = "file:///C:/x" }))));
        Assert.Equal("field_not_allowed", IpcTestUtil.ErrorCode(await host.ProcessAsync(IpcTestUtil.Req("probe_media", new { url = "https://v.example/1", media = "best" }))));
    }
}
