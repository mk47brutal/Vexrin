using System.Diagnostics;
using System.IO;
using System.Windows;
using DownloadManager.Core;
using DownloadManager.Core.Ipc;
using DownloadManager.Networking;
using DownloadManager.Storage;

namespace DownloadManager.UI;

public partial class App : Application
{
    public static DownloadManagerService Manager { get; private set; } = null!;
    public static AppSettingsStore Settings { get; private set; } = null!;
    public static ToolManager Tools { get; private set; } = null!;
    internal static UpdateService Updates { get; private set; } = null!;
    public static LicenseService License { get; private set; } = null!;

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
            Tools = new ToolManager(http, Path.Combine(DataDir, "tools"));
            // Plain files use the HTTP engine; YouTube links go to yt-dlp.
            var mediaEngine = new YtDlpEngine(Tools, engineOptions, limiter);
            var engine = new RoutingDownloadEngine(new HttpDownloadEngine(http, engineOptions, limiter), mediaEngine);
            Manager = new DownloadManagerService(repo, engine, managerOptions, license: License);

            // Settings must be applied before downloads resume, so the first transfers already use them.
            await repo.InitializeAsync();
            Settings = new AppSettingsStore(repo, engineOptions, limiter, managerOptions);
            await Settings.LoadAsync();
            await Manager.InitializeAsync();

            _scheduler = new QueueScheduler(Manager);
            _scheduler.Start();

            // Browser integration: the native host talks to this pipe (current user only).
            var handler = new IpcCommandHandler(Manager, managerOptions, OpenFolderAsync, license: License,
                probeMedia: (probe, ct) => mediaEngine.ProbeAsync(
                    probe.Url.AbsoluteUri, probe.CookieHeader, probe.UserAgent, probe.Referrer, ct));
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
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            MessageBox.Show($"Vexrin could not start:\n\n{ex.Message}", "Vexrin", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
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
