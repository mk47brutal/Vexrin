using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using DownloadManager.Core;
using DownloadManager.Core.Torrents;

namespace DownloadManager.UI;

/// <summary>Small helpers shared by the torrent windows.</summary>
internal static class TorrentUi
{
    public static Style? WindowStyle => Application.Current.TryFindResource(typeof(Window)) as Style;

    public static TextBlock Heading(string text) =>
        new() { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };

    public static TextBlock Muted(string text, double size = 12.5)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return t;
    }

    public static TextBlock Error()
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        t.SetResourceReference(TextBlock.ForegroundProperty, "BadBrush");
        return t;
    }

    public static void Show(this TextBlock error, string? message)
    {
        error.Text = message ?? "";
        error.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    public static Button MakeButton(string text, bool primary = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(8, 0, 0, 0) };
        if (Application.Current.TryFindResource(primary ? "PrimaryButton" : "GhostButton") is Style style) b.Style = style;
        return b;
    }

    public static string Ratio(DownloadItem item)
    {
        var state = item.Torrent!;
        var downloaded = Math.Max(item.DownloadedBytes, 0);
        return downloaded > 0 ? TorrentState.Ratio(state.UploadedBytes, downloaded).ToString("0.00", CultureInfo.CurrentCulture) : "0.00";
    }

    public static string Duration(long seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : t.TotalMinutes >= 1 ? $"{t.Minutes} min" : $"{t.Seconds} s";
    }

    /// <summary>
    /// Opens the Add torrent window for a source that still has to be read (a magnet link asks peers for the file list,
    /// a web link fetches the .torrent file). Returns at once; the window does the rest.
    /// </summary>
    public static void ShowAdd(TorrentSource source, string label, MagnetInfo? magnet = null)
    {
        var owner = App.MainWin is { IsVisible: true } w ? w : null;
        var window = new AddTorrentWindow(
            ct => App.Torrents.PreviewAsync(source, ct), label, magnet) { Owner = owner };
        window.Show();
        window.Activate();
    }

    /// <summary>Like <see cref="ShowAdd(TorrentSource, string, MagnetInfo?)"/>, for any way of getting the preview.</summary>
    public static void ShowAdd(Func<CancellationToken, Task<TorrentPreview>> load, string label, MagnetInfo? magnet = null)
    {
        var owner = App.MainWin is { IsVisible: true } w ? w : null;
        var window = new AddTorrentWindow(load, label, magnet) { Owner = owner };
        window.Show();
        window.Activate();
    }
}

