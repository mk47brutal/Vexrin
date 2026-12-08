using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DownloadManager.Core;

namespace Vexrin.Licensing.Generator;

/// <summary>
/// One window to issue Vexrin license keys: pick the private key once, type the customer, choose the license type,
/// press Generate, copy. Every key is checked against the public key built into Vexrin and logged to
/// issued-licenses.csv next to the private key (the key ID there is what you need to revoke a key later).
/// </summary>
internal sealed class GeneratorForm : Form
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vexrin", "LicenseGenerator.json");

    private readonly TextBox _keyPath = new() { ReadOnly = true, Dock = DockStyle.Fill };
    private readonly Label _keyStatus = new() { AutoSize = true, Padding = new Padding(0, 2, 0, 6) };
    private readonly TextBox _customer = new() { Dock = DockStyle.Fill, PlaceholderText = "Customer name or e-mail" };
    private readonly ComboBox _type = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly NumericUpDown _days = new() { Minimum = 1, Maximum = 36500, Value = 30, Width = 80, Enabled = false };
    private readonly ComboBox _updates = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly NumericUpDown _years = new() { Minimum = 1, Maximum = 50, Value = 3, Width = 80, Enabled = false };
    private readonly TextBox _machine = new() { Width = 220, PlaceholderText = "Optional, e.g. 3F9A-12BC-77D0-A41E" };
    private readonly TextBox _output = new() { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Font = new Font(FontFamily.GenericMonospace, 9f) };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    private readonly Button _generate = new() { Text = "Generate key", AutoSize = true };
    private readonly Button _copy = new() { Text = "Copy", AutoSize = true, Enabled = false };
    private readonly Button _save = new() { Text = "Save as .txt", AutoSize = true, Enabled = false };
    private string? _privatePem;
    private IssuedLicense? _last;

    public GeneratorForm()
    {
        Text = "Vexrin License Generator";
        Width = 640;
        Height = 600;
        MinimumSize = new Size(560, 520);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f);
        Padding = new Padding(12);

        _type.Items.AddRange(["Lifetime (never expires)", "1 year", "30 days", "Custom number of days"]);
        _type.SelectedIndex = 0;
        _type.SelectedIndexChanged += (_, _) => { _days.Enabled = _type.SelectedIndex == 3; UpdateUpdatesDefault(); };
        _updates.Items.AddRange(["3 years", "1 year", "Forever", "Custom number of years"]);
        _updates.SelectedIndex = 0;
        _updates.SelectedIndexChanged += (_, _) => _years.Enabled = _updates.SelectedIndex == 3;

        var browse = new Button { Text = "Choose...", AutoSize = true };
        browse.Click += (_, _) => ChooseKey();
        _generate.Click += (_, _) => Generate();
        _copy.Click += (_, _) => { if (_last is not null) Clipboard.SetText(_last.Key); SetStatus("Key copied to the clipboard.", ok: true); };
        _save.Click += (_, _) => SaveKey();
        AcceptButton = _generate;

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var keyRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
        keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        keyRow.Controls.Add(_keyPath, 0, 0);
        keyRow.Controls.Add(browse, 1, 0);

        AddRow(grid, "Private key:", keyRow);
        AddRow(grid, "", _keyStatus);
        AddRow(grid, "Customer:", _customer);
        AddRow(grid, "License:", Flow(_type, _days, new Label { Text = "days", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }));
        AddRow(grid, "Free updates:", Flow(_updates, _years, new Label { Text = "years", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }));
        AddRow(grid, "Computer ID:", Flow(_machine, new Label { Text = "lock the key to one PC (from Vexrin's License window)", AutoSize = true, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 6, 0, 0) }));

        var buttons = Flow(_generate, _copy, _save);
        var outputBox = new GroupBox { Text = "License key", Dock = DockStyle.Fill, Padding = new Padding(8) };
        outputBox.Controls.Add(_output);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 4 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(grid, 0, 0);
        root.Controls.Add(buttons, 0, 1);
        root.Controls.Add(outputBox, 0, 2);
        root.Controls.Add(_status, 0, 3);
        Controls.Add(root);

        var remembered = LoadSettings();
        if (remembered is not null && File.Exists(remembered)) LoadKey(remembered);
        else SetKeyStatus("Choose your private key file (fetchly-license-private.pem).", ok: false);
    }

    // ------------------------------------------------------------------ actions

    private void ChooseKey()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose the private signing key",
            Filter = "Private key (*.pem)|*.pem|All files (*.*)|*.*",
            FileName = "fetchly-license-private.pem",
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) LoadKey(dialog.FileName);
    }

    private void LoadKey(string path)
    {
        try
        {
            var pem = File.ReadAllText(path);
            var publicPem = LicenseFactory.PublicKeyFromPrivate(pem);
            _privatePem = pem;
            _keyPath.Text = path;
            SaveSettings(path);

            var mine = LicenseFactory.Fingerprint(publicPem);
            var app = LicenseFactory.Fingerprint(LicenseService.PublicKeyPem);
            if (mine == app) SetKeyStatus($"✓ Matches the key built into Vexrin (fingerprint {mine}).", ok: true);
            else SetKeyStatus($"✗ This key ({mine}) does not match Vexrin's built-in key ({app}). Keys made with it will be refused.", ok: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            _privatePem = null;
            _keyPath.Text = path;
            SetKeyStatus("✗ Not a private key file: " + ex.Message, ok: false);
        }
    }

    private void Generate()
    {
        if (_privatePem is null) { SetStatus("Choose your private key file first.", ok: false); return; }
        var days = _type.SelectedIndex switch { 0 => 0, 1 => 365, 2 => 30, _ => (int)_days.Value };
        var years = _updates.SelectedIndex switch { 0 => 3, 1 => 1, 2 => 0, _ => (int)_years.Value };
        try
        {
            var issued = LicenseFactory.Issue(new LicenseRequest(_customer.Text, days, years, _machine.Text), _privatePem);

            // Same check Vexrin does first: the signature against its built-in public key.
            if (!LicenseFactory.Verify(issued.Key, LicenseService.PublicKeyPem, out _))
            {
                SetStatus("This key would be refused by Vexrin: the private key does not match its built-in key. Nothing was saved.", ok: false);
                return;
            }

            _last = issued;
            _output.Text = issued.Key;
            _copy.Enabled = _save.Enabled = true;
            Log(issued);
            Clipboard.SetText(issued.Key);
            SetStatus(
                $"Key for {issued.Customer} copied to the clipboard. " +
                (issued.ExpiresAt is null ? "Never expires" : $"Expires {issued.ExpiresAt:yyyy-MM-dd}") + "; " +
                (issued.UpdatesUntil is null ? "free updates forever" : $"free updates until {issued.UpdatesUntil:yyyy-MM-dd}") + "; " +
                (issued.MachineId is null ? "any computer." : $"only computer {issued.MachineId}.") +
                " Logged in issued-licenses.csv.", ok: true);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            SetStatus(ex.Message, ok: false);
        }
    }

    private void SaveKey()
    {
        if (_last is null) return;
        using var dialog = new SaveFileDialog
        {
            Filter = "Text file (*.txt)|*.txt",
            FileName = $"Vexrin license - {string.Join("_", _last.Customer.Split(Path.GetInvalidFileNameChars()))}.txt",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        File.WriteAllText(dialog.FileName,
            $"Vexrin license for {_last.Customer}\r\n\r\n{_last.Key}\r\n\r\n" +
            "To activate: open Vexrin, click License, paste the key and press Activate.\r\n", new UTF8Encoding(false));
        SetStatus("Saved " + dialog.FileName, ok: true);
    }

    private void Log(IssuedLicense issued)
    {
        try
        {
            var log = Path.Combine(Path.GetDirectoryName(_keyPath.Text) ?? ".", "issued-licenses.csv");
            if (!File.Exists(log)) File.WriteAllText(log, LicenseFactory.CsvHeader + "\r\n", new UTF8Encoding(false));
            File.AppendAllText(log, LicenseFactory.CsvLine(issued) + "\r\n", new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("The key was made, but the log could not be written: " + ex.Message, ok: false);
        }
    }

    private void UpdateUpdatesDefault()
    {
        // Lifetime keys come with 3 years of free updates (like IDM); time-limited keys update for as long as they last.
        _updates.SelectedIndex = _type.SelectedIndex == 0 ? 0 : 2;
    }

    // ------------------------------------------------------------------ helpers

    private void SetStatus(string text, bool ok)
    {
        _status.Text = text;
        _status.ForeColor = ok ? Color.SeaGreen : Color.Firebrick;
    }

    private void SetKeyStatus(string text, bool ok)
    {
        _keyStatus.Text = text;
        _keyStatus.ForeColor = ok ? Color.SeaGreen : Color.Firebrick;
    }

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private static void AddRow(TableLayoutPanel grid, string label, Control control)
    {
        var row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 8, 0) }, 0, row);
        grid.Controls.Add(control, 1, row);
    }

    private static string? LoadSettings()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonDocument.Parse(File.ReadAllText(SettingsPath)).RootElement.GetProperty("privateKey").GetString()
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private static void SaveSettings(string privateKeyPath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new { privateKey = privateKeyPath }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
