using System.Diagnostics;

namespace DownloadManager.Core;

/// <summary>Live-tunable engine settings. The engine reads them at the start of each run.</summary>
public sealed class EngineOptions
{
    /// <summary>Connections per download. 1 = single stream (the safe default for the bare engine).</summary>
    public int MaxConnections { get; set; } = 1;
    /// <summary>Files smaller than 2x this are never split.</summary>
    public long MinSegmentBytes { get; set; } = 1024 * 1024;
    /// <summary>Quick in-engine retries per segment for dropped connections before the whole attempt fails.</summary>
    public int SegmentRetries { get; set; } = 3;
    /// <summary>
    /// When set, finished files whose destination is exactly this folder are filed into a sub-folder named after
    /// their category (Video, Music, ...). Downloads with any other destination are left where they are.
    /// </summary>
    public string? CategoryRoot { get; set; }
    /// <summary>
    /// A connection that sends no data for this long is treated as dropped and retried (resuming where it stopped).
    /// Without it a stalled server could leave a download "running" forever.
    /// </summary>
    public TimeSpan StallTimeout { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>How long to wait for a server to start answering a request.</summary>
    public TimeSpan HeaderTimeout { get; set; } = TimeSpan.FromSeconds(60);
    /// <summary>YouTube downloads: embed the title/description, chapters and cover art in the finished file.</summary>
    public bool EmbedMediaExtras { get; set; } = true;
    /// <summary>
    /// Experimental. Split large files into many small chunks pulled by a pool of MaxConnections workers, so a
    /// connection that finishes early grabs the next chunk instead of idling while the slowest piece finishes.
    /// Off keeps the classic one-segment-per-connection behaviour.
    /// </summary>
    public bool DynamicSegmentation { get; set; }
}

/// <summary>
/// Shared token-bucket speed limiter (all downloads and segments draw from one budget).
/// Each caller books its bytes and sleeps off any resulting debt, so the aggregate rate converges to the limit.
/// </summary>
public sealed class SpeedLimiter
{
    private readonly object _lock = new();
    private long _bytesPerSecond;
    private double _available;
    private long _lastTimestamp = Stopwatch.GetTimestamp();

    /// <summary>0 = unlimited. Can be changed while downloads are running.</summary>
    public long BytesPerSecond
    {
        get { lock (_lock) return _bytesPerSecond; }
        set { lock (_lock) { _bytesPerSecond = Math.Max(0, value); _available = 0; _lastTimestamp = Stopwatch.GetTimestamp(); } }
    }

    public async ValueTask WaitAsync(int bytes, CancellationToken ct)
    {
        double waitSeconds;
        lock (_lock)
        {
            var rate = _bytesPerSecond;
            if (rate <= 0) return;

            var now = Stopwatch.GetTimestamp();
            var elapsed = (now - _lastTimestamp) / (double)Stopwatch.Frequency;
            _lastTimestamp = now;
            _available = Math.Min(_available + elapsed * rate, rate * 0.25); // at most 250 ms burst
            _available -= bytes;
            waitSeconds = _available < 0 ? -_available / rate : 0;
        }

        if (waitSeconds > 0.001)
            await Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct).ConfigureAwait(false);
    }
}
