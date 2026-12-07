using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DownloadManager.Core;

namespace DownloadManager.Networking;

/// <summary>
/// Downloads YouTube videos / audio by running yt-dlp. Fits the normal download pipeline: it reports progress, honours
/// pause / stop (the process is ended and yt-dlp resumes from its partial files next time), and finishes by moving the
/// result into the destination like any other download.
/// </summary>
public sealed class YtDlpEngine : IDownloadEngine
{
    private const string ProgressPrefix = "[fetchly] ";
    private const string PlaceholderPrefix = "YouTube ";
    private static readonly Regex FragmentName = new(@"\.f\d+\.[A-Za-z0-9]+$", RegexOptions.Compiled);

    private readonly ToolManager _tools;
    private readonly EngineOptions _options;
    private readonly SpeedLimiter? _limiter;

    public YtDlpEngine(ToolManager tools, EngineOptions? options = null, SpeedLimiter? limiter = null)
    {
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _options = options ?? new EngineOptions();
        _limiter = limiter;
    }

    public async Task RunAsync(DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(progress);

        var format = MediaFormats.Find(item.MediaFormat)
                     ?? throw new DownloadException("This download has no video format selected.");
        if (!Uri.TryCreate(item.Url, UriKind.Absolute, out var uri) || !VideoSites.IsVideoPage(uri))
            throw new DownloadException("This is not a supported YouTube link.");

        var tempDir = Path.GetDirectoryName(Path.GetFullPath(item.TempPath))!;
        var tempDirIsNew = !Directory.Exists(tempDir);
        Directory.CreateDirectory(tempDir);
        if (tempDirIsNew && Path.GetFileName(tempDir).StartsWith(".fetchly", StringComparison.OrdinalIgnoreCase))
        {
            try { File.SetAttributes(tempDir, File.GetAttributes(tempDir) | FileAttributes.Hidden); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* cosmetic only */ }
        }

        await PrepareToolsAsync(item, progress, ct).ConfigureAwait(false);

        var updatedOnce = false;
        while (true)
        {
            try
            {
                if (!HasTitle(item)) await ReadMetadataAsync(item, format, progress, ct).ConfigureAwait(false);
                await DownloadAsync(item, format, progress, ct).ConfigureAwait(false);
                return;
            }
            catch (DownloadException ex) when (!updatedOnce && NeedsNewerYtDlp(ex.Message))
            {
                // YouTube changes often; the usual cure is the newest yt-dlp. Try that once, then run again.
                updatedOnce = true;
                item.StatusNote = "Updating YouTube tools...";
                progress.Report(new DownloadProgress(item.DownloadedBytes, item.TotalBytes, 0));
                try { await _tools.UpdateYtDlpAsync(null, ct).ConfigureAwait(false); }
                catch (Exception e) when (e is not OperationCanceledException) { throw ex; }
                item.StatusNote = null;
            }
        }
    }

    // ------------------------------------------------------------------ steps

