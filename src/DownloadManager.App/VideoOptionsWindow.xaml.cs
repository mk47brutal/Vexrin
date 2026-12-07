using System.Windows;
using DownloadManager.Core;

namespace DownloadManager.UI;

public partial class VideoOptionsWindow : Window
{
    public string SelectedFormat { get; private set; } = MediaFormats.Best;
    public bool IncludePlaylist { get; private set; }

    /// <param name="offerPlaylist">A video link that also carries a playlist: let the user choose to take the whole list.</param>
    /// <param name="hasPlaylistLink">At least one link is a playlist page, so the whole list is downloaded.</param>
    public VideoOptionsWindow(int linkCount, bool toolsInstalled, bool offerPlaylist, bool hasPlaylistLink)
    {
        InitializeComponent();

        CountText.Text = (linkCount == 1 ? "1 link" : $"{linkCount} links") +
                         (hasPlaylistLink ? ". Playlist links add every video in the list (up to 200)." : "");

        foreach (var option in MediaFormats.All)
            FormatBox.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = option.Label, Tag = option.Id });
        FormatBox.SelectedIndex = 0;

        PlaylistBox.Visibility = offerPlaylist ? Visibility.Visible : Visibility.Collapsed;

        ToolsNote.Text = toolsInstalled
            ? ""
            : "The first YouTube download sets up three helper tools (yt-dlp, ffmpeg and deno: a download of roughly 200 MB) " +
              "from their official releases. This happens once; Vexrin keeps yt-dlp up to date afterwards.";
        ToolsNote.Visibility = toolsInstalled ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (FormatBox.SelectedItem is System.Windows.Controls.ComboBoxItem { Tag: string id }) SelectedFormat = id;
        IncludePlaylist = PlaylistBox.IsChecked == true;
        DialogResult = true;
    }
}
