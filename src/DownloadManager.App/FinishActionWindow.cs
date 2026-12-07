using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace DownloadManager.UI;

/// <summary>"Everything finished" countdown. DialogResult true = go ahead, false = cancelled.</summary>
internal sealed class FinishActionWindow : Window
{
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly string _what;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _left;

    public FinishActionWindow(string what, int seconds)
    {
        _what = what;
        _left = seconds;

        Title = "Vexrin";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Style = (Style)Application.Current.FindResource(typeof(Window));

        var cancel = new Button
        {
            Content = "Cancel",
            IsCancel = true,
            IsDefault = true,
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(20, 6, 20, 6),
            Margin = new Thickness(0, 18, 0, 0),
        };

        var panel = new StackPanel { Margin = new Thickness(24) };
        panel.Children.Add(new TextBlock { Text = "All downloads have finished", FontSize = 16, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(_text);
        panel.Children.Add(cancel);
        Content = panel;

        Update();
        _timer.Tick += (_, _) =>
        {
            _left--;
            if (_left <= 0) { _timer.Stop(); DialogResult = true; }
            else Update();
        };
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void Update() => _text.Text = $"{_what} in {_left} seconds.";
}
