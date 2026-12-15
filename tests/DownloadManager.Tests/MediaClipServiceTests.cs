using DownloadManager.Core;
using DownloadManager.Networking;

namespace DownloadManager.Tests;

public sealed class MediaClipServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "VexrinClipTests-" + Guid.NewGuid().ToString("N"));
    private readonly ToolManager _tools;
    private readonly FfmpegMediaClipService _clips;
    private readonly FfmpegLiveStreamRecorder _recorder;

    public MediaClipServiceTests()
    {
        Directory.CreateDirectory(_directory);
        _tools = new ToolManager(new HttpClient(), Path.Combine(_directory, "tools"));
        _clips = new FfmpegMediaClipService(_tools);
        _recorder = new FfmpegLiveStreamRecorder(_tools);
    }

    [Fact]
    public async Task ClipAsync_RefusesToOverwriteSource()
    {
        var input = Path.Combine(_directory, "source.mp4");
        await File.WriteAllTextAsync(input, "placeholder");

        await Assert.ThrowsAsync<ArgumentException>(() => _clips.ClipAsync(
            new MediaClipRequest(input, input, TimeSpan.Zero, TimeSpan.FromSeconds(1))));
    }

    [Fact]
    public async Task ClipAsync_RequiresEndAfterStart()
    {
        var input = Path.Combine(_directory, "source.mp4");
        await File.WriteAllTextAsync(input, "placeholder");

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _clips.ClipAsync(
            new MediaClipRequest(input, Path.Combine(_directory, "clip.mp4"),
                TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1))));
    }

    [Fact]
    public async Task ProbeAsync_ReportsMissingMediaTools()
    {
        var input = Path.Combine(_directory, "source.mp4");
        await File.WriteAllTextAsync(input, "placeholder");

        await Assert.ThrowsAsync<MediaToolsNotReadyException>(() => _clips.ProbeAsync(input));
    }

    [Fact]
    public async Task LiveRecorder_RejectsNonHttpSchemes()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _recorder.StartAsync(
            new Uri("ftp://example.invalid/live.m3u8"),
            Path.Combine(_directory, "recording.mp4")));
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
