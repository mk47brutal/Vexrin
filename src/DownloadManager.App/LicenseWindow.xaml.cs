using System.Windows;
using DownloadManager.Core;

namespace DownloadManager.UI;

public partial class LicenseWindow : Window
{
    public LicenseWindow()
    {
        InitializeComponent();
        RefreshState();
    }

    private void RefreshState()
    {
        var state = App.License.Current;
        StateText.Text = state.IsLicensed
            ? $"Licensed to {state.Customer}. {state.Message}"
            : state.IsTrial
                ? $"{state.Message}. Enter a license key below to activate Fetchly permanently or for the licensed period."
                : state.Message;

        // Why a saved key is not in use (expired, other computer, revoked), and the ID a vendor needs for a machine-bound key.
        if (!state.IsLicensed && state.Notice.Length > 0 && state.IsTrial) StateText.Text += "\n" + state.Notice;
        StateText.Text += "\nComputer ID: " + App.License.MachineId;
    }

    private void Activate_Click(object sender, RoutedEventArgs e)
    {
        if (App.License.TryActivate(KeyBox.Text, out var message))
        {
            MessageBox.Show(this, message, "Fetchly", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            return;
        }

        MessageBox.Show(this, message, "Invalid license", MessageBoxButton.OK, MessageBoxImage.Warning);
        RefreshState();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}