/// <summary>
/// "Add torrent": shows the files of a torrent (a magnet link first asks peers for the list), lets the user choose
/// which to download and where, then adds the download.
/// </summary>
internal sealed class AddTorrentWindow : Window
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Func<CancellationToken, Task<TorrentPreview>> _load;
    private readonly MagnetInfo? _magnet;
    private readonly TextBlock _name = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _summary = TorrentUi.Muted("");
    private readonly StackPanel _wait = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel _filesPanel = new();
    private readonly DockPanel _filesHeader = new() { Margin = new Thickness(0, 14, 0, 6), Visibility = Visibility.Collapsed };
    private readonly ScrollViewer _filesScroll = new() { MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
    private readonly TextBox _folder = new() { MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly CheckBox _startNow = new() { Content = "Start downloading now", IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _error = TorrentUi.Error();
    private readonly Button _download = TorrentUi.MakeButton("Download", primary: true);
    private readonly Button _withoutList = TorrentUi.MakeButton("Download everything without waiting");
    private readonly List<(CheckBox Box, TorrentFileEntry File)> _files = [];
    private TorrentPreview? _preview;

    public AddTorrentWindow(Func<CancellationToken, Task<TorrentPreview>> load, string label, MagnetInfo? magnet)
    {
        _load = load;
        _magnet = magnet;
        Title = "Add torrent";
        Width = 620;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (TorrentUi.WindowStyle is { } style) Style = style;

        _name.Text = string.IsNullOrWhiteSpace(label) ? "Torrent" : label;
        _folder.Text = App.Settings.DownloadDirectory;

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(TorrentUi.Heading("Add torrent"));
        panel.Children.Add(_name);
        panel.Children.Add(_summary);

        _wait.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4 });
        _wait.Children.Add(TorrentUi.Muted(magnet is null
            ? "Reading the torrent..."
            : "Getting the file list from other peers. For a new magnet link this can take a minute.", 12.5));
        if (magnet is not null)
        {
            _withoutList.HorizontalAlignment = HorizontalAlignment.Left;
            _withoutList.Margin = new Thickness(0, 10, 0, 0);
            _withoutList.Click += async (_, _) => await AddAsync(magnetOnly: true);
            _wait.Children.Add(_withoutList);
        }
        panel.Children.Add(_wait);

        var all = TorrentUi.MakeButton("All");
        var none = TorrentUi.MakeButton("None");
        all.Click += (_, _) => SetAll(true);
        none.Click += (_, _) => SetAll(false);
        var headerButtons = new StackPanel { Orientation = Orientation.Horizontal };
        headerButtons.Children.Add(all);
        headerButtons.Children.Add(none);
        DockPanel.SetDock(headerButtons, Dock.Right);
        _filesHeader.Children.Add(headerButtons);
        _filesHeader.Children.Add(new TextBlock { Text = "Files to download", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(_filesHeader);
        _filesScroll.Content = _filesPanel;
        panel.Children.Add(_filesScroll);

        panel.Children.Add(new TextBlock { Text = "Save to", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 6) });
        var folderRow = new DockPanel();
        var browse = TorrentUi.MakeButton("Browse...");
        browse.Click += (_, _) => Browse();
        DockPanel.SetDock(browse, Dock.Right);
        folderRow.Children.Add(browse);
        folderRow.Children.Add(_folder);
        panel.Children.Add(folderRow);
        panel.Children.Add(_startNow);
        panel.Children.Add(_error);

        _download.IsEnabled = false;
        _download.IsDefault = true;
        _download.Click += async (_, _) => await AddAsync(magnetOnly: false);
        var cancel = TorrentUi.MakeButton("Cancel");
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(_download);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        Content = panel;
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _cts.Cancel();
    }

    private async Task LoadAsync()
    {
        try
        {
            _preview = await _load(_cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex)
        {
            _wait.Children[0].Visibility = Visibility.Collapsed;
            _error.Show("Could not read this torrent: " + ex.Message);
            return;
        }

        if (App.Manager.FindTorrent(_preview.InfoHash) is { } existing)
        {
            _wait.Visibility = Visibility.Collapsed;
            _error.Show($"This torrent is already in your list as \"{existing.FileName}\".");
            return;
        }

        _wait.Visibility = Visibility.Collapsed;
        _name.Text = _preview.Name;
        foreach (var file in _preview.Files)
        {
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var size = TorrentUi.Muted(DownloadRow.FormatBytes(file.Length));
            size.Margin = new Thickness(12, 0, 4, 0);
            size.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(size, Dock.Right);
            var box = new CheckBox
            {
                Content = new TextBlock { Text = file.Path, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = file.Path },
                IsChecked = true,
            };
            box.Checked += (_, _) => UpdateSummary();
            box.Unchecked += (_, _) => UpdateSummary();
            row.Children.Add(size);
            row.Children.Add(box);
            _filesPanel.Children.Add(row);
            _files.Add((box, file));
        }
        _filesHeader.Visibility = Visibility.Visible;
        _filesScroll.Visibility = Visibility.Visible;
        _download.IsEnabled = true;
        UpdateSummary();
    }

    private void SetAll(bool value)
    {
        foreach (var (box, _) in _files) box.IsChecked = value;
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_preview is null) return;
        var chosen = _files.Where(f => f.Box.IsChecked == true).ToList();
        var size = chosen.Sum(f => f.File.Length);
        var text = _files.Count == 1
            ? DownloadRow.FormatBytes(size)
            : $"{chosen.Count} of {_files.Count} files, {DownloadRow.FormatBytes(size)}";
        if (_preview.IsPrivate) text += ". Private torrent: only its own trackers are used.";
        _summary.Text = text;
        _download.IsEnabled = chosen.Count > 0;
    }

    private void Browse()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Choose where this torrent is saved",
            InitialDirectory = Directory.Exists(_folder.Text) ? _folder.Text : "",
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName)) _folder.Text = dialog.FolderName;
    }

    private async Task AddAsync(bool magnetOnly)
    {
        var folder = _folder.Text.Trim();
        if (!Path.IsPathFullyQualified(folder)) { _error.Show("Choose a full folder path, for example C:\\Downloads."); return; }
        _error.Show(null);
        _download.IsEnabled = false;
        _withoutList.IsEnabled = false;
        try
        {
            var skipped = _files.Where(f => f.Box.IsChecked != true).Select(f => f.File.Index).ToList();
            var (item, existing) = magnetOnly || _preview is null
                ? await App.Manager.AddTorrentAsync(null, _magnet, null, folder, startNow: _startNow.IsChecked == true)
                : await App.Manager.AddTorrentAsync(_preview, null, skipped, folder, startNow: _startNow.IsChecked == true);
            if (existing) MessageBox.Show(this, $"This torrent is already in your list as \"{item.FileName}\".", "Vexrin");
            Close();
        }
        catch (Exception ex)
        {
            _error.Show(ex.Message);
            _download.IsEnabled = _preview is not null;
            _withoutList.IsEnabled = true;
        }
    }
}

