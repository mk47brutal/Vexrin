namespace DownloadManager.Core;

/// <summary>
/// The video / audio choices for media downloads (YouTube, and video pages on other sites that yt-dlp supports, such
/// as players that stream HLS/DASH). The ids are part of the browser protocol.
/// </summary>
public static class MediaFormats
{
    public const string Best = "best";

    // A media download is named after its title once yt-dlp has read it; until then it carries one of these names.
    public const string YouTubePlaceholderPrefix = "YouTube ";
    public const string PagePlaceholderPrefix = "Video from ";

    public static bool IsPlaceholderName(string? fileName) =>
        fileName is not null &&
        (fileName.StartsWith(YouTubePlaceholderPrefix, StringComparison.Ordinal) ||
         fileName.StartsWith(PagePlaceholderPrefix, StringComparison.Ordinal));

    public sealed record Option(string Id, string Label, bool AudioOnly, string Extension);

    public static readonly IReadOnlyList<Option> All =
    [
        new("best", "Best quality (video + audio)", false, "mp4"),
        new("2160", "2160p (4K) video", false, "mp4"),
        new("1440", "1440p (2K) video", false, "mp4"),
        new("1080", "1080p video", false, "mp4"),
        new("720", "720p video", false, "mp4"),
        new("480", "480p video", false, "mp4"),
        new("360", "360p video", false, "mp4"),
        new("audio-mp3", "Audio only (MP3)", true, "mp3"),
        new("audio-m4a", "Audio only (M4A, original quality)", true, "m4a"),
    ];

    public static Option? Find(string? id) =>
        id is null ? null : All.FirstOrDefault(o => string.Equals(o.Id, id, StringComparison.Ordinal));

    public static bool IsValid(string? id) => Find(id) is not null;

    /// <summary>Height limits behind the numeric ids, highest first.</summary>
    public static readonly IReadOnlyList<int> Heights = [2160, 1440, 1080, 720, 480, 360];

    /// <summary>The height limit of a numeric id ("720" -> 720), or null for best/audio.</summary>
    public static int? HeightOf(string? id) =>
        int.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var h) &&
        Heights.Contains(h) ? h : null;
}
