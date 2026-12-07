using System.Diagnostics;
using System.IO.Compression;
using DownloadManager.Core;

namespace DownloadManager.Networking;

/// <summary>
/// Installs and updates the helper programs behind YouTube downloads: yt-dlp (the extractor), ffmpeg (joins video and
/// audio, makes MP3) and deno (the JavaScript runtime YouTube now requires). They are fetched from their official
/// GitHub releases on first use, checked against the SHA-256 checksums published with each release, and kept in one
/// folder inside Vexrin's data directory.
/// </summary>
public sealed class ToolManager
{
    private const string YtDlpBase = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";
    private const string FfmpegBase = "https://github.com/yt-dlp/FFmpeg-Builds/releases/latest/download/";
    private const string DenoBase = "https://github.com/denoland/deno/releases/latest/download/";
    private const string FfmpegZip = "ffmpeg-master-latest-win64-gpl.zip";
    private const string DenoZip = "deno-x86_64-pc-windows-msvc.zip";

    /// <summary>yt-dlp has to follow YouTube's changes, so it is refreshed when it is older than this.</summary>
    public static readonly TimeSpan YtDlpMaxAge = TimeSpan.FromDays(5);

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public ToolManager(HttpClient http, string toolsDirectory)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        ToolsDirectory = Path.GetFullPath(toolsDirectory);
    }

    public string ToolsDirectory { get; }
    public string YtDlpPath => Path.Combine(ToolsDirectory, "yt-dlp.exe");
    public string FfmpegPath => Path.Combine(ToolsDirectory, "ffmpeg.exe");
    public string FfprobePath => Path.Combine(ToolsDirectory, "ffprobe.exe");
    public string DenoPath => Path.Combine(ToolsDirectory, "deno.exe");
    public string CacheDirectory => Path.Combine(ToolsDirectory, "cache");

    public bool IsYtDlpInstalled => File.Exists(YtDlpPath);
    public bool IsFfmpegInstalled => File.Exists(FfmpegPath);
    public bool IsDenoInstalled => File.Exists(DenoPath);

    /// <summary>yt-dlp and ffmpeg are required; deno is installed on a best-effort basis.</summary>
    public bool AreInstalled => IsYtDlpInstalled && IsFfmpegInstalled;

    public bool IsYtDlpStale =>
        IsYtDlpInstalled && DateTime.UtcNow - File.GetLastWriteTimeUtc(YtDlpPath) > YtDlpMaxAge;

    // ------------------------------------------------------------------ install

    public async Task EnsureInstalledAsync(IProgress<string>? status, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(ToolsDirectory);
            if (!IsYtDlpInstalled) await InstallYtDlpAsync(status, ct).ConfigureAwait(false);
            if (!IsFfmpegInstalled) await InstallZipAsync(
                "ffmpeg", FfmpegBase + FfmpegZip, FfmpegBase + "checksums.sha256", FfmpegZip,
                ["ffmpeg.exe", "ffprobe.exe"], status, ct).ConfigureAwait(false);
            if (!IsDenoInstalled)
            {
                try
                {
                    await InstallZipAsync("deno", DenoBase + DenoZip, DenoBase + DenoZip + ".sha256sum", DenoZip,
                        ["deno.exe"], status, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Optional: without it YouTube may offer fewer formats, but downloads can still work.
                }
            }
        }
        finally { _lock.Release(); }
    }

    /// <summary>Checks for a newer yt-dlp and installs it. Returns a short result text for the UI.</summary>
    public async Task<string> UpdateYtDlpAsync(IProgress<string>? status, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(ToolsDirectory);
            if (!IsYtDlpInstalled)
            {
                await InstallYtDlpAsync(status, ct).ConfigureAwait(false);
                return "yt-dlp installed.";
            }

            status?.Report("Checking for a newer yt-dlp...");
            var expected = await GetChecksumAsync(YtDlpBase + "SHA2-256SUMS", "yt-dlp.exe", ct).ConfigureAwait(false);
            var current = await Checksum.ComputeSha256Async(YtDlpPath, ct).ConfigureAwait(false);
            if (string.Equals(expected, current, StringComparison.OrdinalIgnoreCase))
            {
                File.SetLastWriteTimeUtc(YtDlpPath, DateTime.UtcNow); // up to date: look again in a few days
                return "yt-dlp is up to date.";
            }

            await InstallYtDlpAsync(status, ct, replace: true).ConfigureAwait(false);
            return "yt-dlp updated.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DownloadException("yt-dlp is in use. Try again when YouTube downloads have finished.", null, ex);
        }
        finally { _lock.Release(); }
    }

    private async Task InstallYtDlpAsync(IProgress<string>? status, CancellationToken ct, bool replace = false)
    {
        var temp = YtDlpPath + ".download";
        try
        {
            await DownloadAsync(YtDlpBase + "yt-dlp.exe", temp, "yt-dlp", status, ct).ConfigureAwait(false);
            status?.Report("Verifying yt-dlp...");
            var expected = await GetChecksumAsync(YtDlpBase + "SHA2-256SUMS", "yt-dlp.exe", ct).ConfigureAwait(false);
            await VerifyAsync(temp, expected, "yt-dlp", ct).ConfigureAwait(false);
            File.Move(temp, YtDlpPath, overwrite: replace);
        }
        finally { TryDelete(temp); }
    }

    private async Task InstallZipAsync(
        string label, string zipUrl, string checksumUrl, string checksumName,
        string[] wanted, IProgress<string>? status, CancellationToken ct)
    {
        var zipPath = Path.Combine(ToolsDirectory, label + ".zip.download");
        try
        {
            await DownloadAsync(zipUrl, zipPath, label, status, ct).ConfigureAwait(false);
            status?.Report($"Verifying {label}...");
            var expected = await GetChecksumAsync(checksumUrl, checksumName, ct).ConfigureAwait(false);
            await VerifyAsync(zipPath, expected, label, ct).ConfigureAwait(false);

            status?.Report($"Installing {label}...");
            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var name in wanted)
            {
                // Only exact file names are extracted, always into the tools folder: nothing in the zip chooses a path.
                var entry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase) && e.Length > 0);
                if (entry is null)
                {
                    if (name == wanted[0]) throw new DownloadException($"The {label} download did not contain {name}.");
                    continue; // secondary files such as ffprobe are optional
                }
                var target = Path.Combine(ToolsDirectory, name);
                var staging = target + ".new";
                entry.ExtractToFile(staging, overwrite: true);
                File.Move(staging, target, overwrite: true);
            }
        }
        finally { TryDelete(zipPath); }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Gives up on a transfer that delivers no data for this long (a stuck connection must not run forever).</summary>
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);

    public string LogPath => Path.Combine(Path.GetDirectoryName(ToolsDirectory) ?? ToolsDirectory, "logs", "youtube.log");

    /// <summary>Appends one line to the YouTube log (for troubleshooting). Never throws.</summary>
    public void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            var info = new FileInfo(LogPath);
            if (info.Exists && info.Length > 512 * 1024) File.Delete(LogPath); // keep it small
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async Task DownloadAsync(string url, string destination, string label, IProgress<string>? status, CancellationToken ct)
    {
        const int attempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadOnceAsync(url, destination, label, status, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < attempts && !ct.IsCancellationRequested &&
                                       (ex is TimeoutException or HttpRequestException or IOException ||
                                        ex is DownloadException { IsTransient: true }))
            {
                Log($"{label}: attempt {attempt} failed ({ex.Message}); retrying");
                status?.Report($"Downloading {label}... connection problem, retrying ({attempt + 1}/{attempts})");
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or HttpRequestException)
            {
                Log($"{label}: failed ({ex.Message})");
                throw new DownloadException(
                    $"Could not download {label}: GitHub did not respond. Check your connection (or proxy/VPN) and try again.", null, ex)
                { IsTransient = true };
            }
        }
    }

    private async Task DownloadOnceAsync(string url, string destination, string label, IProgress<string>? status, CancellationToken ct)
    {
        status?.Report($"Downloading {label}...");
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(StallTimeout);

        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new DownloadException($"Could not download {label} (HTTP {(int)response.StatusCode}).", response.StatusCode)
                {
                    IsTransient = Core_IsTransient(response.StatusCode),
                };

            var total = response.Content.Headers.ContentLength ?? -1;
            await using var source = await response.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
            await using var target = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long done = 0;
            var watch = Stopwatch.StartNew();
            int read;
            while ((read = await source.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
            {
                stall.CancelAfter(StallTimeout); // data is flowing: restart the stall clock
                await target.WriteAsync(buffer.AsMemory(0, read), stall.Token).ConfigureAwait(false);
                done += read;
                if (status is not null && watch.ElapsedMilliseconds > 400)
                {
                    watch.Restart();
                    var mb = done / 1048576.0;
                    status.Report(total > 0
                        ? $"Downloading {label}... {mb:0} of {total / 1048576.0:0} MB ({done * 100 / total}%)"
                        : $"Downloading {label}... {mb:0} MB");
                }
            }
            Log($"{label}: downloaded {done / 1048576.0:0.0} MB");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No data received for {StallTimeout.TotalSeconds:0} seconds while downloading {label}.");
        }
    }

    private static bool Core_IsTransient(System.Net.HttpStatusCode code) => RetryPolicy.IsTransientStatus(code);

    private async Task<string> GetChecksumAsync(string url, string fileName, CancellationToken ct)
    {
        string text;
        try { text = await _http.GetStringAsync(url, ct).ConfigureAwait(false); }
        catch (HttpRequestException ex)
        {
            throw new DownloadException($"Could not fetch the checksum for {fileName}, so it was not installed.", null, ex)
            { IsTransient = true };
        }
        return FindSha256(text, fileName)
               ?? throw new DownloadException($"No checksum was published for {fileName}, so it was not installed.");
    }

    private static async Task VerifyAsync(string path, string expected, string label, CancellationToken ct)
    {
        var actual = await Checksum.ComputeSha256Async(path, ct).ConfigureAwait(false);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new DownloadException($"The {label} download failed its integrity check and was discarded.");
    }

    /// <summary>
    /// Finds the SHA-256 for <paramref name="fileName"/> in a "hash  name" checksum list (sha256sum / SHA2-256SUMS format),
    /// or the only hash in a one-line file. Returns lower-case hex or null.
    /// </summary>
    public static string? FindSha256(string? text, string fileName)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        foreach (var raw in text.Split('\n'))
        {
            var parts = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !IsSha256(parts[0])) continue;

            var name = parts[^1].TrimStart('*').Replace('\\', '/');
            name = name[(name.LastIndexOf('/') + 1)..];
            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
                return parts[0].ToLowerInvariant();
        }

        var single = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return single.Length == 1 && IsSha256(single[0]) ? single[0].ToLowerInvariant() : null;
    }

    private static bool IsSha256(string s) => s.Length == 64 && s.All(Uri.IsHexDigit);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>A process start description for one of the tools; the tools folder is put first on PATH so yt-dlp finds ffmpeg and deno.</summary>
    public ProcessStartInfo CreateStartInfo(string executable, IEnumerable<string> arguments, string workingDirectory)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
            WorkingDirectory = workingDirectory,
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        psi.Environment["PATH"] = ToolsDirectory + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        return psi;
    }
}
