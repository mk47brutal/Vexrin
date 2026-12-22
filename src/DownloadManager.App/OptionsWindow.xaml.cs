using System.Globalization;
using System.IO;
using System.Windows;
using DownloadManager.Core;

namespace DownloadManager.UI;

public partial class OptionsWindow : Window
{
    /// <summary>The theme showing when the window opened; Cancel (or closing without saving) goes back to it.</summary>
    private readonly string _themeAtOpen = ThemeManager.Current;

    public OptionsWindow()
    {
        InitializeComponent();
        ThemeBox.ItemsSource = ThemeManager.Available;
        ThemeBox.SelectedItem = ThemeManager.Available.FirstOrDefault(t => t.Name == ThemeManager.Current) ?? ThemeManager.Available[0];
        Closed += (_, _) =>
        {
            if (DialogResult != true && ThemeManager.Current != _themeAtOpen) ThemeManager.Apply(_themeAtOpen);
        };
        ShowToolsStatus();
        AboutText.Text = "Vexrin " + (typeof(OptionsWindow).Assembly.GetName().Version?.ToString(3) ?? "");
        var s = App.Settings.Current;
        ConnectionsBox.Text = s.MaxConnections.ToString(CultureInfo.InvariantCulture);
        SpeedBox.Text = s.SpeedLimitKBps.ToString(CultureInfo.InvariantCulture);
        RetriesBox.Text = s.MaxRetries.ToString(CultureInfo.InvariantCulture);
        DelayBox.Text = s.RetryBaseDelaySeconds.ToString("0.##", CultureInfo.InvariantCulture);
        EmbedBox.IsChecked = s.EmbedVideoExtras;
        AutoCategorizeBox.IsChecked = s.AutoCategorize;
        NotifyBox.IsChecked = s.NotifyOnComplete;
        ScanBox.IsChecked = s.ScanDownloads;
        DynamicSegmentationBox.IsChecked = s.DynamicSegmentation;
        TrayBox.IsChecked = s.MinimizeToTray;
        StartupBox.IsChecked = s.StartWithWindows;
        UpdatesBox.IsChecked = s.CheckForUpdates;
        ConcurrentBox.Text = App.Manager.GetQueue(QueueInfo.MainName).MaxConcurrent.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Live preview: the whole app switches as soon as a theme is picked.</summary>
    private void ThemeBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ThemeBox.SelectedItem is ThemeInfo theme && theme.Name != ThemeManager.Current) ThemeManager.Apply(theme.Name);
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
            // Start from the saved settings so values this window does not show (torrent settings, the download
            // folder, a skipped update) are kept.
            var settings = App.Settings.Current.Normalized();
            settings.MaxConnections = connections;
            settings.SpeedLimitKBps = speed;
            settings.MaxRetries = retries;
            settings.RetryBaseDelaySeconds = delay;
            settings.Theme = (ThemeBox.SelectedItem as ThemeInfo)?.Name ?? ThemeManager.Current;
            settings.EmbedVideoExtras = EmbedBox.IsChecked == true;
            settings.AutoCategorize = AutoCategorizeBox.IsChecked == true;
            settings.NotifyOnComplete = NotifyBox.IsChecked == true;
            settings.ScanDownloads = ScanBox.IsChecked == true;
            settings.DynamicSegmentation = DynamicSegmentationBox.IsChecked == true;
            settings.MinimizeToTray = TrayBox.IsChecked == true;
            settings.StartWithWindows = StartupBox.IsChecked == true;
            settings.CheckForUpdates = UpdatesBox.IsChecked == true;
            await App.Settings.SaveAsync(settings);
            ThemeManager.Apply(App.Settings.Current.Theme);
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
