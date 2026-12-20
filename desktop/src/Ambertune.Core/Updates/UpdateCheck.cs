using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Ambertune.Core.Lookup;

namespace Ambertune.Core.Updates;

/// <summary>A release on GitHub that has the PC's setup file.</summary>
/// <param name="Sha256">The setup file's SHA-256 as GitHub gives it (lower-case hex); null when GitHub gave none.</param>
public sealed record AppRelease(Version Version, string Tag, string PageUrl, string SetupName, string SetupUrl, long SetupSize, string? Sha256);

/// <summary>
/// Is there a newer Ambertune? Asks GitHub for the repository's releases and picks the newest one with a PC setup file
/// (a release may hold only the phone app). Sends nothing about the user: a plain request with Ambertune's name and
/// version, as every web request must have. Also downloads that setup file, checking its size and SHA-256.
/// </summary>
public sealed class UpdateCheck
{
    /// <summary>The releases, newest first (drafts aren't listed; pre-releases are skipped here).</summary>
    public const string ReleasesUrl = "https://api.github.com/repos/BagOfMayo/Ambertune/releases?per_page=30";

    /// <summary>Tests point the check at a stand-in instead of GitHub.</summary>
    public const string UrlVariable = "AMBERTUNE_UPDATE_URL";

    /// <summary>The PC's setup file: Ambertune-Setup-1.2.0.exe.</summary>
    public const string SetupPrefix = "Ambertune-Setup";

    private readonly HttpClient _http;
    private readonly string _url;

    public UpdateCheck(HttpClient http, string? url = null)
    {
        _http = http;
        _url = url ?? NullIfBlank(Environment.GetEnvironmentVariable(UrlVariable)) ?? ReleasesUrl;
    }

    /// <summary>The newest release with a setup file; null when there's none (or no releases at all yet).</summary>
    public async Task<AppRelease?> LatestAsync(CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _url);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await _http.SendAsync(request, cancel).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null; // the repository isn't public yet
        }

        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        return Newest(json);
    }

    /// <summary>The newest release in GitHub's list of releases that has a setup file and isn't a draft or pre-release.</summary>
    public static AppRelease? Newest(string json)
    {
        using var document = JsonDocument.Parse(json);
        AppRelease? best = null;
        foreach (var release in document.RootElement.EnumerateArray())
        {
            if (Bool(release, "draft") || Bool(release, "prerelease") || ParseVersion(Text(release, "tag_name")) is not { } version)
            {
                continue;
            }

            if (best is not null && version <= best.Version)
            {
                continue;
            }

            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var asset in assets.EnumerateArray())
            {
                var name = Text(asset, "name");
                var url = Text(asset, "browser_download_url");
                if (name.StartsWith(SetupPrefix, StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    && IsSafe(url))
                {
                    var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
                    var digest = Text(asset, "digest");
                    var sha = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null;
                    best = new AppRelease(version, Text(release, "tag_name"), Text(release, "html_url"), name, url, size, sha);
                    break;
                }
            }
        }

        return best;
    }

    /// <summary>"v1.2.0" or "1.2" → 1.2.0 (two to four parts); null when it isn't a version.</summary>
    public static Version? ParseVersion(string? tag)
    {
        var text = (tag ?? "").Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        var plus = text.IndexOfAny(['-', '+']);
        if (plus >= 0)
        {
            text = text[..plus];
        }

        if (!Version.TryParse(text, out var version))
        {
            return null;
        }

        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
    }

    /// <summary>The release is newer than <paramref name="current"/> (compared by major, minor and patch).</summary>
    public static bool IsNewer(AppRelease release, Version current) =>
        release.Version > new Version(current.Major, current.Minor, Math.Max(current.Build, 0));

    /// <summary>
    /// Downloads the release's setup file into <paramref name="folder"/>, reporting how far it got (0-1). The file
    /// must have the size and SHA-256 GitHub gave, or it's deleted and this throws.
    /// </summary>
    public async Task<string> DownloadAsync(AppRelease release, string folder, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, Path.GetFileName(release.SetupName));
        var partial = target + ".part";
        try
        {
            using (var response = await _http.GetAsync(release.SetupUrl, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var total = response.Content.Headers.ContentLength ?? release.SetupSize;
                await using var input = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
                await using var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, cancel).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                    done += read;
                    if (total > 0)
                    {
                        progress?.Report(Math.Min(1, (double)done / total));
                    }
                }
            }

            var length = new FileInfo(partial).Length;
            if (release.SetupSize > 0 && length != release.SetupSize)
            {
                throw new InvalidDataException($"The download is {length} bytes, not {release.SetupSize}.");
            }

            if (release.Sha256 is { } expected)
            {
                await using var check = File.OpenRead(partial);
                var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, cancel).ConfigureAwait(false));
                if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("The download doesn't match the release's checksum.");
                }
            }

            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    /// <summary>Where the repository is (its releases page lists every version).</summary>
    public const string ReleasesPage = MusicBrainzClient.Contact + "/releases";

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Downloads come over https only (a stand-in on this PC, for tests, may use http).</summary>
    private static bool IsSafe(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
