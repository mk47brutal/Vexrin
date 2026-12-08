using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DownloadManager.Core;
using DownloadManager.Core.Ipc;
using DownloadManager.Core.Torrents;
using DownloadManager.NativeHost;
using DownloadManager.Storage;
using DownloadManager.Torrent;
using MonoTorrent;
using MonoTorrent.Client;
using static DownloadManager.Tests.TestHelpers;
using TorrentState = DownloadManager.Core.Torrents.TorrentState;

namespace DownloadManager.Tests;

public class MagnetLinkTests
{
    private const string Hex = "C12FE1C06BBA254A9DC9F519B335AA7C1367A88A";

    [Fact]
    public void Reads_hash_name_and_trackers()
    {
        var link = $"magnet:?xt=urn:btih:{Hex.ToLowerInvariant()}&dn=Ubuntu%2024.04&tr=udp%3A%2F%2Ftracker.example.org%3A1337%2Fannounce&tr=https%3A%2F%2Ft.example.com%2Fannounce";
        Assert.True(MagnetLinks.TryParse(link, out var m, out _));
        Assert.Equal(Hex, m!.InfoHash);
        Assert.Equal("Ubuntu 24.04", m.Name);
        Assert.Equal(2, m.Trackers.Count);
        Assert.StartsWith("magnet:?xt=urn:btih:" + Hex, m.Canonical);
    }

    [Fact]
    public void Base32_hash_becomes_hex()
    {
        // 20 bytes of the hex hash above, written in base32.
        var base32 = "YEX6DQDLXISUVHOJ6UM3GNNKPQJWPKEK";
        Assert.True(MagnetLinks.TryParse("magnet:?xt=urn:btih:" + base32, out var m, out _));
        Assert.Equal(Hex, m!.InfoHash);
    }

    [Fact]
    public void V2_multihash_is_accepted()
    {
        var v2 = new string('a', 64);
        Assert.True(MagnetLinks.TryParse("magnet:?xt=urn:btmh:1220" + v2, out var m, out _));
        Assert.Equal(v2.ToUpperInvariant(), m!.InfoHash);
    }

    [Theory]
    [InlineData("")]
    [InlineData("https://example.com/file.torrent")]
    [InlineData("magnet:?dn=no-hash")]
    [InlineData("magnet:?xt=urn:btih:1234")]
    [InlineData("magnet:?xt=urn:sha1:C12FE1C06BBA254A9DC9F519B335AA7C1367A88A")]
    public void Rejects_links_without_a_usable_hash(string link) =>
        Assert.False(MagnetLinks.TryParse(link, out _, out _));

    [Fact]
    public void Ignores_trackers_with_other_schemes()
    {
        Assert.True(MagnetLinks.TryParse($"magnet:?xt=urn:btih:{Hex}&tr=javascript%3Aalert(1)&tr=file%3A%2F%2F%2Fc%3A%2F", out var m, out _));
        Assert.Empty(m!.Trackers);
    }

    [Fact]
    public void Torrent_state_round_trips_and_rejects_garbage()
    {
        var state = new TorrentState { InfoHash = Hex, SkippedFiles = [1, 3], UploadedBytes = 42, ExtraTrackers = ["udp://t.example:1/announce"] };
        var back = TorrentState.Deserialize(state.Serialize());
        Assert.Equal([1, 3], back!.SkippedFiles);
        Assert.Equal(42, back.UploadedBytes);
        Assert.Null(TorrentState.Deserialize("{\"infoHash\":\"short\"}"));
        Assert.Null(TorrentState.Deserialize("not json"));
    }

    [Fact]
    public void Seeding_limits()
    {
        var o = new TorrentOptions { SeedRatioLimit = 1.0 };
        Assert.False(o.SeedingLimitReached(uploaded: 50, downloaded: 100, seedingSeconds: 0));
        Assert.True(o.SeedingLimitReached(uploaded: 100, downloaded: 100, seedingSeconds: 0));
        o = new TorrentOptions { SeedRatioLimit = 0, SeedTimeLimitMinutes = 1 };
        Assert.False(o.SeedingLimitReached(10_000, 1, 59));
        Assert.True(o.SeedingLimitReached(0, 1, 60));
        Assert.True(new TorrentOptions { SeedAfterDownload = false }.SeedingLimitReached(0, 1, 0));
    }
}

