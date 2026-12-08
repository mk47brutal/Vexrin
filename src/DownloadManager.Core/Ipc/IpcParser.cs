using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace DownloadManager.Core.Ipc;

/// <summary>probe_media: which qualities does the video on this page offer?</summary>
public sealed record ProbeMediaRequest(Uri Url, string? Referrer, string? CookieHeader, string? UserAgent);

public sealed record AddDownloadRequest(
    Uri Url,
    string? FileName,
    string Source,
    string? Referrer = null,
    string? Media = null,
    string? CookieHeader = null,
    string? UserAgent = null,
    string? Mime = null);

/// <summary>
/// add_torrent / open_torrent_file: a magnet link, a .torrent file to fetch from the web (with the browser's context),
/// or a .torrent file on this computer (open_torrent_file only).
/// </summary>
public sealed record AddTorrentRequest(
    Torrents.MagnetInfo? Magnet,
    Uri? Url,
    string? FilePath,
    string Source,
    string? FileName = null,
    string? Referrer = null,
    string? CookieHeader = null,
    string? UserAgent = null);

/// <summary>Strict validation of everything that arrives from outside the process.</summary>
public static class IpcParser
{
    private static readonly HashSet<string> AddDownloadFields =
        new(StringComparer.Ordinal) { "url", "fileName", "referrer", "source", "media", "cookieHeader", "userAgent", "mime" };

