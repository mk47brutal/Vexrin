using Microsoft.Win32;

namespace DownloadManager.UI;

/// <summary>"Start with Windows" via the per-user Run key (no admin rights, easy to remove).</summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Must match the value the uninstaller removes (installer/Fetchly.iss).
    private const string ValueName = "Vexrin";
    // Written by builds before 1.5.0; removed so Windows does not try to start a path that no longer exists.
    private const string LegacyValueName = "Fetchly";

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is null) return;
            key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            if (enabled && Environment.ProcessPath is { } exe)
                key.SetValue(ValueName, $"\"{exe}\" --minimized");
            else
                key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { /* policy or permissions: the setting simply has no effect */ }
    }
}
