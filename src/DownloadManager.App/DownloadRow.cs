using System.ComponentModel;
using DownloadManager.Core;

namespace DownloadManager.UI;

/// <summary>Display wrapper around a DownloadItem; Refresh() re-reads every property.</summary>
public sealed class DownloadRow : INotifyPropertyChanged
{
    public DownloadRow(DownloadItem item) => Item = item;

    public DownloadItem Item { get; }
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    public string FileName => Item.FileName;

    public string Category => FileCategories.ForFileName(Item.FileName);

    public string Queue => Item.QueueName;

    /// <summary>Segoe Fluent / MDL2 icon for the file type.</summary>
    public string Glyph => Item.IsTorrent ? "\uE8E5" : Category switch
    {
        FileCategories.Video => "\uE714",
        FileCategories.Music => "\uE8D6",
        FileCategories.Images => "\uE91B",
        FileCategories.Archives => "\uE7B8",
        _ => "\uE8A5",
    };

    /// <summary>Where the file comes from (the link's host), shown under the name.</summary>
    public string Host => Item.IsTorrent ? TorrentHost : Uri.TryCreate(Item.Url, UriKind.Absolute, out var uri)
        ? uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host
        : "";

    public string Status => Item.Status == DownloadStatus.Downloading && Item.StatusNote is { Length: > 0 } note
        ? note
        : Item.IsTorrent ? TorrentStatus : StatusText;

    private string TorrentHost
    {
        get
        {
            var live = Item.TorrentLive;
            if (live is null || (Item.Status != DownloadStatus.Downloading && live.IsSeeding != true)) return "BitTorrent";
            return live.ConnectedPeers == 1 ? "BitTorrent, 1 peer" : $"BitTorrent, {live.ConnectedPeers} peers";
        }
    }

    private string TorrentStatus
    {
        get
        {
            var live = Item.TorrentLive;
            return Item.Status switch
            {
                DownloadStatus.Downloading when live?.State is "Getting the file list" or "Checking files" or "Starting" => live.State,
                DownloadStatus.Completed when live?.IsSeeding == true => $"Seeding (ratio {TorrentUi.Ratio(Item)})",
                _ => StatusText,
            };
        }
    }

    /// <summary>Coarse state used by the list to colour the status text.</summary>
    public string StatusKind => Item.Status switch
    {
        DownloadStatus.Completed => Item.Scan == ScanVerdict.Threat ? "failed" : "completed",
        DownloadStatus.Downloading => "downloading",
        DownloadStatus.Failed => "failed",
        DownloadStatus.Paused => "paused",
        _ => "other",
    };

    private string StatusText => Item.Status switch
    {
        DownloadStatus.Queued => "Queued",
        DownloadStatus.Downloading => "Downloading",
        DownloadStatus.Paused => "Paused",
        DownloadStatus.Completed => Item.Scan switch
        {
            ScanVerdict.Scanning => "Completed · Scanning…",
            ScanVerdict.Threat => Item.ThreatName is { Length: > 0 } threat ? $"⚠ Threat: {threat}" : "⚠ Threat found",
            ScanVerdict.Clean => "Completed · Clean",
            _ => "Completed",
        },
        DownloadStatus.Cancelled => "Cancelled",
        DownloadStatus.Failed => string.IsNullOrEmpty(Item.ErrorMessage) ? "Failed" : "Failed: " + Item.ErrorMessage,
        _ => Item.Status.ToString(),
    };

    public string Size => Item.TotalBytes >= 0 ? FormatBytes(Item.TotalBytes) : Item.IsTorrent ? "" : "Unknown";
    public string Downloaded => FormatBytes(Item.DownloadedBytes);

    public double Percent => Item.Status == DownloadStatus.Completed ? 100 : Item.Percent ?? 0;
    public string PercentText => Item.Status == DownloadStatus.Completed ? "100%"
        : Item.Percent is double p ? $"{p:0.0}%" : "";
    public bool IsIndeterminate => Item.Status == DownloadStatus.Downloading && Item.TotalBytes < 0;

    public string Speed => Item.IsTorrent ? TorrentSpeed
        : Item.Status == DownloadStatus.Downloading && Item.BytesPerSecond >= 1 ? FormatBytes((long)Item.BytesPerSecond) + "/s" : "";

    /// <summary>Torrents also upload: "2.1 MB/s, up 300 KB/s" while downloading, "up 300 KB/s" while seeding.</summary>
    private string TorrentSpeed
    {
        get
        {
            var up = Item.TorrentLive?.UploadBytesPerSecond ?? 0;
            var upText = up >= 1 ? "up " + FormatBytes((long)up) + "/s" : "";
            if (Item.Status == DownloadStatus.Downloading)
            {
                var down = Item.BytesPerSecond >= 1 ? FormatBytes((long)Item.BytesPerSecond) + "/s" : "";
                return down.Length > 0 && upText.Length > 0 ? $"{down}, {upText}" : down + upText;
            }
            return Item.TorrentLive?.IsSeeding == true ? upText : "";
        }
    }

    public string Remaining => Item.Status == DownloadStatus.Downloading && Item.Remaining is TimeSpan t
        ? FormatTime(t) : "";

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        var i = 0;
        while (value >= 1024 && i < units.Length - 1) { value /= 1024; i++; }
        return i == 0 ? $"{value:0} {units[i]}" : $"{value:0.##} {units[i]}";
    }

    private static string FormatTime(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m"
        : t.TotalMinutes >= 1 ? $"{t.Minutes}m {t.Seconds}s"
        : $"{t.Seconds}s";
}