/// <summary>Files, peers and trackers of one torrent, refreshed every second while the window is open.</summary>
internal sealed class TorrentDetailsWindow : Window
{
    public sealed class FileRow : INotifyPropertyChanged
    {
        private bool _download;
        private string _progress = "";
        public int Index { get; init; }
        public string Path { get; init; } = "";
        public long Length { get; init; }
        public string Size => DownloadRow.FormatBytes(Length);
        public bool Download { get => _download; set { _download = value; Changed(nameof(Download)); } }
        public string Progress { get => _progress; set { if (_progress != value) { _progress = value; Changed(nameof(Progress)); } } }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed record PeerRow(string Address, string Client, string Progress, string Down, string Up, string Details);
    public sealed record TrackerRow(string Url, string Status, string Message);

    private readonly DownloadItem _item;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, TextBlock> _values = [];
    private readonly ObservableCollection<FileRow> _files = [];
    private readonly DataGrid _peers = NewGrid();
    private readonly DataGrid _trackers = NewGrid();
    private readonly TextBlock _filesNote = TorrentUi.Muted("The file list arrives once peers have sent it.");
    private readonly Button _seeding = TorrentUi.MakeButton("Stop seeding");
    private readonly Button _applyFiles = TorrentUi.MakeButton("Apply file choice", primary: true);
    private readonly TextBox _newTracker = new() { MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = TorrentUi.Error();

    public TorrentDetailsWindow(DownloadItem item)
    {
        _item = item;
        Title = "Torrent details: " + item.FileName;
        Width = 780;
        Height = 540;
        MinWidth = 560;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (TorrentUi.WindowStyle is { } style) Style = style;

        var tabs = new TabControl { Margin = new Thickness(16, 16, 16, 0) };
        tabs.Items.Add(new TabItem { Header = "General", Content = BuildGeneral() });
        tabs.Items.Add(new TabItem { Header = "Files", Content = BuildFiles() });
        tabs.Items.Add(new TabItem { Header = "Peers", Content = BuildPeers() });
        tabs.Items.Add(new TabItem { Header = "Trackers", Content = BuildTrackers() });

        var root = new DockPanel();
        var bottom = new StackPanel { Margin = new Thickness(16, 8, 16, 16) };
        bottom.Children.Add(_error);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(tabs);
        Content = root;

        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private static DataGrid NewGrid() => new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        CanUserAddRows = false,
        HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.None,
        SelectionMode = DataGridSelectionMode.Single,
    };

    private static DataGridTextColumn Column(string header, string path, double star = 0, double width = 0) => new()
    {
        Header = header,
        Binding = new Binding(path),
        Width = star > 0 ? new DataGridLength(star, DataGridLengthUnitType.Star) : new DataGridLength(width),
    };

    private UIElement BuildGeneral()
    {
        var grid = new Grid { Margin = new Thickness(12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        string[] labels = ["Status", "Downloaded", "Uploaded", "Share ratio", "Peers", "Speed", "Seeding time", "Saved to", "Info hash"];
        for (var i = 0; i < labels.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = TorrentUi.Muted(labels[i], 13);
            label.Margin = new Thickness(0, 4, 0, 4);
            Grid.SetRow(label, i);
            var value = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
            Grid.SetRow(value, i);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
            _values[labels[i]] = value;
        }

        var openFolder = TorrentUi.MakeButton("Show in folder");
        openFolder.Margin = new Thickness(0);
        openFolder.Click += (_, _) => ShowInFolder();
        var copyMagnet = TorrentUi.MakeButton("Copy magnet link");
        copyMagnet.Click += (_, _) =>
        {
            try { Clipboard.SetText(_item.Url); } catch (Exception ex) { _error.Show("Could not access the clipboard: " + ex.Message); }
        };
        _seeding.Click += async (_, _) => await ToggleSeedingAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(openFolder);
        buttons.Children.Add(copyMagnet);
        buttons.Children.Add(_seeding);

        var panel = new StackPanel();
        panel.Children.Add(grid);
        var wrap = new StackPanel { Margin = new Thickness(12, 0, 12, 12) };
        wrap.Children.Add(buttons);
        panel.Children.Add(wrap);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private UIElement BuildFiles()
    {
        var grid = NewGrid();
        grid.IsReadOnly = false;
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(FileRow.Download))
        {
            Mode = BindingMode.TwoWay,
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
        });
        check.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        grid.Columns.Add(new DataGridTemplateColumn { Header = "Get", Width = new DataGridLength(48), CellTemplate = new DataTemplate { VisualTree = check } });
        grid.Columns.Add(new DataGridTextColumn { Header = "File", Binding = new Binding(nameof(FileRow.Path)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Size", Binding = new Binding(nameof(FileRow.Size)), IsReadOnly = true, Width = new DataGridLength(90) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Done", Binding = new Binding(nameof(FileRow.Progress)), IsReadOnly = true, Width = new DataGridLength(80) });
        grid.ItemsSource = _files;

        _applyFiles.HorizontalAlignment = HorizontalAlignment.Right;
        _applyFiles.Click += async (_, _) => await ApplyFilesAsync();
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(_applyFiles, Dock.Right);
        bottom.Children.Add(_applyFiles);
        bottom.Children.Add(_filesNote);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);
        root.Children.Add(grid);
        return root;
    }

    private UIElement BuildPeers()
    {
        _peers.Columns.Add(Column("Address", nameof(PeerRow.Address), star: 1.4));
        _peers.Columns.Add(Column("Client", nameof(PeerRow.Client), star: 1));
        _peers.Columns.Add(Column("Has", nameof(PeerRow.Progress), width: 70));
        _peers.Columns.Add(Column("Down", nameof(PeerRow.Down), width: 90));
        _peers.Columns.Add(Column("Up", nameof(PeerRow.Up), width: 90));
        _peers.Columns.Add(Column("Details", nameof(PeerRow.Details), star: 1));
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(_peers);
        return root;
    }

    private UIElement BuildTrackers()
    {
        _trackers.Columns.Add(Column("Tracker", nameof(TrackerRow.Url), star: 2));
        _trackers.Columns.Add(Column("Status", nameof(TrackerRow.Status), width: 130));
        _trackers.Columns.Add(Column("Message", nameof(TrackerRow.Message), star: 1));

        var add = TorrentUi.MakeButton("Add tracker");
        add.Click += async (_, _) => await AddTrackerAsync();
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(add, Dock.Right);
        row.Children.Add(add);
        row.Children.Add(_newTracker);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(row, Dock.Bottom);
        root.Children.Add(row);
        root.Children.Add(_trackers);
        return root;
    }

    private void Refresh()
    {
        var item = _item;
        var state = item.Torrent;
        if (state is null) return;
        var live = item.TorrentLive;
        Title = "Torrent details: " + item.FileName;

        _values["Status"].Text = item.Status switch
        {
            DownloadStatus.Completed when live?.IsSeeding == true => "Seeding",
            DownloadStatus.Completed => state.SeedingStopped ? "Finished (not seeding)" : "Finished",
            DownloadStatus.Downloading => live?.State is { Length: > 0 } s ? s : "Downloading",
            DownloadStatus.Failed => "Failed: " + item.ErrorMessage,
            _ => item.Status.ToString(),
        };
        _values["Downloaded"].Text = item.TotalBytes >= 0
            ? $"{DownloadRow.FormatBytes(item.DownloadedBytes)} of {DownloadRow.FormatBytes(item.TotalBytes)}"
            : "Waiting for the file list";
        _values["Uploaded"].Text = DownloadRow.FormatBytes(state.UploadedBytes);
        _values["Share ratio"].Text = TorrentUi.Ratio(item);
        _values["Peers"].Text = live is null ? "Not connected" : $"{live.ConnectedPeers} connected, {live.ConnectedSeeds} with the whole torrent";
        _values["Speed"].Text = live is null ? "" :
            $"Down {DownloadRow.FormatBytes((long)item.BytesPerSecond)}/s, up {DownloadRow.FormatBytes((long)live.UploadBytesPerSecond)}/s";
        _values["Seeding time"].Text = TorrentUi.Duration(state.SeedingSeconds);
        _values["Saved to"].Text = item.FinalPath;
        _values["Info hash"].Text = state.InfoHash;

        _seeding.Visibility = item.Status == DownloadStatus.Completed ? Visibility.Visible : Visibility.Collapsed;
        _seeding.Content = live?.IsSeeding == true ? "Stop seeding" : "Start seeding";

        if (live is { Files.Count: > 0 } && _files.Count == 0)
        {
            foreach (var f in live.Files)
                _files.Add(new FileRow { Index = f.Index, Path = f.Path, Length = f.Length, Download = !f.Skipped });
            _filesNote.Text = "Untick files you don't want, then apply.";
        }
        if (live is not null)
        {
            foreach (var f in live.Files)
            {
                var row = _files.FirstOrDefault(r => r.Index == f.Index);
                if (row is not null) row.Progress = f.Length > 0 ? $"{Math.Min(100.0, f.Downloaded * 100.0 / f.Length):0}%" : "100%";
            }
            _peers.ItemsSource = live.Peers.Select(p => new PeerRow(
                p.Address, p.Client, $"{p.Progress:0}%",
                p.DownloadBytesPerSecond > 0 ? DownloadRow.FormatBytes(p.DownloadBytesPerSecond) + "/s" : "",
                p.UploadBytesPerSecond > 0 ? DownloadRow.FormatBytes(p.UploadBytesPerSecond) + "/s" : "",
                string.Join(", ", new[] { p.IsSeeder ? "has everything" : null, p.Encrypted ? "encrypted" : null, p.Incoming ? "connected to you" : null }
                    .Where(s => s is not null)))).ToList();
            _trackers.ItemsSource = live.Trackers.Select(t => new TrackerRow(t.Url, t.Status, t.Message ?? "")).ToList();
        }
        _applyFiles.IsEnabled = _files.Count > 0;
        _newTracker.IsEnabled = !state.IsPrivate;
    }

    private async Task ApplyFilesAsync()
    {
        var skipped = _files.Where(f => !f.Download).Select(f => f.Index).ToList();
        if (skipped.Count == _files.Count) { _error.Show("Choose at least one file."); return; }
        _error.Show(null);
        try
        {
            var size = _files.Where(f => f.Download).Sum(f => f.Length);
            await App.Manager.SetTorrentFilesAsync(_item.Id, skipped, size);
        }
        catch (Exception ex) { _error.Show(ex.Message); }
    }

    private async Task ToggleSeedingAsync()
    {
        _error.Show(null);
        try { await App.Manager.SetSeedingAsync(_item.Id, seed: _item.TorrentLive?.IsSeeding != true); }
        catch (Exception ex) { _error.Show(ex.Message); }
        Refresh();
    }

    private async Task AddTrackerAsync()
    {
        var text = _newTracker.Text.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "udp"))
        {
            _error.Show("Enter a tracker address that starts with http://, https:// or udp://.");
            return;
        }
        _error.Show(null);
        try
        {
            await App.Torrents.AddTrackerAsync(_item, uri);
            await App.Manager.SetTorrentFilesAsync(_item.Id, _item.Torrent!.SkippedFiles, -1); // persists the tracker list
            _newTracker.Clear();
        }
        catch (Exception ex) { _error.Show(ex.Message); }
    }

