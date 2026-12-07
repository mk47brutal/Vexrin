using System.Diagnostics;
using System.IO.Pipes;
using DownloadManager.Core.Ipc;

namespace DownloadManager.NativeHost;

/// <summary>Forwards already-validated requests to the running desktop app over the per-user named pipe.</summary>
public sealed class AppForwarder
{
    private readonly string _pipeName;
    private readonly string? _appPath;

    public AppForwarder(string pipeName = IpcProtocol.PipeName, string? appPath = null)
    {
        _pipeName = pipeName;
        _appPath = appPath ?? Path.Combine(AppContext.BaseDirectory, "Vexrin.exe");
    }

    public async Task<bool> IsAppRunningAsync(CancellationToken ct = default)
    {
        await using var client = await TryConnectAsync(TimeSpan.FromMilliseconds(400), ct).ConfigureAwait(false);
        return client is not null;
    }

    /// <param name="launchIfNeeded">Start Vexrin.exe (next to this host) when it is not running; used only for add_download.</param>
    public async Task<byte[]> ForwardAsync(byte[] request, string? id, bool launchIfNeeded, CancellationToken ct = default, TimeSpan? replyTimeout = null)
    {
        var client = await TryConnectAsync(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
        if (client is null && launchIfNeeded && TryLaunchApp())
            client = await TryConnectAsync(TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);

        if (client is null)
            return IpcResponse.Fail(id, "app_unavailable", "The Vexrin desktop app is not running.").ToBytes();

        await using (client)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(replyTimeout ?? TimeSpan.FromSeconds(20));

                await IpcFraming.WriteFrameAsync(client, request, timeout.Token).ConfigureAwait(false);
                var reply = await IpcFraming.ReadFrameAsync(client, IpcProtocol.MaxResponseBytes, timeout.Token).ConfigureAwait(false);
                return reply ?? IpcResponse.Fail(id, "app_unavailable", "The app closed the connection.").ToBytes();
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException or EndOfStreamException)
            {
                return IpcResponse.Fail(id, "app_unavailable", "The app did not answer in time.").ToBytes();
            }
        }
    }

    private async Task<NamedPipeClientStream?> TryConnectAsync(TimeSpan total, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + total;
        while (true)
        {
            var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                var remaining = (int)Math.Max(50, (deadline - DateTime.UtcNow).TotalMilliseconds);
                await client.ConnectAsync(Math.Min(remaining, 500), ct).ConfigureAwait(false);
                return client;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                await client.DisposeAsync().ConfigureAwait(false);
                if (DateTime.UtcNow >= deadline) return null;
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
    }

    private bool TryLaunchApp()
    {
        try
        {
            if (_appPath is null || !File.Exists(_appPath)) return false;
            var info = new ProcessStartInfo(_appPath)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(_appPath)!,
            };
            info.ArgumentList.Add("--minimized");
            Process.Start(info);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
