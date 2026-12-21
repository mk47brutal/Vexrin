using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using DownloadManager.Core;

namespace DownloadManager.Networking;

/// <summary>
/// Performs local media inspection and clipping with VEXRIN's already-managed FFmpeg tools.
/// This service is deliberately separate from IDownloadEngine and the download queue.
/// </summary>
public sealed class FfmpegMediaClipService : IMediaClipService
{
    private readonly ToolManager _tools;

    public FfmpegMediaClipService(ToolManager tools) =>
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));

    public async Task<MediaClipSource> ProbeAsync(string inputPath, CancellationToken ct = default)
    {
        var input = ValidateInput(inputPath);
        EnsureTools();

        var psi = _tools.CreateStartInfo(_tools.FfprobePath,
            ["-v", "error", "-show_entries", "format=duration:stream=codec_type", "-of", "json", input],
            Path.GetDirectoryName(input)!);
        var result = await RunCaptureAsync(psi, ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"Could not inspect this media file: {TrimError(result.Error)}");

        try
        {
            using var document = JsonDocument.Parse(result.Output);
            var root = document.RootElement;
            var durationText = root.TryGetProperty("format", out var format) &&
                               format.TryGetProperty("duration", out var duration)
                ? duration.GetString()
                : null;
            if (!double.TryParse(durationText, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
                !double.IsFinite(seconds) || seconds <= 0)
                throw new InvalidDataException("The selected file does not have a readable duration.");

            var hasVideo = false;
            var hasAudio = false;
            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    if (!stream.TryGetProperty("codec_type", out var type)) continue;
                    var value = type.GetString();
                    hasVideo |= value == "video";
                    hasAudio |= value == "audio";
                }
            }

            if (!hasVideo && !hasAudio)
                throw new InvalidDataException("No audio or video stream was found in this file.");

            return new MediaClipSource(input, TimeSpan.FromSeconds(seconds), hasVideo, hasAudio);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("FFprobe returned media information that VEXRIN could not read.", ex);
        }
    }

    public async Task ClipAsync(
        MediaClipRequest request,
        IProgress<MediaClipProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var input = ValidateInput(request.InputPath);
        if (string.IsNullOrWhiteSpace(request.OutputPath))
            throw new ArgumentException("Choose an output file.", nameof(request));
        var output = Path.GetFullPath(request.OutputPath);
        if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The output file cannot overwrite the source file.", nameof(request));
        if (request.Start < TimeSpan.Zero || request.End <= request.Start)
            throw new ArgumentOutOfRangeException(nameof(request), "The clip end must be later than its start.");

        EnsureTools();
        var source = await ProbeAsync(input, ct).ConfigureAwait(false);
        if (request.End > source.Duration)
            throw new ArgumentOutOfRangeException(nameof(request), "The clip end is beyond the media duration.");

        var outputDirectory = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(outputDirectory);
        if (File.Exists(output))
            throw new IOException("The output file already exists. Choose a different name to avoid overwriting it.");

        var extension = Path.GetExtension(output);
        if (string.IsNullOrWhiteSpace(extension))
            throw new ArgumentException("The output file needs a media extension, such as .mp4 or .mkv.", nameof(request));

        var staging = Path.Combine(outputDirectory, $".{Path.GetFileNameWithoutExtension(output)}.{Guid.NewGuid():N}.partial{extension}");
        var selectedDuration = request.End - request.Start;
        try
        {
            var args = new List<string>
            {
                "-hide_banner", "-nostdin", "-y",
                "-ss", FormatTime(request.Start),
                "-i", input,
                "-t", FormatTime(selectedDuration),
                "-map", "0:v?", "-map", "0:a?", "-sn", "-dn"
            };

            if (request.FrameAccurate)
                args.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-c:a", "aac", "-b:a", "192k"]);
            else
                args.AddRange(["-c", "copy"]);

            if (Path.GetExtension(output).Equals(".mp4", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(output).Equals(".m4v", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(output).Equals(".mov", StringComparison.OrdinalIgnoreCase))
                args.AddRange(["-movflags", "+faststart"]);
            args.AddRange(["-progress", "pipe:1", "-nostats", staging]);

            var psi = _tools.CreateStartInfo(_tools.FfmpegPath, args, Path.GetDirectoryName(input)!);
            await RunWithProgressAsync(psi, selectedDuration, progress, ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            if (!File.Exists(staging) || new FileInfo(staging).Length == 0)
                throw new IOException("FFmpeg did not produce a clip file.");

            // The destination was checked before processing; never replace a file that appeared while FFmpeg ran.
            File.Move(staging, output, overwrite: false);
        }
        finally
        {
            try { if (File.Exists(staging)) File.Delete(staging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void EnsureTools()
    {
        if (!File.Exists(_tools.FfmpegPath))
            throw new MediaToolsNotReadyException("FFmpeg is not installed yet. Install or repair VEXRIN's media tools first.");
        if (!File.Exists(_tools.FfprobePath))
            throw new MediaToolsNotReadyException("FFprobe is missing. Repair VEXRIN's media tools to enable clipping.");
    }

    private static string ValidateInput(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Choose a media file.", nameof(path));
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException("The selected media file was not found.", full);
        return full;
    }

    private static string FormatTime(TimeSpan value) =>
        ((int)value.TotalHours).ToString("00", CultureInfo.InvariantCulture) + ":" +
        value.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
        value.Seconds.ToString("00", CultureInfo.InvariantCulture) + "." +
        value.Milliseconds.ToString("000", CultureInfo.InvariantCulture);

    private static async Task RunWithProgressAsync(
        ProcessStartInfo psi, TimeSpan duration, IProgress<MediaClipProgress>? progress, CancellationToken ct)
    {
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start()) throw new InvalidOperationException("FFmpeg could not be started.");

        var errorTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                if (!line.StartsWith("out_time_ms=", StringComparison.Ordinal)) continue;
                if (long.TryParse(line.AsSpan("out_time_ms=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var micros))
                {
                    var processed = TimeSpan.FromTicks(Math.Max(0, micros) * 10);
                    progress?.Report(new MediaClipProgress(processed, duration,
                        duration > TimeSpan.Zero ? Math.Clamp(processed.TotalMilliseconds / duration.TotalMilliseconds * 100, 0, 100) : null));
                }
            }

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"FFmpeg could not create the clip: {TrimError(error)}");
            progress?.Report(new MediaClipProgress(duration, duration, 100));
        }
        catch
        {
            TryKill(process);
            throw;
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunCaptureAsync(ProcessStartInfo psi, CancellationToken ct)
    {
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start()) throw new InvalidOperationException("FFprobe could not be started.");
        var outputTask = process.StandardOutput.ReadToEndAsync(ct);
        var errorTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return (process.ExitCode, await outputTask.ConfigureAwait(false), await errorTask.ConfigureAwait(false));
        }
        catch
        {
            TryKill(process);
            throw;
        }
    }

    private static string TrimError(string error)
    {
        var value = error.Trim();
        return value.Length <= 600 ? value : value[^600..];
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
