using System.Text.Json;
using DownloadManager.Core;
using DownloadManager.Core.Ipc;
using DownloadManager.Networking;
using DownloadManager.Storage;

namespace DownloadManager.Tests;

public class VideoSitesTests
{
    private const string Id = "dQw4w9WgXcQ";

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/watch?v=dQw4w9WgXcQ&list=PL123&t=42s")]
    [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://music.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?si=abc")]
    [InlineData("https://www.youtube.com/shorts/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ")]
    public void Recognises_video_links(string url)
    {
        Assert.True(VideoSites.TryGetVideoId(new Uri(url), out var id));
        Assert.Equal(Id, id);
    }

    [Theory]
    [InlineData("https://www.youtube.com/")]
    [InlineData("https://www.youtube.com/playlist?list=PL123")]
    [InlineData("https://www.youtube.com/watch")]
    [InlineData("https://www.youtube.com/watch?v=short")]
    [InlineData("https://notyoutube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com.evil.example/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://example.com/video.mp4")]
    public void Rejects_everything_else(string url) =>
        Assert.False(VideoSites.IsVideoPage(url));

    [Fact]
    public void Canonical_url_keeps_only_the_id() =>
        Assert.Equal("https://www.youtube.com/watch?v=" + Id, VideoSites.CanonicalUrl(Id));

    [Fact]
    public void Format_ids_are_validated()
    {
        Assert.True(MediaFormats.IsValid("best"));
        Assert.True(MediaFormats.IsValid("audio-mp3"));
        Assert.False(MediaFormats.IsValid("4k"));
        Assert.False(MediaFormats.IsValid(null));
    }
}

public class MediaIpcTests
{
    private static JsonElement Payload(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    [Fact]
    public void Media_is_accepted_for_youtube_links()
    {
        var ok = IpcParser.TryGetAddDownload(
            Payload(new { url = "https://youtu.be/dQw4w9WgXcQ", media = "720", source = "popup-youtube" }), out var add, out _);
        Assert.True(ok);
        Assert.Equal("720", add!.Media);
    }

    [Fact]
    public void Media_is_optional()
    {
        Assert.True(IpcParser.TryGetAddDownload(Payload(new { url = "https://example.com/a.zip" }), out var add, out _));
        Assert.Null(add!.Media);
    }

    [Fact]
    public void Unknown_media_formats_are_rejected()
    {
        Assert.False(IpcParser.TryGetAddDownload(
            Payload(new { url = "https://youtu.be/dQw4w9WgXcQ", media = "--exec calc" }), out _, out var error));
        Assert.Equal("invalid_media", error!.Code);
    }

    [Fact]
    public void Media_is_accepted_for_other_sites_since_09()
    {
        // 1.5.0: yt-dlp also downloads videos from other sites' pages (HLS/DASH players), so 'media' is not YouTube-only.
        Assert.True(IpcParser.TryGetAddDownload(
            Payload(new { url = "https://example.com/video-page", media = "best" }), out var add, out _));
        Assert.Equal("best", add!.Media);
    }
}

public class MediaManagerTests
{
    private sealed class NoopEngine : IDownloadEngine
    {
        public Task RunAsync(DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct) =>
            Task.CompletedTask;
    }

    [Fact]
    public async Task Youtube_links_become_media_downloads_with_a_clean_url()
    {
        using var dir = new TempDir();
        var repo = new SqliteDownloadRepository(Path.Combine(dir.Root, "x.sqlite"));
        await repo.InitializeAsync();
        var options = new DownloadManagerOptions
        {
            DefaultDirectory = Path.Combine(dir.Root, "dl"),
            TempDirectory = Path.Combine(dir.Root, "tmp"),
        };
        await using var manager = new DownloadManagerService(repo, new NoopEngine(), options);
        await manager.InitializeAsync();

        var item = await manager.AddAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL1&t=9s",
            mediaFormat: "audio-mp3", startNow: false);

        Assert.Equal("audio-mp3", item.MediaFormat);
        Assert.Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", item.Url);
        Assert.False(item.FileNameLocked);
        Assert.EndsWith(".mp3", item.FileName);

        var stored = await repo.GetAsync(item.Id);
        Assert.Equal("audio-mp3", stored!.MediaFormat);
    }

