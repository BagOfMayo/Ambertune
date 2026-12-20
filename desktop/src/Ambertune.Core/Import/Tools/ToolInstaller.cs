using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Ambertune.Core.Import.Tools;

/// <summary>Where a helper program is downloaded from, and how big the download is.</summary>
/// <param name="Url">The download (always the latest release, over HTTPS).</param>
/// <param name="ChecksumUrl">The SHA-256 checksum the publisher lists for it, checked before anything is installed.</param>
/// <param name="ZipEntries">For a zip: the files to take out of it (found in any folder). Null: the download is the program.</param>
public sealed record ToolPackage(ToolKind Kind, string Name, string Publisher, Uri Url, Uri ChecksumUrl, int ApproximateMegabytes, IReadOnlyList<string>? ZipEntries);

/// <summary>Bytes downloaded so far, out of the total when the server says.</summary>
public sealed record DownloadProgress(long Received, long? Total);

/// <summary>
/// Downloads helper programs from their publishers into Ambertune's tools folder, when the user asks for it. Each
/// download is checked against the publisher's SHA-256 checksum before it replaces anything.
/// </summary>
public sealed partial class ToolInstaller
{
    private readonly ToolLocator _locator;
    private readonly HttpClient _http;

    public ToolInstaller(ToolLocator locator, HttpClient http)
    {
        _locator = locator;
        _http = http;
    }

    public static ToolPackage Package(ToolKind kind) => kind switch
    {
        ToolKind.Ffmpeg => new(kind, "FFmpeg", "gyan.dev (the Windows builds linked from ffmpeg.org)",
            new Uri("https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"),
            new Uri("https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip.sha256"),
            120, ["ffmpeg.exe", "ffprobe.exe"]),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), "Ambertune doesn't install this program."),
    };

    /// <summary>
    /// Downloads the program, checks it, and puts it in the tools folder (replacing an older copy). Throws
    /// <see cref="ImportException"/> with a message for the user when something goes wrong.
    /// </summary>
    public async Task InstallAsync(ToolKind kind, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        var package = Package(kind);
        var folder = _locator.ToolsDirectory;
        var download = Path.Combine(folder, $"{kind}.download");
        try
        {
            Directory.CreateDirectory(folder);
            var expected = await GetChecksumAsync(package, cancellationToken);
            var actual = await DownloadAsync(package.Url, download, progress, cancellationToken);
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                // Rarely, a new release is published between the two requests; trying again then works.
                throw new ImportException(ImportFailure.ToolFailed,
                    $"The {package.Name} download didn't match its checksum, so it wasn't installed. Please try again.");
            }

            await Task.Run(() => Install(package, download, folder), cancellationToken);
            Log.Info($"Installed {package.Name} into '{folder}'.");
        }
        catch (HttpRequestException ex)
        {
            throw new ImportException(ImportFailure.NoConnection,
                $"Couldn't download {package.Name}: {(ex.StatusCode is { } status ? $"the server answered {(int)status}" : "check your internet connection")}.", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ImportException(ImportFailure.NoConnection, $"Downloading {package.Name} timed out. Check your internet connection.", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ImportException(ImportFailure.SaveFailed, ex is InvalidDataException
                ? $"The {package.Name} download was damaged. Please try again."
                : $"Couldn't install {package.Name} (is it running right now?): {ex.Message}", ex);
        }
        finally
        {
            SongFiles.TryDelete(download);
            _locator.NotifyChanged();
        }
    }

    /// <summary>The checksum for the package's file in a publisher's checksum list.</summary>
    internal static string? FindChecksum(string checksumFile, string fileName)
    {
        // "SHA2-256SUMS": one "<hash>  <file>" line per file. Other publishers list just the one hash.
        foreach (var line in checksumFile.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && Sha256().IsMatch(parts[0]) && parts[^1].TrimStart('*') == fileName)
            {
                return parts[0].ToLowerInvariant();
            }
        }

        var match = Sha256().Match(checksumFile);
        return match.Success && Sha256().Matches(checksumFile).Count == 1 ? match.Value.ToLowerInvariant() : null;
    }

    private async Task<string> GetChecksumAsync(ToolPackage package, CancellationToken cancellationToken)
    {
        var text = await _http.GetStringAsync(package.ChecksumUrl, cancellationToken);
        return FindChecksum(text, Path.GetFileName(package.Url.AbsolutePath))
               ?? throw new ImportException(ImportFailure.ToolFailed, $"Couldn't check the {package.Name} download (no checksum found), so it wasn't installed.");
    }

    // Streams the file to disk, hashing as it goes. Returns the SHA-256 (lowercase hex).
    private async Task<string> DownloadAsync(Uri url, string path, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        long received = 0, reported = 0;
        progress?.Report(new DownloadProgress(0, total));
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            if (received - reported >= 256 * 1024)
            {
                reported = received;
                progress?.Report(new DownloadProgress(received, total));
            }
        }

        progress?.Report(new DownloadProgress(received, total));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static void Install(ToolPackage package, string download, string folder)
    {
        // Each program is written next to its final name first, then swapped in, so an old copy is never half-replaced.
        if (package.ZipEntries is null)
        {
            File.Move(download, Path.Combine(folder, ToolLocator.ExeName(package.Kind)), overwrite: true);
            return;
        }

        using var zip = ZipFile.OpenRead(download);
        foreach (var name in package.ZipEntries)
        {
            var entry = zip.Entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException($"{name} is missing from the download.");
            var temp = Path.Combine(folder, name + ".new");
            entry.ExtractToFile(temp, overwrite: true);
            File.Move(temp, Path.Combine(folder, name), overwrite: true);
        }
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{64}\b")]
    private static partial Regex Sha256();
}
