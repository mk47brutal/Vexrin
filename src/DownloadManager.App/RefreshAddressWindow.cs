using System.Windows;
using System.Windows.Controls;
using DownloadManager.Core;

namespace DownloadManager.UI;

/// <summary>
/// "Refresh download address" (as in IDM): give an unfinished download a new link to the same file, either pasted here
/// or captured when the user clicks the link again in the browser. DialogResult true = go ahead.
/// </summary>
internal sealed class RefreshAddressWindow : Window
{
    private readonly TextBox _url = new() { Margin = new Thickness(0, 6, 0, 0), MinWidth = 420 };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };

    /// <summary>The pasted link, when <see cref="FromBrowser"/> is false.</summary>
    public string NewUrl => _url.Text.Trim();

    /// <summary>True: wait for the user to click the download link again in the browser.</summary>
    public bool FromBrowser { get; private set; }

    public RefreshAddressWindow(string fileName, string? suggestedUrl)
    {
        Title = "Refresh download address";
        Width = 520;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Style = (Style)Application.Current.FindResource(typeof(Window));
        _url.Text = suggestedUrl ?? "";
        _error.SetResourceReference(TextBlock.ForegroundProperty, "BadBrush");

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = "Refresh download address", FontSize = 16, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = $"The link for \"{fileName}\" may have expired. Give Vexrin a new link to the same file; " +
                   "the part already downloaded is kept and the download continues.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 12),
        });
        panel.Children.Add(new TextBlock { Text = "New link:" });
        panel.Children.Add(_url);
        panel.Children.Add(_error);

        var useLink = new Button { Content = "Use this link", IsDefault = true, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 0, 8, 0) };
        var fromBrowser = new Button { Content = "Get it from the browser", Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(16, 6, 16, 6) };
        useLink.Click += (_, _) =>
        {
            if (!UrlValidator.TryParse(NewUrl, out _, out var error)) { _error.Text = error; return; }
            DialogResult = true;
        };
        fromBrowser.Click += (_, _) => { FromBrowser = true; DialogResult = true; };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(useLink);
        buttons.Children.Add(fromBrowser);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        panel.Children.Add(new TextBlock
        {
            Text = "\"Get it from the browser\" opens the page the file came from. Click its download link again within " +
                   "10 minutes and Vexrin takes the new link (browser integration must be on).",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
            FontSize = 12,
            Margin = new Thickness(0, 12, 0, 0),
        });
        Content = panel;
        Loaded += (_, _) => { _url.Focus(); _url.SelectAll(); };
    }
}
