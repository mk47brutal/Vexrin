using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using DownloadManager.Core;
using DownloadManager.Core.Ipc;
using DownloadManager.Core.Net;
using DownloadManager.Core.Torrents;
using DownloadManager.Networking;
using DownloadManager.Storage;
using DownloadManager.Torrent;

namespace DownloadManager.UI;

public partial class App : Application
{
    public static DownloadManagerService Manager { get; private set; } = null!;
    public static AppSettingsStore Settings { get; private set; } = null!;
    public static ToolManager Tools { get; private set; } = null!;
    internal static UpdateService Updates { get; private set; } = null!;
    public static LicenseService License { get; private set; } = null!;
    public static TorrentEngine Torrents { get; private set; } = null!;
    private static HttpClient _http = null!;
    internal static HttpClient Http => _http;

    /// <summary>True once the user chose Exit (or Windows is shutting down): the window may then really close.</summary>
    public static bool IsExiting { get; private set; }
    public static MainWindow? MainWin { get; private set; }
    internal static TrayService? Tray { get; private set; }

    private static Mutex? _singleInstance;
    private IpcPipeServer? _ipc;
    private QueueScheduler? _scheduler;

    private static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vexrin");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // One instance only: two copies would fight over the database and the IPC pipe.
        _singleInstance = new Mutex(true, @"Local\Vexrin.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            // Started by Windows for a magnet link or a .torrent file: hand it to the running Vexrin and leave quietly.
            if (await ForwardToRunningAppAsync(e.Args))
            {
                Shutdown(0);
                return;
            }
            if (!e.Args.Contains("--minimized"))
                MessageBox.Show("Vexrin is already running. Look for its window in the taskbar.", "Vexrin",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash(args.Exception);
            MessageBox.Show(args.Exception.Message, "Vexrin - unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        try
        {
            Directory.CreateDirectory(DataDir);
            License = new LicenseService(DataDir);
            var repo = new SqliteDownloadRepository(Path.Combine(DataDir, "vexrin.sqlite"));
            var engineOptions = new EngineOptions();
            var limiter = new SpeedLimiter();
            var managerOptions = new DownloadManagerOptions
            {
                TempDirectory = Path.Combine(DataDir, "Temp"),
                PartialFilesInDestination = true,
            };
            var http = DownloadHttpClientFactory.Create();
            _http = http;
            Tools = new ToolManager(http, Path.Combine(DataDir, "tools"));
            // Plain files use the HTTP engine; YouTube links go to yt-dlp; magnet links and .torrent files to BitTorrent.
            var mediaEngine = new YtDlpEngine(Tools, engineOptions, limiter);
            var torrentOptions = new TorrentOptions();
            Torrents = new TorrentEngine(DataDir, torrentOptions);
            var engine = new RoutingDownloadEngine(new HttpDownloadEngine(http, engineOptions, limiter), mediaEngine, Torrents);
            Manager = new DownloadManagerService(repo, engine, managerOptions, license: License) { Torrents = Torrents };

            // Settings must be applied before downloads resume, so the first transfers already use them.
            await repo.InitializeAsync();
            Settings = new AppSettingsStore(repo, engineOptions, limiter, managerOptions, torrentOptions)
            {
                AfterSave = () => Torrents.ApplyOptionsAsync(),
            };
            await Settings.LoadAsync();
            await Manager.InitializeAsync();
            ResumeSeeding();

            _scheduler = new QueueScheduler(Manager);
            _scheduler.Start();

            // Browser integration: the native host talks to this pipe (current user only).
            var handler = new IpcCommandHandler(Manager, managerOptions, OpenFolderAsync, license: License,
                probeMedia: (probe, ct) => mediaEngine.ProbeAsync(
                    probe.Url.AbsoluteUri, probe.CookieHeader, probe.UserAgent, probe.Referrer, ct),
                addTorrent: HandleTorrentRequestAsync);
            _ipc = new IpcPipeServer(handler);
            _ipc.Start();

            Updates = new UpdateService(http, DataDir);
            Updates.Start();

            // Keep the persisted settings model backward-compatible, while making the new default visual style dark purple.
            var startupTheme = Settings.Current.Theme == "Light" ? "Light" : "Dark";
            var startupAccent = Settings.Current.Accent == "Terracotta" ? "Purple" : Settings.Current.Accent;
            Theme.Apply(startupTheme, startupAccent);
            StartupRegistration.Set(Settings.Current.StartWithWindows);
            SessionEnding += (_, _) => IsExiting = true;

            var window = new MainWindow();
            MainWin = window;
            if (!License.Current.CanDownload)
                await window.Dispatcher.InvokeAsync(window.OpenLicenseWindow);
            Tray = new TrayService(ShowMainWindow, ExitApp);

            var startHidden = e.Args.Contains("--minimized");
            if (startHidden && Settings.Current.MinimizeToTray)
            {
                // Started by the browser extension or Windows: live in the tray, no window flash.
            }
            else
            {
                if (startHidden) window.WindowState = WindowState.Minimized;
                window.Show();
            }

            // Vexrin was opened with a magnet link or a .torrent file (double-click, or a link in another app).
            foreach (var request in TorrentRequestsFromArgs(e.Args))
                await HandleTorrentRequestAsync(request, CancellationToken.None);
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            MessageBox.Show($"Vexrin could not start:\n\n{ex.Message}", "Vexrin", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    // ---------------- torrents ----------------

    /// <summary>Finished torrents keep sharing with other peers after a restart (until their seeding limit).</summary>
    private static void ResumeSeeding()
    {
        foreach (var item in Manager.Items.Where(i => i.IsTorrent && i.Status == DownloadStatus.Completed && !i.Torrent!.SeedingStopped))
        {
            _ = Task.Run(async () =>
            {
                try { await Torrents.StartSeedingAsync(item); }
                catch (Exception ex) { LogCrash(ex); }
            });
        }
    }

    /// <summary>
    /// A torrent from the browser extension, from Windows (file or magnet link opened with Vexrin) or from a second
    /// Vexrin.exe: show the Add torrent window so the user picks the files. Web links are fetched first, so the
    /// browser hears about a failure (and keeps its own download).
    /// </summary>
    internal static async Task<TorrentRequestResult> HandleTorrentRequestAsync(AddTorrentRequest request, CancellationToken ct)
    {
        if (request.Magnet is { } magnet)
        {
            if (Manager.FindTorrent(magnet.InfoHash) is { } known) return new TorrentRequestResult("duplicate", known.FileName);
            await Current.Dispatcher.InvokeAsync(() =>
            {
                ShowMainWindow();
                TorrentUi.ShowAdd(TorrentSource.FromMagnet(magnet.Link), magnet.Name ?? "Magnet link", magnet);
            });
            return new TorrentRequestResult("opened", magnet.Name);
        }

        if (request.FilePath is { } path)
        {
            if (!File.Exists(path)) throw new InvalidOperationException("The .torrent file was not found.");
            await Current.Dispatcher.InvokeAsync(() =>
            {
                ShowMainWindow();
                TorrentUi.ShowAdd(TorrentSource.FromFile(path), Path.GetFileNameWithoutExtension(path));
            });
            return new TorrentRequestResult("opened", Path.GetFileName(path));
        }

        byte[] bytes;
        try
        {
            bytes = await TorrentFileFetcher.FetchAsync(_http,
                new DownloadRequestContext(request.Url!.AbsoluteUri, Referrer: request.Referrer, UserAgent: request.UserAgent,
                    CookieHeader: request.CookieHeader), ct);
        }
        catch (DownloadException ex)
        {
            throw new InvalidOperationException("Could not get the .torrent file: " + ex.Message, ex);
        }
        var label = string.IsNullOrWhiteSpace(request.FileName) ? "Torrent" : Path.GetFileNameWithoutExtension(request.FileName);
        await Current.Dispatcher.InvokeAsync(() =>
        {
            ShowMainWindow();
            TorrentUi.ShowAdd(TorrentSource.FromData(bytes), label);
        });
        return new TorrentRequestResult("opened", request.FileName);
    }

    /// <summary>Magnet links and .torrent files on the command line (Windows passes them when Vexrin is their handler).</summary>
    private static IEnumerable<AddTorrentRequest> TorrentRequestsFromArgs(string[] args)
    {
        foreach (var arg in args)
        {
            if (MagnetLinks.TryParse(arg, out var magnet, out _))
                yield return new AddTorrentRequest(magnet, null, null, "windows");
            else if (arg.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(arg) && File.Exists(arg))
                yield return new AddTorrentRequest(null, null, Path.GetFullPath(arg), "windows");
        }
    }

    /// <summary>Sends this process's torrent arguments to the Vexrin that is already running. False when there were none.</summary>
    private static async Task<bool> ForwardToRunningAppAsync(string[] args)
    {
        var requests = TorrentRequestsFromArgs(args).ToList();
        if (requests.Count == 0) return false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            foreach (var request in requests)
            {
                await using var pipe = new NamedPipeClientStream(".", IpcProtocol.PipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(5000, timeout.Token);
                var message = request.Magnet is { } magnet
                    ? new { v = IpcProtocol.Version, id = "windows", command = "add_torrent", payload = (object)new { magnet = magnet.Link, source = "windows" } }
                    : new { v = IpcProtocol.Version, id = "windows", command = "open_torrent_file", payload = (object)new { path = request.FilePath, source = "windows" } };
                await IpcFraming.WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(message), timeout.Token);
                await IpcFraming.ReadFrameAsync(pipe, IpcProtocol.MaxResponseBytes, timeout.Token);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false; // the running copy did not answer: fall back to the "already running" message
        }
    }

    public static void ShowMainWindow()
    {
        var w = MainWin;
        if (w is null) return;
        if (!w.IsVisible) w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    public static void ExitApp()
    {
        IsExiting = true;
        Current.Shutdown();
    }

    private static Task OpenFolderAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Tray?.Dispose(); } catch { /* shutting down */ }
        try { _scheduler?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)); } catch { /* shutting down */ }
        try { _ipc?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)); } catch { /* shutting down */ }
        // Pauses running downloads and persists their state so they resume next launch.
        try { Manager?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10)); } catch { /* shutting down */ }
        // Stops seeding and keeps each torrent's upload total.
        try { Torrents?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(15)); } catch { /* shutting down */ }
        try { Manager?.SaveTorrentsAsync().Wait(TimeSpan.FromSeconds(5)); } catch { /* shutting down */ }
        base.OnExit(e);
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.AppendAllText(Path.Combine(DataDir, "crash.log"), $"{DateTime.Now:O}\n{ex}\n\n");
        }
        catch { /* nothing more we can do */ }
    }
}
