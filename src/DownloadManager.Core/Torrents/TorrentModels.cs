using System.Text.Json;
using System.Text.Json.Serialization;

namespace DownloadManager.Core.Torrents;

/// <summary>Persisted torrent part of a download (stored as JSON next to the other download fields).</summary>
public sealed class TorrentState
{
    /// <summary>Info hash, 40 (v1) or 64 (v2) upper-case hex characters.</summary>
    public string InfoHash { get; set; } = "";
    /// <summary>Vexrin's own copy of the .torrent file, once the file list is known. Null while only the magnet is known.</summary>
    public string? MetadataPath { get; set; }
    /// <summary>Indexes (in the torrent's file order) of files the user chose not to download.</summary>
    public List<int> SkippedFiles { get; set; } = [];
    /// <summary>Trackers the user added on top of the torrent's own.</summary>
    public List<string> ExtraTrackers { get; set; } = [];
    /// <summary>Bytes uploaded to other peers, over all sessions.</summary>
    public long UploadedBytes { get; set; }
    /// <summary>Time spent seeding after the download finished, over all sessions.</summary>
    public long SeedingSeconds { get; set; }
    /// <summary>True when seeding should not run (limit reached or stopped by the user).</summary>
    public bool SeedingStopped { get; set; }
    public bool IsPrivate { get; set; }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    public static TorrentState? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<TorrentState>(json, Json);
            return state is { InfoHash.Length: 40 or 64 } ? state : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Uploaded divided by downloaded (the "share ratio"). 0 before anything was downloaded.</summary>
    public static double Ratio(long uploaded, long downloaded) => downloaded > 0 ? (double)uploaded / downloaded : 0;
}

/// <summary>One file inside a torrent.</summary>
public sealed record TorrentFileEntry(int Index, string Path, long Length);

/// <summary>What the "Add torrent" window shows before anything is downloaded.</summary>
public sealed record TorrentPreview(
    string InfoHash,
    string Name,
    long TotalBytes,
    IReadOnlyList<TorrentFileEntry> Files,
    bool IsPrivate,
    IReadOnlyList<string> Trackers,
    string MetadataPath,
    string Link);

/// <summary>Where a torrent comes from: a magnet link, a .torrent file on disk, or the bytes of one.</summary>
public sealed record TorrentSource(string? Magnet = null, string? FilePath = null, byte[]? Data = null)
{
    public static TorrentSource FromMagnet(string magnet) => new(Magnet: magnet);
    public static TorrentSource FromFile(string path) => new(FilePath: path);
    public static TorrentSource FromData(byte[] data) => new(Data: data);
}

/// <summary>Live numbers for a torrent, refreshed about once a second while it runs. Never persisted.</summary>
public sealed class TorrentLive
{
    /// <summary>"Getting the file list", "Checking files", "Downloading", "Seeding", "Stopped", ...</summary>
    public string State { get; set; } = "";
    public bool IsSeeding { get; set; }
    public int ConnectedPeers { get; set; }
    public int ConnectedSeeds { get; set; }
    public double UploadBytesPerSecond { get; set; }
    public long SessionUploadedBytes { get; set; }
    public IReadOnlyList<TorrentFileLive> Files { get; set; } = [];
    public IReadOnlyList<TorrentPeerLive> Peers { get; set; } = [];
    public IReadOnlyList<TorrentTrackerLive> Trackers { get; set; } = [];
    public bool DhtEnabled { get; set; }
}

public sealed record TorrentFileLive(int Index, string Path, long Length, long Downloaded, bool Skipped);

public sealed record TorrentPeerLive(string Address, string Client, double Progress, long DownloadBytesPerSecond,
    long UploadBytesPerSecond, bool IsSeeder, bool Encrypted, bool Incoming);

public sealed record TorrentTrackerLive(string Url, string Status, string? Message);

/// <summary>Torrent settings the engine reads live (kept in sync with the app settings).</summary>
public sealed class TorrentOptions
{
    /// <summary>Port other peers connect to. 0 = let the engine choose.</summary>
    public int ListenPort { get; set; }
    public bool EnableDht { get; set; } = true;
    public bool EnablePeerExchange { get; set; } = true;
    public bool EnableLocalPeerDiscovery { get; set; } = true;
    /// <summary>Ask the router to open the listen port (UPnP / NAT-PMP).</summary>
    public bool EnablePortForwarding { get; set; } = true;
    /// <summary>"Prefer", "Require" or "Off".</summary>
    public string Encryption { get; set; } = "Prefer";
    /// <summary>All torrents together. 0 = unlimited.</summary>
    public long MaxDownloadBytesPerSecond { get; set; }
    /// <summary>All torrents together. 0 = unlimited.</summary>
    public long MaxUploadBytesPerSecond { get; set; }
    public int MaxConnections { get; set; } = 200;
    /// <summary>"SmartAdaptive" applies a processor-aware safety ceiling; "Turbo" uses the configured ceiling directly.</summary>
    public string PerformanceMode { get; set; } = "SmartAdaptive";
    /// <summary>Keep uploading to other peers after the download finishes.</summary>
    public bool SeedAfterDownload { get; set; } = true;
    /// <summary>Stop seeding at this share ratio. 0 = no limit.</summary>
    public double SeedRatioLimit { get; set; } = 1.0;
    /// <summary>Stop seeding after this many minutes. 0 = no limit.</summary>
    public int SeedTimeLimitMinutes { get; set; }

    /// <summary>True when a torrent with these numbers has seeded enough.</summary>
    public bool SeedingLimitReached(long uploaded, long downloaded, long seedingSeconds) =>
        !SeedAfterDownload ||
        (SeedRatioLimit > 0 && TorrentState.Ratio(uploaded, downloaded) >= SeedRatioLimit) ||
        (SeedTimeLimitMinutes > 0 && seedingSeconds >= SeedTimeLimitMinutes * 60L);
}

/// <summary>
/// Torrent operations that are not part of the plain download life cycle (implemented by the torrent engine).
/// Every method is safe to call from any thread.
/// </summary>
public interface ITorrentBackend
{
    /// <summary>Reads the file list. Magnet links ask peers for it first, which can take a while.</summary>
    Task<TorrentPreview> PreviewAsync(TorrentSource source, CancellationToken ct);

    /// <summary>
    /// Stops the torrent (seeding included), removes it from the engine and, when asked, deletes its files.
    /// <paramref name="forget"/> also deletes Vexrin's copy of the .torrent file (the download is being deleted).
    /// </summary>
    Task RemoveAsync(DownloadItem item, bool deleteFiles, bool forget = false);

    /// <summary>Starts seeding a finished torrent again (used at start-up and by "Start seeding").</summary>
    Task StartSeedingAsync(DownloadItem item);

    Task StopSeedingAsync(DownloadItem item);

    /// <summary>Changes which files are downloaded. Works while the torrent runs.</summary>
    Task SetSkippedFilesAsync(DownloadItem item, IReadOnlyCollection<int> skipped);

    Task AddTrackerAsync(DownloadItem item, Uri tracker);

    /// <summary>Applies changed <see cref="TorrentOptions"/> to the running engine.</summary>
    Task ApplyOptionsAsync();

    /// <summary>Called whenever a torrent's persisted state changed outside a running download (seeding numbers).</summary>
    event EventHandler<DownloadItem>? StateChanged;
}
