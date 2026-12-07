using System.Globalization;
using System.Text.Json;

namespace DownloadManager.Core;

/// <summary>One choice offered for a video page: a <see cref="MediaFormats"/> id, a label and an estimated size.</summary>
public sealed record MediaQuality(string Id, string Label, long? ApproxBytes);

/// <summary>What a video page offers, read from yt-dlp's JSON (-J) before downloading.</summary>
public sealed record MediaProbeResult(string Title, double? DurationSeconds, IReadOnlyList<MediaQuality> Qualities);

/// <summary>Turns yt-dlp's -J output into the qualities that really exist for a video (IDM-style quality picker).</summary>
public static class MediaProbe
{
    private sealed record Format(int? Height, bool HasVideo, bool HasAudio, long? Size);

    public static MediaProbeResult Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("yt-dlp did not describe a video.");

        // A playlist page answers with entries; the first entry is the video that would be downloaded (--no-playlist).
        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array &&
            entries.GetArrayLength() > 0 && entries[0].ValueKind == JsonValueKind.Object)
            root = entries[0];

        var title = Str(root, "title") ?? "Video";
        double? duration = root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : null;

        var formats = new List<Format>();
        if (root.TryGetProperty("formats", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var f in list.EnumerateArray()) formats.Add(Read(f, duration));
        if (formats.Count == 0) formats.Add(Read(root, duration));   // single-format pages

        var videos = formats.Where(f => f.HasVideo && f.Height > 0).ToList();
        var bestAudio = formats.Where(f => f.HasAudio && !f.HasVideo).Select(f => f.Size).Where(s => s > 0).DefaultIfEmpty().Max();
        long? SizeAtOrBelow(int cap)
        {
            var under = videos.Where(v => v.Height <= cap).ToList();
            if (under.Count == 0) return null;
            var top = under.Max(v => v.Height);
            var best = under.Where(v => v.Height == top).OrderByDescending(v => v.Size ?? 0).First();
            if (best.Size is not long video) return null;
            return best.HasAudio ? video : video + (bestAudio ?? 0);
        }

        var qualities = new List<MediaQuality>();
        if (videos.Count > 0)
        {
            var max = videos.Max(v => v.Height!.Value);
            qualities.Add(new("best", $"Best quality ({max}p)", SizeAtOrBelow(int.MaxValue)));
            for (var i = 0; i < MediaFormats.Heights.Count; i++)
            {
                var cap = MediaFormats.Heights[i];
                var below = i + 1 < MediaFormats.Heights.Count ? MediaFormats.Heights[i + 1] : 0;
                // Offer a tier only when the video really has a format in it (no "4K" for a 720p video).
                if (!videos.Any(v => v.Height > below && v.Height <= cap)) continue;
                qualities.Add(new(cap.ToString(CultureInfo.InvariantCulture), Label(cap), SizeAtOrBelow(cap)));
            }
        }
        else if (formats.Any(f => f.HasVideo))
        {
            qualities.Add(new("best", "Best quality", formats.Where(f => f.HasVideo).Select(f => f.Size).Max()));
        }

        if (formats.Any(f => f.HasAudio))
        {
            qualities.Add(new("audio-mp3", "Audio only (MP3)", bestAudio));
            qualities.Add(new("audio-m4a", "Audio only (M4A)", bestAudio));
        }

        return new MediaProbeResult(title, duration, qualities);
    }

    private static string Label(int height) => height switch
    {
        2160 => "2160p (4K)",
        1440 => "1440p (2K)",
        _ => height.ToString(CultureInfo.InvariantCulture) + "p",
    };

    private static Format Read(JsonElement f, double? duration)
    {
        var vcodec = Str(f, "vcodec");
        var acodec = Str(f, "acodec");
        int? height = f.TryGetProperty("height", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt32(out var hv) ? hv : null;
        // yt-dlp says "none" for a missing stream; unknown (null) codecs count as present.
        var hasVideo = vcodec != "none" && (height > 0 || vcodec is not null || acodec is null);
        var hasAudio = acodec != "none";
        long? size = Num(f, "filesize") ?? Num(f, "filesize_approx");
        if (size is null && duration > 0 && f.TryGetProperty("tbr", out var tbr) && tbr.ValueKind == JsonValueKind.Number)
            size = (long)(tbr.GetDouble() * 1000 / 8 * duration.Value);   // kbit/s x seconds
        return new Format(height, hasVideo, hasAudio, size > 0 ? size : null);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (long)v.GetDouble() : null;
}
