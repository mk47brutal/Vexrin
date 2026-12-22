using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using System.Windows.Media.Animation;
using DownloadManager.Core;
using DownloadManager.Core.Net;
using DownloadManager.Core.Torrents;
using DownloadManager.Networking;

namespace DownloadManager.UI;

public partial class MainWindow : Window
{
    private static readonly HashSet<string> RiskyExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".msi", ".bat", ".cmd", ".ps1", ".scr", ".com", ".vbs", ".js", ".jar", ".lnk" };

    private static DownloadManagerService Manager => App.Manager;

    private readonly ObservableCollection<DownloadRow> _rows = new();
    private readonly Dictionary<Guid, DownloadRow> _byId = new();
    private readonly ICollectionView? _view;
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private UpdateInfo? _pendingUpdate;
    private string _statusFilter = "All";
    private string? _busyText;
    private bool _finishArmed;
    private bool _finishSawCompletion;
    private const int PlaylistLimit = 200;

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = "Version " + (typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "");

        foreach (var item in Manager.Items) AddRow(item);
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = FilterRow;
        DownloadsGrid.ItemsSource = _view;

        Manager.Changed += OnManagerChanged;
        Manager.Removed += OnManagerRemoved;
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _statusTimer.Start();
        NavAll.IsChecked = true;
        RefreshSaveTo();
        UpdateStatus();
        PlayFirstLaunchExtensionCue();
        App.Updates.UpdateAvailable += OnUpdateAvailable;

        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized && App.Settings.Current.MinimizeToTray && !App.IsExiting)
            {
                Hide();
                App.Tray?.ShowHiddenHint();
            }
        };

        Closing += (_, e) =>
        {
            // Closing the window keeps downloads running in the tray; Exit in the tray menu really quits.
            if (!App.IsExiting && App.Settings.Current.MinimizeToTray)
            {
                e.Cancel = true;
                Hide();
                App.Tray?.ShowHiddenHint();
            }
        };

        Closed += (_, _) =>
        {
            _statusTimer.Stop();
            Manager.Changed -= OnManagerChanged;
            Manager.Removed -= OnManagerRemoved;
        };
    }

    // ---------------- manager events (background threads) ----------------

    private void OnManagerChanged(object? sender, DownloadChangedEventArgs e) =>
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!_byId.TryGetValue(e.Item.Id, out var row)) row = AddRow(e.Item);
            row.Refresh();
            CheckFinishAction(e.Item);
        });

    private void OnManagerRemoved(object? sender, Guid id) =>
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (_byId.Remove(id, out var row)) _rows.Remove(row);
        });

    private DownloadRow AddRow(DownloadItem item)
    {
        var row = new DownloadRow(item);
        _byId[item.Id] = row;
        _rows.Add(row);
        return row;
    }

    private void UpdateStatus()
    {
        var items = Manager.Items.ToList();
        var active = items.Where(i => i.Status == DownloadStatus.Downloading).ToList();
        var speed = active.Sum(i => i.BytesPerSecond);

        CountAll.Text = Count(items.Count);
        CountDownloading.Text = Count(active.Count);
        CountQueued.Text = Count(items.Count(i => i.Status == DownloadStatus.Queued));
        CountPaused.Text = Count(items.Count(i => i.Status == DownloadStatus.Paused));
        CountCompleted.Text = Count(items.Count(i => i.Status == DownloadStatus.Completed));
        CountFailed.Text = Count(items.Count(i => i.Status == DownloadStatus.Failed));

        StatusText.Text = _busyText ?? (active.Count > 0
            ? $"{active.Count} downloading  \u00B7  {DownloadRow.FormatBytes((long)speed)}/s"
            : "Idle");

        // Taskbar progress and window title give a glance without opening the window.
        var known = active.Where(i => i.TotalBytes > 0).ToList();
        if (known.Count > 0)
        {
            TaskbarInfo.ProgressState = TaskbarItemProgressState.Normal;
            TaskbarInfo.ProgressValue = Math.Clamp(
                known.Sum(i => (double)i.DownloadedBytes) / known.Sum(i => (double)i.TotalBytes), 0, 1);
        }
        else
        {
            TaskbarInfo.ProgressState = active.Count > 0 ? TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.None;
        }
        Title = active.Count > 0 ? $"Vexrin - {DownloadRow.FormatBytes((long)speed)}/s" : "Vexrin";

        var visible = _view?.Cast<object>().Count() ?? 0;
        ViewCount.Text = visible == 1 ? "1 item" : $"{visible} items";
        EmptyState.Visibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = _rows.Count == 0 ? "No downloads yet" : "Nothing matches";
        EmptyHint.Text = _rows.Count == 0
            ? "Paste a link above, or drop one onto this window."
            : "Try another view, file type or search.";
    }

    private static string Count(int n) => n > 0 ? n.ToString() : "";

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.RadioButton { Tag: string tag }) return;
        _statusFilter = tag;
        if (ViewTitle is null) return; // still loading
        ViewTitle.Text = tag == "All" ? "All downloads" : tag;
        _view?.Refresh();
        UpdateStatus();
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Responsive: icon-only sidebar on narrow windows, fewer columns on medium ones.
        SidebarColumn.Width = new GridLength(ActualWidth < 980 ? 72 : 232);
        var narrow = ActualWidth < 1120;
        SetColumnVisible(2, !narrow); // Type
        SetColumnVisible(3, !narrow); // Queue
        SetColumnVisible(5, !narrow); // Done
    }

    private void SetColumnVisible(int index, bool visible)
    {
        if (index < DownloadsGrid.Columns.Count)
            DownloadsGrid.Columns[index].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------- adding ----------------

    private async void Add_Click(object sender, RoutedEventArgs e) => await AddUrlsAsync(UrlBox.Text);

    private void PlayFirstLaunchExtensionCue()
    {
        // Show the cue only once per Windows user. It gently draws attention to
        // the browser-extension action without blocking the user.
        var marker = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Vexrin", "extension-cue-seen");

        try
        {
            if (File.Exists(marker)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker, DateTime.UtcNow.ToString("O"));
        }
        catch
        {
            // If persistence is unavailable, skip the cue rather than affecting startup.
            return;
        }

        Loaded += (_, _) =>
        {
            var storyboard = new Storyboard();

            var points = new (double left, double top)[]
            {
                (2, 2), (183, 2), (183, 33), (2, 33)
            };

            Border[] squares = { CueSquare1, CueSquare2, CueSquare3, CueSquare4 };
            for (var i = 0; i < squares.Length; i++)
            {
                var square = squares[i];
                Canvas.SetLeft(square, points[i].left);
                Canvas.SetTop(square, points[i].top);

                var moveX = new DoubleAnimationUsingKeyFrames();
                moveX.KeyFrames.Add(new LinearDoubleKeyFrame(points[i].left, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                moveX.KeyFrames.Add(new LinearDoubleKeyFrame(183, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(500))));
                moveX.KeyFrames.Add(new LinearDoubleKeyFrame(183, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1000))));
                moveX.KeyFrames.Add(new LinearDoubleKeyFrame(2, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1500))));
                moveX.KeyFrames.Add(new LinearDoubleKeyFrame(2, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2000))));

                var moveY = new DoubleAnimationUsingKeyFrames();
                moveY.KeyFrames.Add(new LinearDoubleKeyFrame(points[i].top, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                moveY.KeyFrames.Add(new LinearDoubleKeyFrame(2, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(500))));
                moveY.KeyFrames.Add(new LinearDoubleKeyFrame(33, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1000))));
                moveY.KeyFrames.Add(new LinearDoubleKeyFrame(33, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1500))));
                moveY.KeyFrames.Add(new LinearDoubleKeyFrame(2, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2000))));

                var opacity = new DoubleAnimationUsingKeyFrames();
                opacity.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                opacity.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
                opacity.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1700))));
                opacity.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2200))));

                Storyboard.SetTarget(moveX, square);
                Storyboard.SetTargetProperty(moveX, new PropertyPath("(Canvas.Left)"));
                Storyboard.SetTarget(moveY, square);
                Storyboard.SetTargetProperty(moveY, new PropertyPath("(Canvas.Top)"));
                Storyboard.SetTarget(opacity, square);
                Storyboard.SetTargetProperty(opacity, new PropertyPath(UIElement.OpacityProperty));

                storyboard.Children.Add(moveX);
                storyboard.Children.Add(moveY);
                storyboard.Children.Add(opacity);
            }

            storyboard.Begin();
        };
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        // .torrent files dragged from Explorer.
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            var torrents = files.Where(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(f)).ToList();
            foreach (var file in torrents) TorrentUi.ShowAdd(TorrentSource.FromFile(file), Path.GetFileNameWithoutExtension(file));
            if (torrents.Count == 0) Info("Drop a link or a .torrent file here.");
            return;
        }
        if (e.Data.GetDataPresent(DataFormats.UnicodeText))
            await AddUrlsAsync(e.Data.GetData(DataFormats.UnicodeText) as string);
    }

    // ---------------- torrents ----------------

    private void OpenTorrent_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Open a torrent file",
            Filter = "Torrent files (*.torrent)|*.torrent",
            Multiselect = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var file in dialog.FileNames) TorrentUi.ShowAdd(TorrentSource.FromFile(file), Path.GetFileNameWithoutExtension(file));
    }

    private void TorrentSettings_Click(object sender, RoutedEventArgs e) => new TorrentSettingsWindow { Owner = this }.ShowDialog();

    private void StreamClipper_Click(object sender, RoutedEventArgs e) => new StreamClipperWindow(App.ClipService, new FfmpegLiveStreamRecorder(App.Tools)) { Owner = this }.ShowDialog();

    private void RowMenu_Opened(object sender, RoutedEventArgs e)
    {
        var torrent = Selected().FirstOrDefault(i => i.IsTorrent);
        var visible = torrent is null ? Visibility.Collapsed : Visibility.Visible;
        TorrentMenuSeparator.Visibility = visible;
        TorrentDetailsMenu.Visibility = visible;
        SeedingMenu.Visibility = torrent?.Status == DownloadStatus.Completed ? Visibility.Visible : Visibility.Collapsed;
        SeedingMenu.Header = torrent?.TorrentLive?.IsSeeding == true ? "Stop seeding" : "Start seeding";
    }

    private void TorrentDetails_Click(object sender, RoutedEventArgs e)
    {
        var item = Selected().FirstOrDefault(i => i.IsTorrent);
        if (item is null) { Info("Select a torrent first."); return; }
        new TorrentDetailsWindow(item) { Owner = this }.Show();
    }

    private async void Seeding_Click(object sender, RoutedEventArgs e)
    {
        var item = Selected().FirstOrDefault(i => i.IsTorrent && i.Status == DownloadStatus.Completed);
        if (item is null) return;
        try { await Manager.SetSeedingAsync(item.Id, seed: item.TorrentLive?.IsSeeding != true); }
        catch (Exception ex) { Info(ex.Message); }
    }

    /// <summary>Magnet links and links to .torrent files open the Add torrent window instead of being downloaded as files.</summary>
    private static bool IsTorrentLink(string url) =>
        MagnetLinks.IsMagnet(url) ||
        (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
         uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase));

    private static void OpenTorrentLink(string url)
    {
        if (MagnetLinks.TryParse(url, out var magnet, out var error))
        {
            if (Manager.FindTorrent(magnet.InfoHash) is { } known)
            {
                MessageBox.Show(App.MainWin!, $"This torrent is already in your list as \"{known.FileName}\".", "Vexrin");
                return;
            }
            TorrentUi.ShowAdd(TorrentSource.FromMagnet(magnet.Link), magnet.Name ?? "Magnet link", magnet);
            return;
        }
        if (MagnetLinks.IsMagnet(url)) { MessageBox.Show(App.MainWin!, error, "Vexrin"); return; }

        var uri = new Uri(url);
        TorrentUi.ShowAdd(async ct =>
        {
            var bytes = await TorrentFileFetcher.FetchAsync(App.Http, new DownloadRequestContext(uri.AbsoluteUri), ct);
            return await App.Torrents.PreviewAsync(TorrentSource.FromData(bytes), ct);
        }, Path.GetFileNameWithoutExtension(uri.AbsolutePath));
    }

    private async Task AddUrlsAsync(string? text)
    {
        var urls = (text ?? "").Split(new[] { '\r', '\n', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (urls.Length == 0) return;

        // Torrents (magnet links, .torrent links) show their file list first.
        var torrentLinks = urls.Where(IsTorrentLink).ToList();
        if (torrentLinks.Count > 0)
        {
            foreach (var link in torrentLinks) OpenTorrentLink(link);
            urls = urls.Where(u => !IsTorrentLink(u)).ToArray();
            if (urls.Length == 0) { UrlBox.Clear(); return; }
        }

        // YouTube links need a quality choice (asked once for the whole batch).
        string? mediaFormat = null;
        var wholePlaylist = false;
        var youtube = urls.Where(u => VideoSites.IsVideoPage(u) || IsPlaylistOnly(u)).ToList();
        if (youtube.Count > 0)
        {
            var offerPlaylist = youtube.Any(u => VideoSites.IsVideoPage(u) && HasPlaylist(u));
            var hasPlaylistLink = youtube.Any(IsPlaylistOnly);
            var dialog = new VideoOptionsWindow(youtube.Count, App.Tools.AreInstalled, offerPlaylist, hasPlaylistLink) { Owner = IsVisible ? this : null };
            if (dialog.ShowDialog() != true) return;
            mediaFormat = dialog.SelectedFormat;
            wholePlaylist = dialog.IncludePlaylist;
        }

        // Like IDM: links that were already downloaded (and whose file still exists) are not fetched again silently.
        var downloadedBefore = urls
            .Select(u => (Url: u, Item: Manager.FindCompleted(u)))
            .Where(x => x.Item is not null)
            .ToList();
        if (downloadedBefore.Count > 0)
        {
            var names = string.Join("\n", downloadedBefore.Take(8).Select(x => "  • " + x.Item!.FileName));
            if (downloadedBefore.Count > 8) names += $"\n  … and {downloadedBefore.Count - 8} more";
            var answer = MessageBox.Show(this,
                (downloadedBefore.Count == 1 ? "This file was already downloaded:" : $"{downloadedBefore.Count} of these files were already downloaded:") +
                $"\n\n{names}\n\nYes: download again (a numbered copy is kept next to the old file)\nNo: skip them\nCancel: add nothing",
                "Already downloaded", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.No)
            {
                var skip = downloadedBefore.Select(x => x.Url).ToHashSet(StringComparer.Ordinal);
                urls = urls.Where(u => !skip.Contains(u)).ToArray();
                if (urls.Length == 0) { UrlBox.Clear(); return; }
            }
        }

        var errors = new List<string>();
        foreach (var url in urls)
        {
            try
            {
                if (IsPlaylistOnly(url) || (wholePlaylist && VideoSites.IsVideoPage(url) && HasPlaylist(url)))
                    await AddPlaylistAsync(url, mediaFormat!, errors);
                else
                    await Manager.AddAsync(url, mediaFormat: VideoSites.IsVideoPage(url) ? mediaFormat : null);
            }
            catch (Exception ex) { errors.Add($"{url}\n   {ex.Message}"); }
        }

        if (errors.Count == 0) UrlBox.Clear();
        else MessageBox.Show(this, "Some links could not be added:\n\n" + string.Join("\n\n", errors),
            "Vexrin", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static bool IsPlaylistOnly(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && VideoSites.IsPlaylistOnly(uri);

    private static bool HasPlaylist(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && VideoSites.TryGetPlaylistId(uri, out _);

    private async Task AddPlaylistAsync(string url, string mediaFormat, List<string> errors)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !VideoSites.TryGetPlaylistId(uri, out var playlistId))
        {
            errors.Add($"{url}\n   Not a playlist link.");
            return;
        }

        IReadOnlyList<string> ids;
        _busyText = "Reading playlist...";
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var status = new Progress<string>(text => _busyText = text);
            ids = await new PlaylistReader(App.Tools).GetVideoIdsAsync(playlistId, PlaylistLimit, status, CancellationToken.None);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _busyText = null;
        }

        if (ids.Count == 0) { errors.Add($"{url}\n   No videos were found in this playlist."); return; }
        if (ids.Count > 25 && MessageBox.Show(this,
                $"This playlist has {ids.Count}{(ids.Count >= PlaylistLimit ? "+" : "")} videos. Add them all?",
                "Vexrin", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        foreach (var id in ids)
        {
            try { await Manager.AddAsync(VideoSites.CanonicalUrl(id), mediaFormat: mediaFormat); }
            catch (Exception ex) { errors.Add($"{id}\n   {ex.Message}"); }
        }
    }

    /// <summary>Adds links from elsewhere in the app (for example the tray).</summary>
    public Task AddLinksAsync(IReadOnlyList<string> links) => AddUrlsAsync(string.Join("\n", links));

    // Ctrl+V anywhere outside a text box adds the links on the clipboard.
    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        var focusedTextBox = Keyboard.FocusedElement is System.Windows.Controls.TextBox;

        // Fast navigation shortcuts. They intentionally avoid stealing normal
        // text-editing shortcuts while a TextBox is focused.
        if (modifiers == ModifierKeys.Control && e.Key == Key.L && !focusedTextBox)
        {
            UrlBox.Focus();
            UrlBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (modifiers == ModifierKeys.Control && e.Key == Key.F && !focusedTextBox)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        // Escape clears search before it does anything else, which makes it
        // quick to get back to the full library after filtering.
        if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Clear();
            e.Handled = true;
            return;
        }

        // Ctrl+V anywhere outside a text box adds URLs from the clipboard.
        if (e.Key != Key.V || modifiers != ModifierKeys.Control || focusedTextBox) return;

        string text;
        try
        {
            if (!Clipboard.ContainsText()) return;
            text = Clipboard.GetText();
        }
        catch (Exception) { return; } // the clipboard can be busy

        var links = LinkExtractor.Find(text);
        if (links.Count == 0) return;
        e.Handled = true;
        await AddUrlsAsync(string.Join("\n", links));
    }

    // ---------------- when everything has finished ----------------

    private void FinishBox_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox box) return;
        _finishArmed = box.SelectedIndex > 0;
        _finishSawCompletion = false;
    }

    private void CheckFinishAction(DownloadItem changed)
    {
        if (!_finishArmed) return;
        if (changed.Status == DownloadStatus.Completed) _finishSawCompletion = true;
        if (!_finishSawCompletion) return;
        if (Manager.Items.Any(i => i.Status is DownloadStatus.Queued or DownloadStatus.Downloading)) return;

        var action = FinishBox.SelectedIndex;
        FinishBox.SelectedIndex = 0; // one-shot: back to "Do nothing"
        _ = RunFinishActionAsync(action);
    }

    private async Task RunFinishActionAsync(int action)
    {
        var what = action switch { 1 => "Vexrin will close", 2 => "Windows will go to sleep", _ => "Windows will shut down" };
        var dialog = new FinishActionWindow(what, 30);
        if (IsVisible) dialog.Owner = this;
        if (dialog.ShowDialog() != true) return;

        try
        {
            switch (action)
            {
                case 1:
                    App.ExitApp();
                    break;
                case 2:
                    System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false);
                    break;
                default:
                    Process.Start(new ProcessStartInfo("shutdown", "/s /t 5 /c \"Vexrin finished all downloads\"")
                        { UseShellExecute = false, CreateNoWindow = true });
                    break;
            }
        }
        catch (Exception ex) { Info("Could not complete the action: " + ex.Message); }
        await Task.CompletedTask;
    }

    // ---------------- toolbar / menu actions ----------------

    private IReadOnlyList<DownloadItem> Selected() =>
        DownloadsGrid.SelectedItems.OfType<DownloadRow>().Select(r => r.Item).ToList();

    private async Task ForSelectedAsync(Func<DownloadItem, Task> action)
    {
        foreach (var item in Selected())
        {
            try { await action(item); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Vexrin", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private async void Resume_Click(object sender, RoutedEventArgs e) =>
        await ForSelectedAsync(i => i.Status is DownloadStatus.Completed or DownloadStatus.Downloading
            ? Task.CompletedTask : Manager.StartAsync(i.Id));

    private async void Pause_Click(object sender, RoutedEventArgs e) =>
        await ForSelectedAsync(i => Manager.PauseAsync(i.Id));

    private async void Stop_Click(object sender, RoutedEventArgs e) =>
        await ForSelectedAsync(i => Manager.CancelAsync(i.Id));

    private async void Restart_Click(object sender, RoutedEventArgs e) =>
        await ForSelectedAsync(i => i.Status == DownloadStatus.Completed ? Task.CompletedTask : Manager.RestartAsync(i.Id));

    private async void RefreshAddress_Click(object sender, RoutedEventArgs e)
    {
        var item = Selected().FirstOrDefault();
        if (item is null) { Info("Select a download first."); return; }
        if (item.Status == DownloadStatus.Completed) { Info("This download has already finished."); return; }
        if (item.MediaFormat is not null) { Info("Video downloads find their own address. Use Resume instead."); return; }

        string? clipboardLink = null;
        try { if (Clipboard.ContainsText()) clipboardLink = LinkExtractor.Find(Clipboard.GetText()).FirstOrDefault(); }
        catch (Exception) { /* the clipboard can be busy */ }

        var dialog = new RefreshAddressWindow(item.FileName, clipboardLink) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            if (dialog.FromBrowser)
            {
                Manager.BeginAddressRefresh(item.Id);
                var page = item.Referrer ?? item.Url;   // both were validated as http(s) when the download was added
                Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
                Info($"Click the download link for \"{item.FileName}\" again in your browser within 10 minutes. " +
                     "Vexrin will use the new link and continue the download.");
            }
            else
            {
                await Manager.RefreshAddressAsync(item.Id, dialog.NewUrl);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Refresh download address", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e) => await DeleteSelectedAsync();

    private async Task DeleteSelectedAsync()
    {
        var items = Selected();
        if (items.Count == 0) return;

        var hasCompleted = items.Any(i => i.Status == DownloadStatus.Completed);
        var answer = hasCompleted
            ? MessageBox.Show(this, "Also delete the downloaded file(s) from disk?\n\nYes = delete files too\nNo = remove from list only",
                "Delete", MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
            : MessageBox.Show(this, $"Remove {items.Count} download(s) and any partial data?",
                "Delete", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer is MessageBoxResult.Cancel or MessageBoxResult.None) return;

        var deleteFiles = answer == MessageBoxResult.Yes;
        foreach (var item in items)
        {
            try { await Manager.DeleteAsync(item.Id, deleteFiles); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Vexrin", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e) => OpenSelectedFile();

    private void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControlHit(d)) OpenSelectedFile();
    }

    private static bool ItemsControlHit(DependencyObject d)
    {
        for (var cur = d; cur is not null; cur = System.Windows.Media.VisualTreeHelper.GetParent(cur))
            if (cur is System.Windows.Controls.DataGridRow) return true;
        return false;
    }

    private void Grid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete) { e.Handled = true; _ = DeleteSelectedAsync(); }
    }

    private void OpenSelectedFile()
    {
        var item = Selected().FirstOrDefault(i => i.Status == DownloadStatus.Completed);
        if (item is null) { Info("Only completed downloads can be opened."); return; }
        if (item.IsTorrent && Directory.Exists(item.FinalPath))
        {
            // A torrent with several files is a folder.
            try { Process.Start(new ProcessStartInfo(item.FinalPath) { UseShellExecute = true }); }
            catch (Exception ex) { Info(ex.Message); }
            return;
        }
        if (!File.Exists(item.FinalPath)) { Info("The file no longer exists:\n" + item.FinalPath); return; }

        if (RiskyExtensions.Contains(Path.GetExtension(item.FinalPath)))
        {
            var answer = MessageBox.Show(this,
                "This is a program or script file. Vexrin does not scan downloads for malware.\n\n" +
                "Tip: right-click the file in Explorer and choose \"Scan with Microsoft Defender\" before running it.\n\n" +
                "Open it anyway?",
                "Security warning", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
        }

        try { Process.Start(new ProcessStartInfo(item.FinalPath) { UseShellExecute = true }); }
        catch (Exception ex) { Info(ex.Message); }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var item = Selected().FirstOrDefault();
        var dir = item?.DestinationDirectory ?? App.Manager.Items.FirstOrDefault()?.DestinationDirectory;
        if (dir is null) { Info("Select a download first."); return; }

        try
        {
            if (item is not null && (File.Exists(item.FinalPath) || (item.IsTorrent && Directory.Exists(item.FinalPath))))
                Process.Start("explorer.exe", $"/select,\"{item.FinalPath}\"");
            else
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            }
        }
        catch (Exception ex) { Info(ex.Message); }
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        var urls = Selected().Select(i => i.Url).ToList();
        if (urls.Count == 0) return;
        try { Clipboard.SetText(string.Join(Environment.NewLine, urls)); }
        catch (Exception ex) { Info("Could not access the clipboard: " + ex.Message); }
    }

    // ---------------- SHA-256 ----------------

    private DownloadItem? SelectedCompletedFile()
    {
        var item = Selected().FirstOrDefault(i => i.Status == DownloadStatus.Completed);
        if (item is null) { Info("Select a completed download first."); return null; }
        if (!File.Exists(item.FinalPath)) { Info("The file no longer exists:\n" + item.FinalPath); return null; }
        return item;
    }

    private async Task<string?> HashAsync(DownloadItem item)
    {
        var previous = StatusText.Text;
        StatusText.Text = $"Calculating SHA-256 of {item.FileName}...";
        try { return await Checksum.ComputeSha256Async(item.FinalPath); }
        catch (Exception ex) { Info("Could not read the file: " + ex.Message); return null; }
        finally { StatusText.Text = previous; }
    }

    private async void Sha256Copy_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCompletedFile() is not { } item) return;
        if (await HashAsync(item) is not { } hash) return;
        try { Clipboard.SetText(hash); Info($"SHA-256 copied to the clipboard:\n\n{hash}"); }
        catch (Exception ex) { Info($"SHA-256:\n\n{hash}\n\n(Could not copy: {ex.Message})"); }
    }

    private async void Sha256Verify_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCompletedFile() is not { } item) return;

        string? clip = null;
        try { clip = Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch { /* clipboard busy */ }
        var expected = Checksum.ExtractSha256(clip);
        if (expected is null)
        {
            Info("Copy the file's published SHA-256 first (64 hex characters), then try again.");
            return;
        }

        if (await HashAsync(item) is not { } actual) return;
        if (string.Equals(actual, expected, StringComparison.Ordinal))
            MessageBox.Show(this, $"The checksum matches.\n\n{item.FileName}\n{actual}", "SHA-256 verified",
                MessageBoxButton.OK, MessageBoxImage.Information);
        else
            MessageBox.Show(this, $"The checksum does NOT match. The file may be corrupt or altered.\n\nExpected:\n{expected}\n\nActual:\n{actual}",
                "SHA-256 mismatch", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void ScanNow_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedCompletedFile() is not { } item) return;
        if (!Manager.Scanner.IsAvailable)
        {
            Info("No antivirus scanner is available on this PC, so Vexrin can't scan the file here.");
            return;
        }

        var previous = StatusText.Text;
        StatusText.Text = $"Scanning {item.FileName}...";
        try
        {
            var result = await Manager.ScanAsync(item.Id);
            switch (result.Verdict)
            {
                case ScanVerdict.Clean:
                    MessageBox.Show(this, $"No threats found.\n\n{item.FileName}\nScanned with {result.Engine}.",
                        "Scan complete", MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                case ScanVerdict.Threat:
                    MessageBox.Show(this,
                        $"A threat was detected in this file:\n\n{item.FileName}\n{result.ThreatName ?? "Unknown malware"}\n\n" +
                        $"Reported by {result.Engine}. Do not open it. Your antivirus may have already quarantined it.",
                        "Threat found", MessageBoxButton.OK, MessageBoxImage.Warning);
                    break;
                default:
                    Info("The scan couldn't be completed. Try your antivirus directly, or scan the file again.");
                    break;
            }
        }
        catch (Exception ex) { Info("Could not scan the file: " + ex.Message); }
        finally { StatusText.Text = previous; }
    }

    // ---------------- update notice ----------------

    private void OnUpdateAvailable(UpdateInfo update)
    {
        _pendingUpdate = update;
        var current = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
        UpdateBannerText.Text = $"Vexrin {UpdateService.DisplayVersion(update.Version)} is available \u2014 you have {current}.";
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private async void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingUpdate is { } update) await App.Updates.InstallAsync(update, this);
    }

    private void UpdateDismiss_Click(object sender, RoutedEventArgs e) => UpdateBanner.Visibility = Visibility.Collapsed;

    // ---------------- search ----------------

    private void Search_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => _view?.Refresh();

    private void Filter_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => _view?.Refresh();

    private bool FilterRow(object o)
    {
        if (o is not DownloadRow r) return false;

        if (_statusFilter != "All" &&
            !string.Equals(r.Item.Status.ToString(), _statusFilter, StringComparison.OrdinalIgnoreCase))
            return false;

        var type = (CategoryFilter.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content as string;
        if (type is not null and not "All types" &&
            !string.Equals(r.Category, type, StringComparison.OrdinalIgnoreCase))
            return false;

        var q = SearchBox.Text?.Trim();
        return string.IsNullOrEmpty(q) ||
               r.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               r.Item.Url.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------- save folder ----------------

    private void RefreshSaveTo()
    {
        SaveToText.Text = App.Settings.DownloadDirectory;
        SaveToText.ToolTip = App.Settings.DownloadDirectory;
    }

    private async void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose where new downloads are saved",
            InitialDirectory = Directory.Exists(App.Settings.DownloadDirectory) ? App.Settings.DownloadDirectory : "",
        };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;

        try
        {
            var settings = App.Settings.Current.Normalized();
            settings.DownloadFolder = dialog.FolderName;
            await App.Settings.SaveAsync(settings);
            RefreshSaveTo();
        }
        catch (Exception ex) { Info("Could not change the folder: " + ex.Message); }
    }

    // ---------------- queues, scheduler, options ----------------

    private void ExtensionSetup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var extensionPath = Path.Combine(AppContext.BaseDirectory, "extension");
            if (!Directory.Exists(extensionPath))
            {
                Info("The Vexrin browser extension folder was not found. Reinstall Vexrin or run the latest installer.");
                return;
            }

            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{extensionPath}\"") { UseShellExecute = false });

            var browser = DetectBrowser();
            var extensionUrl = browser switch
            {
                "edge" => "edge://extensions/",
                "chrome" => "chrome://extensions/",
                "brave" => "brave://extensions/",
                _ => "edge://extensions/"
            };

            Process.Start(new ProcessStartInfo(extensionUrl) { UseShellExecute = true });

            var tutorial = new ExtensionSetupWindow(browser, extensionPath) { Owner = this };
            tutorial.ShowDialog();
        }
        catch (Exception ex)
        {
            Info("Could not start extension setup: " + ex.Message);
        }
    }

    private static string DetectBrowser()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            var progId = key?.GetValue("ProgId")?.ToString()?.ToLowerInvariant() ?? "";
            if (progId.Contains("edge")) return "edge";
            if (progId.Contains("chrome")) return "chrome";
            if (progId.Contains("brave")) return "brave";
        }
        catch { }
        return "edge";
    }

    private void Pulse_Click(object sender, RoutedEventArgs e)
    {
        var window = new IntelligenceWindow { Owner = this };
        window.ShowDialog();
    }

    private void Options_Click(object sender, RoutedEventArgs e) => new OptionsWindow { Owner = this }.ShowDialog();

    private void Scheduler_Click(object sender, RoutedEventArgs e) => new SchedulerWindow { Owner = this }.ShowDialog();

    private void MoveMenu_Opened(object sender, RoutedEventArgs e)
    {
        MoveMenu.Items.Clear();
        foreach (var queue in Manager.Queues)
        {
            var name = queue.Name;
            var entry = new System.Windows.Controls.MenuItem { Header = name };
            entry.Click += async (_, _) => await ForSelectedAsync(i => Manager.MoveToQueueAsync(i.Id, name));
            MoveMenu.Items.Add(entry);
        }
    }

    private void Info(string message) =>
        MessageBox.Show(this, message, "Vexrin", MessageBoxButton.OK, MessageBoxImage.Information);
}