    /// <summary>Parses and validates the envelope. <paramref name="id"/> is set whenever it could be read, so errors can echo it.</summary>
    public static bool TryParse(
        byte[] bytes,
        [NotNullWhen(true)] out IpcRequest? request,
        [NotNullWhen(false)] out IpcError? error,
        out string? id)
    {
        request = null;
        error = null;
        id = null;

        if (bytes.Length == 0) { error = new("empty_message", "Message is empty."); return false; }
        if (bytes.Length > IpcProtocol.MaxMessageBytes) { error = new("message_too_large", "Message is too large."); return false; }

        JsonDocument doc;
        try { doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 }); }
        catch (JsonException) { error = new("invalid_json", "Message is not valid JSON."); return false; }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = new("bad_request", "Message must be a JSON object."); return false; }

            if (root.TryGetProperty("id", out var idEl))
            {
                if (idEl.ValueKind != JsonValueKind.String || idEl.GetString()!.Length > 64)
                { error = new("bad_request", "'id' must be a string of at most 64 characters."); return false; }
                id = idEl.GetString();
            }

            if (!root.TryGetProperty("v", out var vEl) || vEl.ValueKind != JsonValueKind.Number ||
                !vEl.TryGetInt32(out var version) || version != IpcProtocol.Version)
            { error = new("unsupported_version", $"Protocol version {IpcProtocol.Version} is required."); return false; }

            if (!root.TryGetProperty("command", out var cEl) || cEl.ValueKind != JsonValueKind.String)
            { error = new("bad_request", "'command' is required."); return false; }
            var command = cEl.GetString()!;
            if (!IpcProtocol.Commands.Contains(command))
            { error = new("unknown_command", "Unknown command."); return false; }

            JsonElement payload;
            if (root.TryGetProperty("payload", out var pEl) && pEl.ValueKind != JsonValueKind.Null)
            {
                if (pEl.ValueKind != JsonValueKind.Object)
                { error = new("bad_request", "'payload' must be an object."); return false; }
                payload = pEl.Clone();
            }
            else
            {
                using var empty = JsonDocument.Parse("{}");
                payload = empty.RootElement.Clone();
            }

            request = new IpcRequest { V = version, Id = id, Command = command, Payload = payload };
            return true;
        }
    }

    /// <summary>
    /// add_download payload: only url (http/https), optional fileName/referrer/source/media/cookieHeader/userAgent/mime are accepted.
    /// 'media' asks for the video on that page (any site yt-dlp supports), in one of <see cref="MediaFormats"/>.
    /// Destination paths and any unknown field are rejected - the extension cannot choose where files go.
    /// </summary>
    public static bool TryGetAddDownload(
        JsonElement payload,
        [NotNullWhen(true)] out AddDownloadRequest? result,
        [NotNullWhen(false)] out IpcError? error)
    {
        result = null;
        error = null;

        foreach (var prop in payload.EnumerateObject())
        {
            if (!AddDownloadFields.Contains(prop.Name))
            {
                error = new("field_not_allowed", $"Field '{prop.Name}' is not allowed.");
                return false;
            }
        }

        if (!payload.TryGetProperty("url", out var urlEl) || urlEl.ValueKind != JsonValueKind.String)
        { error = new("invalid_url", "'url' is required."); return false; }
        if (!UrlValidator.TryParse(urlEl.GetString(), out var uri, out var urlError))
        { error = new("invalid_url", urlError); return false; }

        string? referrer = null;
        if (payload.TryGetProperty("referrer", out var refEl) && refEl.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(refEl.GetString()))
        {
            if (!UrlValidator.TryParse(refEl.GetString(), out var refUri, out _))
            { error = new("invalid_referrer", "'referrer' must be an http(s) URL."); return false; }
            referrer = refUri.AbsoluteUri;
        }

        string? fileName = null;
        if (payload.TryGetProperty("fileName", out var fnEl) && fnEl.ValueKind == JsonValueKind.String)
        {
            var raw = fnEl.GetString();
            if (raw is { Length: > 1024 }) { error = new("invalid_file_name", "'fileName' is too long."); return false; }
            if (!string.IsNullOrWhiteSpace(raw)) fileName = FileNameHelper.Sanitize(raw);
        }

        var source = "unknown";
        if (payload.TryGetProperty("source", out var srcEl) && srcEl.ValueKind == JsonValueKind.String)
        {
            var s = srcEl.GetString() ?? "";
            if (s.Length is > 0 and <= 32 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) source = s;
        }

        string? media = null;
        if (payload.TryGetProperty("media", out var mediaEl) && mediaEl.ValueKind != JsonValueKind.Null)
        {
            if (mediaEl.ValueKind != JsonValueKind.String || !MediaFormats.IsValid(mediaEl.GetString()))
            { error = new("invalid_media", "'media' must be one of the supported video or audio formats."); return false; }
            media = mediaEl.GetString();
        }

        string? cookieHeader = null;
        if (payload.TryGetProperty("cookieHeader", out var cookieEl) && cookieEl.ValueKind == JsonValueKind.String)
        {
            cookieHeader = cookieEl.GetString();
            if (cookieHeader is { Length: > 16384 })
            { error = new("invalid_cookie_header", "'cookieHeader' is too large."); return false; }
            if (cookieHeader is not null && cookieHeader.Any(char.IsControl))
            { error = new("invalid_cookie_header", "'cookieHeader' contains invalid characters."); return false; }
        }

        string? userAgent = null;
        if (payload.TryGetProperty("userAgent", out var uaEl) && uaEl.ValueKind == JsonValueKind.String)
        {
            userAgent = uaEl.GetString();
            if (userAgent is { Length: > 512 })
            { error = new("invalid_user_agent", "'userAgent' is too long."); return false; }
        }

        string? mime = null;
        if (payload.TryGetProperty("mime", out var mimeEl) && mimeEl.ValueKind == JsonValueKind.String)
        {
            mime = mimeEl.GetString();
            if (mime is { Length: > 256 })
            { error = new("invalid_mime", "'mime' is too long."); return false; }
        }

        result = new AddDownloadRequest(uri, fileName, source, referrer, media, cookieHeader, userAgent, mime);
        return true;
    }

    private static readonly HashSet<string> ProbeFields = new(StringComparer.Ordinal) { "url", "referrer", "cookieHeader", "userAgent" };

    /// <summary>probe_media payload: url (http/https) plus the same optional browser context as add_download.</summary>
    public static bool TryGetProbeMedia(
        JsonElement payload,
        [NotNullWhen(true)] out ProbeMediaRequest? result,
        [NotNullWhen(false)] out IpcError? error)
    {
        result = null;
        foreach (var prop in payload.EnumerateObject())
        {
            if (!ProbeFields.Contains(prop.Name))
            {
                error = new("field_not_allowed", $"Field '{prop.Name}' is not allowed.");
                return false;
            }
        }
        // Same validation as add_download (url, referrer, cookie and user-agent limits).
        if (!TryGetAddDownload(payload, out var add, out error)) return false;
        result = new ProbeMediaRequest(add.Url, add.Referrer, add.CookieHeader, add.UserAgent);
        return true;
    }

    private static readonly HashSet<string> AddTorrentFields =
        new(StringComparer.Ordinal) { "magnet", "url", "fileName", "referrer", "source", "cookieHeader", "userAgent" };

    /// <summary>
    /// add_torrent payload: exactly one of 'magnet' (a magnet link) or 'url' (http/https address of a .torrent file),
    /// plus the optional browser context of add_download. No paths: the extension cannot point Vexrin at local files.
    /// </summary>
    public static bool TryGetAddTorrent(
        JsonElement payload,
        [NotNullWhen(true)] out AddTorrentRequest? result,
        [NotNullWhen(false)] out IpcError? error)
    {
        result = null;
        foreach (var prop in payload.EnumerateObject())
        {
            if (!AddTorrentFields.Contains(prop.Name))
            {
                error = new("field_not_allowed", $"Field '{prop.Name}' is not allowed.");
                return false;
            }
        }

        var hasMagnet = payload.TryGetProperty("magnet", out var magnetEl) && magnetEl.ValueKind != JsonValueKind.Null;
        var hasUrl = payload.TryGetProperty("url", out _);
        if (hasMagnet == hasUrl)
        { error = new("bad_request", "Send either 'magnet' or 'url'."); return false; }

        if (hasMagnet)
        {
            if (magnetEl.ValueKind != JsonValueKind.String)
            { error = new("invalid_magnet", "'magnet' must be a string."); return false; }
            if (!Torrents.MagnetLinks.TryParse(magnetEl.GetString(), out var magnet, out var magnetError))
            { error = new("invalid_magnet", magnetError); return false; }
            result = new AddTorrentRequest(magnet, null, null, ReadSource(payload));
            error = null;
            return true;
        }

        // A .torrent address: the same checks (and limits) as a browser download.
        var addPayload = new Dictionary<string, JsonElement>();
        foreach (var prop in payload.EnumerateObject()) addPayload[prop.Name] = prop.Value;
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(addPayload));
        if (!TryGetAddDownload(doc.RootElement, out var add, out error)) return false;
        result = new AddTorrentRequest(null, add.Url, null, add.Source, add.FileName, add.Referrer, add.CookieHeader, add.UserAgent);
        return true;
    }

    private static readonly HashSet<string> OpenTorrentFields = new(StringComparer.Ordinal) { "path", "source" };

    /// <summary>open_torrent_file payload (local only): the full path of a .torrent file.</summary>
    public static bool TryGetOpenTorrentFile(
        JsonElement payload,
        [NotNullWhen(true)] out AddTorrentRequest? result,
        [NotNullWhen(false)] out IpcError? error)
    {
        result = null;
        foreach (var prop in payload.EnumerateObject())
        {
            if (!OpenTorrentFields.Contains(prop.Name))
            {
                error = new("field_not_allowed", $"Field '{prop.Name}' is not allowed.");
                return false;
            }
        }
        if (!payload.TryGetProperty("path", out var pathEl) || pathEl.ValueKind != JsonValueKind.String)
        { error = new("invalid_path", "'path' is required."); return false; }
        var path = pathEl.GetString()!;
        if (path.Length is 0 or > 1024 || path.Any(char.IsControl) || !Path.IsPathFullyQualified(path) ||
            !path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
        { error = new("invalid_path", "'path' must be the full path of a .torrent file."); return false; }

        result = new AddTorrentRequest(null, null, Path.GetFullPath(path), ReadSource(payload));
        error = null;
        return true;
    }

    private static string ReadSource(JsonElement payload)
    {
        if (payload.TryGetProperty("source", out var srcEl) && srcEl.ValueKind == JsonValueKind.String)
        {
            var s = srcEl.GetString() ?? "";
            if (s.Length is > 0 and <= 32 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return s;
        }
        return "unknown";
    }

    public static bool TryGetId(JsonElement payload, [NotNullWhen(true)] out Guid? id, [NotNullWhen(false)] out IpcError? error)
    {
        id = null;
        error = null;
        if (payload.TryGetProperty("id", out var el) && el.ValueKind == JsonValueKind.String &&
            Guid.TryParse(el.GetString(), out var guid))
        { id = guid; return true; }

        error = new("invalid_id", "'id' must be a download id.");
        return false;
    }

    public static int GetLimit(JsonElement payload, int fallback = 10, int max = 50) =>
        payload.TryGetProperty("limit", out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n)
            ? Math.Clamp(n, 1, max) : fallback;
}
