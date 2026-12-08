using DownloadManager.Core;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DownloadManager.Core.Ipc;

/// <summary>Executes validated protocol commands against the real download manager.</summary>
[SupportedOSPlatform("windows")]
public sealed class IpcCommandHandler
{
    private readonly DownloadManagerService _manager;
    private readonly DownloadManagerOptions _options;
    private readonly LicenseService? _license;
    private readonly Func<string, Task>? _openFolder;
    private readonly string _appVersion;
    private readonly ILogger _log;
    private readonly Func<ProbeMediaRequest, CancellationToken, Task<MediaProbeResult>>? _probeMedia;
    private readonly Func<AddTorrentRequest, CancellationToken, Task<TorrentRequestResult>>? _addTorrent;

    public IpcCommandHandler(
        DownloadManagerService manager,
        DownloadManagerOptions options,
        Func<string, Task>? openFolder = null,
        string? appVersion = null,
        LicenseService? license = null,
        ILogger? logger = null,
        Func<ProbeMediaRequest, CancellationToken, Task<MediaProbeResult>>? probeMedia = null,
        Func<AddTorrentRequest, CancellationToken, Task<TorrentRequestResult>>? addTorrent = null)
    {
        _addTorrent = addTorrent;
        _probeMedia = probeMedia;
        _manager = manager;
        _options = options;
        _openFolder = openFolder;
        _appVersion = appVersion ?? typeof(IpcCommandHandler).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        _license = license;
        _log = logger ?? NullLogger.Instance;
    }

