using System.Net;
using System.Security.Cryptography;
using AloneVpn.Ipc;

namespace AloneVpn.Tests;

public class UpdateCheckTests : IDisposable
{
    private const string Downloads = "https://github.com/" + UpdateCheck.Repository + "/releases/download/";
    private static readonly string GoodDigest = new('a', 64);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "alonevpn-update-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    /// <summary>Answers every request with a fixed response and remembers what was asked.</summary>
    private sealed class FakeServer(HttpStatusCode status, byte[] body) : HttpMessageHandler
    {
        public FakeServer(HttpStatusCode status, string body) : this(status, System.Text.Encoding.UTF8.GetBytes(body))
        {
        }

        public HttpRequestMessage? Request { get; private set; }
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Request = request;
            Requests++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
        }
    }

    private sealed class Unreachable : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation) =>
            throw new HttpRequestException("no route to host");
    }

    private static string Release(
        string tag, string assetName = "AloneVpn-Setup-0.3.0.exe", string? url = null, string? digest = null,
        long size = 1000, string flags = "\"draft\": false, \"prerelease\": false") =>
        ReleaseJson(NativeTag(tag), Native(assetName), url is null ? null : Native(url), digest, size, flags);

    /// <summary>The cases are written for Windows' .exe; on macOS the same holds for its .pkg.</summary>
    private static string Native(string text) => text.Replace(".exe", UpdateCheck.InstallerExtension);

    /// <summary>The cases are written with Windows' tags ("v0.3.0"); on macOS the same holds for "mac-v0.3.0".</summary>
    internal static string NativeTag(string tag) =>
        tag.StartsWith('v') ? UpdateCheck.TagPrefix + tag[1..] : tag;

    private static string ReleaseJson(
        string tag, string assetName, string? url, string? digest, long size, string flags) =>
        $$"""
          {
            "tag_name": "{{tag}}",
            "html_url": "https://github.com/{{UpdateCheck.Repository}}/releases/tag/{{tag}}",
            {{flags}},
            "body": "notes",
            "assets": [
              { "name": "notes.txt", "size": 10, "digest": "sha256:{{GoodDigest}}",
                "browser_download_url": "{{Downloads}}{{tag}}/notes.txt" },
              { "name": "{{assetName}}", "size": {{size}}, "digest": "{{digest ?? "sha256:" + GoodDigest}}",
                "browser_download_url": "{{url ?? Downloads + tag + "/" + assetName}}" }
            ]
          }
          """;

    [Theory]
    [InlineData("0.3.0", "0.2.0", true)]
    [InlineData("v0.3.0", "0.2.0", true)]
    [InlineData("0.10.0", "0.9.9", true)]     // numbers, not text
    [InlineData("1.0", "0.9.9", true)]
    [InlineData("0.2.0", "0.2.0", false)]
    [InlineData("0.2", "0.2.0", false)]       // the same version written shorter
    [InlineData("0.1.9", "0.2.0", false)]
    [InlineData("0.3.0-beta", "0.2.0", false)]
    [InlineData("latest", "0.2.0", false)]
    [InlineData("", "0.2.0", false)]
    [InlineData("0.3.0", "", false)]
    public void Versions_are_compared_as_numbers(string candidate, string current, bool newer) =>
        Assert.Equal(newer, UpdateCheck.IsNewer(candidate, current));

    [Fact]
    public void Each_system_looks_for_its_own_kind_of_setup_program() =>
        Assert.Equal(
            OperatingSystem.IsMacOS() ? "AloneVpn-Setup-0.6.0.pkg" : "AloneVpn-Setup-0.6.0.exe",
            UpdateCheck.InstallerName("0.6.0"));

    [Theory]
    [InlineData("0.6.0", "/tag/{0}0.6.0")]
    [InlineData("", "")]
    [InlineData("../../evil", "")]
    public void A_versions_release_page_is_on_this_projects_releases(string version, string expected) =>
        Assert.Equal(
            "https://github.com/" + UpdateCheck.Repository + "/releases" + string.Format(expected, UpdateCheck.TagPrefix),
            UpdateCheck.ReleasePage(version));

    [Fact]
    public void Another_systems_releases_are_not_this_systems_updates()
    {
        var other = OperatingSystem.IsMacOS() ? "v0.9.0" : "mac-v0.9.0";
        var json = "[" + Release(other).Replace(NativeTag(other), other) + "," + Release("v0.3.0") + "]";

        var update = UpdateCheck.Parse(json, "0.2.0");

        Assert.NotNull(update);
        Assert.Equal("0.3.0", update.Version);
        Assert.Equal(["0.3.0"], update.Releases!.Select(r => r.Version).ToArray());
    }

    [Theory]
    [InlineData("mac-v0.5.0", "0.5.0", "")]
    [InlineData("v0.5.0", "", "0.5.0")]
    [InlineData("win-v0.5.0", "", "")]
    [InlineData("mac-0.5.0", "", "")]
    public void Each_system_reads_only_its_own_tags(string tag, string onMac, string onWindows) =>
        Assert.Equal(OperatingSystem.IsMacOS() ? onMac : onWindows, UpdateCheck.TagVersion(tag)?.ToString() ?? "");

    [Fact]
    public void A_newer_release_with_its_setup_program_is_offered()
    {
        var update = UpdateCheck.Parse(Release("v0.3.0"), "0.2.0");

        Assert.NotNull(update);
        Assert.Equal("0.3.0", update.Version);
        Assert.True(update.HasInstaller);
        Assert.Equal(Downloads + NativeTag("v0.3.0") + "/" + UpdateCheck.InstallerName("0.3.0"), update.InstallerUrl);
        Assert.Equal(GoodDigest, update.InstallerSha256);
        Assert.Equal(1000, update.InstallerSize);
        Assert.Equal($"https://github.com/{UpdateCheck.Repository}/releases/tag/{NativeTag("v0.3.0")}", update.PageUrl);
    }

    [Theory]
    [InlineData("v0.2.0")]
    [InlineData("v0.1.0")]
    [InlineData("nightly")]
    public void A_release_that_is_not_newer_is_no_update(string tag) =>
        Assert.Null(UpdateCheck.Parse(Release(tag), "0.2.0"));

    [Theory]
    [InlineData("\"draft\": true, \"prerelease\": false")]
    [InlineData("\"draft\": false, \"prerelease\": true")]
    public void Drafts_and_pre_releases_are_not_offered(string flags) =>
        Assert.Null(UpdateCheck.Parse(Release("v0.3.0", flags: flags), "0.2.0"));

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"tag_name\": 3}")]
    public void A_malformed_answer_is_no_update(string json) =>
        Assert.Null(UpdateCheck.Parse(json, "0.2.0"));

    /// <summary>
    /// The version is still announced, but there is nothing the app would
    /// download and run: the user can only be sent to the release page.
    /// </summary>
    [Theory]
    [InlineData("Other-Setup-0.3.0.exe", null, null, 1000)]                                 // not our setup
    [InlineData("AloneVpn-Setup-0.4.0.exe", null, null, 1000)]                              // another version's
    [InlineData("AloneVpn-Setup-0.3.0.exe", "https://example.net/AloneVpn-Setup-0.3.0.exe", null, 1000)]
    [InlineData("AloneVpn-Setup-0.3.0.exe", "http://github.com/" + UpdateCheck.Repository + "/releases/download/v0.3.0/AloneVpn-Setup-0.3.0.exe", null, 1000)]
    [InlineData("AloneVpn-Setup-0.3.0.exe", "https://github.com/someone-else/AloneVpn/releases/download/v0.3.0/AloneVpn-Setup-0.3.0.exe", null, 1000)]
    [InlineData("AloneVpn-Setup-0.3.0.exe", null, "", 1000)]                                // nothing to check it against
    [InlineData("AloneVpn-Setup-0.3.0.exe", null, "md5:0123456789abcdef0123456789abcdef", 1000)]
    [InlineData("AloneVpn-Setup-0.3.0.exe", null, "sha256:abc", 1000)]
    [InlineData("AloneVpn-Setup-0.3.0.exe", null, null, 0)]
    [InlineData("AloneVpn-Setup-0.3.0.exe", null, null, 5_000_000_000)]
    public void A_setup_program_that_cannot_be_trusted_is_not_offered(string name, string? url, string? digest, long size)
    {
        var update = UpdateCheck.Parse(Release("v0.3.0", name, url, digest, size), "0.2.0");

        Assert.NotNull(update);
        Assert.Equal("0.3.0", update.Version);
        Assert.False(update.HasInstaller);
    }

    [Fact]
    public void A_release_page_outside_the_project_is_replaced_by_the_projects_own()
    {
        var json = Release("v0.3.0").Replace(
            $"https://github.com/{UpdateCheck.Repository}/releases/tag/{NativeTag("v0.3.0")}", "https://example.net/get-it-here");

        Assert.Equal($"https://github.com/{UpdateCheck.Repository}/releases", UpdateCheck.Parse(json, "0.2.0")!.PageUrl);
    }

    [Fact]
    public async Task The_request_names_only_the_program_and_its_version()
    {
        var server = new FakeServer(HttpStatusCode.OK, Release("v0.3.0"));

        var update = await UpdateCheck.LatestAsync(server, "0.2.0", default);

        Assert.Equal("0.3.0", update!.Version);
        Assert.Equal($"https://api.github.com/repos/{UpdateCheck.Repository}/releases?per_page=30",
            server.Request!.RequestUri!.ToString());
        Assert.Equal("AloneVpn/0.2.0", server.Request.Headers.UserAgent.ToString());
        Assert.Null(server.Request.Headers.Authorization);
        Assert.Null(server.Request.Content);
    }

    [Fact]
    public async Task No_published_release_is_not_an_error() =>
        Assert.Null(await UpdateCheck.LatestAsync(new FakeServer(HttpStatusCode.NotFound, "{}"), "0.2.0", default));

    [Fact]
    public async Task A_failing_server_is_reported()
    {
        var error = await Assert.ThrowsAsync<UpdateException>(() =>
            UpdateCheck.LatestAsync(new FakeServer(HttpStatusCode.Forbidden, "rate limited"), "0.2.0", default));
        Assert.Contains("403", error.Message);
    }

    [Fact]
    public async Task No_connection_is_reported_in_plain_words()
    {
        var error = await Assert.ThrowsAsync<UpdateException>(() =>
            UpdateCheck.LatestAsync(new Unreachable(), "0.2.0", default));
        Assert.Contains("ulaşılamadı", error.Message);
    }

    private static AvailableUpdate UpdateFor(byte[] content, string? sha256 = null, long? size = null) => new(
        "0.3.0", $"https://github.com/{UpdateCheck.Repository}/releases",
        Downloads + "v0.3.0/" + UpdateCheck.InstallerName("0.3.0"),
        sha256 ?? Convert.ToHexStringLower(SHA256.HashData(content)), size ?? content.Length);

    [Fact]
    public async Task A_download_that_matches_is_kept()
    {
        var content = RandomNumberGenerator.GetBytes(200_000);
        var shares = new List<double>();

        var path = await UpdateCheck.DownloadAsync(
            new FakeServer(HttpStatusCode.OK, content), UpdateFor(content), _directory,
            new SynchronousProgress(shares.Add), default);

        Assert.Equal(Path.Combine(_directory, UpdateCheck.InstallerName("0.3.0")), path);
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Equal(1, shares[^1]);
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task A_download_with_another_hash_is_deleted()
    {
        var content = RandomNumberGenerator.GetBytes(5000);

        var error = await Assert.ThrowsAsync<UpdateException>(() => UpdateCheck.DownloadAsync(
            new FakeServer(HttpStatusCode.OK, content), UpdateFor(content, sha256: GoodDigest), _directory, null, default));

        Assert.Contains("doğrulanamadı", error.Message);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Theory]
    [InlineData(4000)] // more arrives than was announced
    [InlineData(6000)] // less arrives than was announced
    public async Task A_download_of_another_size_is_deleted(int announced)
    {
        var content = RandomNumberGenerator.GetBytes(5000);

        await Assert.ThrowsAsync<UpdateException>(() => UpdateCheck.DownloadAsync(
            new FakeServer(HttpStatusCode.OK, content), UpdateFor(content, size: announced), _directory, null, default));

        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task A_failed_download_is_reported_and_leaves_nothing()
    {
        var content = RandomNumberGenerator.GetBytes(100);

        await Assert.ThrowsAsync<UpdateException>(() => UpdateCheck.DownloadAsync(
            new FakeServer(HttpStatusCode.NotFound, "gone"), UpdateFor(content), _directory, null, default));
        await Assert.ThrowsAsync<UpdateException>(() => UpdateCheck.DownloadAsync(
            new Unreachable(), UpdateFor(content), _directory, null, default));

        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task A_verified_file_from_an_earlier_attempt_is_reused_and_a_tampered_one_is_not()
    {
        var content = RandomNumberGenerator.GetBytes(5000);
        var update = UpdateFor(content);
        var first = new FakeServer(HttpStatusCode.OK, content);
        var path = await UpdateCheck.DownloadAsync(first, update, _directory, null, default);

        var second = new FakeServer(HttpStatusCode.OK, content);
        await UpdateCheck.DownloadAsync(second, update, _directory, null, default);
        Assert.Equal(0, second.Requests);

        File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(5000)); // same size, other content
        var third = new FakeServer(HttpStatusCode.OK, content);
        await UpdateCheck.DownloadAsync(third, update, _directory, null, default);
        Assert.Equal(1, third.Requests);
        Assert.Equal(content, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Nothing_is_downloaded_for_an_update_without_a_trusted_setup_program()
    {
        var server = new FakeServer(HttpStatusCode.OK, "x");
        var without = new AvailableUpdate("0.3.0", "https://github.com/x", null, null, 0);
        var elsewhere = new AvailableUpdate("0.3.0", "https://github.com/x", "https://example.net/setup.exe", GoodDigest, 1);

        await Assert.ThrowsAsync<UpdateException>(() => UpdateCheck.DownloadAsync(server, without, _directory, null, default));
        await Assert.ThrowsAsync<UpdateException>(() => UpdateCheck.DownloadAsync(server, elsewhere, _directory, null, default));

        Assert.Equal(0, server.Requests);
    }

    /// <summary>Progress&lt;T&gt; posts to a thread pool; this one reports in order, at once.</summary>
    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}

public class UpdateCheckSeveralReleasesTests
{
    private static string Release(string tag, string body, string flags = "\"draft\": false, \"prerelease\": false") =>
        ReleaseJson(UpdateCheckTests.NativeTag(tag), tag.TrimStart('v'), body, flags);

    private static string ReleaseJson(string tag, string version, string body, string flags) =>
        $$"""
          {
            "tag_name": "{{tag}}", {{flags}},
            "html_url": "https://github.com/{{UpdateCheck.Repository}}/releases/tag/{{tag}}",
            "body": "{{body}}",
            "assets": [
              { "name": "{{UpdateCheck.InstallerName(version)}}", "size": 1000, "digest": "sha256:{{new string('b', 64)}}",
                "browser_download_url": "https://github.com/{{UpdateCheck.Repository}}/releases/download/{{tag}}/{{UpdateCheck.InstallerName(version)}}" }
            ]
          }
          """;

    [Fact]
    public void Every_version_in_between_is_presented_and_the_newest_is_installed()
    {
        // As GitHub lists them: in the order they were created, which need not be the order of the versions.
        var json = "[" + string.Join(",",
            Release("v0.2.2", "- ikinci\\n## Sunucu tarafı\\n- sunucuyu güncelleyin"),
            Release("v0.3.0", "- üçüncü"),
            Release("v0.4.0", "- hazır değil", "\"draft\": false, \"prerelease\": true"),
            Release("v0.2.1", "- birinci"),
            Release("v0.2.0", "- şu anki"),
            Release("v0.1.0", "- eski")) + "]";

        var update = UpdateCheck.Parse(json, "0.2.0");

        Assert.NotNull(update);
        Assert.Equal("0.3.0", update.Version);
        Assert.EndsWith("/" + UpdateCheckTests.NativeTag("v0.3.0") + "/" + UpdateCheck.InstallerName("0.3.0"), update.InstallerUrl);
        Assert.Equal(["0.3.0", "0.2.2", "0.2.1"], update.Releases!.Select(r => r.Version).ToArray());
        Assert.Equal("üçüncü", update.Releases![0].Changes.Single().Text);

        // The newest version needs nothing on the server, but one on the way to it does.
        Assert.True(update.NeedsServerChange);
        Assert.Equal("sunucuyu güncelleyin", update.Releases[1].ServerSteps.Single().Text);
    }

    [Fact]
    public void A_list_without_a_newer_version_is_no_update()
    {
        var json = "[" + Release("v0.2.0", "- şu anki") + "," + Release("v0.1.0", "- eski") + "]";

        Assert.Null(UpdateCheck.Parse(json, "0.2.0"));
        Assert.Null(UpdateCheck.Parse("[]", "0.2.0"));
        Assert.Null(UpdateCheck.Parse("[3, \"x\", null]", "0.2.0"));
    }

    [Fact]
    public void A_single_release_carries_its_notes_too()
    {
        var update = UpdateCheck.Parse(Release("v0.3.0", "- tek"), "0.2.0");

        Assert.Equal("tek", update!.Releases!.Single().Changes.Single().Text);
        Assert.False(update.NeedsServerChange);
    }
}
