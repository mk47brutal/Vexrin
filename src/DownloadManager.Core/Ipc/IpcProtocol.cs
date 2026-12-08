using System.Text.Json;
using System.Text.Json.Serialization;

namespace DownloadManager.Core.Ipc;

/// <summary>
/// Versioned JSON protocol shared by the browser extension, the native host and the desktop app.
/// Request : { "v":1, "id":"abc", "command":"add_download", "payload":{...} }
/// Response: { "v":1, "id":"abc", "ok":true, "data":{...} }  or  { ..., "ok":false, "error":{"code","message"} }
/// </summary>
public static class IpcProtocol
{
    public const int Version = 1;
    /// <summary>Hard cap for any inbound message (extension -> host, host -> app).</summary>
    public const int MaxMessageBytes = 64 * 1024;
    /// <summary>Browsers accept at most 1 MB from a native host.</summary>
    public const int MaxResponseBytes = 1024 * 1024;
    public const string PipeName = "Fetchly.Ipc.v1";
    public const string HostName = "com.fetchly.nativehost";

    public static readonly IReadOnlySet<string> Commands = new HashSet<string>(StringComparer.Ordinal)
    {
        "ping", "get_status", "add_download", "pause_download", "resume_download",
        "cancel_download", "get_recent_downloads", "open_downloads_folder", "probe_media",
        "add_torrent", "open_torrent_file",
    };

    /// <summary>Commands only the local app itself may send (a second Vexrin.exe started by Windows). The native host refuses them.</summary>
    public static readonly IReadOnlySet<string> LocalOnlyCommands = new HashSet<string>(StringComparer.Ordinal) { "open_torrent_file" };

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

public sealed record IpcError(string Code, string Message);

public sealed class IpcRequest
{
    public int V { get; init; }
    public string? Id { get; init; }
    public string Command { get; init; } = "";
    /// <summary>Always an object (empty when the message had none).</summary>
    public JsonElement Payload { get; init; }
}

public sealed class IpcResponse
{
    public int V { get; init; } = IpcProtocol.Version;
    public string? Id { get; init; }
    public bool Ok { get; init; }
    public object? Data { get; init; }
    public IpcError? Error { get; init; }

    public static IpcResponse Success(string? id, object? data = null) => new() { Id = id, Ok = true, Data = data ?? new { } };

    public static IpcResponse Fail(string? id, string code, string message) =>
        new() { Id = id, Ok = false, Error = new IpcError(code, message) };

    public static IpcResponse Fail(string? id, IpcError error) => new() { Id = id, Ok = false, Error = error };

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, IpcProtocol.Json);
}

/// <summary>
/// What the app did with a torrent request: "opened" (the Add torrent window is showing so the user can choose files),
/// "added" (downloading), or "duplicate" (that torrent is already in the list).
/// </summary>
public sealed record TorrentRequestResult(string Outcome, string? Name = null);
