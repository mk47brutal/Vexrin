using System.Diagnostics;
using System.Globalization;
using DownloadManager.Core;

namespace DownloadManager.Networking;

/// <summary>
/// Records a direct HTTP(S) live media stream (for example, an authorized HLS or DASH manifest).
/// Platform page extraction and DRM-protected streams are intentionally out of scope.
/// </summary>
public sealed class FfmpegLiveStreamRecorder : ILiveStreamRecorder
{
    private readonly ToolManager _tools;

    public FfmpegLiveStreamRecorder(ToolManager tools) =>
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));

    public Task<ILiveStreamRecordingSession> StartAsync(
        Uri streamUri, string outputPath,
        IProgress<LiveRecordingProgress>? progress = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (streamUri is null || streamUri.Scheme is not ("http" or "https"))
            throw new ArgumentException("Enter a direct HTTP or HTTPS stream URL.", nameof(streamUri));
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Choose where to save the recording.", nameof(outputPath));
        if (!File.Exists(_tools.FfmpegPath))
            throw new MediaToolsNotReadyException("FFmpeg is not installed. Install or repair VEXRIN's media tools.");

        var output = Path.GetFullPath(outputPath);
        if (Path.GetExtension(output).Length == 0)
            throw new ArgumentException("Choose an output filename with a media extension, such as .mp4.", nameof(outputPath));
        var directory = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(directory);
        if (File.Exists(output))
            throw new IOException("The output file already exists. Choose another filename.");

        var staging = Path.Combine(directory, $".{Path.GetFileNameWithoutExtension(output)}.{Guid.NewGuid():N}.recording{Path.GetExtension(output)}");
        var args = new[]
        {
            "-hide_banner", "-nostdin", "-y", "-i", streamUri.AbsoluteUri,
            "-map", "0", "-c", "copy", "-movflags", "+faststart",
            "-progress", "pipe:1", "-nostats", staging
        };
        var psi = _tools.CreateStartInfo(_tools.FfmpegPath, args, directory);
        psi.RedirectStandardInput = true;
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!process.Start())
            throw new InvalidOperationException("FFmpeg could not start the live recording.");
        return Task.FromResult<ILiveStreamRecordingSession>(
            new LiveStreamRecordingSession(process, staging, output, progress));
    }
}

public sealed class LiveStreamRecordingSession : ILiveStreamRecordingSession
{
    private readonly Process _process;
    private readonly string _staging;
    private readonly string _output;
    private readonly IProgress<LiveRecordingProgress>? _progress;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();
    private readonly List<LiveClipMarker> _markers = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _progressTask;
    private readonly Task<string> _errorTask;
    private bool _stopped;
    private bool _disposed;

    internal LiveStreamRecordingSession(
        Process process, string staging, string output,
        IProgress<LiveRecordingProgress>? progress)
    {
        _process = process;
        _staging = staging;
        _output = output;
        _progress = progress;
        _errorTask = process.StandardError.ReadToEndAsync(_lifetime.Token);
        _progressTask = ReadProgressAsync();
    }

    public IReadOnlyList<LiveClipMarker> Markers
    {
        get { lock (_gate) return _markers.ToArray(); }
    }

    public LiveClipMarker AddMarker(string? label = null)
    {
        if (_stopped || _disposed) throw new InvalidOperationException("This recording has already stopped.");
        var marker = new LiveClipMarker(_clock.Elapsed,
            string.IsNullOrWhiteSpace(label) ? $"Marker {_markers.Count + 1}" : label.Trim());
        lock (_gate) _markers.Add(marker);
        return marker;
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_stopped) return;
        if (_disposed) throw new ObjectDisposedException(nameof(LiveStreamRecordingSession));

        try
        {
            if (!_process.HasExited)
            {
                await _process.StandardInput.WriteLineAsync("q").ConfigureAwait(false);
                await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
                await _process.WaitForExitAsync(ct).ConfigureAwait(false);
            }

            await _progressTask.ConfigureAwait(false);
            var error = await _errorTask.ConfigureAwait(false);
            if (_process.ExitCode != 0)
                throw new InvalidOperationException($"The live recording did not finish cleanly: {TrimError(error)}");
            if (!File.Exists(_staging) || new FileInfo(_staging).Length == 0)
                throw new IOException("The stream ended without producing a recording file.");
            if (File.Exists(_output))
                throw new IOException("The destination file appeared while recording. The partial recording has been preserved.");

            File.Move(_staging, _output, overwrite: false);
            _stopped = true;
        }
        catch
        {
            TryKill(_process);
            throw;
        }
        finally
        {
            _clock.Stop();
            _lifetime.Cancel();
        }
    }

    private async Task ReadProgressAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync(_lifetime.Token).ConfigureAwait(false) is { } line)
            {
                if (line == "progress=end") break;
                if (line.StartsWith("out_time_ms=", StringComparison.Ordinal))
                {
                    var bytes = File.Exists(_staging) ? new FileInfo(_staging).Length : 0;
                    _progress?.Report(new LiveRecordingProgress(_clock.Elapsed, bytes));
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_stopped) TryKill(_process); // Keep the .recording file for recovery; never silently delete a partial capture.
        _lifetime.Cancel();
        try { await _progressTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
        try { await _errorTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
        _process.Dispose();
        _lifetime.Dispose();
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
