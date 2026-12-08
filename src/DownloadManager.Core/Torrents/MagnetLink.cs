using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace DownloadManager.Core.Torrents;

/// <summary>
/// A validated BitTorrent magnet link. Only what Vexrin needs is read: the info hash (v1 "btih" in hex or base32,
/// or v2 "btmh" multihash), the display name and the trackers. Everything else in the link is ignored.
/// </summary>
public sealed record MagnetInfo(string InfoHash, string? Name, IReadOnlyList<string> Trackers, string Link)
{
    /// <summary>Short, stable form of the link (hash, name and trackers only), used as the download's address.</summary>
    public string Canonical
    {
        get
        {
            var sb = new StringBuilder("magnet:?xt=");
            sb.Append(InfoHash.Length == 40 ? "urn:btih:" : "urn:btmh:").Append(InfoHash.Length == 40 ? InfoHash : "1220" + InfoHash);
            if (!string.IsNullOrWhiteSpace(Name)) sb.Append("&dn=").Append(Uri.EscapeDataString(Name));
            foreach (var t in Trackers) sb.Append("&tr=").Append(Uri.EscapeDataString(t));
            return sb.ToString();
        }
    }
}

public static class MagnetLinks
{
    public const int MaxLength = 8192;
    private const int MaxTrackers = 50;

    public static bool IsMagnet(string? text) =>
        text is not null && text.TrimStart().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses a magnet link. The info hash comes back as 40 (v1) or 64 (v2) upper-case hex characters.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out MagnetInfo? magnet, out string error)
    {
        magnet = null;
        error = "";
        if (string.IsNullOrWhiteSpace(text)) { error = "The magnet link is empty."; return false; }
        var link = text.Trim();
        if (link.Length > MaxLength) { error = "The magnet link is too long."; return false; }
        if (!IsMagnet(link)) { error = "This is not a magnet link."; return false; }
        if (link.Any(char.IsControl) || link.Contains(' ')) { error = "The magnet link contains invalid characters."; return false; }

        string? hash = null;
        string? name = null;
        var trackers = new List<string>();
        foreach (var part in link[8..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = part[..eq].ToLowerInvariant();
            string value;
            try { value = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' ')); }
            catch (UriFormatException) { continue; }

            if (key is "xt" or "xt.1" or "xt.2")
            {
                if (hash is null && TryReadHash(value, out var h)) hash = h;
                // A hybrid link carries both hashes: the v1 one is preferred (most peers still announce it).
                else if (hash is { Length: 64 } && TryReadHash(value, out var v1) && v1.Length == 40) hash = v1;
            }
            else if (key == "dn" && name is null)
            {
                var cleaned = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
                if (cleaned.Length > 0) name = cleaned.Length > 300 ? cleaned[..300] : cleaned;
            }
            else if (key.StartsWith("tr", StringComparison.Ordinal) && trackers.Count < MaxTrackers &&
                     Uri.TryCreate(value, UriKind.Absolute, out var tracker) &&
                     tracker.Scheme is "http" or "https" or "udp" && !trackers.Contains(tracker.AbsoluteUri))
            {
                trackers.Add(tracker.AbsoluteUri);
            }
        }

        if (hash is null) { error = "The magnet link has no BitTorrent info hash."; return false; }
        magnet = new MagnetInfo(hash, name, trackers, link);
        return true;
    }

    private static bool TryReadHash(string value, [NotNullWhen(true)] out string? hash)
    {
        hash = null;
        if (value.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase))
        {
            var raw = value[9..];
            if (raw.Length == 40 && raw.All(Uri.IsHexDigit)) { hash = raw.ToUpperInvariant(); return true; }
            if (raw.Length == 32 && TryBase32ToHex(raw, out hash)) return true;
            return false;
        }
        if (value.StartsWith("urn:btmh:", StringComparison.OrdinalIgnoreCase))
        {
            // Multihash: 0x12 (sha2-256), 0x20 (32 bytes), then the digest.
            var raw = value[9..];
            if (raw.Length == 68 && raw.StartsWith("1220", StringComparison.Ordinal) && raw.All(Uri.IsHexDigit))
            { hash = raw[4..].ToUpperInvariant(); return true; }
        }
        return false;
    }

    private static bool TryBase32ToHex(string text, [NotNullWhen(true)] out string? hex)
    {
        hex = null;
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new byte[20];
        int buffer = 0, bits = 0, index = 0;
        foreach (var c in text.ToUpperInvariant())
        {
            var v = alphabet.IndexOf(c);
            if (v < 0) return false;
            buffer = (buffer << 5) | v;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                if (index >= bytes.Length) return false;
                bytes[index++] = (byte)(buffer >> bits);
                buffer &= (1 << bits) - 1;
            }
        }
        if (index != 20) return false;
        hex = Convert.ToHexString(bytes);
        return true;
    }
}
