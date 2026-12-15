namespace DownloadManager.Core;

/// <summary>Basic media metadata used by the Stream Clipper.</summary>
public sealed record MediaClipSource(string Path, TimeSpan Duration, bool HasVideo, bool HasAudio);

public sealed record MediaClipRequest(
    string InputPath,
    string OutputPath,
    TimeSpan Start,
    TimeSpan End,
    bool FrameAccurate = false);

public sealed record MediaClipProgress(TimeSpan Processed, TimeSpan SelectedDuration, double? Percent);

public interface IMediaClipService
{
    Task<MediaClipSource> ProbeAsync(string inputPath, CancellationToken ct = default);
    Task ClipAsync(MediaClipRequest request, IProgress<MediaClipProgress>? progress = null, CancellationToken ct = default);
}

public sealed record LiveRecordingProgress(TimeSpan Elapsed, long? BytesWritten);
public sealed record LiveClipMarker(TimeSpan Position, string Label);

public interface ILiveStreamRecorder
{
    Task<ILiveStreamRecordingSession> StartAsync(
        Uri streamUri, string outputPath,
        IProgress<LiveRecordingProgress>? progress = null,
        CancellationToken ct = default);
}

public interface ILiveStreamRecordingSession : IAsyncDisposable
{
    IReadOnlyList<LiveClipMarker> Markers { get; }
    LiveClipMarker AddMarker(string? label = null);
    Task StopAsync(CancellationToken ct = default);
}