    private async Task PrepareToolsAsync(DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        var status = new InlineProgress<string>(text =>
        {
            item.StatusNote = text;
            progress.Report(new DownloadProgress(item.DownloadedBytes, item.TotalBytes, 0));
        });

        if (!_tools.AreInstalled)
        {
            status.Report("Setting up YouTube tools (first time only)...");
            await _tools.EnsureInstalledAsync(status, ct).ConfigureAwait(false);
        }
        else if (_tools.IsYtDlpStale)
        {
            try { await _tools.UpdateYtDlpAsync(null, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { /* keep using the installed copy */ }
        }
        else if (!_tools.IsDenoInstalled)
        {
            try { await _tools.EnsureInstalledAsync(null, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { }
        }

        item.StatusNote = null;
    }

    private static bool HasTitle(DownloadItem item) =>
        !item.FileName.StartsWith(PlaceholderPrefix, StringComparison.Ordinal);

    private async Task ReadMetadataAsync(DownloadItem item, MediaFormats.Option format, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        item.StatusNote = "Reading video details...";
        progress.Report(new DownloadProgress(item.DownloadedBytes, item.TotalBytes, 0));

        var args = new List<string>(CommonArguments());
        args.AddRange(BuildFormatArguments(format.Id));
        args.AddRange(["--skip-download", "--print", "%(title)s", "--print", "%(filesize,filesize_approx)s", item.Url]);

        var result = await RunProcessAsync(args, Path.GetDirectoryName(Path.GetFullPath(item.TempPath))!, null, ct,
            timeout: TimeSpan.FromMinutes(3)).ConfigureAwait(false);
        if (result.ExitCode != 0) throw ToException(result.Error);

        var lines = result.Output.Where(l => l.Length > 0).ToList();
        if (lines.Count >= 1)
        {
            var stem = FileNameHelper.Sanitize(lines[0]);
            stem = Path.GetFileNameWithoutExtension(stem + ".x"); // keep dots inside titles intact
            if (stem.Length > 0 && stem != FileNameHelper.Fallback)
                item.FileName = $"{stem}.{format.Extension}";
        }
        if (lines.Count >= 2 && long.TryParse(lines[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) && size > 0)
            item.TotalBytes = size;
        else if (lines.Count >= 2 && double.TryParse(lines[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var approx) && approx > 0)
            item.TotalBytes = (long)approx;

        item.StatusNote = null;
        progress.Report(new DownloadProgress(item.DownloadedBytes, item.TotalBytes, 0));
    }

    private async Task DownloadAsync(DownloadItem item, MediaFormats.Option format, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        var tempDir = Path.GetDirectoryName(Path.GetFullPath(item.TempPath))!;
        var outputTemplate = Path.GetFullPath(item.TempPath) + ".%(ext)s";

        var args = new List<string>(CommonArguments());
        args.AddRange(BuildFormatArguments(format.Id));
        if (_options.EmbedMediaExtras) args.AddRange(BuildEmbedArguments(format.AudioOnly));
        args.AddRange(["--newline", "--no-mtime", "--ffmpeg-location", _tools.ToolsDirectory]);
        args.AddRange(["--concurrent-fragments", Math.Clamp(_options.MaxConnections, 1, 16).ToString(CultureInfo.InvariantCulture)]);
        if (_limiter is { BytesPerSecond: > 0 } limiter)
            args.AddRange(["--limit-rate", limiter.BytesPerSecond.ToString(CultureInfo.InvariantCulture)]);
        args.AddRange(["--progress-template",
            "download:" + ProgressPrefix + "%(progress.downloaded_bytes)s %(progress.total_bytes)s %(progress.total_bytes_estimate)s %(progress.speed)s"]);
        args.AddRange(["-o", outputTemplate, item.Url]);

        long baseBytes = 0, lastStream = 0;
        var result = await RunProcessAsync(args, tempDir, line =>
        {
            if (TryParseProgress(line, out var downloaded, out var total, out var speed))
            {
                if (downloaded < lastStream) baseBytes += lastStream; // yt-dlp moved on to the next stream (audio after video)
                lastStream = downloaded;
                var overall = baseBytes + downloaded;
                if (item.TotalBytes > 0) overall = Math.Min(overall, item.TotalBytes);
                item.DownloadedBytes = overall;
                item.StatusNote = null;
                progress.Report(new DownloadProgress(overall, item.TotalBytes, speed));
            }
            else if (line.StartsWith("[Merger]", StringComparison.Ordinal) || line.StartsWith("[ExtractAudio]", StringComparison.Ordinal) ||
                     line.StartsWith("[VideoConvertor]", StringComparison.Ordinal) || line.StartsWith("[VideoRemuxer]", StringComparison.Ordinal))
            {
                item.StatusNote = "Finishing (joining video and audio)...";
                progress.Report(new DownloadProgress(item.DownloadedBytes, item.TotalBytes, 0));
            }
        }, ct).ConfigureAwait(false);

        // A failed cover-art / metadata step must not throw away a video that was downloaded and joined.
        var produced = FindOutput(item.TempPath);
        if (result.ExitCode != 0 && !(produced is not null && IsPostProcessingFailure(result.Error)))
            throw ToException(result.Error);
        if (produced is null) throw new DownloadException("YouTube finished but no file was produced.");
        var length = new FileInfo(produced).Length;

        // Keep the title, use the real extension (an MP4/MKV choice is made by yt-dlp).
        var stem = Path.GetFileNameWithoutExtension(item.FileName);
        item.FileName = stem + Path.GetExtension(produced);
        item.DownloadedBytes = item.TotalBytes = length;
        item.StatusNote = null;

        FileFinalizer.MoveIntoPlace(item, produced, _options.CategoryRoot);
        TempFiles.DeleteAll(item.TempPath);
        progress.Report(new DownloadProgress(length, length, 0));
    }

    private static string? FindOutput(string tempPath)
    {
        var full = Path.GetFullPath(tempPath);
        var dir = Path.GetDirectoryName(full)!;
        var prefix = Path.GetFileName(full) + ".";

        return Directory.EnumerateFiles(dir, prefix + "*")
            .Where(f =>
            {
                var name = Path.GetFileName(f);
                return !name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) &&
                       !name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase) &&
                       !name.EndsWith(".temp", StringComparison.OrdinalIgnoreCase) &&
                       !FragmentName.IsMatch(name);
            })
            .OrderByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();
    }

    // ------------------------------------------------------------------ process

    private sealed record ProcessResult(int ExitCode, List<string> Output, string Error);

    private IEnumerable<string> CommonArguments() =>
    [
        "--ignore-config", "--no-playlist", "--no-warnings", "--encoding", "UTF-8",
        "--socket-timeout", "30", "--retries", "10", "--fragment-retries", "10",
        "--cache-dir", _tools.CacheDirectory,
    ];

    private async Task<ProcessResult> RunProcessAsync(
        IEnumerable<string> args, string workingDirectory, Action<string>? onLine, CancellationToken outerCt, TimeSpan? timeout = null)
    {
        var argList = args.ToList();
        _tools.Log("yt-dlp " + string.Join(' ', argList.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a)));

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        if (timeout is { } limit) timeoutCts.CancelAfter(limit);
        var ct = timeoutCts.Token;

        var psi = _tools.CreateStartInfo(_tools.YtDlpPath, argList, workingDirectory);
        using var process = new Process { StartInfo = psi };
        var error = new StringBuilder();
        var output = new List<string>();

        try { process.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new DownloadException("Could not start yt-dlp: " + ex.Message, null, ex);
        }

        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (error) error.AppendLine(e.Data); };
        process.BeginErrorReadLine();

        try
        {
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)) is not null)
            {
                line = line.Trim();
                output.Add(line);
                onLine?.Invoke(line);
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!outerCt.IsCancellationRequested)
        {
            throw new DownloadException("YouTube did not answer in time. Check your connection and try again.") { IsTransient = true };
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }

        string errorText;
        lock (error) errorText = error.ToString();
        _tools.Log($"yt-dlp exit code {process.ExitCode}" + (errorText.Length > 0 ? "\n" + errorText.TrimEnd() : ""));
        return new ProcessResult(process.ExitCode, output, errorText);
    }

