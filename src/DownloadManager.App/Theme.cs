using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DownloadManager.UI;

/// <summary>
/// Vexrin's visual tokens. The UI intentionally uses a restrained desktop-app look:
/// deep graphite surfaces, one purple accent, compact spacing and minimal decoration.
/// </summary>
internal static class Theme
{
    public static readonly string[] Accents = ["Purple", "Sage", "Forest", "Ink", "Mono"];

    private static readonly Dictionary<string, (string Light, string Dark)> AccentColors = new()
    {
        ["Purple"] = ("#6D4ACF", "#9B7BFF"),
        ["Sage"] = ("#55695A", "#8FB596"),
        ["Forest"] = ("#2E6B4F", "#5FB58A"),
        ["Ink"] = ("#2D5394", "#7DA5EA"),
        ["Mono"] = ("#2A2826", "#E9E5DD"),
    };

    public static bool IsDark(string preference) => preference switch
    {
        "Dark" => true,
        "Light" => false,
        _ => SystemUsesDark(),
    };

    private static bool SystemUsesDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch { return false; }
    }

    public static void Apply(string preference, string accent = "Purple")
    {
        var dark = IsDark(preference);
        var accentHex = AccentColors.TryGetValue(accent, out var pair) ? pair : AccentColors["Purple"];
        var accentColor = Parse(dark ? accentHex.Dark : accentHex.Light);

        // Deep purple/graphite desktop palette. No gradients, glow effects or oversized cards.
        var window = Parse(dark ? "#111017" : "#F6F4FA");
        var hover = Parse(dark ? "#211C2B" : "#EEEAF6");

        var map = new Dictionary<string, Color>
        {
            ["WindowBrush"] = window,
            ["SidebarBrush"] = Parse(dark ? "#15121D" : "#EFECF5"),
            ["CardBrush"] = Parse(dark ? "#191620" : "#FBFAFD"),
            ["InputBrush"] = Parse(dark ? "#14121A" : "#FFFFFF"),
            ["PopupBrush"] = Parse(dark ? "#211D29" : "#FFFFFF"),
            ["LineBrush"] = Parse(dark ? "#2C2736" : "#DFDAE8"),
            ["StrongLineBrush"] = Parse(dark ? "#40384D" : "#C8C1D6"),
            ["TextBrush"] = Parse(dark ? "#F0EDF6" : "#25222B"),
            ["MutedBrush"] = Parse(dark ? "#AAA3B6" : "#625C69"),
            ["FaintBrush"] = Parse(dark ? "#7F778B" : "#7C7485"),
            ["AccentBrush"] = accentColor,
            ["AccentHoverBrush"] = Blend(accentColor, dark ? Colors.White : Colors.Black, 0.12),
            ["AccentFgBrush"] = Parse(dark ? "#100C16" : "#FFFFFF"),
            ["PrimaryFillBrush"] = accentColor,
            ["OkBrush"] = Parse(dark ? "#6CC08F" : "#3A7855"),
            ["BadBrush"] = Parse(dark ? "#F0816F" : "#B03A2E"),
            ["WarnBrush"] = Parse(dark ? "#E0B04A" : "#98690F"),
            ["RowHoverBrush"] = hover,
            ["SelectedBrush"] = Blend(window, accentColor, dark ? 0.18 : 0.10),
            ["ScrollThumbBrush"] = Parse(dark ? "#4A4355" : "#CEC8D8"),
        };

        var resources = Application.Current.Resources;
        foreach (var (key, color) in map) resources[key] = new SolidColorBrush(color);

        resources["ControlRadius"] = new CornerRadius(5);
        resources["CardRadius"] = new CornerRadius(6);
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static Color Blend(Color a, Color b, double amount) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * amount),
        (byte)Math.Round(a.G + (b.G - a.G) * amount),
        (byte)Math.Round(a.B + (b.B - a.B) * amount));
}