    private void ShowInFolder()
    {
        try
        {
            if (File.Exists(_item.FinalPath) || Directory.Exists(_item.FinalPath))
                Process.Start("explorer.exe", $"/select,\"{_item.FinalPath}\"");
            else
            {
                Directory.CreateDirectory(_item.DestinationDirectory);
                Process.Start(new ProcessStartInfo(_item.DestinationDirectory) { UseShellExecute = true });
            }
        }
        catch (Exception ex) { _error.Show(ex.Message); }
    }
}

/// <summary>Torrent settings: connection, speed limits and seeding.</summary>
internal sealed class TorrentSettingsWindow : Window
{
    private readonly TextBox _port = Box();
    private readonly CheckBox _dht = Check("Find peers without trackers (DHT)");
    private readonly CheckBox _pex = Check("Exchange peer addresses with other peers (PEX)");
    private readonly CheckBox _lsd = Check("Find peers on the local network");
    private readonly CheckBox _upnp = Check("Open the port on the router automatically (UPnP / NAT-PMP)");
    private readonly ComboBox _encryption = new() { MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _down = Box();
    private readonly TextBox _up = Box();
    private readonly TextBox _connections = Box();
    private readonly ComboBox _performanceMode = new() { MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly CheckBox _seed = Check("Keep sharing (seeding) after a download finishes");
    private readonly TextBox _ratio = Box();
    private readonly TextBox _minutes = Box();
    private readonly TextBlock _error = TorrentUi.Error();

    private static TextBox Box() => new() { Width = 110, MinHeight = 28, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center };
    private static CheckBox Check(string text) => new() { Content = text, Margin = new Thickness(0, 4, 0, 4) };

    public TorrentSettingsWindow()
    {
        Title = "Torrent settings";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        if (TorrentUi.WindowStyle is { } style) Style = style;

        var s = App.Settings.Current;
        _port.Text = s.TorrentPort.ToString(CultureInfo.InvariantCulture);
        _dht.IsChecked = s.TorrentDht;
        _pex.IsChecked = s.TorrentPeerExchange;
        _lsd.IsChecked = s.TorrentLocalPeers;
        _upnp.IsChecked = s.TorrentPortForwarding;
        _encryption.Items.Add("Prefer encrypted connections");
        _encryption.Items.Add("Only encrypted connections");
        _encryption.Items.Add("No encryption");
        _encryption.SelectedIndex = s.TorrentEncryption switch { "Require" => 1, "Off" => 2, _ => 0 };
        _down.Text = s.TorrentDownloadLimitKBps.ToString(CultureInfo.InvariantCulture);
        _up.Text = s.TorrentUploadLimitKBps.ToString(CultureInfo.InvariantCulture);
        _connections.Text = s.TorrentMaxConnections.ToString(CultureInfo.InvariantCulture);
        _performanceMode.Items.Add("Smart Adaptive (recommended)");
        _performanceMode.Items.Add("Turbo (use configured connection ceiling)");
        _performanceMode.SelectedIndex = s.TorrentPerformanceMode == "Turbo" ? 1 : 0;
        _seed.IsChecked = s.TorrentSeed;
        _ratio.Text = s.TorrentSeedRatio.ToString("0.##", CultureInfo.CurrentCulture);
        _minutes.Text = s.TorrentSeedMinutes.ToString(CultureInfo.InvariantCulture);

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(TorrentUi.Heading("Torrent settings"));

        panel.Children.Add(Section("Connection"));
        panel.Children.Add(Field("Listening port", _port, "Other peers connect to this port (1024 to 65535)."));
        panel.Children.Add(_dht);
        panel.Children.Add(_pex);
        panel.Children.Add(_lsd);
        panel.Children.Add(_upnp);
        panel.Children.Add(Field("Encryption", _encryption, null));

        panel.Children.Add(Section("Speed"));
        panel.Children.Add(Field("Download limit (KB/s)", _down, "0 means no limit. Applies to all torrents together."));
        panel.Children.Add(Field("Upload limit (KB/s)", _up, "0 means no limit."));
        panel.Children.Add(Field("Maximum connections", _connections, "Upper ceiling; Smart Adaptive may apply a lower CPU-aware ceiling."));
        panel.Children.Add(Field("Performance mode", _performanceMode, "Turbo uses the configured ceiling directly. More connections do not guarantee faster transfers."));

        panel.Children.Add(Section("Seeding"));
        panel.Children.Add(_seed);
        panel.Children.Add(Field("Stop at share ratio", _ratio, "Uploaded divided by downloaded. 0 means no limit."));
        panel.Children.Add(Field("Stop after (minutes)", _minutes, "0 means no limit."));
        panel.Children.Add(_error);

        var save = TorrentUi.MakeButton("Save", primary: true);
        save.IsDefault = true;
        save.Click += async (_, _) => await SaveAsync();
        var cancel = TorrentUi.MakeButton("Cancel");
        cancel.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 760 };
    }

    private static TextBlock Section(string text) =>
        new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 16, 0, 6) };