    [Fact]
    public async Task Plain_links_have_no_media_format_unless_one_is_asked_for()
    {
        using var dir = new TempDir();
        var repo = new SqliteDownloadRepository(Path.Combine(dir.Root, "x.sqlite"));
        await repo.InitializeAsync();
        var options = new DownloadManagerOptions
        {
            DefaultDirectory = Path.Combine(dir.Root, "dl"),
            TempDirectory = Path.Combine(dir.Root, "tmp"),
        };
        await using var manager = new DownloadManagerService(repo, new NoopEngine(), options);
        await manager.InitializeAsync();

        var item = await manager.AddAsync("https://example.com/a.zip", startNow: false);
        Assert.Null(item.MediaFormat);

        // 1.5.0: a format turns any page into a media (yt-dlp) download; an unknown format is still rejected.
        var page = await manager.AddAsync("https://example.com/b", mediaFormat: "best", startNow: false);
        Assert.Equal("best", page.MediaFormat);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            manager.AddAsync("https://example.com/c", mediaFormat: "4k-hdr", startNow: false));
    }
}

public class YtDlpHelperTests
{
    [Theory]
    [InlineData("best")]
    [InlineData("1080")]
    [InlineData("720")]
    [InlineData("480")]
    [InlineData("audio-mp3")]
    [InlineData("audio-m4a")]
    public void Every_format_has_a_format_selector(string id)
    {
        var args = YtDlpEngine.BuildFormatArguments(id);
        Assert.Contains("-f", args);
    }

    [Fact]
    public void Height_limits_and_audio_extraction_are_applied()
    {
        Assert.Contains("bv*[height<=720]+ba/b[height<=720]/b", YtDlpEngine.BuildFormatArguments("720"));
        var mp3 = YtDlpEngine.BuildFormatArguments("audio-mp3");
        Assert.Contains("-x", mp3);
        Assert.Contains("mp3", mp3);
    }

    [Fact]
    public void Parses_progress_lines()
    {
        Assert.True(YtDlpEngine.TryParseProgress("[fetchly] 1048576 5242880 NA 262144.5", out var done, out var total, out var speed));
        Assert.Equal(1048576, done);
        Assert.Equal(5242880, total);
        Assert.Equal(262144.5, speed, 1);
    }

    [Fact]
    public void Progress_falls_back_to_the_estimate_and_tolerates_missing_speed()
    {
        Assert.True(YtDlpEngine.TryParseProgress("[fetchly] 100 NA 400 NA", out var done, out var total, out var speed));
        Assert.Equal(100, done);
        Assert.Equal(400, total);
        Assert.Equal(0, speed);
    }

    [Theory]
    [InlineData("[download] Destination: x.mp4")]
    [InlineData("[fetchly] NA NA NA NA")]
    [InlineData("")]
    public void Ignores_other_lines(string line) =>
        Assert.False(YtDlpEngine.TryParseProgress(line, out _, out _, out _));

    [Theory]
    [InlineData("ERROR: [youtube] abc: Private video. Sign in if you've been granted access", "This video is private.")]
    [InlineData("ERROR: [youtube] abc: Video unavailable", "This video is unavailable.")]
    [InlineData("ERROR: [youtube] abc: Requested format is not available. Use --list-formats", "That quality is not available for this video. Try Best quality.")]
    public void Friendly_errors(string stderr, string expected) =>
        Assert.Equal(expected, YtDlpEngine.FriendlyError(stderr));

    [Fact]
    public void Unknown_errors_keep_the_useful_part()
    {
        var text = YtDlpEngine.FriendlyError("WARNING: x\nERROR: [youtube] abc123: Something odd happened\n");
        Assert.Equal("Something odd happened", text);
    }

    [Fact]
    public void Extraction_failures_trigger_an_update_but_unavailable_videos_do_not()
    {
        Assert.True(YtDlpEngine.NeedsNewerYtDlp("Unable to extract player response"));
        Assert.True(YtDlpEngine.NeedsNewerYtDlp("HTTP Error 403: Forbidden"));
        Assert.False(YtDlpEngine.NeedsNewerYtDlp("This video is private."));
    }
}

public class ToolChecksumTests
{
    private const string A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    [Fact]
    public void Finds_the_hash_for_the_named_file_in_a_list()
    {
        var text = $"{A}  yt-dlp\n{B} *yt-dlp.exe\n";
        Assert.Equal(B, ToolManager.FindSha256(text, "yt-dlp.exe"));
        Assert.Equal(A, ToolManager.FindSha256(text, "yt-dlp"));
    }

