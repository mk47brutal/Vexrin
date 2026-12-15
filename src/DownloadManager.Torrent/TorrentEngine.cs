using System.Collections.Concurrent;
using System.Net;
using DownloadManager.Core;
using DownloadManager.Core.Torrents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MonoTorrent;
using MonoTorrent.Client;
using MonoTorrent.Connections;
using MonoTorrent.Trackers;
using MtState = MonoTorrent.Client.TorrentState;
using TorrentState = DownloadManager.Core.Torrents.TorrentState;

namespace DownloadManager.Torrent;

/// <summary>
/// BitTorrent downloads with MonoTorrent. One <see cref="ClientEngine"/> serves every torrent.
/// <para>
/// A torrent download "runs" (for the download manager) until the chosen files are complete. After that it may keep
/// seeding in the background until the share-ratio or time limit of <see cref="TorrentOptions"/> is reached.
/// Fast-resume data, DHT nodes and magnet metadata are cached under the data folder, so a restart continues
/// where it stopped without re-checking everything.
/// </para>
/// </summary>
public sealed class TorrentEngine : IDownloadEngine, ITorrentBackend, IAsyncDisposable
{
    private const long MaxTorrentFileBytes = 20 * 1024 * 1024;
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    private sealed class Entry
    {
        public required TorrentManager Manager { get; init; }
        public DownloadItem Item { get; set; } = null!;
        /// <summary>Monitor.DataBytesSent at the last time it was added to the item's upload total.</summary>
        public long CountedSent;
        public CancellationTokenSource? Seeding;
        public Task? SeedingTask;
    }

    private readonly string _metadataDir;
    private readonly string _cacheDir;
    private readonly TorrentOptions _options;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _engineLock = new(1, 1);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private ClientEngine? _engine;
    private volatile bool _disposed;

    public event EventHandler<DownloadItem>? StateChanged;

    /// <param name="dataDirectory">Vexrin's data folder; torrents keep their cache in sub-folders of it.</param>
    public TorrentEngine(string dataDirectory, TorrentOptions options, ILogger? logger = null)
    {
        _metadataDir = Path.Combine(dataDirectory, "torrents");
        _cacheDir = Path.Combine(dataDirectory, "torrent-cache");
        _options = options;
        _log = logger ?? NullLogger.Instance;
    }

