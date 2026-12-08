using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Animation;

namespace DownloadManager.UI;

public partial class ExtensionSetupWindow : Window
{
    private int _step;
    private readonly string _browser;

    private static readonly (string Title, string Description, string Action)[] Steps =
    {
        ("Turn on Developer mode", "Enable developer mode on the browser extension page.", "Developer mode"),
        ("Click Load unpacked", "Choose the Vexrin extension folder that is already open.", "Load unpacked"),
        ("Select the Vexrin folder", "Select the folder named “extension” and confirm.", "Select folder"),
        ("Pin Vexrin", "Pin Vexrin from the browser's Extensions menu so it is always one click away.", "Pin Vexrin")
    };

    public ExtensionSetupWindow(string browser, string extensionPath)
    {
        InitializeComponent();
        _browser = browser;
        _step = 0;
        BeginStoryboard((Storyboard)FindResource("StepPulse"));
        UpdateStep();
    }

    private void UpdateStep()
    {
        var step = Steps[_step];
        StepNumber.Text = (_step + 1).ToString();
        StepHeading.Text = step.Title;
        StepDescription.Text = step.Description;
        ActionText.Text = step.Action;
        TitleText.Text = $"{step.Title} — step {_step + 1} of {Steps.Length}";
        HintText.Text = _browser == "edge"
            ? "Edge is open on edge://extensions/. Follow the highlighted action."
            : $"Your {_browser} extensions page is open. Follow the highlighted action.";
        BackButton.IsEnabled = _step > 0;
        NextButton.Content = _step == Steps.Length - 1 ? "Finish" : "Next";

        Toggle.Background = _step == 0
            ? (System.Windows.Media.Brush)FindResource("MutedBrush")
            : (System.Windows.Media.Brush)FindResource("AccentBrush");
        ToggleKnob.HorizontalAlignment = _step == 0
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Right;
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_step >= Steps.Length - 1)
        {
            DialogResult = true;
            return;
        }
        _step++;
        UpdateStep();
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_step == 0) return;
        _step--;
        UpdateStep();
    }

    private void Skip_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}