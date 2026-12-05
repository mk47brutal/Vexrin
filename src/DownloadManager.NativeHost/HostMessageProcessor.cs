using DownloadManager.Core.Ipc;

namespace DownloadManager.NativeHost;

/// <summary>Validates one browser message and produces the reply bytes. Contains no I/O of its own besides forwarding.</summary>
public sealed class HostMessageProcessor
{
    /// <summary>Release version of this build (kept in Directory.Build.props), e.g. "0.9".</summary>
    public static readonly string HostVersion =
        typeof(HostMessageProcessor).Assembly.GetName().Version?.ToString(2) ?? "0.9";
    private readonly AppForwarder _forwarder;

    public HostMessageProcessor(AppForwarder forwarder) => _forwarder = forwarder;

    public async Task<byte[]> ProcessAsync(byte[] message, CancellationToken ct = default)
    {
        if (!IpcParser.TryParse(message, out var request, out var error, out var id))
            return IpcResponse.Fail(id, error).ToBytes();

        // Fail early on bad payloads so nothing malformed ever reaches the app.
        if (request.Command == "add_download" &&
            !IpcParser.TryGetAddDownload(request.Payload, out _, out var addError))
            return IpcResponse.Fail(id, addError).ToBytes();

        if (request.Command is "pause_download" or "resume_download" or "cancel_download" &&
            !IpcParser.TryGetId(request.Payload, out _, out var idError))
            return IpcResponse.Fail(id, idError).ToBytes();

        if (request.Command == "ping")
        {
            var connected = await _forwarder.IsAppRunningAsync(ct).ConfigureAwait(false);
            return IpcResponse.Success(id, new
            {
                pong = true,
                host = "Vexrin.NativeHost",
                hostVersion = HostVersion,
                protocol = IpcProtocol.Version,
                appConnected = connected,
            }).ToBytes();
        }

        var reply = await _forwarder
            .ForwardAsync(message, id, launchIfNeeded: request.Command == "add_download", ct)
            .ConfigureAwait(false);

        return reply.Length <= IpcProtocol.MaxResponseBytes
            ? reply
            : IpcResponse.Fail(id, "response_too_large", "The reply was too large.").ToBytes();
    }
}