    /// <summary>For tests: connects a running torrent straight to a peer (normally trackers, DHT and PEX find them).</summary>
    public async Task<bool> AddPeerAsync(DownloadItem item, IPEndPoint endPoint)
    {
        if (!_entries.TryGetValue(item.Torrent?.InfoHash ?? "", out var entry)) return false;
        return await entry.Manager.AddPeerAsync(new PeerInfo(new Uri($"ipv4://{endPoint}"))).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------
    // Engine
    // ------------------------------------------------------------------

    private async Task<ClientEngine> EngineAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_engine is { } ready) return ready;
        await _engineLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_engine is null)
            {
                Directory.CreateDirectory(_metadataDir);
                Directory.CreateDirectory(_cacheDir);
                _engine = new ClientEngine(BuildSettings());
                _log.LogInformation("Torrent engine started (port {Port}, DHT {Dht})", _options.ListenPort, _options.EnableDht);
            }
            return _engine;
        }
        finally { _engineLock.Release(); }
    }

    private EngineSettings BuildSettings()
    {
        var port = _options.ListenPort is >= 1 and <= 65535 ? _options.ListenPort : 0;
        var builder = new EngineSettingsBuilder
        {
            CacheDirectory = _cacheDir,
            AllowPortForwarding = _options.EnablePortForwarding,
            AllowLocalPeerDiscovery = _options.EnableLocalPeerDiscovery,
            AutoSaveLoadFastResume = true,
            AutoSaveLoadDhtCache = true,
            AutoSaveLoadMagnetLinkMetadata = true,
            // Unfinished files carry a ".!mt" suffix, so a half-done file is never mistaken for the real one.
            UsePartialFiles = true,
            FastResumeMode = FastResumeMode.BestEffort,
            MaximumConnections = EffectiveMaximumConnections(),
            MaximumDownloadRate = ClampRate(_options.MaxDownloadBytesPerSecond),
            MaximumUploadRate = ClampRate(_options.MaxUploadBytesPerSecond),
            AllowedEncryption = _options.Encryption switch
            {
                "Require" => [EncryptionType.RC4Full, EncryptionType.RC4Header],
                "Off" => [EncryptionType.PlainText],
                _ => [EncryptionType.RC4Full, EncryptionType.RC4Header, EncryptionType.PlainText],
            },
            ListenEndPoints = new Dictionary<string, IPEndPoint>
            {
                ["ipv4"] = new IPEndPoint(IPAddress.Any, port),
                ["ipv6"] = new IPEndPoint(IPAddress.IPv6Any, port),
            },
            DhtEndPoint = _options.EnableDht ? new IPEndPoint(IPAddress.Any, port) : null,
        };
        return builder.ToSettings();
    }

    private int EffectiveMaximumConnections()
    {
        var configured = Math.Clamp(_options.MaxConnections, 10, 2000);
        if (_options.PerformanceMode == "Turbo") return configured;

        // Adaptive mode only reduces the user's ceiling on lower-core machines.
        // It never raises the configured limit or removes an explicit bandwidth cap.
        var processorCeiling = Math.Clamp(Environment.ProcessorCount * 64, 128, 512);
        var effective = Math.Min(configured, processorCeiling);
        _log.LogDebug("Torrent Smart Adaptive mode: {Configured} configured connections, {Effective} effective (CPU ceiling {CpuCeiling})",
            configured, effective, processorCeiling);
        return effective;
    }

    private static int ClampRate(long bytesPerSecond) => (int)Math.Clamp(bytesPerSecond, 0, int.MaxValue);

    private TorrentSettings BuildTorrentSettings(bool isPrivate) => new TorrentSettingsBuilder
    {
        // Private torrents may only use their own trackers.
        AllowDht = _options.EnableDht && !isPrivate,
        AllowPeerExchange = _options.EnablePeerExchange && !isPrivate,
        CreateContainingDirectory = true,
    }.ToSettings();

    public async Task ApplyOptionsAsync()
    {
        if (_engine is not { } engine) return;
        await engine.UpdateSettingsAsync(BuildSettings()).ConfigureAwait(false);
        foreach (var entry in _entries.Values)
        {
            var isPrivate = entry.Manager.Torrent?.IsPrivate ?? false;
            await entry.Manager.UpdateSettingsAsync(BuildTorrentSettings(isPrivate)).ConfigureAwait(false);
            // New limits may end (or allow) seeding right away.
            if (entry.Item.Status == DownloadStatus.Completed && entry.Seeding is not null && SeedingDone(entry))
                await StopSeedingAsync(entry.Item).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------
    // Preview (the "Add torrent" window)
    // ------------------------------------------------------------------

    public async Task<TorrentPreview> PreviewAsync(TorrentSource source, CancellationToken ct)
    {
        byte[] bytes;
        string link;
        if (source.Magnet is { } magnetText)
        {
            if (!MagnetLinks.TryParse(magnetText, out var info, out var error)) throw new ArgumentException(error);
            link = info.Link;
            var cached = Path.Combine(_metadataDir, info.InfoHash + ".torrent");
            if (File.Exists(cached))
            {
                bytes = await File.ReadAllBytesAsync(cached, ct).ConfigureAwait(false);
            }
            else
            {
                var engine = await EngineAsync().ConfigureAwait(false);
                var magnet = MagnetLink.Parse(info.Link);
                // Peers send the file list (BEP 9). Without trackers this needs DHT, which may take a while to warm up.
                var metadata = await engine.DownloadMetadataAsync(magnet, ct).ConfigureAwait(false);
                bytes = metadata.ToArray();
            }
        }
        else if (source.FilePath is { } path)
        {
            var length = new FileInfo(path).Length;
            if (length > MaxTorrentFileBytes) throw new InvalidDataException("This .torrent file is too large.");
            bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            link = path;
        }
        else if (source.Data is { } data)
        {
            if (data.Length > MaxTorrentFileBytes) throw new InvalidDataException("This .torrent file is too large.");
            bytes = data;
            link = "";
        }
        else throw new ArgumentException("No torrent was given.");

        if (!MonoTorrent.Torrent.TryLoad(bytes, out var torrent))
            throw new InvalidDataException("This is not a valid .torrent file.");

        var hash = torrent.InfoHashes.V1OrV2.ToHex().ToUpperInvariant();
        if (torrent.InfoHashes.V1 is { } v1) hash = v1.ToHex().ToUpperInvariant();
        Directory.CreateDirectory(_metadataDir);
        var metadataPath = Path.Combine(_metadataDir, hash + ".torrent");
        if (!File.Exists(metadataPath))
        {
            var tmp = metadataPath + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
            File.Move(tmp, metadataPath, overwrite: true);
        }

        var files = torrent.Files.Select((f, i) => new TorrentFileEntry(i, f.Path, f.Length)).ToList();
        var trackers = torrent.AnnounceUrls.SelectMany(t => t).Distinct().Take(50).ToList();
        return new TorrentPreview(hash, torrent.Name, torrent.Size, files, torrent.IsPrivate, trackers, metadataPath, link);
    }

    // ------------------------------------------------------------------
    // Downloading
    // ------------------------------------------------------------------

    public async Task RunAsync(DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        if (item.Torrent is not { } state) throw new InvalidOperationException("This is not a torrent download.");
        var entry = await GetOrAddAsync(item).ConfigureAwait(false);
        var manager = entry.Manager;
        await StopSeedingLoopAsync(entry).ConfigureAwait(false);

        var prioritiesApplied = false;
        try
        {
            if (manager.HasMetadata) { await ApplyPrioritiesAsync(manager, state).ConfigureAwait(false); prioritiesApplied = true; }
            if (manager.State is MtState.Stopped or MtState.Paused or MtState.Error) await manager.StartAsync().ConfigureAwait(false);

            while (true)
            {
                await Task.Delay(Tick, ct).ConfigureAwait(false);

                if (manager.State == MtState.Error)
                {
                    var reason = manager.Error?.Exception?.Message ?? "The torrent stopped with an error.";
                    throw new DownloadException(reason, inner: manager.Error?.Exception);
                }

                if (manager.HasMetadata && !prioritiesApplied)
                {
                    // A magnet link just received its file list.
                    await AdoptMetadataAsync(entry).ConfigureAwait(false);
                    await ApplyPrioritiesAsync(manager, state).ConfigureAwait(false);
                    prioritiesApplied = true;
                }

                CountUpload(entry);
                await UpdateLiveAsync(entry).ConfigureAwait(false);
                item.BytesPerSecond = manager.Monitor.DownloadRate;
                progress.Report(new DownloadProgress(item.DownloadedBytes, item.TotalBytes, item.BytesPerSecond));

                if (manager.HasMetadata && manager.State is not (MtState.Hashing or MtState.Starting or MtState.Metadata) &&
                    (manager.State == MtState.Seeding || manager.PartialProgress >= 100.0))
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // Paused or cancelled: stop transferring (fast-resume data is saved on stop).
            CountUpload(entry);
            await StopQuietlyAsync(manager).ConfigureAwait(false);
            if (item.TorrentLive is { } live) { live.State = "Stopped"; live.Peers = []; live.ConnectedPeers = 0; live.ConnectedSeeds = 0; }
            throw;
        }
        catch
        {
            await StopQuietlyAsync(manager).ConfigureAwait(false);
            throw;
        }

        item.DownloadedBytes = Math.Max(item.DownloadedBytes, item.TotalBytes);
        item.BytesPerSecond = 0;
        _log.LogInformation("Torrent {Hash} finished downloading", state.InfoHash);

        // Done for the download manager. Keep sharing with others unless the limits say otherwise.
        if (!state.SeedingStopped && !SeedingDone(entry)) StartSeedingLoop(entry);
        else
        {
            await StopQuietlyAsync(manager).ConfigureAwait(false);
            if (item.TorrentLive is { } live) live.State = "Finished";
        }
    }

    private async Task<Entry> GetOrAddAsync(DownloadItem item)
    {
        var state = item.Torrent!;
        if (_entries.TryGetValue(state.InfoHash, out var known))
        {
            known.Item = item;
            return known;
        }

        var engine = await EngineAsync().ConfigureAwait(false);
        TorrentManager manager;
        var existing = engine.Torrents.FirstOrDefault(t =>
            string.Equals(t.InfoHashes.V1OrV2.ToHex(), state.InfoHash, StringComparison.OrdinalIgnoreCase) ||
            (t.InfoHashes.V1 is { } v1 && string.Equals(v1.ToHex(), state.InfoHash, StringComparison.OrdinalIgnoreCase)));
        if (existing is not null)
        {
            manager = existing;
        }
        else
        {
            Directory.CreateDirectory(item.DestinationDirectory);
            var settings = BuildTorrentSettings(state.IsPrivate);
            if (state.MetadataPath is { } path && File.Exists(path))
            {
                var torrent = await MonoTorrent.Torrent.LoadAsync(path).ConfigureAwait(false);
                manager = await engine.AddAsync(torrent, item.DestinationDirectory, settings).ConfigureAwait(false);
            }
            else
            {
                if (!MagnetLinks.TryParse(item.Url, out var info, out var error)) throw new DownloadException(error);
                manager = await engine.AddAsync(MagnetLink.Parse(info.Link), item.DestinationDirectory, settings).ConfigureAwait(false);
            }

            foreach (var tracker in state.ExtraTrackers)
            {
                if (Uri.TryCreate(tracker, UriKind.Absolute, out var uri))
                {
                    try { await manager.TrackerManager.AddTrackerAsync(uri); }
                    catch (Exception ex) { _log.LogDebug(ex, "Could not add tracker"); }
                }
            }
        }

        var entry = new Entry { Manager = manager, Item = item, CountedSent = manager.Monitor.DataBytesSent };
        entry = _entries.GetOrAdd(state.InfoHash, entry);
        entry.Item = item;
        if (manager.HasMetadata && state.MetadataPath is null) await AdoptMetadataAsync(entry).ConfigureAwait(false);
        return entry;
    }

    /// <summary>Keeps a copy of the .torrent file (from a magnet link) and names the download after the torrent.</summary>
    private async Task AdoptMetadataAsync(Entry entry)
    {
        var manager = entry.Manager;
        var item = entry.Item;
        var state = item.Torrent!;
        if (manager.Torrent is not { } torrent) return;

        state.IsPrivate = torrent.IsPrivate;
        if (state.MetadataPath is null && File.Exists(manager.MetadataPath))
        {
            Directory.CreateDirectory(_metadataDir);
            var copy = Path.Combine(_metadataDir, state.InfoHash + ".torrent");
            try { File.Copy(manager.MetadataPath, copy, overwrite: true); state.MetadataPath = copy; }
            catch (IOException ex) { _log.LogDebug(ex, "Could not keep the torrent metadata"); }
        }
        item.FileName = OnDiskName(manager);
        await Task.CompletedTask;
    }

    /// <summary>The name of what appears in the destination folder: the single file, or the torrent's folder.</summary>
    private static string OnDiskName(TorrentManager manager)
    {
        if (manager.Files.Count == 1) return Path.GetFileName(manager.Files[0].DownloadCompleteFullPath);
        var dir = manager.ContainingDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return Path.GetFileName(dir);
    }

    private static async Task ApplyPrioritiesAsync(TorrentManager manager, TorrentState state)
    {
        var skipped = state.SkippedFiles.ToHashSet();
        for (var i = 0; i < manager.Files.Count; i++)
        {
            var wanted = skipped.Contains(i) ? Priority.DoNotDownload : Priority.Normal;
            if (manager.Files[i].Priority != wanted)
                await manager.SetFilePriorityAsync(manager.Files[i], wanted).ConfigureAwait(false);
        }
    }

    public async Task SetSkippedFilesAsync(DownloadItem item, IReadOnlyCollection<int> skipped)
    {
        if (item.Torrent is not { } state) return;
        state.SkippedFiles = skipped.Distinct().Order().ToList();
        if (_entries.TryGetValue(state.InfoHash, out var entry) && entry.Manager.HasMetadata)
            await ApplyPrioritiesAsync(entry.Manager, state).ConfigureAwait(false);
    }

    public async Task AddTrackerAsync(DownloadItem item, Uri tracker)
    {
        if (item.Torrent is not { } state) return;
        if (tracker.Scheme is not ("http" or "https" or "udp")) throw new ArgumentException("A tracker address starts with http://, https:// or udp://.");
        if (state.IsPrivate) throw new InvalidOperationException("Private torrents only use their own trackers.");
        if (!state.ExtraTrackers.Contains(tracker.AbsoluteUri)) state.ExtraTrackers.Add(tracker.AbsoluteUri);
        if (_entries.TryGetValue(state.InfoHash, out var entry))
            await entry.Manager.TrackerManager.AddTrackerAsync(tracker);
    }

    // ------------------------------------------------------------------
    // Seeding
    // ------------------------------------------------------------------

    private bool SeedingDone(Entry entry)
    {
        var state = entry.Item.Torrent!;
        return _options.SeedingLimitReached(state.UploadedBytes, Math.Max(entry.Item.TotalBytes, entry.Item.DownloadedBytes), state.SeedingSeconds);
    }

    public async Task StartSeedingAsync(DownloadItem item)
    {
        if (item.Torrent is not { } state || item.Status != DownloadStatus.Completed) return;
        if (state.SeedingStopped || _disposed) return;
        var entry = await GetOrAddAsync(item).ConfigureAwait(false);
        if (SeedingDone(entry)) return;
        if (entry.Manager.State is MtState.Stopped or MtState.Paused or MtState.Error)
        {
            if (entry.Manager.HasMetadata) await ApplyPrioritiesAsync(entry.Manager, state).ConfigureAwait(false);
            await entry.Manager.StartAsync().ConfigureAwait(false);
        }
        StartSeedingLoop(entry);
    }

    public async Task StopSeedingAsync(DownloadItem item)
    {
        if (item.Torrent is not { } state || !_entries.TryGetValue(state.InfoHash, out var entry)) return;
        await StopSeedingLoopAsync(entry).ConfigureAwait(false);
        CountUpload(entry);
        await StopQuietlyAsync(entry.Manager).ConfigureAwait(false);
        if (item.TorrentLive is { } live)
        {
            live.IsSeeding = false;
            live.State = "Finished";
            live.UploadBytesPerSecond = 0;
            live.Peers = [];
            live.ConnectedPeers = 0;
            live.ConnectedSeeds = 0;
        }
        StateChanged?.Invoke(this, item);
    }

    private void StartSeedingLoop(Entry entry)
    {
        if (entry.Seeding is not null) return;
        var cts = new CancellationTokenSource();
        entry.Seeding = cts;
        entry.SeedingTask = Task.Run(() => SeedLoopAsync(entry, cts.Token));
    }

    private static async Task StopSeedingLoopAsync(Entry entry)
    {
        var cts = entry.Seeding;
        if (cts is null) return;
        entry.Seeding = null;
        cts.Cancel();
        try { if (entry.SeedingTask is { } t) await t.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        cts.Dispose();
        entry.SeedingTask = null;
    }

    private async Task SeedLoopAsync(Entry entry, CancellationToken ct)
    {
        var item = entry.Item;
        var state = item.Torrent!;
        var last = DateTime.UtcNow;
        var sinceSave = TimeSpan.Zero;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(Tick, ct).ConfigureAwait(false);
                var now = DateTime.UtcNow;
                var elapsed = now - last;
                last = now;

                if (entry.Manager.State == MtState.Seeding) state.SeedingSeconds += (long)Math.Round(elapsed.TotalSeconds);
                CountUpload(entry);
                await UpdateLiveAsync(entry).ConfigureAwait(false);

                sinceSave += elapsed;
                if (SeedingDone(entry))
                {
                    _log.LogInformation("Torrent {Hash} reached its seeding limit", state.InfoHash);
                    entry.Seeding = null;
                    await StopQuietlyAsync(entry.Manager).ConfigureAwait(false);
                    state.SeedingStopped = true;
                    if (item.TorrentLive is { } live) { live.IsSeeding = false; live.State = "Finished"; live.UploadBytesPerSecond = 0; live.Peers = []; }
                    StateChanged?.Invoke(this, item);
                    return;
                }
                if (sinceSave >= TimeSpan.FromSeconds(5))
                {
                    sinceSave = TimeSpan.Zero;
                    StateChanged?.Invoke(this, item); // persists the upload total and refreshes the list
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log.LogWarning(ex, "Seeding {Hash} stopped", state.InfoHash); }
    }

    // ------------------------------------------------------------------
    // Removing
    // ------------------------------------------------------------------

    public async Task RemoveAsync(DownloadItem item, bool deleteFiles, bool forget = false)
    {
        if (item.Torrent is not { } state) return;
        _entries.TryRemove(state.InfoHash, out var entry);
        if (entry is null && deleteFiles && !_disposed && state.MetadataPath is { } path && File.Exists(path))
        {
            // Not loaded this session (e.g. paused since the last start): load it so its partial files can be found.
            try { entry = await GetOrAddAsync(item).ConfigureAwait(false); _entries.TryRemove(state.InfoHash, out _); }
            catch (Exception ex) { _log.LogDebug(ex, "Could not load torrent {Hash} for removal", state.InfoHash); }
        }

        if (entry is not null)
        {
            await StopSeedingLoopAsync(entry).ConfigureAwait(false);
            await StopQuietlyAsync(entry.Manager).ConfigureAwait(false);
            if (_engine is { } engine)
            {
                var mode = deleteFiles ? RemoveMode.CacheDataAndDownloadedData : RemoveMode.CacheDataOnly;
                try { await engine.RemoveAsync(entry.Manager, mode).ConfigureAwait(false); }
                catch (Exception ex) { _log.LogWarning(ex, "Could not remove torrent {Hash}", state.InfoHash); }
            }
        }
        item.TorrentLive = null;

        if (forget && state.MetadataPath is { } metadata && metadata.StartsWith(_metadataDir, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(metadata); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private async Task StopQuietlyAsync(TorrentManager manager)
    {
        // Stopping a torrent in the moment it switches modes (hash check -> start) can fail inside MonoTorrent;
        // a second try a moment later stops it for real.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (manager.State is MtState.Stopped or MtState.Stopping) return;
            try { await manager.StopAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); return; }
            catch (Exception ex) { _log.LogDebug(ex, "Stopping a torrent failed"); }
            await Task.Delay(250).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var entry in _entries.Values)
        {
            await StopSeedingLoopAsync(entry).ConfigureAwait(false);
            CountUpload(entry);
        }
        if (_engine is { } engine)
        {
            try { await engine.StopAllAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); }
            catch (Exception ex) { _log.LogDebug(ex, "Stopping torrents failed"); }
            foreach (var entry in _entries.Values) StateChanged?.Invoke(this, entry.Item);
            engine.Dispose();
        }
        _engineLock.Dispose();
    }

    // ------------------------------------------------------------------
    // Numbers
    // ------------------------------------------------------------------

    /// <summary>Adds what was uploaded since the last call to the item's lifetime upload total.</summary>
    private static void CountUpload(Entry entry)
    {
        var sent = entry.Manager.Monitor.DataBytesSent;
        var delta = sent - entry.CountedSent;
        if (delta < 0) delta = sent; // the monitor restarts at 0 when the torrent is started again
        entry.CountedSent = sent;
        if (delta > 0 && entry.Item.Torrent is { } state) state.UploadedBytes += delta;
    }

    private async Task UpdateLiveAsync(Entry entry)
    {
        var manager = entry.Manager;
        var item = entry.Item;
        var live = item.TorrentLive ??= new TorrentLive();

        live.DhtEnabled = manager.CanUseDht;
        live.IsSeeding = item.Status == DownloadStatus.Completed && manager.State == MtState.Seeding;
        live.State = manager.State switch
        {
            MtState.Metadata => "Getting the file list",
            MtState.Hashing or MtState.HashingPaused => "Checking files",
            MtState.FetchingHashes => "Getting the file list",
            MtState.Starting => "Starting",
            MtState.Downloading => "Downloading",
            MtState.Seeding => item.Status == DownloadStatus.Completed ? "Seeding" : "Downloading",
            MtState.Paused or MtState.Stopped or MtState.Stopping => "Stopped",
            MtState.Error => "Error",
            _ => manager.State.ToString(),
        };
        live.UploadBytesPerSecond = manager.Monitor.UploadRate;
        live.SessionUploadedBytes = manager.Monitor.DataBytesSent;

        if (manager.HasMetadata)
        {
            var skipped = item.Torrent!.SkippedFiles.ToHashSet();
            var files = new List<TorrentFileLive>(manager.Files.Count);
            long selected = 0, done = 0;
            for (var i = 0; i < manager.Files.Count; i++)
            {
                var f = manager.Files[i];
                var downloaded = Math.Min(f.Length, f.BytesDownloaded());
                var isSkipped = skipped.Contains(i);
                files.Add(new TorrentFileLive(i, f.Path, f.Length, downloaded, isSkipped));
                if (isSkipped) continue;
                selected += f.Length;
                done += downloaded;
            }
            live.Files = files;
            item.TotalBytes = selected;
            item.DownloadedBytes = done;
        }

        try
        {
            var peers = await manager.GetPeersAsync().ConfigureAwait(false);
            live.ConnectedPeers = peers.Count;
            live.ConnectedSeeds = peers.Count(p => p.IsSeeder);
            live.Peers = peers.Take(200).Select(p => new TorrentPeerLive(
                Address: p.Uri.Host + ":" + p.Uri.Port,
                Client: p.ClientApp.Client == ClientApp.Unknown ? p.ClientApp.ShortId : p.ClientApp.Client.ToString(),
                Progress: p.BitField.PercentComplete,
                DownloadBytesPerSecond: p.Monitor.DownloadRate,
                UploadBytesPerSecond: p.Monitor.UploadRate,
                IsSeeder: p.IsSeeder,
                Encrypted: p.EncryptionType is EncryptionType.RC4Full or EncryptionType.RC4Header,
                Incoming: p.ConnectionDirection == Direction.Incoming)).ToList();
        }
        catch (Exception ex) { _log.LogDebug(ex, "Reading peers failed"); }

        live.Trackers = manager.TrackerManager.Tiers
            .SelectMany(t => t.Trackers)
            .Select(t => new TorrentTrackerLive(
                t.Uri.ToString(),
                t.Status switch
                {
                    TrackerState.Ok => "Working",
                    TrackerState.Connecting => "Connecting",
                    TrackerState.Offline => "Not reachable",
                    TrackerState.InvalidResponse => "Invalid answer",
                    _ => "Not contacted yet",
                },
                string.IsNullOrEmpty(t.FailureMessage) ? (string.IsNullOrEmpty(t.WarningMessage) ? null : t.WarningMessage) : t.FailureMessage))
            .ToList();
    }
}
