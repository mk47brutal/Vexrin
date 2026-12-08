using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using DownloadManager.Core;

namespace DownloadManager.Networking;

/// <summary>A newer Vexrin installer found on GitHub Releases.</summary>
public sealed record UpdateInfo(
    Version Version, string Tag, string InstallerName, Uri InstallerUrl, long Size, string? Sha256, Uri ReleasePage, string Notes);

/// <summary>
/// Checks GitHub Releases for a newer Vexrin and downloads its installer.
/// The version is read from the installer's file name (Vexrin-Setup-&lt;version&gt;.exe), which the build takes from the
/// app's own version, not from the release tag: tags in this repository have not always matched the app version.
/// Downloads are only accepted from this repository's release URLs and are checked against the size and the SHA-256
/// digest GitHub publishes for every asset.
/// <para>
/// Every release carries a small <c>latest.json</c> (version, tag, installer name, size, SHA-256). It is read through
/// github.com's ordinary download link, which has no request limit. The GitHub API, which allows only 60 anonymous
/// requests an hour per IP address (shared by everyone behind the same public address), is used only for releases
/// made before the manifest existed.
/// </para>
/// </summary>
public sealed class UpdateChecker
{
    public const string DefaultRepository = "mk47brutal/Vexrin";
    private static readonly Regex InstallerName = new(@"^Vexrin-Setup-(\d+(?:\.\d+){1,3})\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly HttpClient _http;
    private readonly Version _current;
    private readonly Uri _latestUrl;
    private readonly Uri _manifestUrl;
    private readonly Uri _releasePageBase;
    private readonly string _allowedDownloadPrefix;

    public const string ManifestName = "latest.json";
    private static readonly Regex SafeTag = new(@"^[A-Za-z0-9._-]{1,40}$", RegexOptions.CultureInvariant);

    public UpdateChecker(HttpClient http, Version current, string repository = DefaultRepository,
        Uri? apiBase = null, string? allowedDownloadPrefix = null, Uri? webBase = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _current = Normalize(current);
        _latestUrl = new Uri(apiBase ?? new Uri("https://api.github.com/"), $"repos/{repository}/releases/latest");
        var web = webBase ?? new Uri("https://github.com/");
        _manifestUrl = new Uri(web, $"{repository}/releases/latest/download/{ManifestName}");
        _releasePageBase = new Uri(web, $"{repository}/releases/tag/");
        _allowedDownloadPrefix = allowedDownloadPrefix ?? $"https://github.com/{repository}/releases/download/";
    }

    /// <summary>The newest release's installer when it is newer than this build; otherwise null.</summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        var (found, fromManifest) = await TryManifestAsync(ct).ConfigureAwait(false);
        if (found) return fromManifest;
        return await CheckApiAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Reads latest.json from the newest release. Found = false when that release has none (or it is unusable).</summary>
    private async Task<(bool Found, UpdateInfo? Update)> TryManifestAsync(CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _manifestUrl);
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.ParseAdd($"Vexrin/{_current}");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return (false, null);
            if (response.Content.Headers.ContentLength is > 64 * 1024) return (false, null);
            var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!TryParseManifest(json, _allowedDownloadPrefix, _releasePageBase, out var latest)) return (false, null);
            return (true, latest.Version > _current ? latest : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (false, null); // try the API instead
        }
    }

    /// <summary>
    /// Pure part of the manifest check (unit-tested). The installer address is built from the tag and the file name, so a
    /// manifest can only ever point at this repository's own release downloads.
    /// </summary>
    public static bool TryParseManifest(string json, string allowedDownloadPrefix, Uri releasePageBase, out UpdateInfo update)
    {
        update = null!;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var tag = Str(root, "tag");
            var installer = Str(root, "installer");
            var sha = Str(root, "sha256");
            var size = root.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var n) ? n : 0;
            if (tag is null || !SafeTag.IsMatch(tag) || installer is null || size <= 0) return false;
            if (sha is null || sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return false;
            var match = InstallerName.Match(installer);
            if (!match.Success || !Version.TryParse(match.Groups[1].Value, out var version)) return false;
            if (Str(root, "version") is { } stated && Version.TryParse(stated, out var v) && Normalize(v) != Normalize(version)) return false;

            var url = new Uri(allowedDownloadPrefix + tag + "/" + installer);
            update = new UpdateInfo(Normalize(version), tag, installer, url, size, sha.ToLowerInvariant(),
                new Uri(releasePageBase, tag), "");
            return true;
        }
        catch (JsonException) { return false; }
        catch (UriFormatException) { return false; }
    }

    private async Task<UpdateInfo?> CheckApiAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _latestUrl);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.ParseAdd($"Vexrin/{_current}");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;   // no releases yet
        if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests)
            throw new DownloadException(
                "GitHub is limiting update checks from your network right now. Try again in about an hour, " +
                "or get the newest version from the Vexrin releases page.", response.StatusCode) { IsTransient = true };
        if (!response.IsSuccessStatusCode)
            throw new DownloadException($"GitHub answered {(int)response.StatusCode} when checking for updates.", response.StatusCode);
        var json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        return Parse(json, _current, _allowedDownloadPrefix);
    }

    /// <summary>Pure part of <see cref="CheckAsync"/> (unit-tested).</summary>
    public static UpdateInfo? Parse(string releaseJson, Version current, string allowedDownloadPrefix)
    {
        using var doc = JsonDocument.Parse(releaseJson);
        var root = doc.RootElement;
        if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        UpdateInfo? best = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = Str(asset, "name");
            var match = name is null ? null : InstallerName.Match(name);
            if (match is not { Success: true } || !Version.TryParse(match.Groups[1].Value, out var version)) continue;

            var url = Str(asset, "browser_download_url");
            if (url is null || !url.StartsWith(allowedDownloadPrefix, StringComparison.Ordinal) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var downloadUri)) continue;

            var size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
            if (size <= 0) continue;

            var digest = Str(asset, "digest");
            string? sha256 = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                ? digest[7..].ToLowerInvariant() : null;

            var normalized = Normalize(version);
            if (best is null || normalized > best.Version)
            {
                var page = Uri.TryCreate(Str(root, "html_url"), UriKind.Absolute, out var p) ? p : downloadUri;
                best = new UpdateInfo(normalized, Str(root, "tag_name") ?? "", name!, downloadUri, size, sha256, page,
                    Trim(Str(root, "body") ?? "", 1200));
            }
        }

        return best is not null && best.Version > Normalize(current) ? best : null;
    }

    /// <summary>
    /// Downloads the installer into <paramref name="directory"/> and checks its size and SHA-256 digest.
    /// Returns the path of the verified file; a file that fails a check is deleted.
    /// </summary>
    public async Task<string> DownloadAsync(UpdateInfo update, string directory, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FileNameHelper.Sanitize(update.InstallerName));
        var temp = path + ".download";
        try
        {
            using (var response = await _http.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw new DownloadException($"The update download failed ({(int)response.StatusCode}).", response.StatusCode);
                await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > update.Size) throw new DownloadException("The update is larger than GitHub says it should be.");
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    progress?.Report((double)total / update.Size);
                }
            }

            if (new FileInfo(temp).Length != update.Size)
                throw new DownloadException("The update download is incomplete. Try again.") { IsTransient = true };
            if (update.Sha256 is not null)
            {
                var actual = await Checksum.ComputeSha256Async(temp, ct).ConfigureAwait(false);
                if (!string.Equals(actual, update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new DownloadException("The update failed its SHA-256 check and was not installed.");
            }

            File.Move(temp, path, overwrite: true);
            return path;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Arguments for a silent Inno Setup update that starts Vexrin again afterwards (see installer/Fetchly.iss).</summary>
    public static IReadOnlyList<string> InstallerArguments => ["/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/RELAUNCH=1"];

    private static Version Normalize(Version v) =>
        new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Trim(string text, int max) => text.Length <= max ? text.Trim() : text[..max].TrimEnd() + "…";
}
