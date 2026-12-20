using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ambertune.Core.Updates;
using Xunit;

namespace Ambertune.Core.Tests;

public class UpdateCheckTests
{
    private static string Release(string tag, bool prerelease = false, bool draft = false, string? asset = null, long size = 100, string? digest = null)
    {
        var assets = new List<string> { $$"""{ "name": "ambertune-{{tag}}.apk", "browser_download_url": "https://example.test/{{tag}}.apk", "size": 5 }""" };
        if (asset is not null)
        {
            var hash = digest is null ? "" : $", \"digest\": \"{digest}\"";
            assets.Add($$"""{ "name": "{{asset}}", "browser_download_url": "https://example.test/{{asset}}", "size": {{size}}{{hash}} }""");
        }

        return $$"""
            { "tag_name": "{{tag}}", "html_url": "https://github.com/BagOfMayo/Ambertune/releases/tag/{{tag}}",
              "draft": {{(draft ? "true" : "false")}}, "prerelease": {{(prerelease ? "true" : "false")}}, "assets": [{{string.Join(",", assets)}}] }
            """;
    }

    private static string List(params string[] releases) => "[" + string.Join(",", releases) + "]";

    [Fact]
    public void TheNewestReleaseWithASetupFileIsPicked()
    {
        var json = List(
            Release("v1.3.0"), // the phone app only
            Release("v1.2.0", asset: "Ambertune-Setup-1.2.0.exe", digest: "sha256:ABCDEF"),
            Release("v1.4.0", prerelease: true, asset: "Ambertune-Setup-1.4.0.exe"),
            Release("v1.1.0", asset: "Ambertune-Setup-1.1.0.exe"));

        var latest = UpdateCheck.Newest(json)!;

        Assert.Equal(new Version(1, 2, 0), latest.Version);
        Assert.Equal("Ambertune-Setup-1.2.0.exe", latest.SetupName);
        Assert.Equal("https://example.test/Ambertune-Setup-1.2.0.exe", latest.SetupUrl);
        Assert.Equal("abcdef", latest.Sha256);
        Assert.Equal("https://github.com/BagOfMayo/Ambertune/releases/tag/v1.2.0", latest.PageUrl);
    }

    [Fact]
    public void ASetupOverPlainHttpIsIgnored()
    {
        var json = List(Release("v2.0.0", asset: "Ambertune-Setup-2.0.0.exe").Replace("https://example.test/Ambertune", "http://example.test/Ambertune"));
        Assert.Null(UpdateCheck.Newest(json));
    }

    [Fact]
    public void NoReleasesMeansNoUpdate() => Assert.Null(UpdateCheck.Newest("[]"));

    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("V2.0.1-beta", "2.0.1")]
    [InlineData("android-1.0", null)]
    [InlineData("", null)]
    public void TagsAreReadAsVersions(string tag, string? expected) =>
        Assert.Equal(expected is null ? null : Version.Parse(expected), UpdateCheck.ParseVersion(tag));

    [Theory]
    [InlineData("1.2.0", "1.1.9", true)]
    [InlineData("1.2.0", "1.2.0", false)]
    [InlineData("1.2.0", "1.2.0.0", false)] // the app's own version has four parts
    [InlineData("1.2.0", "1.3.0", false)]
    public void OnlyANewerVersionCounts(string release, string current, bool newer)
    {
        var r = new AppRelease(Version.Parse(release), "v" + release, "", "Ambertune-Setup.exe", "https://x", 1, null);
        Assert.Equal(newer, UpdateCheck.IsNewer(r, Version.Parse(current)));
    }

    [Fact]
    public async Task ARepositoryThatIsntPublicYetHasNoUpdate()
    {
        using var http = new HttpClient(new Answer(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        Assert.Null(await new UpdateCheck(http, "https://example.test/releases").LatestAsync());
    }

    [Fact]
    public async Task TheSetupIsDownloadedAndChecked()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('x', 200_000));
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using var http = new HttpClient(new Answer(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
        var folder = Path.Combine(Path.GetTempPath(), "ambertune-update-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var release = new AppRelease(new Version(9, 0, 0), "v9.0.0", "", "Ambertune-Setup-9.0.0.exe", "https://example.test/setup", bytes.Length, sha);
            var seen = new List<double>();
            var path = await new UpdateCheck(http, "https://example.test/releases").DownloadAsync(release, folder, new SyncProgress(seen.Add));
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(1.0, seen[^1]);

            // A file that doesn't match is thrown away.
            var wrong = release with { SetupName = "Ambertune-Setup-9.0.1.exe", Sha256 = new string('0', 64) };
            await Assert.ThrowsAsync<InvalidDataException>(() => new UpdateCheck(http, "https://example.test/releases").DownloadAsync(wrong, folder));
            Assert.Equal(["Ambertune-Setup-9.0.0.exe"], Directory.GetFiles(folder).Select(Path.GetFileName));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class Answer(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