    [Fact]
    public void Accepts_paths_and_a_single_bare_hash()
    {
        Assert.Equal(A, ToolManager.FindSha256($"{A}  ./builds/ffmpeg.zip\r\n", "ffmpeg.zip"));
        Assert.Equal(B, ToolManager.FindSha256(B.ToUpperInvariant() + "\n", "anything.zip"));
    }

    [Fact]
    public void Returns_null_when_the_file_is_not_listed()
    {
        Assert.Null(ToolManager.FindSha256($"{A}  other.exe\n{B}  more.exe\n", "yt-dlp.exe"));
        Assert.Null(ToolManager.FindSha256("", "yt-dlp.exe"));
        Assert.Null(ToolManager.FindSha256("not a checksum file", "yt-dlp.exe"));
    }
}

public class LinkExtractorTests
{
    [Fact]
    public void Finds_distinct_http_links_in_messy_text()
    {
        var links = LinkExtractor.Find("see <https://example.com/a.zip>, and (https://example.com/b.iso);\nhttps://example.com/a.zip ftp://x/y not-a-link");
        Assert.Equal(2, links.Count);
        Assert.Equal("https://example.com/a.zip", links[0]);
        Assert.Equal("https://example.com/b.iso", links[1]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("just words and no links")]
    public void Returns_nothing_for_text_without_links(string? text) =>
        Assert.Empty(LinkExtractor.Find(text));

    [Fact]
    public void Honours_the_maximum()
    {
        var text = string.Join(' ', Enumerable.Range(1, 10).Select(i => $"https://example.com/{i}"));
        Assert.Equal(3, LinkExtractor.Find(text, 3).Count);
    }
}

public class PlaylistLinkTests
{
    [Fact]
    public void Recognises_playlist_pages_and_playlist_parameters()
    {
        var page = new Uri("https://www.youtube.com/playlist?list=PLabcdefghijk123");
        Assert.True(VideoSites.TryGetPlaylistId(page, out var id));
        Assert.Equal("PLabcdefghijk123", id);
        Assert.True(VideoSites.IsPlaylistOnly(page));
        Assert.False(VideoSites.IsVideoPage(page));

        var watch = new Uri("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PLabcdefghijk123");
        Assert.True(VideoSites.IsVideoPage(watch));
        Assert.True(VideoSites.TryGetPlaylistId(watch, out _));
        Assert.False(VideoSites.IsPlaylistOnly(watch));
    }

    [Theory]
    [InlineData("https://example.com/playlist?list=PLabcdefghijk123")]
    [InlineData("https://www.youtube.com/playlist?list=short")]
    [InlineData("https://www.youtube.com/playlist")]
    public void Rejects_other_links(string url) =>
        Assert.False(VideoSites.TryGetPlaylistId(new Uri(url), out _));
}

public class YtDlpExtrasTests
{
    [Fact]
    public void Embed_options_add_cover_art_and_chapters_only_where_they_apply()
    {
        var video = YtDlpEngine.BuildEmbedArguments(false);
        var audio = YtDlpEngine.BuildEmbedArguments(true);
        Assert.Contains("--embed-chapters", video);
        Assert.DoesNotContain("--embed-chapters", audio);
        Assert.Contains("--embed-thumbnail", audio);
    }

