namespace DownloadManager.Core;

public readonly record struct DownloadProgress(long DownloadedBytes, long TotalBytes, double BytesPerSecond);

/// <summary>
/// Performs one download attempt. Mutates <paramref name="item"/> (metadata, byte counters, file name).
/// Throws on failure; throws OperationCanceledException when cancelled. Leaves partial data on disk
/// so a later call can resume.
/// </summary>
public interface IDownloadEngine
{
    Task RunAsync(DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct);
}

public interface IDownloadRepository
{
    Task InitializeAsync(CancellationToken ct = default);
    Task SaveAsync(DownloadItem item, CancellationToken ct = default);
    Task<DownloadItem?> GetAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<DownloadItem>> ListAsync(CancellationToken ct = default);
    Task DeleteAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<QueueInfo>> ListQueuesAsync(CancellationToken ct = default);
    Task SaveQueueAsync(QueueInfo queue, CancellationToken ct = default);
    Task DeleteQueueAsync(string name, CancellationToken ct = default);

    Task<string?> GetSettingAsync(string key, CancellationToken ct = default);
    Task SetSettingAsync(string key, string value, CancellationToken ct = default);
}

/// <summary>Synchronous IProgress (the BCL Progress&lt;T&gt; posts to a SynchronizationContext).</summary>
public sealed class InlineProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;
    public InlineProgress(Action<T> handler) => _handler = handler;
    public void Report(T value) => _handler(value);
}

public sealed class DownloadException : Exception
{
    public System.Net.HttpStatusCode? StatusCode { get; }
    /// <summary>True for failures worth retrying automatically (timeouts, 429/5xx, truncated transfers).</summary>
    public bool IsTransient { get; init; }
    /// <summary>The server's Retry-After, when it sent one.</summary>
    public TimeSpan? RetryAfter { get; init; }

    public DownloadException(string message, System.Net.HttpStatusCode? statusCode = null, Exception? inner = null)
        : base(message, inner) => StatusCode = statusCode;
}

/// <summary>The video tools (yt-dlp, ffmpeg) are still being installed; the request can be repeated shortly.</summary>
public sealed class MediaToolsNotReadyException : Exception
{
    public MediaToolsNotReadyException(string message) : base(message) { }
}

/// <summary>Engines that can tell how big the file behind a link is, without downloading it.</summary>
public interface IAddressProbe
{
    /// <summary>
    /// Total size of the file at <paramref name="url"/>, requested with the browser context of <paramref name="context"/>.
    /// Null when the server does not say. Throws <see cref="DownloadException"/> when the link does not work.
    /// </summary>
    Task<long?> GetTotalSizeAsync(DownloadItem context, Uri url, CancellationToken ct);
}