    public async Task<byte[]> HandleAsync(byte[] requestBytes, CancellationToken ct = default)
    {
        if (!IpcParser.TryParse(requestBytes, out var request, out var parseError, out var id))
            return IpcResponse.Fail(id, parseError).ToBytes();

        try
        {
            return (await DispatchAsync(request, ct).ConfigureAwait(false)).ToBytes();
        }
        catch (LicenseRequiredException ex)
        {
            return IpcResponse.Fail(request.Id, "license_required", ex.Message).ToBytes();
        }
        catch (KeyNotFoundException)
        {
            return IpcResponse.Fail(request.Id, "not_found", "No such download.").ToBytes();
        }
        catch (InvalidOperationException ex)
        {
            return IpcResponse.Fail(request.Id, "invalid_state", ex.Message).ToBytes();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "IPC command {Command} failed", request.Command);
            return IpcResponse.Fail(request.Id, "internal_error", "The command failed.").ToBytes();
        }
    }

    private async Task<IpcResponse> DispatchAsync(IpcRequest req, CancellationToken ct)
    {
        switch (req.Command)
        {
            case "ping":
                return IpcResponse.Success(req.Id, new { pong = true, app = "Vexrin", appVersion = _appVersion, protocol = IpcProtocol.Version });

            case "get_status":
            {
                var items = _manager.Items;
                return IpcResponse.Success(req.Id, new
                {
                    active = items.Count(i => i.Status == DownloadStatus.Downloading),
                    queued = items.Count(i => i.Status == DownloadStatus.Queued),
                    paused = items.Count(i => i.Status == DownloadStatus.Paused),
                    failed = items.Count(i => i.Status == DownloadStatus.Failed),
                    completed = items.Count(i => i.Status == DownloadStatus.Completed),
                    total = items.Count,
                    bytesPerSecond = (long)items.Where(i => i.Status == DownloadStatus.Downloading).Sum(i => i.BytesPerSecond),
                    license = _license?.Current.Message ?? "Licensed",
                    canDownload = _license?.Current.CanDownload ?? true,
                });
            }

            case "add_download":
            {
                if (!IpcParser.TryGetAddDownload(req.Payload, out var add, out var err))
                    return IpcResponse.Fail(req.Id, err);

                // "Refresh download address": the user re-clicked the link in the browser for a download whose
                // address expired. Give that download the new link and resume it instead of starting a new one.
                if (add.Media is null && _manager.FindAwaitingAddress(add.FileName, add.Url) is { } waiting)
                {
                    try
                    {
                        var refreshed = await _manager.RefreshAddressAsync(waiting.Id, add.Url.AbsoluteUri, add.Referrer,
                            add.CookieHeader, add.UserAgent, ct: ct).ConfigureAwait(false);
                        return IpcResponse.Success(req.Id, Describe(refreshed, duplicate: false, refreshed: true));
                    }
                    catch (InvalidOperationException ex)
                    {
                        // Not the same file after all: add it as a normal new download below.
                        _log.LogInformation("Address refresh for {Id} not applied: {Reason}", waiting.Id, ex.Message);
                    }
                }

                // Prevent duplicates: the same URL already waiting or transferring is reused, not queued twice.
                var url = VideoSites.TryGetVideoId(add.Url, out var videoId)
                    ? VideoSites.CanonicalUrl(videoId)
                    : add.Url.AbsoluteUri;
                var existing = _manager.Items.FirstOrDefault(i =>
                    i.Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Paused &&
                    string.Equals(i.Url, url, StringComparison.Ordinal));
                if (existing is not null)
                    return IpcResponse.Success(req.Id, Describe(existing, duplicate: true));

                // Like IDM: tell the browser when the same file was downloaded before (it is downloaded again, not skipped).
                var downloadedBefore = _manager.FindCompleted(url) is not null;
                var item = await _manager.AddAsync(
                    url,
                    fileName: add.FileName,
                    referrer: add.Referrer,
                    mediaFormat: add.Media,
                    browserCookieHeader: add.CookieHeader,
                    browserUserAgent: add.UserAgent,
                    browserMime: add.Mime,
                    ct: ct).ConfigureAwait(false);
                _log.LogInformation("Accepted download {Id} from {Source} ({Url})", item.Id, add.Source, UrlValidator.Redact(url));
                return IpcResponse.Success(req.Id, Describe(item, duplicate: false, downloadedBefore));
            }

            case "pause_download":
            case "resume_download":
            case "cancel_download":
            {
                if (!IpcParser.TryGetId(req.Payload, out var id, out var err))
                    return IpcResponse.Fail(req.Id, err);

                switch (req.Command)
                {
                    case "pause_download": await _manager.PauseAsync(id.Value).ConfigureAwait(false); break;
                    case "cancel_download": await _manager.CancelAsync(id.Value).ConfigureAwait(false); break;
                    default: await _manager.StartAsync(id.Value, ct).ConfigureAwait(false); break;
                }
                return IpcResponse.Success(req.Id, Describe(_manager.Get(id.Value), duplicate: false));
            }

            case "get_recent_downloads":
            {
                var limit = IpcParser.GetLimit(req.Payload);
                var recent = _manager.Items.OrderByDescending(i => i.CreatedAt).Take(limit)
                    .Select(i => Describe(i, duplicate: false)).ToList();
                return IpcResponse.Success(req.Id, new { downloads = recent });
            }

            case "probe_media":
            {
                if (!IpcParser.TryGetProbeMedia(req.Payload, out var probe, out var err))
                    return IpcResponse.Fail(req.Id, err);
                if (_probeMedia is null)
                    return IpcResponse.Fail(req.Id, "not_supported", "Reading video qualities is not available.");
                try
                {
                    var result = await _probeMedia(probe, ct).ConfigureAwait(false);
                    return IpcResponse.Success(req.Id, new
                    {
                        title = result.Title,
                        duration = result.DurationSeconds,
                        qualities = result.Qualities.Select(q => new { id = q.Id, label = q.Label, bytes = q.ApproxBytes }).ToList(),
                    });
                }
                catch (MediaToolsNotReadyException ex)
                {
                    return IpcResponse.Fail(req.Id, "tools_installing", ex.Message);
                }
                catch (DownloadException ex)
                {
                    return IpcResponse.Fail(req.Id, "probe_failed", ex.Message);
                }
            }

            case "add_torrent":
            case "open_torrent_file":
            {
                AddTorrentRequest? torrent;
                IpcError? err;
                var parsed = req.Command == "add_torrent"
                    ? IpcParser.TryGetAddTorrent(req.Payload, out torrent, out err)
                    : IpcParser.TryGetOpenTorrentFile(req.Payload, out torrent, out err);
                if (!parsed) return IpcResponse.Fail(req.Id, err!);
                if (_addTorrent is null)
                    return IpcResponse.Fail(req.Id, "not_supported", "Torrent downloads are not available.");

                // The same torrent already in the list: say so instead of asking again.
                if (torrent!.Magnet is { } magnet && _manager.FindTorrent(magnet.InfoHash) is { } known)
                    return IpcResponse.Success(req.Id, Describe(known, duplicate: true));

                var result = await _addTorrent(torrent, ct).ConfigureAwait(false);
                _log.LogInformation("Torrent request from {Source}: {Outcome}", torrent.Source, result.Outcome);
                return IpcResponse.Success(req.Id, new
                {
                    torrent = true,
                    outcome = result.Outcome,
                    fileName = result.Name,
                    duplicate = result.Outcome == "duplicate",
                });
            }

            case "open_downloads_folder":
                if (_openFolder is null)
                    return IpcResponse.Fail(req.Id, "not_supported", "Opening folders is not available.");
                await _openFolder(_options.DefaultDirectory).ConfigureAwait(false);
                return IpcResponse.Success(req.Id);

            default:
                return IpcResponse.Fail(req.Id, "unknown_command", "Unknown command.");
        }
    }

    // Never includes the URL: it may carry signed tokens.
    // (A torrent's address is a magnet link, which is not secret, but it is left out the same way.)
    private static object Describe(DownloadItem i, bool duplicate, bool downloadedBefore = false, bool refreshed = false) => new
    {
        id = i.Id.ToString("D"),
        fileName = i.FileName,
        status = i.Status.ToString().ToLowerInvariant(),
        totalBytes = i.TotalBytes,
        downloadedBytes = i.DownloadedBytes,
        percent = i.Percent,
        bytesPerSecond = (long)i.BytesPerSecond,
        error = i.ErrorMessage,
        media = i.MediaFormat,
        duplicate,
        downloadedBefore,
        refreshed,
    };
}
