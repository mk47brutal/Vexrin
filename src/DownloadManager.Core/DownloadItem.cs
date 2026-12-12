using DownloadManager.Core.Torrents;

namespace DownloadManager.Core;

/// <summary>Persistent state of a single download plus a few runtime-only fields.</summary>
public sealed class DownloadItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Url { get; set; } = "";
    public string FileName { get; set; } = "";
    /// <summary>True when the user chose the file name; the engine then never overrides it.</summary>
    public bool FileNameLocked { get; set; }
    public string DestinationDirectory { get; set; } = "";
    /// <summary>Partial-data file. Lives outside the destination until the download completes.</summary>
    public string TempPath { get; set; } = "";
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    /// <summary>-1 when the server did not report a size.</summary>
    public long TotalBytes { get; set; } = -1;
    public long DownloadedBytes { get; set; }
    public bool AcceptsRanges { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
    /// <summary>0/1 = single stream; N > 1 = the file is split into N byte ranges (boundaries derive from TotalBytes and N).</summary>
    public int SegmentCount { get; set; }
    /// <summary>Page the link came from; sent as the Referer header (many file hosts refuse requests without it).</summary>
    public string? Referrer { get; set; }
    public string QueueName { get; set; } = QueueInfo.MainName;
    /// <summary>Set for video-page links (see <see cref="MediaFormats"/>): the download is handled by the media engine. Null = plain file.</summary>
    public string? MediaFormat { get; set; }

    /// <summary>Set for BitTorrent downloads (magnet links and .torrent files): handled by the torrent engine.</summary>
    public TorrentState? Torrent { get; set; }
    public bool IsTorrent => Torrent is not null;

    // Browser request context is intentionally runtime-only. Cookies are never persisted to disk.
    public string? BrowserCookieHeader { get; set; }
    public string? BrowserUserAgent { get; set; }
    public string? BrowserMime { get; set; }

    // ---- runtime only (not persisted) ----
    public double BytesPerSecond { get; set; }
    /// <summary>Short transient message such as "Retrying in 4s (attempt 2/5)".</summary>
    public string? StatusNote { get; set; }
    /// <summary>Peers, upload, files and trackers of a running torrent.</summary>
    public TorrentLive? TorrentLive { get; set; }

    /// <summary>Antivirus verdict for the finished file. Runtime-only: set after the download completes in this session.</summary>
    public ScanVerdict Scan { get; set; } = ScanVerdict.NotScanned;
    /// <summary>Malware name when <see cref="Scan"/> is <see cref="ScanVerdict.Threat"/>.</summary>
    public string? ThreatName { get; set; }

    public string FinalPath => Path.Combine(DestinationDirectory, FileName);

    public double? Percent =>
        TotalBytes > 0 ? Math.Min(100.0, DownloadedBytes * 100.0 / TotalBytes) : null;

    public TimeSpan? Remaining
    {
        get
        {
            if (TotalBytes < 0 || BytesPerSecond < 1) return null;
            var seconds = Math.Max(0, (TotalBytes - DownloadedBytes) / BytesPerSecond);
            return seconds > 365 * 24 * 3600 ? null : TimeSpan.FromSeconds(seconds);
        }
    }
}
