using DownloadManager.Core;
using DownloadManager.Networking;

namespace DownloadManager.Tests;

public class MediaProbeTests
{
    // Trimmed real-world shape of yt-dlp -J: separate video-only and audio-only formats, sizes partly approximate.
    private const string Hls1080 = """
    {"title":"Launch keynote","duration":600,"formats":[
      {"format_id":"a","vcodec":"none","acodec":"mp4a.40.2","filesize":9600000},
      {"format_id":"v360","vcodec":"avc1","acodec":"none","height":360,"filesize":30000000},
      {"format_id":"v720","vcodec":"avc1","acodec":"none","height":720,"filesize_approx":90000000},
      {"format_id":"v1080","vcodec":"avc1","acodec":"none","height":1080,"tbr":2500},
      {"format_id":"sb","vcodec":"none","acodec":"none","format_note":"storyboard"}
    ]}
    """;

    [Fact]
    public void Offers_only_the_qualities_that_exist_with_size_estimates()
    {
        var r = MediaProbe.Parse(Hls1080);
        Assert.Equal("Launch keynote", r.Title);
        Assert.Equal(new[] { "best", "1080", "720", "360", "audio-mp3", "audio-m4a" }, r.Qualities.Select(q => q.Id).ToArray());
        Assert.Equal("Best quality (1080p)", r.Qualities[0].Label);
        Assert.Equal(187_500_000 + 9_600_000, r.Qualities.Single(q => q.Id == "1080").ApproxBytes);  // 2500 kbit/s x 600 s + audio
        Assert.Equal(90_000_000 + 9_600_000, r.Qualities.Single(q => q.Id == "720").ApproxBytes);
        Assert.Equal(9_600_000, r.Qualities.Single(q => q.Id == "audio-mp3").ApproxBytes);
        Assert.True(r.Qualities.All(q => MediaFormats.IsValid(q.Id)));   // every id is accepted by add_download
    }

    [Fact]
    public void Odd_heights_land_in_the_right_tier_and_4K_is_labelled()
    {
        var r = MediaProbe.Parse("""{"title":"t","formats":[{"vcodec":"vp9","acodec":"opus","height":2026,"filesize":5},{"vcodec":"vp9","acodec":"opus","height":608,"filesize":3}]}""");
        Assert.Equal(new[] { "best", "2160", "720", "audio-mp3", "audio-m4a" }, r.Qualities.Select(q => q.Id).ToArray());
        Assert.Equal("2160p (4K)", r.Qualities[1].Label);
    }

    [Fact]
    public void Single_file_pages_and_playlists_are_understood()
    {
        var single = MediaProbe.Parse("""{"title":"clip","url":"https://cdn/x.mp4","vcodec":"h264","acodec":"aac","height":480,"filesize":1000}""");
        Assert.Equal(new[] { "best", "480", "audio-mp3", "audio-m4a" }, single.Qualities.Select(q => q.Id).ToArray());

        var playlist = MediaProbe.Parse("""{"_type":"playlist","entries":[{"title":"first","formats":[{"vcodec":"avc1","acodec":"mp4a","height":720}]}]}""");
        Assert.Equal("first", playlist.Title);
        Assert.Null(playlist.Qualities[0].ApproxBytes);   // unknown size stays unknown
    }

    [Theory]
    [InlineData("2160")]
    [InlineData("1440")]
    [InlineData("360")]
    public void New_height_tiers_build_height_limited_yt_dlp_formats(string id)
    {
        var args = YtDlpEngine.BuildFormatArguments(id);
        Assert.Equal($"bv*[height<={id}]+ba/b[height<={id}]/b", args[1]);
    }
}