    // ------------------------------------------------------------------ pure helpers (unit-tested)

    /// <summary>The yt-dlp format options for one of <see cref="MediaFormats"/>.</summary>
    public static IReadOnlyList<string> BuildFormatArguments(string mediaFormat)
    {
        switch (mediaFormat)
        {
            case "audio-mp3":
                return ["-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0"];
            case "audio-m4a":
                return ["-f", "ba[ext=m4a]/ba/b", "-x", "--audio-format", "m4a"];
            case "1080":
            case "720":
            case "480":
                return ["-f", $"bv*[height<={mediaFormat}]+ba/b[height<={mediaFormat}]/b",
                        "-S", "res,ext:mp4:m4a", "--merge-output-format", "mp4/mkv"];
            default: // "best"
                return ["-f", "bv*+ba/b", "-S", "res,ext:mp4:m4a", "--merge-output-format", "mp4/mkv"];
        }
    }

    /// <summary>Options that put the title, chapters and cover art inside the finished file.</summary>
    public static IReadOnlyList<string> BuildEmbedArguments(bool audioOnly) => audioOnly
        ? ["--embed-metadata", "--embed-thumbnail", "--convert-thumbnails", "jpg"]
        : ["--embed-metadata", "--embed-chapters", "--embed-thumbnail", "--convert-thumbnails", "jpg"];