    private static UIElement Field(string label, FrameworkElement input, string? hint)
    {
        var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        var right = new StackPanel();
        right.Children.Add(input);
        if (hint is not null) right.Children.Add(TorrentUi.Muted(hint, 12));
        Grid.SetColumn(right, 1);
        grid.Children.Add(l);
        grid.Children.Add(right);
        return grid;
    }

    private async Task SaveAsync()
    {
        static bool Int(TextBox box, int min, int max, out int value) =>
            int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out value) && value >= min && value <= max;

        if (!Int(_port, 1024, 65535, out var port)) { _error.Show("The port must be a number from 1024 to 65535."); return; }
        if (!Int(_down, 0, 10_000_000, out var down) || !Int(_up, 0, 10_000_000, out var up))
        { _error.Show("Speed limits must be whole numbers (0 for no limit)."); return; }
        if (!Int(_connections, 10, 2000, out var connections)) { _error.Show("Maximum connections must be from 10 to 2000."); return; }
        if (!double.TryParse(_ratio.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var ratio) || ratio < 0 || ratio > 100)
        { _error.Show("The share ratio must be a number from 0 to 100."); return; }
        if (!Int(_minutes, 0, 60 * 24 * 365, out var minutes)) { _error.Show("Minutes must be a whole number (0 for no limit)."); return; }

        var s = App.Settings.Current.Normalized();
        s.TorrentPort = port;
        s.TorrentDht = _dht.IsChecked == true;
        s.TorrentPeerExchange = _pex.IsChecked == true;
        s.TorrentLocalPeers = _lsd.IsChecked == true;
        s.TorrentPortForwarding = _upnp.IsChecked == true;
        s.TorrentEncryption = _encryption.SelectedIndex switch { 1 => "Require", 2 => "Off", _ => "Prefer" };
        s.TorrentDownloadLimitKBps = down;
        s.TorrentUploadLimitKBps = up;
        s.TorrentMaxConnections = connections;
        s.TorrentPerformanceMode = _performanceMode.SelectedIndex == 1 ? "Turbo" : "SmartAdaptive";
        s.TorrentSeed = _seed.IsChecked == true;
        s.TorrentSeedRatio = ratio;
        s.TorrentSeedMinutes = minutes;
        try
        {
            await App.Settings.SaveAsync(s);
            Close();
        }
        catch (Exception ex) { _error.Show("Could not save: " + ex.Message); }
    }
}
