using System.Windows;
using DownloadManager.Core;

namespace DownloadManager.UI;

/// <summary>One of Vexrin's themes: its saved name, the name shown in Options and a few colors for the picker swatch.</summary>
internal sealed record ThemeInfo(string Name, string DisplayName, string Description, string Background, string Surface, string Accent);

/// <summary>
/// Applies, swaps and remembers the theme. Each theme is a ResourceDictionary in Themes/ that defines the same
/// semantic keys (BackgroundBrush, SurfaceBrush, AccentBrush, ControlRadius, ProgressHeight, ...). All styles read those
/// keys through DynamicResource, so replacing the dictionary repaints every open window at once.
/// The choice is stored in the existing app settings (AppSettings.Theme).
/// </summary>
internal static class ThemeManager
{
    public static readonly IReadOnlyList<ThemeInfo> Available =
    [
        new("VexrinDark", "Vexrin Dark", "Charcoal with a restrained purple accent (default)", "#17161C", "#211F28", "#7558E0"),
        new("VexrinLight", "Vexrin Light", "Light surfaces, dark text, purple accent", "#F4F4F6", "#FFFFFF", "#6644D6"),
        new("Midnight", "Midnight", "Cool blue-black, flat surfaces, deep indigo-violet", "#08090C", "#11131A", "#5E4CDC"),
        new("Classic", "Classic", "Neutral grays, grid lines, traditional progress bars", "#E4E5E8", "#FFFFFF", "#3E9A50"),
        new("Terminal", "Terminal", "Dark charcoal, amber accent, monospace numbers", "#0E100F", "#151816", "#D9A548"),
    ];

    private const string ThemeFolder = "Themes/";

    /// <summary>The theme showing right now.</summary>
    public static string Current { get; private set; } = AppSettings.DefaultTheme;

    /// <summary>Replaces the theme dictionary of the application. Unknown names fall back to Vexrin Dark.</summary>
    public static void Apply(string? name)
    {
        var theme = AppSettings.NormalizeTheme(name);
        var resources = Application.Current.Resources;
        var dictionary = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Vexrin;component/{ThemeFolder}{theme}.xaml", UriKind.Absolute),
        };

        var merged = resources.MergedDictionaries;
        var old = merged.FirstOrDefault(IsThemeDictionary);
        if (old is null) merged.Insert(0, dictionary);
        else merged[merged.IndexOf(old)] = dictionary;
        Current = theme;
    }

    private static bool IsThemeDictionary(ResourceDictionary d) =>
        d.Source?.OriginalString.Contains(ThemeFolder, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Applies the theme and saves it, so the next start uses it too.</summary>
    public static async Task ApplyAndSaveAsync(string name)
    {
        Apply(name);
        var settings = App.Settings.Current.Normalized();
        settings.Theme = Current;
        await App.Settings.SaveAsync(settings);
    }
}
