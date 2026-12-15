using System.Globalization;
using System.Windows;
using Microsoft.Win32;
using DownloadManager.Core;

namespace DownloadManager.UI;

public partial class StreamClipperWindow : Window
{
    private readonly IMediaClipService _clips;
    private readonly ILiveStreamRecorder _recorder;
    private MediaClipSource? _localSource;
    private ILiveStreamRecordingSession? _liveSession;
    private string? _completedRecordingPath;
    private IReadOnlyList<LiveClipMarker> _recordedMarkers = [];

    public StreamClipperWindow(IMediaClipService clips, ILiveStreamRecorder recorder)
    {
        InitializeComponent();
        _clips = clips;
        _recorder = recorder;
        LocalProgress.Value = 0;
    }

    private void BrowseLocalInput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a video or audio file",
            Filter = "Media files|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.mp3;*.m4a;*.wav;*.flac|All files|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;
        LocalInputBox.Text = dialog.FileName;
        var directory = Path.GetDirectoryName(dialog.FileName)!;
        LocalOutputBox.Text = Path.Combine(directory, Path.GetFileNameWithoutExtension(dialog.FileName) + "-clip.mp4");
        _localSource = null;
        LocalStatusText.Text = "File selected. Inspect it to read its duration.";
    }

    private void BrowseLocalOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Save clip", Filter = "MP4 video|*.mp4|MKV video|*.mkv|All files|*.*", AddExtension = true };
        if (dialog.ShowDialog(this) == true) LocalOutputBox.Text = dialog.FileName;
    }

    private async void InspectLocal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            LocalStatusText.Text = "Preparing media tools…";
            await EnsureMediaToolsAsync(LocalStatusText);
            LocalStatusText.Text = "Inspecting media…";
            _localSource = await _clips.ProbeAsync(LocalInputBox.Text);
            LocalEndBox.Text = Format(_localSource.Duration);
            LocalStatusText.Text = $"Duration: {Format(_localSource.Duration)} · Video: {(_localSource.HasVideo ? "yes" : "no")} · Audio: {(_localSource.HasAudio ? "yes" : "no")}";
        }
        catch (Exception ex) { LocalStatusText.Text = ex.Message; }
    }

    private async void CreateLocalClip_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_localSource is null || !string.Equals(_localSource.Path, Path.GetFullPath(LocalInputBox.Text), StringComparison.OrdinalIgnoreCase))
                _localSource = await _clips.ProbeAsync(LocalInputBox.Text);

            await EnsureMediaToolsAsync(LocalStatusText);
            var start = ParseTime(LocalStartBox.Text);
            var end = ParseTime(LocalEndBox.Text);
            LocalProgress.Value = 0;
            LocalStatusText.Text = "Creating clip…";
            var progress = new InlineProgress<MediaClipProgress>(p =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (p.Percent is double percent) LocalProgress.Value = percent;
                    LocalStatusText.Text = p.Percent is double value ? $"Exporting… {value:0}%" : "Exporting…";
                });
            });
            await _clips.ClipAsync(new MediaClipRequest(LocalInputBox.Text, LocalOutputBox.Text, start, end, FrameAccurateBox.IsChecked == true), progress);
            LocalProgress.Value = 100;
            LocalStatusText.Text = $"Clip saved: {LocalOutputBox.Text}";
        }
        catch (Exception ex) { LocalStatusText.Text = ex.Message; }
    }

    private void BrowseLiveOutput_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Save live recording", Filter = "MP4 video|*.mp4|MKV video|*.mkv", AddExtension = true };
        if (dialog.ShowDialog(this) == true) LiveOutputBox.Text = dialog.FileName;
    }

    private async void StartLive_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Uri.TryCreate(LiveUrlBox.Text.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new ArgumentException("Enter a valid direct HTTP(S) stream URL.");
            await EnsureMediaToolsAsync(LiveStatusText);
            var progress = new InlineProgress<LiveRecordingProgress>(p => Dispatcher.Invoke(() =>
                LiveStatusText.Text = $"Recording · {p.Elapsed:hh\\:mm\\:ss} · {p.BytesWritten.GetValueOrDefault() / 1048576.0:0.0} MB"));
            _liveSession = await _recorder.StartAsync(uri, LiveOutputBox.Text, progress);
            _completedRecordingPath = null;
            StartLiveButton.IsEnabled = false;
            MarkLiveButton.IsEnabled = true;
            StopLiveButton.IsEnabled = true;
            LiveProgress.Visibility = Visibility.Visible;
            LiveStatusText.Text = "Recording live stream…";
        }
        catch (Exception ex) { LiveStatusText.Text = ex.Message; }
    }

    private void MarkLive_Click(object sender, RoutedEventArgs e)
    {
        if (_liveSession is null) return;
        var marker = _liveSession.AddMarker();
        MarkersList.Items.Add(new System.Windows.Controls.ListBoxItem { Content = $"{Format(marker.Position)} — {marker.Label}", Tag = marker });
    }

    private async void StopLive_Click(object sender, RoutedEventArgs e)
    {
        if (_liveSession is null) return;
        StopLiveButton.IsEnabled = false;
        try
        {
            await _liveSession.StopAsync();
            _recordedMarkers = _liveSession.Markers;
            _completedRecordingPath = LiveOutputBox.Text;
            LiveClipOutputBox.Text = Path.Combine(Path.GetDirectoryName(_completedRecordingPath)!, Path.GetFileNameWithoutExtension(_completedRecordingPath) + "-clip.mp4");
            LiveStatusText.Text = $"Recording saved: {_completedRecordingPath}. Use the Local Video tab to trim it.";
        }
        catch (Exception ex) { LiveStatusText.Text = ex.Message + " A partial recording may be recoverable beside the destination file."; }
        finally
        {
            await _liveSession.DisposeAsync();
            _liveSession = null;
            StartLiveButton.IsEnabled = true;
            MarkLiveButton.IsEnabled = false;
            LiveProgress.Visibility = Visibility.Collapsed;
        }
    }


    private void SetLiveStart_Click(object sender, RoutedEventArgs e)
    {
        if (MarkersList.SelectedItem is System.Windows.Controls.ListBoxItem { Tag: LiveClipMarker marker })
            LiveClipStartBox.Text = Format(marker.Position);
    }

    private void SetLiveEnd_Click(object sender, RoutedEventArgs e)
    {
        if (MarkersList.SelectedItem is System.Windows.Controls.ListBoxItem { Tag: LiveClipMarker marker })
            LiveClipEndBox.Text = Format(marker.Position);
    }

    private async void ExportLiveClip_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_completedRecordingPath) || !File.Exists(_completedRecordingPath))
                throw new InvalidOperationException("Stop and finalize a live recording before exporting a clip.");
            await EnsureMediaToolsAsync(LiveStatusText);
            var progress = new InlineProgress<MediaClipProgress>(p => Dispatcher.Invoke(() =>
                LiveStatusText.Text = p.Percent is double value ? $"Exporting live clip… {value:0}%" : "Exporting live clip…"));
            await _clips.ClipAsync(new MediaClipRequest(
                _completedRecordingPath, LiveClipOutputBox.Text,
                ParseTime(LiveClipStartBox.Text), ParseTime(LiveClipEndBox.Text)), progress);
            LiveStatusText.Text = $"Clip saved: {LiveClipOutputBox.Text}";
        }
        catch (Exception ex) { LiveStatusText.Text = ex.Message; }
    }

    private async Task EnsureMediaToolsAsync(System.Windows.Controls.TextBlock status)
    {
        if (App.Tools.AreInstalled && File.Exists(App.Tools.FfprobePath)) return;
        await App.Tools.EnsureInstalledAsync(new InlineProgress<string>(message =>
            Dispatcher.Invoke(() => status.Text = message)), CancellationToken.None);
        if (!File.Exists(App.Tools.FfprobePath))
            throw new MediaToolsNotReadyException("FFprobe is missing. Repair VEXRIN's media tools and try again.");
    }

    protected override async void OnClosed(EventArgs e)
    {
        if (_liveSession is not null)
        {
            await _liveSession.DisposeAsync();
            _liveSession = null;
        }
        base.OnClosed(e);
    }

    private static TimeSpan ParseTime(string value)
    {
        if (!TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var time) || time < TimeSpan.Zero)
            throw new FormatException("Enter a valid time in HH:MM:SS format.");
        return time;
    }

    private static string Format(TimeSpan value) =>
        value.TotalHours.ToString("00", CultureInfo.InvariantCulture) + ":" +
        value.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
        value.Seconds.ToString("00", CultureInfo.InvariantCulture);
}
