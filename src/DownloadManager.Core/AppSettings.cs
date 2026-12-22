using System.Text.Json;
using DownloadManager.Core.Torrents;

namespace DownloadManager.Core;

public sealed class AppSettings
{
    public int MaxConnections { get; set; } = 8;
    /// <summary>0 = unlimited.</summary>
    public long SpeedLimitKBps { get; set; }
    public int MaxRetries { get; set; } = 5;
    public double RetryBaseDelaySeconds { get; set; } = 2;
    /// <summary>"VexrinDark" (default), "VexrinLight", "Midnight", "Classic" or "Terminal".</summary>
    public string Theme { get; set; } = DefaultTheme;

    public const string DefaultTheme = "VexrinDark";
    public static readonly IReadOnlyList<string> Themes = ["VexrinDark", "VexrinLight", "Midnight", "Classic", "Terminal"];

    /// <summary>A saved theme name, including the values older versions stored ("Light", "Dark", "System", "Modern").</summary>
    public static string NormalizeTheme(string? theme) => theme switch
    {
        _ when Themes.Contains(theme ?? "") => theme!,
        "Light" => "VexrinLight",
        _ => DefaultTheme,
    };
    /// <summary>"Terracotta", "Sage", "Forest", "Ink" or "Mono".</summary>
    public string Accent { get; set; } = "Terracotta";
    /// <summary>Folder for new downloads; null or empty = the Windows Downloads folder.</summary>
    public string? DownloadFolder { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool NotifyOnComplete { get; set; } = true;
    public bool StartWithWindows { get; set; }
    /// <summary>File finished downloads into Video/Music/Documents/... sub-folders of the downloads folder.</summary>
    public bool AutoCategorize { get; set; } = true;
    /// <summary>YouTube downloads carry their title, chapters and cover art inside the file.</summary>
    public bool EmbedVideoExtras { get; set; } = true;
    /// <summary>Scan each finished download with the machine's own antivirus (AMSI / Microsoft Defender). Nothing is uploaded.</summary>
    public bool ScanDownloads { get; set; } = true;
    /// <summary>Experimental: split large files into many small chunks pulled by the connection pool, so fast connections don't idle waiting on the slowest piece.</summary>
    public bool DynamicSegmentation { get; set; }
    /// <summary>Look for a newer Vexrin on GitHub Releases (at start-up and once a day).</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>A version the user chose to skip; it is not offered again automatically.</summary>
    public string? SkippedUpdateVersion { get; set; }

    // ---- BitTorrent ----
    /// <summary>Port other peers connect to; 0 = pick one at the first start and keep it.</summary>
    public int TorrentPort { get; set; }
    public bool TorrentDht { get; set; } = true;
    public bool TorrentPeerExchange { get; set; } = true;
    public bool TorrentLocalPeers { get; set; } = true;
    public bool TorrentPortForwarding { get; set; } = true;
    /// <summary>"Prefer", "Require" or "Off".</summary>
    public string TorrentEncryption { get; set; } = "Prefer";
    /// <summary>0 = unlimited.</summary>
    public long TorrentDownloadLimitKBps { get; set; }
    /// <summary>0 = unlimited.</summary>
    public long TorrentUploadLimitKBps { get; set; }
    public int TorrentMaxConnections { get; set; } = 200;
    /// <summary>"SmartAdaptive" (default) or "Turbo".</summary>
    public string TorrentPerformanceMode { get; set; } = "SmartAdaptive";
    public bool TorrentSeed { get; set; } = true;
    /// <summary>Stop seeding at this share ratio; 0 = no limit.</summary>
    public double TorrentSeedRatio { get; set; } = 1.0;
    /// <summary>Stop seeding after this many minutes; 0 = no limit.</summary>
    public int TorrentSeedMinutes { get; set; }

    public AppSettings Normalized() => new()
    {
        MaxConnections = Math.Clamp(MaxConnections, 1, 16),
        SpeedLimitKBps = Math.Clamp(SpeedLimitKBps, 0, 10_000_000),
        MaxRetries = Math.Clamp(MaxRetries, 0, 20),
        RetryBaseDelaySeconds = double.IsFinite(RetryBaseDelaySeconds) ? Math.Clamp(RetryBaseDelaySeconds, 0, 300) : 2,
        Theme = NormalizeTheme(Theme),
        Accent = Accent switch
        {
            "Terracotta" or "Sage" or "Forest" or "Ink" or "Mono" => Accent,
            _ => "Terracotta",
        },
        DownloadFolder = !string.IsNullOrWhiteSpace(DownloadFolder) && Path.IsPathFullyQualified(DownloadFolder)
            ? DownloadFolder.Trim() : null,
        MinimizeToTray = MinimizeToTray,
        NotifyOnComplete = NotifyOnComplete,
        StartWithWindows = StartWithWindows,
        AutoCategorize = AutoCategorize,
        EmbedVideoExtras = EmbedVideoExtras,
        ScanDownloads = ScanDownloads,
        DynamicSegmentation = DynamicSegmentation,
        CheckForUpdates = CheckForUpdates,
        SkippedUpdateVersion = Version.TryParse(SkippedUpdateVersion, out var skipped) ? skipped.ToString() : null,
        TorrentPort = TorrentPort is >= 1024 and <= 65535 ? TorrentPort : 0,
        TorrentDht = TorrentDht,
        TorrentPeerExchange = TorrentPeerExchange,
        TorrentLocalPeers = TorrentLocalPeers,
        TorrentPortForwarding = TorrentPortForwarding,
        TorrentEncryption = TorrentEncryption is "Require" or "Off" ? TorrentEncryption : "Prefer",
        TorrentDownloadLimitKBps = Math.Clamp(TorrentDownloadLimitKBps, 0, 10_000_000),
        TorrentUploadLimitKBps = Math.Clamp(TorrentUploadLimitKBps, 0, 10_000_000),
        TorrentMaxConnections = Math.Clamp(TorrentMaxConnections, 10, 2000),
        TorrentPerformanceMode = TorrentPerformanceMode is "Turbo" ? "Turbo" : "SmartAdaptive",
        TorrentSeed = TorrentSeed,
        TorrentSeedRatio = double.IsFinite(TorrentSeedRatio) ? Math.Round(Math.Clamp(TorrentSeedRatio, 0, 100), 2) : 1.0,
        TorrentSeedMinutes = Math.Clamp(TorrentSeedMinutes, 0, 60 * 24 * 365),
    };
}

/// <summary>Loads/saves <see cref="AppSettings"/> in the database and applies them to the live engine objects.</summary>
public sealed class AppSettingsStore
{
    private const string Key = "app.settings";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IDownloadRepository _repo;
    private readonly EngineOptions _engine;
    private readonly SpeedLimiter _limiter;
    private readonly DownloadManagerOptions _managerOptions;
    private readonly string _builtInDownloadDirectory;
    private readonly TorrentOptions? _torrent;

