using System.Runtime.Versioning;
using DownloadManager.Core;
using DownloadManager.Core.Ipc;

namespace DownloadManager.Tests;

/// <summary>IDM-style handling of links that were already downloaded.</summary>
[SupportedOSPlatform("windows")]
public class DuplicateTests
{
    [Fact]
    public async Task Finished_download_is_found_while_its_file_exists()
    {
        await using var rig = new Rig(200_000);
        await rig.Manager.InitializeAsync();
        Assert.Null(rig.Manager.FindCompleted(rig.Url));

        var item = await rig.Manager.AddAsync(rig.Url);
        await rig.Manager.WaitAsync(item.Id);
        Assert.Equal(DownloadStatus.Completed, rig.Manager.Get(item.Id).Status);

        Assert.Equal(item.Id, rig.Manager.FindCompleted(rig.Url)!.Id);
        Assert.Null(rig.Manager.FindCompleted(rig.Url + "?other=1"));   // a different link
        Assert.Null(rig.Manager.FindCompleted("not a url"));

        File.Delete(rig.Manager.Get(item.Id).FinalPath);                   // user deleted the file
        Assert.Null(rig.Manager.FindCompleted(rig.Url));
    }

    [Fact]
    public async Task Browser_hand_off_says_when_a_file_was_downloaded_before_and_still_downloads_it()
    {
        await using var rig = new Rig(200_000);
        await rig.Manager.InitializeAsync();
        var handler = new IpcCommandHandler(rig.Manager, new DownloadManagerOptions { DefaultDirectory = rig.OutDir });

        var first = IpcTestUtil.Parse(await handler.HandleAsync(IpcTestUtil.Req("add_download", new { url = rig.Url })));
        Assert.False(first.GetProperty("data").GetProperty("downloadedBefore").GetBoolean());
        await rig.Manager.WaitAsync(Guid.Parse(first.GetProperty("data").GetProperty("id").GetString()!));

        var again = IpcTestUtil.Parse(await handler.HandleAsync(IpcTestUtil.Req("add_download", new { url = rig.Url })));
        Assert.True(again.GetProperty("ok").GetBoolean());
        Assert.True(again.GetProperty("data").GetProperty("downloadedBefore").GetBoolean());
        Assert.False(again.GetProperty("data").GetProperty("duplicate").GetBoolean());
        var secondId = Guid.Parse(again.GetProperty("data").GetProperty("id").GetString()!);
        await rig.Manager.WaitAsync(secondId);

        // the earlier file is kept; the new one is a numbered copy
        var files = Directory.GetFiles(rig.OutDir).Select(Path.GetFileName).OrderBy(n => n).ToList();
        Assert.Equal(2, files.Count);
        Assert.NotEqual(rig.Manager.Get(secondId).FinalPath, Path.Combine(rig.OutDir, "file.bin"));
    }
}
