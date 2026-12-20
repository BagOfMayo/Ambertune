using System.Security.Cryptography;

namespace Ambertune.Core.Covers;

/// <summary>
/// Content-addressed cache of cover images on disk. A cover's id is "{hash}{.ext}", so songs that share
/// artwork (for example a whole album) share one file, and the same image is never stored twice.
/// </summary>
public sealed class CoverStore
{
    private readonly string _root;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _recentlySaved = new();

    public CoverStore(string rootDirectory)
    {
        _root = rootDirectory;
        Directory.CreateDirectory(rootDirectory);
    }

    public string RootDirectory => _root;

    public string GetPath(string coverId) => Path.Combine(_root, coverId);

    public bool Exists(string? coverId) => !string.IsNullOrEmpty(coverId) && File.Exists(GetPath(coverId));

    /// <summary>Whether <paramref name="coverId"/> was stored (or stored again) within <paramref name="window"/>.</summary>
    public bool WasSavedRecently(string coverId, TimeSpan window) =>
        _recentlySaved.TryGetValue(coverId, out var when) && DateTime.UtcNow - when < window;

    /// <summary>Every stored cover: its id and size in bytes.</summary>
    public IEnumerable<(string Id, long Bytes)> Files()
    {
        foreach (var file in new DirectoryInfo(_root).EnumerateFiles())
        {
            if (!file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                yield return (file.Name, file.Length);
            }
        }
    }

    /// <summary>Deletes a stored cover; returns false if it couldn't be deleted (it is tried again next time).</summary>
    public bool Delete(string coverId)
    {
        try
        {
            File.Delete(GetPath(coverId));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not delete the cover '{coverId}'.", ex);
            return false;
        }
    }

    /// <summary>Stores the image (if not stored already) and returns its cover id.</summary>
    /// <param name="protectFromCleanup">
    /// Keep the cleanup away from it for a few minutes, until whatever uses it is saved too. Library scans don't need
    /// this (the cleanup never runs during a scan), so their covers count as unused as soon as their songs are gone.
    /// </param>
    public string Save(ReadOnlySpan<byte> imageData, bool protectFromCleanup = true)
    {
        if (imageData.IsEmpty)
        {
            throw new ArgumentException("Image data is empty.", nameof(imageData));
        }

        var id = IdFor(imageData);
        if (protectFromCleanup)
        {
            _recentlySaved[id] = DateTime.UtcNow;
        }
        var path = GetPath(id);
        if (!File.Exists(path))
        {
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(temp, imageData);
            try
            {
                File.Move(temp, path);
            }
            catch (IOException)
            {
                // Another scan thread stored the same image first; ours is a duplicate.
                TryDelete(temp);
            }
        }

        return id;
    }

    /// <summary>The cover id an image gets (without storing it).</summary>
    public static string IdFor(ReadOnlySpan<byte> imageData) =>
        Convert.ToHexStringLower(SHA256.HashData(imageData).AsSpan(0, 16)) + DetectExtension(imageData);

    /// <summary>Picks a file extension from the image's magic bytes (tags often lie about the MIME type).</summary>
    public static string DetectExtension(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return ".jpg";
        }

        if (data.Length >= 8 && data[0] == 0x89 && data[1] == (byte)'P' && data[2] == (byte)'N' && data[3] == (byte)'G')
        {
            return ".png";
        }

        if (data.Length >= 6 && data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F')
        {
            return ".gif";
        }

        if (data.Length >= 2 && data[0] == (byte)'B' && data[1] == (byte)'M')
        {
            return ".bmp";
        }

        if (data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8))
        {
            return ".webp";
        }

        return ".img";
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leftover temp file; harmless.
        }
    }
}