    /// <summary>True when yt-dlp's complaint is about the optional metadata / cover-art step only.</summary>
    public static bool IsPostProcessingFailure(string? stderr)
    {
        var text = stderr ?? "";
        return text.Contains("Postprocessing", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("thumbnail", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Parses a line made by our --progress-template. Speed is 0 when yt-dlp reports none.</summary>
    public static bool TryParseProgress(string line, out long downloaded, out long total, out double bytesPerSecond)
    {
        downloaded = 0;
        total = -1;
        bytesPerSecond = 0;
        if (!line.StartsWith(ProgressPrefix, StringComparison.Ordinal)) return false;

        var parts = line[ProgressPrefix.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 || !TryNumber(parts[0], out var d)) return false;

        downloaded = (long)d;
        if (TryNumber(parts[1], out var t)) total = (long)t;
        else if (TryNumber(parts[2], out var e)) total = (long)e;
        if (TryNumber(parts[3], out var s)) bytesPerSecond = s;
        return true;
    }

    private static bool TryNumber(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && value >= 0;

    /// <summary>Turns yt-dlp's stderr into a short message a person can act on.</summary>
    public static string FriendlyError(string? stderr)
    {
        var text = stderr ?? "";
        static bool Has(string haystack, string needle) => haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

        if (Has(text, "confirm you’re not a bot") || Has(text, "confirm you're not a bot"))
            return "YouTube is asking to confirm you are not a bot. Try again later, or update the YouTube tools in Options.";
        if (Has(text, "confirm your age") || Has(text, "age-restricted") || Has(text, "inappropriate for some users"))
            return "This video is age-restricted and needs a signed-in YouTube account, which Vexrin does not use.";
        if (Has(text, "Private video")) return "This video is private.";
        if (Has(text, "members-only") || Has(text, "Join this channel")) return "This video is for channel members only.";
        if (Has(text, "Video unavailable") || Has(text, "This video is not available") || Has(text, "has been removed"))
            return "This video is unavailable.";
        if (Has(text, "copyright")) return "This video is blocked on copyright grounds.";
        if (Has(text, "live event will begin") || Has(text, "Premieres in")) return "This live stream or premiere has not started yet.";
        if (Has(text, "Requested format is not available"))
            return "That quality is not available for this video. Try Best quality.";
        if (Has(text, "DRM")) return "This video is protected by DRM and cannot be downloaded.";

        var line = text.Split('\n').Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase));
        if (line is null) line = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
        if (line is null) return "yt-dlp failed without an error message.";

        line = Regex.Replace(line, @"^ERROR:\s*(\[[^\]]+\]\s*[\w-]*:\s*)?", "", RegexOptions.IgnoreCase);
        return line.Length > 300 ? line[..300] + "..." : line;
    }

    /// <summary>Failures that a newer yt-dlp often fixes (YouTube changed something).</summary>
    public static bool NeedsNewerYtDlp(string? message)
    {
        var m = message ?? "";
        return m.Contains("Unable to extract", StringComparison.OrdinalIgnoreCase) ||
               m.Contains("nsig", StringComparison.OrdinalIgnoreCase) ||
               m.Contains("HTTP Error 403", StringComparison.OrdinalIgnoreCase) ||
               m.Contains("not a bot", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTransient(string message) =>
        message.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("connection", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("HTTP Error 5", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("HTTP Error 429", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("Temporary failure", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("IncompleteRead", StringComparison.OrdinalIgnoreCase);

    private static DownloadException ToException(string stderr)
    {
        var friendly = FriendlyError(stderr);
        // Match transient causes against the raw text: the friendly text may have dropped the detail.
        return new DownloadException(friendly) { IsTransient = IsTransient(stderr) };
    }
}
