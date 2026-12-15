namespace DownloadManager.Core.Torrents;

/// <summary>Computes the global connection ceiling for the selected torrent performance mode.</summary>
public static class TorrentConnectionPolicy
{
    /// <summary>
    /// Smart Adaptive applies a conservative processor-aware ceiling. Turbo uses the configured ceiling.
    /// The configured value is always clamped and Smart Adaptive never raises it.
    /// </summary>
    public static int GetMaximumConnections(string? mode, int configured, int processorCount)
    {
        var userCeiling = Math.Clamp(configured, 10, 2000);
        if (string.Equals(mode, "Turbo", StringComparison.Ordinal)) return userCeiling;

        var cpuCeiling = Math.Clamp(Math.Max(1, processorCount) * 64, 128, 512);
        return Math.Min(userCeiling, cpuCeiling);
    }
}