public class TorrentIpcTests
{
    private static JsonElement Payload(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement;
    private const string Magnet = "magnet:?xt=urn:btih:C12FE1C06BBA254A9DC9F519B335AA7C1367A88A&dn=x";

    [Fact]
    public void Add_torrent_accepts_a_magnet_or_a_torrent_address()
    {
        Assert.True(IpcParser.TryGetAddTorrent(Payload(new { magnet = Magnet, source = "browser" }), out var a, out _));
        Assert.NotNull(a!.Magnet);
        Assert.True(IpcParser.TryGetAddTorrent(Payload(new { url = "https://example.com/a.torrent", cookieHeader = "s=1", referrer = "https://example.com/" }), out var b, out _));
        Assert.Equal("https://example.com/a.torrent", b!.Url!.AbsoluteUri);
        Assert.Equal("s=1", b.CookieHeader);
    }

    [Fact]
    public void Add_torrent_refuses_paths_both_sources_and_bad_links()
    {
        Assert.False(IpcParser.TryGetAddTorrent(Payload(new { magnet = Magnet, path = @"C:\x.torrent" }), out _, out var e1));
        Assert.Equal("field_not_allowed", e1!.Code);
        Assert.False(IpcParser.TryGetAddTorrent(Payload(new { magnet = Magnet, url = "https://example.com/a.torrent" }), out _, out _));
        Assert.False(IpcParser.TryGetAddTorrent(Payload(new { }), out _, out _));
        Assert.False(IpcParser.TryGetAddTorrent(Payload(new { magnet = "magnet:?dn=x" }), out _, out var e2));
        Assert.Equal("invalid_magnet", e2!.Code);
        Assert.False(IpcParser.TryGetAddTorrent(Payload(new { url = "file:///c:/a.torrent" }), out _, out _));
    }

    [Fact]
    public void Open_torrent_file_needs_a_full_torrent_path()
    {
        var full = Path.Combine(Path.GetTempPath(), "a.torrent");
        Assert.True(IpcParser.TryGetOpenTorrentFile(Payload(new { path = full }), out var r, out _));
        Assert.Equal(Path.GetFullPath(full), r!.FilePath);
        Assert.False(IpcParser.TryGetOpenTorrentFile(Payload(new { path = "a.torrent" }), out _, out _));
        Assert.False(IpcParser.TryGetOpenTorrentFile(Payload(new { path = Path.Combine(Path.GetTempPath(), "a.exe") }), out _, out _));
    }

    [Fact]
    public async Task Native_host_never_forwards_local_file_requests_from_the_browser()
    {
        var host = new HostMessageProcessor(new AppForwarder("Vexrin.Tests.NoSuchPipe." + Guid.NewGuid().ToString("N"), appPath: "missing.exe"));
        var message = JsonSerializer.SerializeToUtf8Bytes(new
        {
            v = 1, id = "1", command = "open_torrent_file",
            payload = new { path = Path.Combine(Path.GetTempPath(), "a.torrent") },
        });
        var reply = JsonDocument.Parse(await host.ProcessAsync(message)).RootElement;
        Assert.False(reply.GetProperty("ok").GetBoolean());
        Assert.Equal("not_allowed", reply.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Native_host_checks_add_torrent_before_forwarding()
    {
        var host = new HostMessageProcessor(new AppForwarder("Vexrin.Tests.NoSuchPipe." + Guid.NewGuid().ToString("N"), appPath: "missing.exe"));
        var message = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, id = "2", command = "add_torrent", payload = new { magnet = "nope" } });
        var reply = JsonDocument.Parse(await host.ProcessAsync(message)).RootElement;
        Assert.Equal("invalid_magnet", reply.GetProperty("error").GetProperty("code").GetString());
    }
}

/// <summary>Real BitTorrent transfers between a local seeder and Vexrin's torrent engine (no internet needed).</summary>
public class TorrentEngineTests
{
    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static TorrentOptions LocalOnly(int port) => new()
    {
        ListenPort = port,
        EnableDht = false,
        EnableLocalPeerDiscovery = false,
        EnablePortForwarding = false,
        EnablePeerExchange = false,
        SeedRatioLimit = 0,
    };

    /// <summary>A folder with two random files, its torrent, and a MonoTorrent client seeding it on localhost.</summary>
    private sealed class Seeder : IAsyncDisposable
    {
        public required ClientEngine Engine { get; init; }
        public required TorrentManager Manager { get; init; }
        public required MonoTorrent.Torrent Torrent { get; init; }
        public required byte[] TorrentBytes { get; init; }
        public required Dictionary<string, byte[]> Files { get; init; }
        public required int Port { get; init; }

        public static async Task<Seeder> StartAsync(string root)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "seed", "pack")).FullName;
            var files = new Dictionary<string, byte[]>();
            var rnd = new Random(7);
            foreach (var (name, size) in new[] { ("movie.bin", 2_400_000), ("extras.bin", 900_000) })
            {
                var bytes = new byte[size];
                rnd.NextBytes(bytes);
                await File.WriteAllBytesAsync(Path.Combine(folder, name), bytes);
                files[name] = bytes;
            }
            var dict = await new TorrentCreator(TorrentType.V1Only).CreateAsync(new TorrentFileSource(folder));
            var torrentBytes = dict.Encode();
            var torrent = MonoTorrent.Torrent.Load(torrentBytes);

