using System.Collections.Concurrent;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using DownloadManager.Core.Torrents;

namespace DownloadManager.Core;

/// <summary>
/// Orchestrates downloads: owns item and queue state, persists it, runs the engine for each active item,
/// retries transient failures with backoff and keeps queues progressing automatically.
/// Independent of any UI. Events are raised on background threads.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DownloadManagerService : IAsyncDisposable
{
    private enum StopReason { None = 0, Pause = 1, Cancel = 2 }

    private sealed class RunningDownload
    {
        public CancellationTokenSource Cts { get; } = new();
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile StopReason Reason;
    }

    private readonly IDownloadRepository _repo;
    private readonly IDownloadEngine _engine;
    private readonly DownloadManagerOptions _options;
    private readonly IFileScanner _scanner;
    private readonly ILogger _log;
    private readonly ConcurrentDictionary<Guid, DownloadItem> _items = new();
    private readonly ConcurrentDictionary<Guid, RunningDownload> _running = new();
    private readonly ConcurrentDictionary<string, QueueInfo> _queues = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private volatile bool _disposed;

    public event EventHandler<DownloadChangedEventArgs>? Changed;
    public event EventHandler<Guid>? Removed;

    private ITorrentBackend? _torrents;

    /// <summary>The torrent engine (set once at start-up). Without it torrents cannot be added.</summary>
    public ITorrentBackend? Torrents
    {
        get => _torrents;
        set
        {
            if (_torrents is not null) _torrents.StateChanged -= OnTorrentStateChanged;
            _torrents = value;
            if (value is not null) value.StateChanged += OnTorrentStateChanged;
        }
    }

    private void OnTorrentStateChanged(object? sender, DownloadItem item)
    {
        if (!_items.ContainsKey(item.Id)) return;
        _ = SafeSaveAsync(item);
        Raise(item);
    }

    public DownloadManagerService(
        IDownloadRepository repo,
        IDownloadEngine engine,
        DownloadManagerOptions options,
        ILogger<DownloadManagerService>? logger = null,
        IFileScanner? scanner = null)
    {
        _repo = repo;
        _engine = engine;
        _options = options;
        _scanner = scanner ?? new NullFileScanner();
        _log = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>The antivirus backend used to scan finished files (so the UI can show or hide the feature).</summary>
    public IFileScanner Scanner => _scanner;

    public IReadOnlyList<DownloadItem> Items => _items.Values.OrderBy(i => i.CreatedAt).ToList();

    public IReadOnlyList<QueueInfo> Queues =>
        _queues.Values.OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public DownloadItem Get(Guid id) =>
        _items.TryGetValue(id, out var item) ? item : throw new KeyNotFoundException($"Download {id} not found.");

    /// <summary>
    /// The newest finished download of this link whose file is still on disk, or null. YouTube links are compared by
    /// video id, so a watch link and a youtu.be link of the same video match.
    /// </summary>
    public DownloadItem? FindCompleted(string url)
    {
        if (!UrlValidator.TryParse(url, out var uri, out _)) return null;
        var key = VideoSites.TryGetVideoId(uri, out var videoId) ? VideoSites.CanonicalUrl(videoId) : uri.AbsoluteUri;
        return _items.Values
            .Where(i => i.Status == DownloadStatus.Completed && string.Equals(i.Url, key, StringComparison.Ordinal))
            .OrderByDescending(i => i.CompletedAt ?? i.CreatedAt)
            .FirstOrDefault(i => File.Exists(i.FinalPath));
    }

    public QueueInfo GetQueue(string name) =>
        _queues.TryGetValue(name, out var q) ? q : throw new KeyNotFoundException($"Queue '{name}' not found.");

    // ------------------------------------------------------------------
    // Startup
    // ------------------------------------------------------------------

    /// <summary>Loads persisted state. Anything that was mid-transfer when the app died becomes Paused.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await _repo.InitializeAsync(ct).ConfigureAwait(false);

        foreach (var queue in await _repo.ListQueuesAsync(ct).ConfigureAwait(false)) _queues[queue.Name] = queue;
        if (!_queues.ContainsKey(QueueInfo.MainName))
        {
            var main = new QueueInfo();
            await _repo.SaveQueueAsync(main, ct).ConfigureAwait(false);
            _queues[main.Name] = main;
        }

        foreach (var item in await _repo.ListAsync(ct).ConfigureAwait(false))
        {
            var dirty = false;

            // A download can be interrupted between the final file move and the
            // database write. Treat an existing valid final file as completed
            // instead of downloading it again on the next launch.
            if (!item.IsTorrent && item.Status != DownloadStatus.Completed && File.Exists(item.FinalPath))
            {
                try
                {
                    var length = new FileInfo(item.FinalPath).Length;
                    if (item.TotalBytes > 0 && length == item.TotalBytes)
                    {
                        item.Status = DownloadStatus.Completed;
                        item.DownloadedBytes = length;
                        item.CompletedAt ??= File.GetLastWriteTimeUtc(item.FinalPath);
                        item.ErrorMessage = null;
                        dirty = true;
                        _log.LogInformation("Recovered completed file for download {Id}", item.Id);
                    }
                }
                catch (IOException ex)
                {
                    _log.LogDebug(ex, "Could not inspect final file for recovered download {Id}", item.Id);
                }
            }

            if (item.Status == DownloadStatus.Downloading)
            {
                item.Status = DownloadStatus.Paused;
                item.ErrorMessage = null;
                dirty = true;
                _log.LogInformation("Recovered interrupted download {Id} as Paused", item.Id);
            }

            // A stale database record may point at a missing partial file. Keep
            // the item resumable, but reset byte bookkeeping so the engine does
            // not trust offsets that no longer exist.
            if (!item.IsTorrent && item.Status is DownloadStatus.Paused or DownloadStatus.Failed &&
                item.DownloadedBytes > 0 && !HasPartialData(item))
            {
                item.DownloadedBytes = 0;
                item.TotalBytes = -1;
                item.AcceptsRanges = false;
                item.ETag = null;
                item.LastModified = null;
                item.SegmentCount = 0;
                dirty = true;
                _log.LogInformation("Reset stale partial state for download {Id}", item.Id);
            }

            if (!_queues.ContainsKey(item.QueueName))
            {
                item.QueueName = QueueInfo.MainName;
                dirty = true;
            }

            if (dirty) await _repo.SaveAsync(item, ct).ConfigureAwait(false);
            _items[item.Id] = item;
        }

        // Scheduled queues are started or stopped by the scheduler; the rest resume waiting items now.
        foreach (var queue in _queues.Values.Where(q => !q.ScheduleEnabled).ToList())
            await PumpAsync(queue.Name).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------
    // Downloads
    // ------------------------------------------------------------------

    public async Task<DownloadItem> AddAsync(
        string url,
        string? destinationDirectory = null,
        string? fileName = null,
        bool startNow = true,
        CancellationToken ct = default,
        string? queueName = null,
        string? referrer = null,
        string? mediaFormat = null,
        string? browserCookieHeader = null,
        string? browserUserAgent = null,
        string? browserMime = null)
    {

        if (!UrlValidator.TryParse(url, out var uri, out var error))
            throw new ArgumentException(error, nameof(url));

        // Video pages are not files: they go to the media engine (yt-dlp) with a quality choice. YouTube links always
        // do; any other page does when a format is given (a site player that streams HLS/DASH or plays a blob: URL).
        string? media = null;
        string? placeholder = null;
        if (VideoSites.TryGetVideoId(uri, out var videoId))
        {
            media = MediaFormats.IsValid(mediaFormat) ? mediaFormat : MediaFormats.Best;
            uri = new Uri(VideoSites.CanonicalUrl(videoId));
            placeholder = MediaFormats.YouTubePlaceholderPrefix + videoId;
        }
        else if (!string.IsNullOrEmpty(mediaFormat))
        {
            if (!MediaFormats.IsValid(mediaFormat))
                throw new ArgumentException("Unknown video or audio format.", nameof(mediaFormat));
            media = mediaFormat;
            placeholder = MediaFormats.PagePlaceholderPrefix + FileNameHelper.Sanitize(uri.Host);
        }

        var dir = string.IsNullOrWhiteSpace(destinationDirectory) ? _options.DefaultDirectory : destinationDirectory;
        if (!Path.IsPathFullyQualified(dir))
            throw new ArgumentException("Destination directory must be an absolute path.", nameof(destinationDirectory));

        var queue = string.IsNullOrWhiteSpace(queueName) ? QueueInfo.MainName : queueName;
        if (!_queues.TryGetValue(queue, out var queueInfo))
            throw new ArgumentException($"Unknown queue '{queue}'.", nameof(queueName));

        var id = Guid.NewGuid();
        var locked = media is null && !string.IsNullOrWhiteSpace(fileName);
        var item = new DownloadItem
        {
            Id = id,
            Url = uri.AbsoluteUri,
            FileName = locked ? FileNameHelper.Sanitize(fileName)
                : media is not null ? $"{placeholder}.{MediaFormats.Find(media)!.Extension}"
                : FileNameHelper.FromUrl(uri),
            FileNameLocked = locked,
            DestinationDirectory = Path.GetFullPath(dir),
            TempPath = NewTempPath(id, dir),
            Status = DownloadStatus.Queued,
            QueueName = queueInfo.Name,
            Referrer = UrlValidator.TryParse(referrer, out var refUri, out _) ? refUri.AbsoluteUri : null,
            MediaFormat = media,
            BrowserCookieHeader = browserCookieHeader,
            BrowserUserAgent = browserUserAgent,
            BrowserMime = browserMime,
        };

        await _repo.SaveAsync(item, ct).ConfigureAwait(false);
        _items[id] = item;
        Raise(item);

        if (startNow) await PumpAsync(item.QueueName).ConfigureAwait(false);
        return item;
    }

    /// <summary>
    /// Adds a BitTorrent download. With a <paramref name="preview"/> the file list is known and
    /// <paramref name="skippedFiles"/> are left out; with only a <paramref name="magnet"/> everything is downloaded once
    /// peers have sent the file list. The same torrent is never added twice: the existing download is returned.
    /// </summary>
    public async Task<(DownloadItem Item, bool Existing)> AddTorrentAsync(
        TorrentPreview? preview,
        MagnetInfo? magnet = null,
        IReadOnlyCollection<int>? skippedFiles = null,
        string? destinationDirectory = null,
        string? queueName = null,
        bool startNow = true,
        CancellationToken ct = default)
    {
        if (_torrents is null) throw new InvalidOperationException("Torrent downloads are not available.");
        if (preview is null && magnet is null) throw new ArgumentException("A torrent or a magnet link is required.");

        var hash = preview?.InfoHash ?? magnet!.InfoHash;
        if (FindTorrent(hash) is { } existing) return (existing, true);

        var dir = string.IsNullOrWhiteSpace(destinationDirectory) ? _options.DefaultDirectory : destinationDirectory;
        if (!Path.IsPathFullyQualified(dir))
            throw new ArgumentException("Destination directory must be an absolute path.", nameof(destinationDirectory));
        var queue = string.IsNullOrWhiteSpace(queueName) ? QueueInfo.MainName : queueName;
        if (!_queues.TryGetValue(queue, out var queueInfo))
            throw new ArgumentException($"Unknown queue '{queue}'.", nameof(queueName));

        var skipped = preview is null ? new List<int>()
            : (skippedFiles ?? []).Where(i => i >= 0 && i < preview.Files.Count).Distinct().Order().ToList();
        if (preview is not null && skipped.Count == preview.Files.Count)
            throw new ArgumentException("Choose at least one file to download.", nameof(skippedFiles));

        var name = preview?.Name ?? magnet!.Name ?? hash;
        var item = new DownloadItem
        {
            Url = magnet?.Canonical ?? new MagnetInfo(hash, preview!.Name, preview.Trackers.Take(10).ToList(), "").Canonical,
            FileName = FileNameHelper.Sanitize(name),
            FileNameLocked = true,
            DestinationDirectory = Path.GetFullPath(dir),
            TempPath = "",
            Status = DownloadStatus.Queued,
            QueueName = queueInfo.Name,
            TotalBytes = preview is null ? -1
                : preview.Files.Where(f => !skipped.Contains(f.Index)).Sum(f => f.Length),
            Torrent = new TorrentState
            {
                InfoHash = hash,
                MetadataPath = preview?.MetadataPath,
                SkippedFiles = skipped,
                IsPrivate = preview?.IsPrivate ?? false,
            },
        };

        await _repo.SaveAsync(item, ct).ConfigureAwait(false);
        _items[item.Id] = item;
        Raise(item);
        if (startNow) await PumpAsync(item.QueueName).ConfigureAwait(false);
        return (item, false);
    }

    /// <summary>The download of the torrent with this info hash, or null.</summary>
    public DownloadItem? FindTorrent(string infoHash) =>
        _items.Values.FirstOrDefault(i => string.Equals(i.Torrent?.InfoHash, infoHash, StringComparison.OrdinalIgnoreCase));

    /// <summary>Changes which files of a torrent are downloaded (the size shown follows).</summary>
    public async Task SetTorrentFilesAsync(Guid id, IReadOnlyCollection<int> skipped, long totalSelectedBytes)
    {
        var item = Get(id);
        if (item.Torrent is null || _torrents is null) throw new InvalidOperationException("This is not a torrent download.");
        await _torrents.SetSkippedFilesAsync(item, skipped).ConfigureAwait(false);
        item.Torrent.SkippedFiles = skipped.Distinct().Order().ToList();
        if (totalSelectedBytes >= 0) item.TotalBytes = totalSelectedBytes;
        // Choosing more files of a finished torrent makes it a download again.
        if (item.Status == DownloadStatus.Completed && item.DownloadedBytes < item.TotalBytes)
        {
            item.Status = DownloadStatus.Queued;
            item.CompletedAt = null;
            await _torrents.StopSeedingAsync(item).ConfigureAwait(false);
            await SafeSaveAsync(item).ConfigureAwait(false);
            Raise(item);
            await PumpAsync(item.QueueName).ConfigureAwait(false);
            return;
        }
        await SafeSaveAsync(item).ConfigureAwait(false);
        Raise(item);
    }

    /// <summary>Writes every torrent's state (upload totals, seeding time) to the database. Used when the app closes.</summary>
    public async Task SaveTorrentsAsync()
    {
        foreach (var item in _items.Values.Where(i => i.IsTorrent).ToList())
            await SafeSaveAsync(item).ConfigureAwait(false);
    }

    /// <summary>Starts or stops uploading a finished torrent to other peers.</summary>
    public async Task SetSeedingAsync(Guid id, bool seed)
    {
        var item = Get(id);
        if (item.Torrent is null || _torrents is null) throw new InvalidOperationException("This is not a torrent download.");
        if (item.Status != DownloadStatus.Completed) throw new InvalidOperationException("Only finished torrents can seed.");
        item.Torrent.SeedingStopped = !seed;
        if (seed) await _torrents.StartSeedingAsync(item).ConfigureAwait(false);
        else await _torrents.StopSeedingAsync(item).ConfigureAwait(false);
        await SafeSaveAsync(item).ConfigureAwait(false);
        Raise(item);
    }

    private string NewTempPath(Guid id, string destinationDirectory)
    {
        var root = _options.PartialFilesInDestination
            ? Path.Combine(Path.GetFullPath(destinationDirectory), ".fetchly-partial")
            : Path.GetFullPath(_options.TempDirectory);
        return Path.Combine(root, id.ToString("N") + ".part");
    }

    /// <summary>
    /// Starts or resumes a download through its queue. If the queue is stopped or full,
    /// the item remains Queued and the queue will start it when a slot becomes available.
    /// This keeps manual Resume from bypassing the queue's concurrency limit.
    /// </summary>
    public async Task StartAsync(Guid id, CancellationToken ct = default)
    {
        var item = Get(id);
        if (item.Status == DownloadStatus.Completed)
            throw new InvalidOperationException("Download is already completed.");

        var queue = GetQueue(item.QueueName);
        if (!queue.IsRunning)
        {
            if (item.Status != DownloadStatus.Queued)
            {
                item.Status = DownloadStatus.Queued;
                item.ErrorMessage = null;
                await SafeSaveAsync(item).ConfigureAwait(false);
                Raise(item);
            }
            return;
        }

        // Reserve and check the queue limit atomically. PumpAsync uses the same
        // _running reservation model, so manual Resume cannot race it and exceed
        // MaxConcurrent.
        RunningDownload? run = null;
        lock (_gate)
        {
            if (_running.ContainsKey(item.Id)) return;

            var active = _items.Values.Count(i =>
                string.Equals(i.QueueName, queue.Name, StringComparison.OrdinalIgnoreCase) &&
                _running.ContainsKey(i.Id));

            if (active < queue.MaxConcurrent)
            {
                run = new RunningDownload();
                _running[item.Id] = run;
            }
        }

        if (run is null)
        {
            if (item.Status != DownloadStatus.Queued)
            {
                item.Status = DownloadStatus.Queued;
                item.ErrorMessage = null;
                await SafeSaveAsync(item).ConfigureAwait(false);
                Raise(item);
            }
            return;
        }

        await LaunchAsync(item, run, ct).ConfigureAwait(false);
    }

    public async Task PauseAsync(Guid id)
    {
        var item = Get(id);
        if (_running.TryGetValue(id, out var run))
        {
            if (run.Reason != StopReason.Cancel) run.Reason = StopReason.Pause;
            SafeCancel(run);
            await run.Done.Task.ConfigureAwait(false);
            return;
        }

        if (item.Status == DownloadStatus.Queued)
        {
            item.Status = DownloadStatus.Paused;
            await SafeSaveAsync(item).ConfigureAwait(false);
            Raise(item);
        }
    }

    /// <summary>Stops the transfer, deletes partial data and resets progress.</summary>
    public async Task CancelAsync(Guid id)
    {
        var item = Get(id);
        if (_running.TryGetValue(id, out var run))
        {
            run.Reason = StopReason.Cancel;
            SafeCancel(run);
            await run.Done.Task.ConfigureAwait(false);
            return;
        }

        if (item.Status is DownloadStatus.Completed or DownloadStatus.Cancelled) return;

        await DeletePartialDataAsync(item).ConfigureAwait(false);
        ResetProgress(item);
        item.Status = DownloadStatus.Cancelled;
        await SafeSaveAsync(item).ConfigureAwait(false);
        Raise(item);
    }

    // ------------------------------------------------------------------
    // Refresh download address (IDM-style): links that expired get a new address, the downloaded part is kept.
    // ------------------------------------------------------------------

    public static readonly TimeSpan AddressRefreshWindow = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _awaitingAddress = new();

    /// <summary>
    /// Gives a download a new link (for example after a signed link expired) and resumes it from where it stopped.
    /// The new link must be the same file: when the size is known, a different size is refused.
    /// </summary>
    public async Task<DownloadItem> RefreshAddressAsync(
        Guid id, string newUrl, string? referrer = null, string? cookieHeader = null, string? userAgent = null,
        bool resume = true, CancellationToken ct = default)
    {
        var item = Get(id);
        if (item.Status == DownloadStatus.Completed)
            throw new InvalidOperationException("This download has already finished.");
        if (item.MediaFormat is not null)
            throw new InvalidOperationException("Video page downloads find their own address. Use Resume instead.");
        if (item.IsTorrent)
            throw new InvalidOperationException("Torrents find their peers themselves. Use Resume instead.");
        if (!UrlValidator.TryParse(newUrl, out var uri, out var error))
            throw new ArgumentException(error, nameof(newUrl));

        if (_running.ContainsKey(id)) await PauseAsync(id).ConfigureAwait(false);

        var context = new DownloadItem
        {
            Url = uri.AbsoluteUri,
            FileName = item.FileName,
            Referrer = UrlValidator.TryParse(referrer, out var refUri, out _) ? refUri.AbsoluteUri : item.Referrer,
            BrowserCookieHeader = cookieHeader ?? item.BrowserCookieHeader,
            BrowserUserAgent = userAgent ?? item.BrowserUserAgent,
        };

        if (item.TotalBytes > 0 && _engine is IAddressProbe probe)
        {
            var size = await probe.GetTotalSizeAsync(context, uri, ct).ConfigureAwait(false);
            if (size is long s && s != item.TotalBytes)
                throw new InvalidOperationException(
                    $"The new link is a different file ({s:N0} bytes; this download is {item.TotalBytes:N0} bytes).");
        }

        item.Url = context.Url;
        item.Referrer = context.Referrer;
        item.BrowserCookieHeader = context.BrowserCookieHeader;
        item.BrowserUserAgent = context.BrowserUserAgent;
        item.ErrorMessage = null;
        _awaitingAddress.TryRemove(id, out _);
        await SafeSaveAsync(item).ConfigureAwait(false);
        Raise(item);
        _log.LogInformation("Download {Id} got a new address ({Url})", id, UrlValidator.Redact(item.Url));

        if (resume) await StartAsync(id, ct).ConfigureAwait(false);
        return item;
    }

    /// <summary>
    /// The next browser download of the same file (same name) within <see cref="AddressRefreshWindow"/> gives this
    /// download its new address instead of starting a new one. Used with "get the link again from the browser".
    /// </summary>
    public void BeginAddressRefresh(Guid id, DateTimeOffset? now = null)
    {
        var item = Get(id);
        if (item.Status == DownloadStatus.Completed || item.MediaFormat is not null || item.IsTorrent)
            throw new InvalidOperationException("Only unfinished file downloads can get a new address.");
        _awaitingAddress[id] = (now ?? DateTimeOffset.UtcNow) + AddressRefreshWindow;
    }

    public bool IsAwaitingAddress(Guid id) => _awaitingAddress.ContainsKey(id);

    /// <summary>A download waiting for a new address whose file name matches this browser download, or null.</summary>
    public DownloadItem? FindAwaitingAddress(string? browserFileName, Uri url, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var names = new[] { browserFileName, FileNameHelper.FromUrl(url) }
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => FileNameHelper.Sanitize(n))
            .ToList();
        foreach (var (id, until) in _awaitingAddress)
        {
            if (until < at) { _awaitingAddress.TryRemove(id, out _); continue; }
            if (!_items.TryGetValue(id, out var item) || item.Status == DownloadStatus.Completed || item.IsTorrent) continue;
            if (names.Any(n => string.Equals(n, item.FileName, StringComparison.OrdinalIgnoreCase))) return item;
        }
        return null;
    }

    /// <summary>Discards partial data and downloads from the beginning.</summary>
    public async Task RestartAsync(Guid id, CancellationToken ct = default)
    {
        var item = Get(id);
        if (item.Status == DownloadStatus.Completed)
            throw new InvalidOperationException("Delete the completed download and add it again to re-download it.");
        await CancelAsync(id).ConfigureAwait(false);
        // A restart is a clean slate, so the partial file can move to the current preferred location.
        if (!item.IsTorrent) item.TempPath = NewTempPath(id, item.DestinationDirectory);
        await StartAsync(id, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(Guid id, bool deleteFile = false, CancellationToken ct = default)
    {
        var item = Get(id);
        if (_running.ContainsKey(id)) await CancelAsync(id).ConfigureAwait(false);

        if (item.IsTorrent)
        {
            // Unfinished torrent data is partial and goes; a finished torrent's files stay unless the user asked.
            if (_torrents is not null)
            {
                try { await _torrents.RemoveAsync(item, deleteFiles: deleteFile || item.Status != DownloadStatus.Completed, forget: true).ConfigureAwait(false); }
                catch (Exception ex) { _log.LogWarning(ex, "Could not remove torrent {Id}", id); }
            }
        }
        else TempFiles.DeleteAll(item.TempPath);
        if (deleteFile && item.Status == DownloadStatus.Completed && !item.IsTorrent)
        {
            try { File.Delete(item.FinalPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Could not delete file for download {Id}", id);
            }
        }

        await _repo.DeleteAsync(id, ct).ConfigureAwait(false);
        _items.TryRemove(id, out _);
        Removed?.Invoke(this, id);
    }

    /// <summary>Completes when the download is no longer running (immediately if it is not).</summary>
    public Task WaitAsync(Guid id) =>
        _running.TryGetValue(id, out var run) ? run.Done.Task : Task.CompletedTask;

    // ------------------------------------------------------------------
    // Queues
    // ------------------------------------------------------------------

    public async Task<QueueInfo> CreateQueueAsync(string name, int maxConcurrent = 3, CancellationToken ct = default)
    {
        name = (name ?? "").Trim();
        if (name.Length is 0 or > 40 || name.Any(char.IsControl))
            throw new ArgumentException("A queue name must be 1 to 40 characters.", nameof(name));

        var queue = new QueueInfo { Name = name, MaxConcurrent = Math.Clamp(maxConcurrent, 1, 10) };
        if (!_queues.TryAdd(name, queue))
            throw new ArgumentException($"A queue named '{name}' already exists.", nameof(name));

        try { await _repo.SaveQueueAsync(queue, ct).ConfigureAwait(false); }
        catch { _queues.TryRemove(name, out _); throw; }
        return queue;
    }

    /// <summary>Persists changes made to a queue object (limits, schedule) and lets it start waiting items.</summary>
    public async Task UpdateQueueAsync(QueueInfo queue, CancellationToken ct = default)
    {
        var existing = GetQueue(queue.Name);
        if (!ReferenceEquals(existing, queue))
        {
            existing.MaxConcurrent = queue.MaxConcurrent;
            existing.IsRunning = queue.IsRunning;
            existing.ScheduleEnabled = queue.ScheduleEnabled;
            existing.StartTime = queue.StartTime;
            existing.StopTime = queue.StopTime;
            existing.Days = queue.Days;
        }
        existing.MaxConcurrent = Math.Clamp(existing.MaxConcurrent, 1, 10);

        await _repo.SaveQueueAsync(existing, ct).ConfigureAwait(false);
        await PumpAsync(existing.Name).ConfigureAwait(false);
    }

    public async Task DeleteQueueAsync(string name, CancellationToken ct = default)
    {
        var queue = GetQueue(name);
        if (string.Equals(queue.Name, QueueInfo.MainName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The Main queue cannot be deleted.");

        foreach (var item in _items.Values.Where(i => string.Equals(i.QueueName, queue.Name, StringComparison.OrdinalIgnoreCase)).ToList())
            await MoveToQueueAsync(item.Id, QueueInfo.MainName, ct).ConfigureAwait(false);

        _queues.TryRemove(queue.Name, out _);
        await _repo.DeleteQueueAsync(queue.Name, ct).ConfigureAwait(false);
    }

    public async Task MoveToQueueAsync(Guid id, string queueName, CancellationToken ct = default)
    {
        var item = Get(id);
        var queue = GetQueue(queueName);
        item.QueueName = queue.Name;
        await _repo.SaveAsync(item, ct).ConfigureAwait(false);
        Raise(item);
        await PumpAsync(queue.Name).ConfigureAwait(false);
    }

    /// <summary>Lets the queue run: waiting items start, up to its concurrency limit, and keep progressing.</summary>
    public async Task StartQueueAsync(string name, CancellationToken ct = default)
    {
        var queue = GetQueue(name);
        queue.IsRunning = true;
        await _repo.SaveQueueAsync(queue, ct).ConfigureAwait(false);
        await PumpAsync(queue.Name).ConfigureAwait(false);
    }

    /// <summary>Pauses the queue: running items stop (progress kept) and wait as Queued until the queue starts again.</summary>
    public async Task StopQueueAsync(string name, CancellationToken ct = default)
    {
        var queue = GetQueue(name);
        queue.IsRunning = false;
        await _repo.SaveQueueAsync(queue, ct).ConfigureAwait(false);

        var running = _items.Values
            .Where(i => string.Equals(i.QueueName, queue.Name, StringComparison.OrdinalIgnoreCase) && _running.ContainsKey(i.Id))
            .ToList();
        foreach (var item in running)
        {
            await PauseAsync(item.Id).ConfigureAwait(false);
            if (item.Status == DownloadStatus.Paused)
            {
                item.Status = DownloadStatus.Queued;
                await SafeSaveAsync(item).ConfigureAwait(false);
                Raise(item);
            }
        }
    }

    /// <summary>Starts waiting items of a running queue until its concurrency limit is reached.</summary>
    public async Task PumpAsync(string queueName)
    {
        if (_disposed) return;

        var launches = new List<(DownloadItem Item, RunningDownload Run)>();
        lock (_gate)
        {
            if (!_queues.TryGetValue(queueName, out var queue) || !queue.IsRunning) return;

            var active = _items.Values.Count(i =>
                string.Equals(i.QueueName, queue.Name, StringComparison.OrdinalIgnoreCase) && _running.ContainsKey(i.Id));
            var free = queue.MaxConcurrent - active;
            if (free <= 0) return;

            var waiting = _items.Values
                .Where(i => i.Status == DownloadStatus.Queued &&
                            string.Equals(i.QueueName, queue.Name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(i => i.CreatedAt);
            foreach (var candidate in waiting)
            {
                if (free <= 0) break;
                if (_running.ContainsKey(candidate.Id)) continue;
                var run = new RunningDownload();
                _running[candidate.Id] = run;
                launches.Add((candidate, run));
                free--;
            }
        }

        foreach (var (item, run) in launches)
        {
            try { await LaunchAsync(item, run, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex) { _log.LogError(ex, "Could not start download {Id}", item.Id); }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        var runs = _running.Values.ToArray();
        foreach (var run in runs)
        {
            if (run.Reason == StopReason.None) run.Reason = StopReason.Pause;
            SafeCancel(run);
        }
        await Task.WhenAll(runs.Select(r => r.Done.Task)).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------

    private bool TryReserve(DownloadItem item, out RunningDownload run)
    {
        lock (_gate)
        {
            if (_running.ContainsKey(item.Id)) { run = null!; return false; }
            run = new RunningDownload();
            _running[item.Id] = run;
            return true;
        }
    }

    private async Task LaunchAsync(DownloadItem item, RunningDownload run, CancellationToken ct)
    {
        try
        {
            if (item.Status == DownloadStatus.Cancelled) ResetProgress(item);
            item.Status = DownloadStatus.Downloading;
            item.ErrorMessage = null;
            item.StatusNote = null;
            item.BytesPerSecond = 0;
            await _repo.SaveAsync(item, ct).ConfigureAwait(false);
        }
        catch
        {
            _running.TryRemove(item.Id, out _);
            run.Cts.Dispose();
            run.Done.TrySetResult();
            throw;
        }

        Raise(item);
        _ = Task.Run(() => RunAsync(item, run));
    }

    private async Task RunAsync(DownloadItem item, RunningDownload run)
    {
        using var persistCts = new CancellationTokenSource();
        var persistLoop = PersistLoopAsync(item, persistCts.Token);

        var progress = new InlineProgress<DownloadProgress>(p =>
        {
            item.BytesPerSecond = p.BytesPerSecond;
            Raise(item);
        });

        try
        {
            var attempt = 0;
            while (true)
            {
                try
                {
                    await _engine.RunAsync(item, progress, run.Cts.Token).ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException &&
                                           attempt < _options.Retry.MaxRetries &&
                                           RetryPolicy.IsRetryable(ex))
                {
                    attempt++;
                    var delay = _options.Retry.GetDelay(attempt, (ex as DownloadException)?.RetryAfter);
                    item.BytesPerSecond = 0;
                    item.StatusNote = $"Retrying in {Math.Ceiling(delay.TotalSeconds)}s (attempt {attempt}/{_options.Retry.MaxRetries})";
                    _log.LogWarning("Download {Id} hit a transient error ({Error}); retry {Attempt}/{Max} in {Delay}",
                        item.Id, ex.GetType().Name, attempt, _options.Retry.MaxRetries, delay);
                    Raise(item);

                    await Task.Delay(delay, run.Cts.Token).ConfigureAwait(false); // cancellation exits via the outer catch
                    item.StatusNote = null;
                    Raise(item);
                }
            }

            item.Status = DownloadStatus.Completed;
            item.CompletedAt = DateTimeOffset.UtcNow;
            item.ErrorMessage = null;
            _log.LogInformation("Download {Id} completed ({Bytes} bytes) from {Url}",
                item.Id, item.DownloadedBytes, UrlValidator.Redact(item.Url));

            await ScanCompletedFileAsync(item).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (run.Cts.IsCancellationRequested)
        {
            if (run.Reason == StopReason.Cancel)
            {
                await DeletePartialDataAsync(item).ConfigureAwait(false);
                ResetProgress(item);
                item.Status = DownloadStatus.Cancelled;
            }
            else
            {
                item.Status = DownloadStatus.Paused;
            }
        }
        catch (Exception ex)
        {
            item.Status = DownloadStatus.Failed;
            item.ErrorMessage = ex.Message;
            _log.LogWarning(ex, "Download {Id} failed ({Url})", item.Id, UrlValidator.Redact(item.Url));
        }
        finally
        {
            item.BytesPerSecond = 0;
            item.StatusNote = null;
            persistCts.Cancel();
            await persistLoop.ConfigureAwait(false);
            await SafeSaveAsync(item).ConfigureAwait(false);
            Raise(item);

            _running.TryRemove(item.Id, out _);
            run.Cts.Dispose();
            run.Done.TrySetResult();

            _ = KickAsync(item.QueueName); // a slot is free: start the next waiting download
        }
    }

    private async Task KickAsync(string queueName)
    {
        try { await PumpAsync(queueName).ConfigureAwait(false); }
        catch (Exception ex) { _log.LogError(ex, "Queue progression failed"); }
    }

    /// <summary>Persists byte counters about once a second so a crash loses at most a moment of bookkeeping.</summary>
    private async Task PersistLoopAsync(DownloadItem item, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                await SafeSaveAsync(item).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
    }

    private async Task SafeSaveAsync(DownloadItem item)
    {
        try { await _repo.SaveAsync(item, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { _log.LogError(ex, "Failed to persist download {Id}", item.Id); }
    }

    private void Raise(DownloadItem item)
    {
        try { Changed?.Invoke(this, new DownloadChangedEventArgs(item)); }
        catch (Exception ex) { _log.LogError(ex, "Changed handler threw"); }
    }

    /// <summary>Scans a finished plain file with the machine's antivirus, if scanning is on and an engine is present.</summary>
    private async Task ScanCompletedFileAsync(DownloadItem item)
    {
        if (!_options.ScanDownloads || !_scanner.IsAvailable || item.IsTorrent) return;
        var path = item.FinalPath;
        if (!File.Exists(path)) return;

        item.Scan = ScanVerdict.Scanning;
        item.ThreatName = null;
        Raise(item);
        try
        {
            var result = await _scanner.ScanAsync(path, CancellationToken.None).ConfigureAwait(false);
            item.Scan = result.Verdict;
            item.ThreatName = result.ThreatName;
            if (result.Verdict == ScanVerdict.Threat)
                _log.LogWarning("Download {Id} flagged by {Engine} as {Threat}: {File}",
                    item.Id, result.Engine, result.ThreatName ?? "malware", item.FileName);
        }
        catch (Exception ex)
        {
            item.Scan = ScanVerdict.Error;
            _log.LogWarning(ex, "Scanning {File} failed", item.FileName);
        }
    }

    /// <summary>Re-runs the antivirus scan on a finished download on demand (the "Scan now" action).</summary>
    public async Task<ScanResult> ScanAsync(Guid id)
    {
        if (!_items.TryGetValue(id, out var item)) throw new KeyNotFoundException($"Download {id} not found.");
        if (item.IsTorrent || item.Status != DownloadStatus.Completed || !File.Exists(item.FinalPath))
            return ScanResult.Unsupported;

        item.Scan = ScanVerdict.Scanning;
        item.ThreatName = null;
        Raise(item);
        try
        {
            var result = await _scanner.ScanAsync(item.FinalPath, CancellationToken.None).ConfigureAwait(false);
            item.Scan = result.Verdict;
            item.ThreatName = result.ThreatName;
            Raise(item);
            return result;
        }
        catch (Exception ex)
        {
            item.Scan = ScanVerdict.Error;
            Raise(item);
            _log.LogWarning(ex, "Manual scan of {File} failed", item.FileName);
            return ScanResult.Error("");
        }
    }

    private static void SafeCancel(RunningDownload run)
    {
        try { run.Cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task DeletePartialDataAsync(DownloadItem item)
    {
        if (!item.IsTorrent) { TempFiles.DeleteAll(item.TempPath); return; }
        if (_torrents is null) return;
        try { await _torrents.RemoveAsync(item, deleteFiles: true).ConfigureAwait(false); }
        catch (Exception ex) { _log.LogWarning(ex, "Could not delete torrent data for {Id}", item.Id); }
    }

    private static bool HasPartialData(DownloadItem item)
    {
        if (string.IsNullOrWhiteSpace(item.TempPath)) return false;
        try
        {
            if (File.Exists(item.TempPath)) return new FileInfo(item.TempPath).Length > 0;
            if (item.SegmentCount >= 2)
            {
                var dir = Path.GetDirectoryName(Path.GetFullPath(item.TempPath));
                var name = Path.GetFileName(item.TempPath);
                return dir is not null && Directory.Exists(dir) &&
                    Directory.EnumerateFiles(dir, name + ".seg*").Any(f =>
                    {
                        try { return new FileInfo(f).Length > 0; }
                        catch { return false; }
                    });
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }

    private static void ResetProgress(DownloadItem item)
    {
        item.DownloadedBytes = 0;
        item.TotalBytes = -1;
        item.AcceptsRanges = false;
        item.ETag = null;
        item.LastModified = null;
        item.ErrorMessage = null;
        item.SegmentCount = 0;
        item.BytesPerSecond = 0;
    }
}
