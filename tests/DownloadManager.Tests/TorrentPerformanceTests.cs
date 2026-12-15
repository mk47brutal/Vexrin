using DownloadManager.Core;
using DownloadManager.Core.Torrents;

namespace DownloadManager.Tests;

public sealed class TorrentPerformanceTests
{
    [Fact]
    public void Smart_adaptive_respects_the_users_connection_ceiling()
    {
        Assert.Equal(200, TorrentConnectionPolicy.GetMaximumConnections("SmartAdaptive", 200, 8));
    }

    [Fact]
    public void Smart_adaptive_caps_low_core_machines_conservatively()
    {
        Assert.Equal(128, TorrentConnectionPolicy.GetMaximumConnections("SmartAdaptive", 2000, 1));
        Assert.Equal(256, TorrentConnectionPolicy.GetMaximumConnections("SmartAdaptive", 2000, 4));
        Assert.Equal(512, TorrentConnectionPolicy.GetMaximumConnections("SmartAdaptive", 2000, 16));
    }

    [Fact]
    public void Turbo_uses_the_configured_limit_without_adaptive_reduction()
    {
        Assert.Equal(1500, TorrentConnectionPolicy.GetMaximumConnections("Turbo", 1500, 1));
    }

    [Fact]
    public void Both_modes_clamp_invalid_connection_limits()
    {
        Assert.Equal(10, TorrentConnectionPolicy.GetMaximumConnections("Turbo", 1, 8));
        Assert.Equal(2000, TorrentConnectionPolicy.GetMaximumConnections("Turbo", 9000, 8));
    }

    [Fact]
    public void Settings_default_to_smart_adaptive_and_reject_unknown_modes()
    {
        Assert.Equal("SmartAdaptive", new AppSettings().Normalized().TorrentPerformanceMode);
        Assert.Equal("Turbo", new AppSettings { TorrentPerformanceMode = "Turbo" }.Normalized().TorrentPerformanceMode);
        Assert.Equal("SmartAdaptive", new AppSettings { TorrentPerformanceMode = "Fastest" }.Normalized().TorrentPerformanceMode);
    }
}
