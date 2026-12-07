using DownloadManager.Core;

namespace DownloadManager.Networking;

/// <summary>Sends plain files to the HTTP engine and video-page links (items with a MediaFormat) to the media engine.</summary>
public sealed class RoutingDownloadEngine : IDownloadEngine, IAddressProbe
{
    private readonly IDownloadEngine _http;
    private readonly IDownloadEngine _media;

    public RoutingDownloadEngine(IDownloadEngine http, IDownloadEngine media)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _media = media ?? throw new ArgumentNullException(nameof(media));
    }

    public Task<long?> GetTotalSizeAsync(DownloadItem context, Uri url, CancellationToken ct) =>
        _http is IAddressProbe probe ? probe.GetTotalSizeAsync(context, url, ct) : Task.FromResult<long?>(null);

    public Task RunAsync(DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct) =>
        (item.MediaFormat is null ? _http : _media).RunAsync(item, progress, ct);
}