    [Fact]
    public void Only_metadata_step_failures_are_forgiven()
    {
        Assert.True(YtDlpEngine.IsPostProcessingFailure("ERROR: Postprocessing: Unable to embed thumbnail"));
        Assert.False(YtDlpEngine.IsPostProcessingFailure("ERROR: [youtube] abc: Video unavailable"));
    }
}

public class AppSettingsDesignTests
{
    [Fact]
    public void Accent_and_theme_are_validated_and_the_old_modern_theme_maps_to_dark()
    {
        Assert.Equal("Terracotta", new AppSettings().Normalized().Accent);
        Assert.Equal("Forest", new AppSettings { Accent = "Forest" }.Normalized().Accent);
        Assert.Equal("Terracotta", new AppSettings { Accent = "Neon" }.Normalized().Accent);
        // Older versions stored Light/Dark/System/Modern; they map to the new themes.
        Assert.Equal("VexrinDark", new AppSettings().Normalized().Theme);
        Assert.Equal("VexrinDark", new AppSettings { Theme = "Modern" }.Normalized().Theme);
        Assert.Equal("VexrinDark", new AppSettings { Theme = "Dark" }.Normalized().Theme);
        Assert.Equal("VexrinDark", new AppSettings { Theme = "System" }.Normalized().Theme);
        Assert.Equal("VexrinLight", new AppSettings { Theme = "Light" }.Normalized().Theme);
        Assert.Equal("VexrinDark", new AppSettings { Theme = "Plaid" }.Normalized().Theme);
        foreach (var theme in AppSettings.Themes) Assert.Equal(theme, new AppSettings { Theme = theme }.Normalized().Theme);
        Assert.True(new AppSettings().Normalized().EmbedVideoExtras);
    }
}

/// <summary>1.5.0: the media engine (yt-dlp) also handles video pages on other sites, e.g. HLS/DASH players.</summary>
public class PageVideoTests
{
    private sealed class NoopEngine : IDownloadEngine
    {
        public Task RunAsync(DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task Any_page_with_a_format_becomes_a_media_download_named_after_the_site_until_the_title_is_known()
    {
        using var dir = new TempDir();
        var repo = new SqliteDownloadRepository(Path.Combine(dir.Root, "x.sqlite"));
        await repo.InitializeAsync();
        var options = new DownloadManagerOptions { DefaultDirectory = Path.Combine(dir.Root, "dl"), TempDirectory = Path.Combine(dir.Root, "tmp") };
        await using var manager = new DownloadManagerService(repo, new NoopEngine(), options);
        await manager.InitializeAsync();

        var item = await manager.AddAsync("https://videos.example.com/watch/42?t=5", mediaFormat: "720", startNow: false,
            browserCookieHeader: "sid=1", browserUserAgent: "UA");

        Assert.Equal("720", item.MediaFormat);
        Assert.Equal("https://videos.example.com/watch/42?t=5", item.Url);   // not rewritten
        Assert.Equal("Video from videos.example.com.mp4", item.FileName);
        Assert.True(MediaFormats.IsPlaceholderName(item.FileName));
        Assert.Equal("sid=1", item.BrowserCookieHeader);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            manager.AddAsync("https://videos.example.com/x", mediaFormat: "--exec calc", startNow: false));
    }

    [Fact]
    public void Ipc_accepts_media_for_any_http_page_but_still_validates_the_format()
    {
        Assert.True(IpcParser.TryGetAddDownload(Json(new { url = "https://videos.example.com/watch/42", media = "best", source = "page-button" }), out var add, out _));
        Assert.Equal("best", add!.Media);
        Assert.False(IpcParser.TryGetAddDownload(Json(new { url = "https://videos.example.com/watch/42", media = "--exec calc" }), out _, out var error));
        Assert.Equal("invalid_media", error!.Code);
        Assert.False(IpcParser.TryGetAddDownload(Json(new { url = "file:///C:/x.mp4", media = "best" }), out _, out _));
    }

    private static System.Text.Json.JsonElement Json(object o) =>
        System.Text.Json.JsonSerializer.SerializeToElement(o);

    [Fact]
    public void Cookie_file_is_scoped_to_the_page_host_and_skips_bad_cookies()
    {
        var text = BrowserContextFiles.BuildCookieFile("https://videos.example.com/watch/42", "sid=abc; theme=dark; bad name=x; =nokey; ctl=a\u0001b")!;
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("# Netscape HTTP Cookie File", lines[0]);
        Assert.Equal(3, lines.Length);
        Assert.Equal("videos.example.com\tFALSE\t/\tTRUE\t0\tsid\tabc", lines[1]);
        Assert.Equal("videos.example.com\tFALSE\t/\tTRUE\t0\ttheme\tdark", lines[2]);

        Assert.Null(BrowserContextFiles.BuildCookieFile("https://videos.example.com/", null));
        Assert.Null(BrowserContextFiles.BuildCookieFile("https://videos.example.com/", "   "));
        Assert.Equal("example.org\tFALSE\t/\tFALSE\t0\ta\tb", BrowserContextFiles.BuildCookieFile("http://example.org/", "a=b")!.Split('\n')[1]);
    }

    [Fact]
    public void Unsupported_pages_get_a_clear_message()
    {
        Assert.Contains("No downloadable video was found", YtDlpEngine.FriendlyError("ERROR: Unsupported URL: https://x.example/"));
        Assert.Contains("DRM", YtDlpEngine.FriendlyError("ERROR: [generic] This video is DRM protected"));
    }
}
