using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DownloadManager.Core;
using DownloadManager.Networking;

namespace DownloadManager.UI;

/// <summary>
/// In-app updates: looks for a newer installer on GitHub Releases (shortly after start-up and once a day, when enabled),
/// asks the user, downloads and verifies it, then runs it silently and closes Vexrin; the installer starts Vexrin again.
/// Nothing is downloaded or installed without the user saying yes.
/// </summary>
internal sealed class UpdateService
{
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly UpdateChecker _checker;
    private readonly string _downloadDirectory;
    private readonly DispatcherTimer _timer = new() { Interval = CheckInterval };
    private bool _busy;

    /// <summary>Raised on the UI thread when a check finds a newer version, so the main window can show its notice.</summary>
    public event Action<UpdateInfo>? UpdateAvailable;

    public UpdateService(HttpClient http, string dataDirectory)
    {
        var current = typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);
        _checker = new UpdateChecker(http, current);
        _downloadDirectory = Path.Combine(dataDirectory, "updates");
        _timer.Tick += async (_, _) => await CheckAsync(userInitiated: false);
    }

    public void Start()
    {
        CleanOldInstallers();
        _ = Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(FirstCheckDelay);
            await CheckAsync(userInitiated: false);
            _timer.Start();
        });
    }

    /// <summary>Checks now. A user-initiated check also reports "up to date" and errors; an automatic one stays quiet.</summary>
    public async Task CheckAsync(bool userInitiated, Window? owner = null)
    {
        if (_busy) return;
        if (!userInitiated && !App.Settings.Current.CheckForUpdates) return;
        _busy = true;
        try
        {
            UpdateInfo? update;
            try { update = await _checker.CheckAsync(); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or DownloadException or System.Text.Json.JsonException)
            {
                if (userInitiated) Show(owner, "Could not check for updates: " + ex.Message, MessageBoxImage.Warning);
                return;
            }

            if (update is null)
            {
                if (userInitiated) Show(owner, "You have the latest version of Vexrin.", MessageBoxImage.Information);
                return;
            }
            if (!userInitiated && App.Settings.Current.SkippedUpdateVersion == update.Version.ToString()) return;

            // Show a notice on the main window instead of a surprise modal; the user installs it when ready.
            Application.Current.Dispatcher.Invoke(() => UpdateAvailable?.Invoke(update));
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Downloads the verified installer and runs it, then closes Vexrin so the installer can replace it.</summary>
    public async Task InstallAsync(UpdateInfo update, Window? owner = null)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            string installer;
            Mouse.OverrideCursor = Cursors.Wait;
            try { installer = await _checker.DownloadAsync(update, _downloadDirectory); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or DownloadException or TaskCanceledException)
            {
                Show(owner, "The update could not be downloaded: " + ex.Message, MessageBoxImage.Warning);
                return;
            }
            finally { Mouse.OverrideCursor = null; }

            try
            {
                var start = new ProcessStartInfo(installer) { UseShellExecute = true };   // UseShellExecute: allows the UAC prompt
                foreach (var arg in UpdateChecker.InstallerArguments) start.ArgumentList.Add(arg);
                Process.Start(start);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // Most often the user declined the administrator prompt.
                Show(owner, "The update was not installed: " + ex.Message, MessageBoxImage.Warning);
                return;
            }

            App.ExitApp();   // pauses and saves downloads; the installer waits for Vexrin to close, then starts it again
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>The version shown in the main-window notice, e.g. "1.7.8".</summary>
    public static string DisplayVersion(Version v) => Display(v);

    private static Version Current => typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0);

    private static string Display(Version v) => v.Build > 0 ? v.ToString(3) : v.ToString(2);

    private static void Show(Window? owner, string text, MessageBoxImage icon)
    {
        if (owner is not null) MessageBox.Show(owner, text, "Vexrin", MessageBoxButton.OK, icon);
        else MessageBox.Show(text, "Vexrin", MessageBoxButton.OK, icon);
    }

    private void CleanOldInstallers()
    {
        try
        {
            if (!Directory.Exists(_downloadDirectory)) return;
            foreach (var file in Directory.EnumerateFiles(_downloadDirectory))
                File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
