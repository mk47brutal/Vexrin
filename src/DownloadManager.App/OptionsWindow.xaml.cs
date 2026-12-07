using System.Globalization;
using System.IO;
using System.Windows;
using DownloadManager.Core;

namespace DownloadManager.UI;

public partial class OptionsWindow : Window
{
    public OptionsWindow()
    {
        InitializeComponent();
        ShowToolsStatus();
        AboutText.Text = "Vexrin " + (typeof(OptionsWindow).Assembly.GetName().Version?.ToString(3) ?? "");
        var s = App.Settings.Current;
        ConnectionsBox.Text = s.MaxConnections.ToString(CultureInfo.InvariantCulture);
        SpeedBox.Text = s.SpeedLimitKBps.ToString(CultureInfo.InvariantCulture);
        RetriesBox.Text = s.MaxRetries.ToString(CultureInfo.InvariantCulture);
        DelayBox.Text = s.RetryBaseDelaySeconds.ToString("0.##", CultureInfo.InvariantCulture);
        ThemeBox.SelectedIndex = s.Theme switch { "Light" => 1, _ => 2 };
        AccentBox.SelectedIndex = Math.Max(0, Array.IndexOf(Theme.Accents, s.Accent == "Terracotta" ? "Purple" : s.Accent));
        EmbedBox.IsChecked = s.EmbedVideoExtras;
        AutoCategorizeBox.IsChecked = s.AutoCategorize;
        NotifyBox.IsChecked = s.NotifyOnComplete;
        TrayBox.IsChecked = s.MinimizeToTray;
        StartupBox.IsChecked = s.StartWithWindows;
        UpdatesBox.IsChecked = s.CheckForUpdates;
        ConcurrentBox.Text = App.Manager.GetQueue(QueueInfo.MainName).MaxConcurrent.ToString(CultureInfo.InvariantCulture);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(ConnectionsBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var connections) || connections is < 1 or > 16)
        { ErrorText.Text = "Connections must be a whole number from 1 to 16."; return; }
        if (!int.TryParse(ConcurrentBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var concurrent) || concurrent is < 1 or > 10)
        { ErrorText.Text = "Simultaneous downloads must be a whole number from 1 to 10."; return; }
        if (!long.TryParse(SpeedBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var speed) || speed < 0)
        { ErrorText.Text = "Speed limit must be 0 or a positive number."; return; }
        if (!int.TryParse(RetriesBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var retries) || retries is < 0 or > 20)
        { ErrorText.Text = "Retries must be a whole number from 0 to 20."; return; }
        if (!double.TryParse(DelayBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var delay) || delay is < 0 or > 300)
        { ErrorText.Text = "Retry delay must be between 0 and 300 seconds."; return; }

        try
        {
            await App.Settings.SaveAsync(new AppSettings
            {
                MaxConnections = connections,
                SpeedLimitKBps = speed,
                MaxRetries = retries,
                RetryBaseDelaySeconds = delay,
                Theme = ThemeBox.SelectedIndex switch { 1 => "Light", 2 => "Dark", _ => "Dark" },
                Accent = Theme.Accents[Math.Clamp(AccentBox.SelectedIndex, 0, Theme.Accents.Length - 1)],
                EmbedVideoExtras = EmbedBox.IsChecked == true,
                DownloadFolder = App.Settings.Current.DownloadFolder,
                AutoCategorize = AutoCategorizeBox.IsChecked == true,
                NotifyOnComplete = NotifyBox.IsChecked == true,
                MinimizeToTray = TrayBox.IsChecked == true,
                StartWithWindows = StartupBox.IsChecked == true,
                CheckForUpdates = UpdatesBox.IsChecked == true,
                SkippedUpdateVersion = App.Settings.Current.SkippedUpdateVersion,
            });
            Theme.Apply(App.Settings.Current.Theme, App.Settings.Current.Accent);
            StartupRegistration.Set(App.Settings.Current.StartWithWindows);

            var main = App.Manager.GetQueue(QueueInfo.MainName);
            main.MaxConcurrent = concurrent;
            await App.Manager.UpdateQueueAsync(main);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = "Could not save: " + ex.Message;
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e) =>
        await App.Updates.CheckAsync(userInitiated: true, owner: this);

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(App.Tools.LogPath)) { ToolsStatus.Text = "There is no log yet: no YouTube download has been tried."; return; }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(App.Tools.LogPath) { UseShellExecute = true });
        }
        catch (Exception ex) { ToolsStatus.Text = "Could not open the log: " + ex.Message; }
    }

    private void ShowToolsStatus()
    {
        var t = App.Tools;
        ToolsStatus.Text = t.AreInstalled
            ? "Ready. Vexrin checks for a newer yt-dlp every few days."
            : "Not set up yet. The tools (a download of roughly 200 MB) are downloaded the first time you save a YouTube video.";
    }

    private async void UpdateTools_Click(object sender, RoutedEventArgs e)
    {
        UpdateToolsButton.IsEnabled = false;
        var status = new Progress<string>(text => ToolsStatus.Text = text);
        try
        {
            if (!App.Tools.AreInstalled) await App.Tools.EnsureInstalledAsync(status, CancellationToken.None);
            ToolsStatus.Text = await App.Tools.UpdateYtDlpAsync(status, CancellationToken.None);
        }
        catch (Exception ex) { ToolsStatus.Text = "Could not update: " + ex.Message; }
        finally { UpdateToolsButton.IsEnabled = true; }
    }
}
