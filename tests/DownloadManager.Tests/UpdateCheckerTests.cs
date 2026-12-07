using System.Net;
using System.Security.Cryptography;
using System.Text;
using DownloadManager.Networking;

namespace DownloadManager.Tests;

public class UpdateCheckerTests
{
    private const string Prefix = "https://github.com/mk47brutal/Vexrin/releases/download/";

    private static string Release(string tag, params (string Name, long Size, string? Digest, string? Url)[] assets) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            tag_name = tag, draft = false, prerelease = false, html_url = "https://github.com/mk47brutal/Vexrin/releases/tag/" + tag,
            body = "What's new",
            assets = assets.Select(a => new { name = a.Name, size = a.Size, digest = a.Digest, browser_download_url = a.Url ?? Prefix + tag + "/" + a.Name }),
        });

    [Fact]
    public void Newer_installer_is_offered_and_its_version_comes_from_the_file_name_not_the_tag()
    {
        var info = UpdateChecker.Parse(Release("0.10", ("Vexrin-Setup-0.10.exe", 100, "sha256:ABCD", null), ("Vexrin-0.10-portable.zip", 50, null, null)),
            new Version(0, 9), Prefix)!;
        Assert.Equal(new Version(0, 10, 0, 0), info.Version);
        Assert.Equal("Vexrin-Setup-0.10.exe", info.InstallerName);
        Assert.Equal("abcd", info.Sha256);
        Assert.Equal(100, info.Size);
    }

    [Fact]
    public void A_mislabelled_tag_does_not_cause_an_update_loop()
    {
        // The real repository has a release tagged 1.4.0 that contains the 0.9 installer.
        Assert.Null(UpdateChecker.Parse(Release("1.4.0", ("Vexrin-Setup-0.9.exe", 100, null, null)), new Version(0, 9), Prefix));
        Assert.Null(UpdateChecker.Parse(Release("0.8", ("Vexrin-Setup-0.8.exe", 100, null, null)), new Version(0, 9), Prefix));
    }

    [Fact]
    public void Untrusted_or_unusable_releases_are_ignored()
    {
        var v = new Version(0, 9);
        Assert.Null(UpdateChecker.Parse(Release("0.10", ("Vexrin-Setup-0.10.exe", 100, null, "https://evil.example/Vexrin-Setup-0.10.exe")), v, Prefix));
        Assert.Null(UpdateChecker.Parse(Release("0.10", ("Vexrin-Setup-0.10.exe", 0, null, null)), v, Prefix));
        Assert.Null(UpdateChecker.Parse(Release("0.10", ("Vexrin-Setup-0.10.msi", 100, null, null)), v, Prefix));
        Assert.Null(UpdateChecker.Parse("""{"draft":true,"assets":[]}""", v, Prefix));
        Assert.Null(UpdateChecker.Parse("""{"prerelease":true,"assets":[{"name":"Vexrin-Setup-9.0.exe","size":1,"browser_download_url":"https://github.com/mk47brutal/Vexrin/releases/download/9/Vexrin-Setup-9.0.exe"}]}""", v, Prefix));
    }

    /// <summary>Serves a fake GitHub API and the installer file.</summary>
    private sealed class FakeGitHub : IDisposable
    {
        private readonly HttpListener _listener = new();
        public string Base { get; }
        public byte[] Installer { get; set; } = Encoding.ASCII.GetBytes(new string('x', 5000));
        public string Release { get; set; } = "";
        public FakeGitHub()
        {
            var port = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            port.Start(); var p = ((IPEndPoint)port.LocalEndpoint).Port; port.Stop();
            Base = $"http://127.0.0.1:{p}/";
            _listener.Prefixes.Add(Base);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (_listener.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await _listener.GetContextAsync(); } catch { return; }
                    var body = c.Request.Url!.AbsolutePath.EndsWith("/releases/latest") ? Encoding.UTF8.GetBytes(Release) : Installer;
                    c.Response.ContentLength64 = body.Length;
                    await c.Response.OutputStream.WriteAsync(body);
                    c.Response.Close();
                }
            });
        }
        public void Dispose() => _listener.Close();
    }

    [Fact]
    public async Task Check_and_download_verify_size_and_sha256()
    {
        using var gh = new FakeGitHub();
        using var dir = new TempDir();
        var sha = Convert.ToHexString(SHA256.HashData(gh.Installer)).ToLowerInvariant();
        gh.Release = Release("0.10", ("Vexrin-Setup-0.10.exe", gh.Installer.Length, "sha256:" + sha, gh.Base + "dl/Vexrin-Setup-0.10.exe"));
        using var http = DownloadHttpClientFactory.Create();
        var checker = new UpdateChecker(http, new Version(0, 9), apiBase: new Uri(gh.Base), allowedDownloadPrefix: gh.Base + "dl/");

        var info = await checker.CheckAsync();
        Assert.NotNull(info);
        var path = await checker.DownloadAsync(info!, dir.Root);
        Assert.Equal(gh.Installer, await File.ReadAllBytesAsync(path));

        // a tampered file is refused and not left behind
        gh.Installer = Encoding.ASCII.GetBytes(new string('y', 5000));
        File.Delete(path);
        var ex = await Assert.ThrowsAsync<DownloadManager.Core.DownloadException>(() => checker.DownloadAsync(info!, dir.Root));
        Assert.Contains("SHA-256", ex.Message);
        Assert.Empty(Directory.GetFiles(dir.Root));

        // same version as installed: nothing to do
        Assert.Null(await new UpdateChecker(http, new Version(0, 10), apiBase: new Uri(gh.Base), allowedDownloadPrefix: gh.Base + "dl/").CheckAsync());
    }
}
