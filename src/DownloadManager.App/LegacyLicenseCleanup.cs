using System.IO;
using Microsoft.Win32;

namespace DownloadManager.App;

/// <summary>
/// Vexrin 1.7 is free with no trial. This removes what the old trial and license system left behind
/// (the trial record in three places and a saved license key). Best effort: anything that cannot be removed is left alone.
/// </summary>
internal static class LegacyLicenseCleanup
{
    public static void Run(string dataDir)
    {
        TryDelete(Path.Combine(dataDir, "trial.dat"));
        TryDelete(Path.Combine(dataDir, "license.key"));
        // Shared by all Windows accounts; removing it may need rights this user lacks, which is fine.
        TryDelete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Vexrin", "license-state.dat"));
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Vexrin\Licensing", throwOnMissingSubKey: false); }
        catch (Exception) { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception) { }
    }
}
