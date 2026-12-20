using Ambertune.Core.Library;

namespace Ambertune.Core.Import;

/// <summary>Names and places new song files (converted videos) in the music folder.</summary>
public static class SongFiles
{
    private const int MaxNameLength = 120;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// A file name (without extension) Windows accepts: characters like <c>\ / : * ? " &lt; &gt; |</c> become spaces or
    /// dashes, and it's at most 120 characters. Falls back to <paramref name="fallback"/> when nothing is left.
    /// </summary>
    public static string SafeName(string? name, string fallback = "Song")
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = (name ?? "").Select(c => c switch
        {
            ':' or '/' or '\\' or '|' => '-',
            '"' => '\'',
            _ when char.IsControl(c) || invalid.Contains(c) => ' ',
            _ => c,
        }).ToArray();

        var cleaned = string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length > MaxNameLength)
        {
            cleaned = cleaned[..MaxNameLength];
        }

        // Windows drops trailing dots and spaces, and a name like "CON" is a device.
        cleaned = cleaned.Trim().TrimEnd('.', ' ');
        if (cleaned.Length == 0)
        {
            return fallback;
        }

        return ReservedNames.Contains(cleaned) || ReservedNames.Contains(cleaned.Split('.')[0]) ? $"{cleaned} (song)" : cleaned;
    }

    /// <summary>"Name.mp3" in <paramref name="folder"/>, or "Name (2).mp3", "Name (3).mp3"... if that's taken.</summary>
    public static string FreePath(string folder, string baseName, string extension)
    {
        var name = SafeName(baseName);
        var path = Path.Combine(folder, name + extension);
        for (var n = 2; File.Exists(path) || File.Exists(path + TagWriter.TempExtension); n++)
        {
            path = Path.Combine(folder, $"{name} ({n}){extension}");
        }

        return path;
    }

    /// <summary>
    /// Copies a finished song into <paramref name="folder"/> under a free name and returns its path. It is copied under
    /// a temporary name first (one the library ignores) and then renamed, so the library never sees a half-written file.
    /// </summary>
    public static string Place(string finishedFile, string folder, string baseName)
    {
        var extension = Path.GetExtension(finishedFile);
        try
        {
            Directory.CreateDirectory(folder);
            for (var attempt = 0; ; attempt++)
            {
                var target = FreePath(folder, baseName, extension);
                var temp = target + TagWriter.TempExtension;
                File.Copy(finishedFile, temp, overwrite: true);
                try
                {
                    File.Move(temp, target);
                    return target;
                }
                catch (IOException) when (File.Exists(target) && attempt < 20)
                {
                    TryDelete(temp); // someone took that name in the meantime; try the next one
                }
                catch
                {
                    TryDelete(temp);
                    throw;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var reason = ex is UnauthorizedAccessException ? "Windows denied access" : ex.Message.TrimEnd('.');
            throw new ImportException(ImportFailure.SaveFailed, $"Couldn't save the song in {folder}: {reason}.", ex);
        }
    }

    internal static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not delete '{path}'.", ex);
        }
    }
}