            var port = FreePort();
            var engine = new ClientEngine(new EngineSettingsBuilder
            {
                AllowPortForwarding = false,
                AllowLocalPeerDiscovery = false,
                DhtEndPoint = null,
                CacheDirectory = Path.Combine(root, "seed-cache"),
                // The test seeder never restarts: no fast-resume files to write (and to collide with on Windows).
                AutoSaveLoadFastResume = false,
                ListenEndPoints = new() { ["ipv4"] = new IPEndPoint(IPAddress.Loopback, port) },
            }.ToSettings());
            var manager = await engine.AddAsync(torrent, Path.Combine(root, "seed"));
            await manager.HashCheckAsync(autoStart: true);
            Assert.True(await WaitUntilAsync(() => manager.State == MonoTorrent.Client.TorrentState.Seeding, 10000));
            return new Seeder { Engine = engine, Manager = manager, Torrent = torrent, TorrentBytes = torrentBytes, Files = files, Port = port };
        }

        public async ValueTask DisposeAsync()
        {
            try { await Engine.StopAllAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception ex) when (ex is ObjectDisposedException or IOException)
            { /* MonoTorrent stop race or a cache file still open; the engine is disposed next anyway */ }
            Engine.Dispose();
        }
    }

    private static async Task<(DownloadManagerService Manager, TorrentEngine Torrents, SqliteDownloadRepository Repo)> BuildAsync(
        TempDir dir, TorrentOptions options)
    {
        var managerOptions = new DownloadManagerOptions
        {
            DefaultDirectory = Path.Combine(dir.Root, "out"),
            TempDirectory = Path.Combine(dir.Root, "tmp"),
        };
        managerOptions.Retry.MaxRetries = 0;
        var torrents = new TorrentEngine(Path.Combine(dir.Root, "data"), options);
        var repo = new SqliteDownloadRepository(Path.Combine(dir.Root, "db", "vexrin.sqlite"));
        var http = DownloadManager.Networking.DownloadHttpClientFactory.Create();
        var engine = new DownloadManager.Networking.RoutingDownloadEngine(
            new DownloadManager.Networking.HttpDownloadEngine(http, new EngineOptions(), new SpeedLimiter()), new NeverEngine(), torrents);
        var manager = new DownloadManagerService(repo, engine, managerOptions) { Torrents = torrents };
        await manager.InitializeAsync();
        return (manager, torrents, repo);
    }

    private sealed class NeverEngine : IDownloadEngine
    {
        public Task RunAsync(DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct) =>
            throw new InvalidOperationException("not used");
    }

    /// <summary>Connects Vexrin's running torrent to the seeder (there are no trackers or DHT in the test).</summary>
    private static async Task ConnectAsync(TorrentEngine torrents, DownloadItem item, Seeder seeder)
    {
        Assert.True(await WaitUntilAsync(() => item.Status == DownloadStatus.Downloading, 10000));
        for (var i = 0; i < 50; i++)
        {
            if (await torrents.AddPeerAsync(item, new IPEndPoint(IPAddress.Loopback, seeder.Port))) return;
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Preview_lists_files_and_keeps_a_copy_of_the_torrent()
    {
        using var dir = new TempDir();
        await using var seeder = await Seeder.StartAsync(dir.Root);
        await using var torrents = new TorrentEngine(Path.Combine(dir.Root, "data"), LocalOnly(FreePort()));

        var preview = await torrents.PreviewAsync(TorrentSource.FromData(seeder.TorrentBytes), CancellationToken.None);

        Assert.Equal("pack", preview.Name);
        Assert.Equal(seeder.Torrent.InfoHashes.V1!.ToHex().ToUpperInvariant(), preview.InfoHash);
        Assert.Equal(2, preview.Files.Count);
        Assert.Equal(3_300_000, preview.TotalBytes);
        Assert.True(File.Exists(preview.MetadataPath));
        await Assert.ThrowsAsync<InvalidDataException>(() => torrents.PreviewAsync(TorrentSource.FromData([1, 2, 3]), CancellationToken.None));
    }

    [Fact]
    public async Task Downloads_only_the_chosen_files_from_a_peer_and_keeps_seeding()
    {
        using var dir = new TempDir();
        await using var seeder = await Seeder.StartAsync(dir.Root);
        var options = LocalOnly(FreePort());
        options.SeedRatioLimit = 0; // seed without a ratio limit
        var (manager, torrents, repo) = await BuildAsync(dir, options);
        await using var _ = torrents;
        await using var __ = manager;

        var preview = await torrents.PreviewAsync(TorrentSource.FromData(seeder.TorrentBytes), CancellationToken.None);
        var extras = preview.Files.Single(f => f.Path.EndsWith("extras.bin")).Index;
        var (item, existing) = await manager.AddTorrentAsync(preview, skippedFiles: [extras]);
        Assert.False(existing);
        Assert.Equal(2_400_000, item.TotalBytes);

        await ConnectAsync(torrents, item, seeder);
        await manager.WaitAsync(item.Id);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(item.TotalBytes, item.DownloadedBytes);
        var folder = Path.Combine(manager.Items.Single().DestinationDirectory, "pack");
        Assert.Equal("pack", item.FileName);
        Assert.Equal(seeder.Files["movie.bin"], await File.ReadAllBytesAsync(Path.Combine(folder, "movie.bin")));
        Assert.False(File.Exists(Path.Combine(folder, "extras.bin")));

        // Seeding continues after the download (no limit set); stopping it is remembered.
        Assert.True(await WaitUntilAsync(() => item.TorrentLive?.IsSeeding == true, 10000));
        await manager.SetSeedingAsync(item.Id, seed: false);
        Assert.True(item.Torrent!.SeedingStopped);
        Assert.False(item.TorrentLive!.IsSeeding);

        // The torrent part survives a restart of the database layer.
        var stored = await repo.GetAsync(item.Id);
        Assert.Equal(preview.InfoHash, stored!.Torrent!.InfoHash);
        Assert.Equal([extras], stored.Torrent.SkippedFiles);

        // Adding the same torrent again returns the existing download.
        var again = await manager.AddTorrentAsync(preview);
        Assert.True(again.Existing);
        Assert.Equal(item.Id, again.Item.Id);
    }

    [Fact]
    public async Task Pause_resume_and_delete_with_files()
    {
        using var dir = new TempDir();
        await using var seeder = await Seeder.StartAsync(dir.Root);
        var options = LocalOnly(FreePort());
        options.SeedAfterDownload = false;
        var (manager, torrents, _) = await BuildAsync(dir, options);
        await using var t = torrents;
        await using var m = manager;

        var preview = await torrents.PreviewAsync(TorrentSource.FromData(seeder.TorrentBytes), CancellationToken.None);
        var (item, _) = await manager.AddTorrentAsync(preview);
        await ConnectAsync(torrents, item, seeder);
        await manager.PauseAsync(item.Id);
        Assert.Equal(DownloadStatus.Paused, item.Status);

        await manager.StartAsync(item.Id);
        await ConnectAsync(torrents, item, seeder);
        await manager.WaitAsync(item.Id);
        Assert.Equal(DownloadStatus.Completed, item.Status);
        var folder = Path.Combine(item.DestinationDirectory, "pack");
        Assert.Equal(seeder.Files["extras.bin"], await File.ReadAllBytesAsync(Path.Combine(folder, "extras.bin")));
        // No seeding when it is turned off.
        Assert.False(item.TorrentLive?.IsSeeding ?? false);

        await manager.DeleteAsync(item.Id, deleteFile: true);
        Assert.False(File.Exists(Path.Combine(folder, "movie.bin")));
        Assert.False(File.Exists(preview.MetadataPath));
        Assert.Empty(manager.Items);
    }

    [Fact]
    public async Task Magnet_only_download_gets_the_file_list_from_the_peer()
    {
        using var dir = new TempDir();
        await using var seeder = await Seeder.StartAsync(dir.Root);
        var options = LocalOnly(FreePort());
        options.SeedAfterDownload = false;
        var (manager, torrents, _) = await BuildAsync(dir, options);
        await using var t = torrents;
        await using var m = manager;

        var hash = seeder.Torrent.InfoHashes.V1!.ToHex();
        Assert.True(MagnetLinks.TryParse($"magnet:?xt=urn:btih:{hash}&dn=pack", out var magnet, out _));
        var (item, _) = await manager.AddTorrentAsync(null, magnet);
        Assert.Equal(-1, item.TotalBytes);

        await ConnectAsync(torrents, item, seeder);
        await manager.WaitAsync(item.Id);

        Assert.Equal(DownloadStatus.Completed, item.Status);
        Assert.Equal(3_300_000, item.TotalBytes);
        Assert.NotNull(item.Torrent!.MetadataPath);
        Assert.Equal(seeder.Files["movie.bin"], await File.ReadAllBytesAsync(Path.Combine(item.DestinationDirectory, "pack", "movie.bin")));
    }
}