    /// <summary>Runs after saved settings were applied (the torrent engine picks up its new options here).</summary>
    public Func<Task>? AfterSave { get; set; }

    public AppSettingsStore(IDownloadRepository repo, EngineOptions engine, SpeedLimiter limiter, DownloadManagerOptions managerOptions,
        TorrentOptions? torrent = null)
    {
        _torrent = torrent;
        _repo = repo;
        _engine = engine;
        _limiter = limiter;
        _managerOptions = managerOptions;
        _builtInDownloadDirectory = managerOptions.DefaultDirectory;
    }

    /// <summary>The folder new downloads are saved to right now.</summary>
    public string DownloadDirectory => _managerOptions.DefaultDirectory;

    public AppSettings Current { get; private set; } = new AppSettings().Normalized();

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var settings = new AppSettings();
        var json = await _repo.GetSettingAsync(Key, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try { settings = JsonSerializer.Deserialize<AppSettings>(json, Json) ?? settings; }
            catch (JsonException) { /* corrupt value: fall back to defaults */ }
        }
        Current = settings.Normalized();
        if (_torrent is not null && Current.TorrentPort == 0)
        {
            // A fixed port lets routers and firewalls remember the rule; choose one once, outside the busy 6881-6889 range.
            Current.TorrentPort = Random.Shared.Next(20000, 60000);
            await _repo.SetSettingAsync(Key, JsonSerializer.Serialize(Current, Json), ct).ConfigureAwait(false);
        }
        Apply();
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        Current = settings.Normalized();
        await _repo.SetSettingAsync(Key, JsonSerializer.Serialize(Current, Json), ct).ConfigureAwait(false);
        Apply();
        if (AfterSave is { } after) await after().ConfigureAwait(false);
    }

    private void Apply()
    {
        _engine.MaxConnections = Current.MaxConnections;
        _limiter.BytesPerSecond = Current.SpeedLimitKBps * 1024;
        _managerOptions.Retry.MaxRetries = Current.MaxRetries;
        _managerOptions.Retry.BaseDelaySeconds = Current.RetryBaseDelaySeconds;
        _managerOptions.DefaultDirectory = Current.DownloadFolder ?? _builtInDownloadDirectory;
        _engine.EmbedMediaExtras = Current.EmbedVideoExtras;
        _engine.DynamicSegmentation = Current.DynamicSegmentation;
        _engine.CategoryRoot = Current.AutoCategorize ? _managerOptions.DefaultDirectory : null;
        _managerOptions.ScanDownloads = Current.ScanDownloads;
        if (_torrent is { } t)
        {
            t.ListenPort = Current.TorrentPort;
            t.EnableDht = Current.TorrentDht;
            t.EnablePeerExchange = Current.TorrentPeerExchange;
            t.EnableLocalPeerDiscovery = Current.TorrentLocalPeers;
            t.EnablePortForwarding = Current.TorrentPortForwarding;
            t.Encryption = Current.TorrentEncryption;
            t.MaxDownloadBytesPerSecond = Current.TorrentDownloadLimitKBps * 1024;
            t.MaxUploadBytesPerSecond = Current.TorrentUploadLimitKBps * 1024;
            t.MaxConnections = Current.TorrentMaxConnections;
            t.PerformanceMode = Current.TorrentPerformanceMode;
            t.SeedAfterDownload = Current.TorrentSeed;
            t.SeedRatioLimit = Current.TorrentSeedRatio;
            t.SeedTimeLimitMinutes = Current.TorrentSeedMinutes;
        }
    }
}
