using System.Globalization;
using System.Text;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>One song in an .m3u file: where it says the file is, and what its #EXTINF line says about it.</summary>
/// <param name="Path">The file, made absolute (a relative path is relative to the .m3u's folder).</param>
/// <param name="Description">"Artist - Title" from #EXTINF, if there was one.</param>
public sealed record M3uEntry(string Path, string? Description, TimeSpan? Length);

/// <summary>What an .m3u file holds.</summary>
/// <param name="Name">The playlist's name: #PLAYLIST if given, else the file's name.</param>
/// <param name="Skipped">Lines that point at web addresses or aren't paths (they can't become songs).</param>
public sealed record M3uFile(string Name, IReadOnlyList<M3uEntry> Entries, int Skipped);

/// <summary>
/// .m3u / .m3u8 playlist files, the format most players read and write (VLC, foobar2000, Winamp, Windows Media
/// Player...): one file path per line, with optional #EXTINF lines ("#EXTINF:245,Artist - Title"). Ambertune writes
/// UTF-8 (so names in any language survive), "extended" M3U, with paths relative to the playlist file when the song
/// is in its folder or below, and full paths otherwise.
/// </summary>
public static class M3uPlaylist
{
    /// <summary>Whether the file looks like a playlist file by its extension.</summary>
    public static bool IsPlaylistFile(string path) => Path.GetExtension(path).ToLowerInvariant() is ".m3u" or ".m3u8";

    /// <summary>The text of an .m3u file at <paramref name="m3uPath"/> for these songs (by file path; a song's info if known).</summary>
    public static string Write(string m3uPath, string name, IEnumerable<(string Path, Track? Track)> songs)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(m3uPath)) ?? "";
        var text = new StringBuilder();
        text.Append("#EXTM3U\r\n");
        text.Append("#PLAYLIST:").Append(OneLine(name)).Append("\r\n");
        foreach (var (path, track) in songs)
        {
            if (track is not null)
            {
                var seconds = track.Duration > TimeSpan.Zero ? (long)Math.Round(track.Duration.TotalSeconds) : -1;
                text.Append("#EXTINF:").Append(seconds.ToString(CultureInfo.InvariantCulture)).Append(',')
                    .Append(OneLine($"{track.Artist} - {track.Title}")).Append("\r\n");
            }

            text.Append(Relative(folder, path)).Append("\r\n");
        }

        return text.ToString();
    }

    /// <summary>Saves the playlist file (UTF-8 without a byte order mark, which some players show as junk).</summary>
    public static void Save(string m3uPath, string name, IEnumerable<(string Path, Track? Track)> songs) =>
        File.WriteAllText(m3uPath, Write(m3uPath, name, songs), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    /// <summary>Reads a playlist file. Throws IOException / UnauthorizedAccessException when it can't be read.</summary>
    public static M3uFile Read(string m3uPath)
    {
        var bytes = File.ReadAllBytes(m3uPath);
        return Parse(Decode(bytes, m3uPath), m3uPath);
    }

    /// <summary>
    /// The lines of an .m3u file at <paramref name="m3uPath"/> (only its folder is used, for relative paths).
    /// </summary>
    public static M3uFile Parse(string text, string m3uPath)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(m3uPath)) ?? "";
        var name = Path.GetFileNameWithoutExtension(m3uPath);
        var entries = new List<M3uEntry>();
        var skipped = 0;
        string? description = null;
        TimeSpan? length = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith('#'))
            {
                if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
                {
                    (length, description) = ExtInf(line[8..]);
                }
                else if (line.StartsWith("#PLAYLIST:", StringComparison.OrdinalIgnoreCase) && line[10..].Trim() is { Length: > 0 } title)
                {
                    name = title;
                }

                continue;
            }

            if (ToPath(line, folder) is { } path)
            {
                entries.Add(new M3uEntry(path, description, length));
            }
            else
            {
                skipped++;
            }

            description = null;
            length = null;
        }

        return new M3uFile(name, entries, skipped);
    }

    /// <summary>
    /// The library song an entry stands for: the file itself; else (a playlist from another PC, or files that moved)
    /// a library song with the same file name; else one whose "Artist - Title" matches the #EXTINF line or the file
    /// name. Null when none fits.
    /// </summary>
    public static Track? Match(M3uEntry entry, LibraryService library)
    {
        if (library.FindTrack(entry.Path) is { } exact)
        {
            return exact;
        }

        var fileName = Path.GetFileName(entry.Path);
        var sameName = library.Tracks.Where(t => string.Equals(Path.GetFileName(t.FilePath), fileName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (sameName.Count > 0)
        {
            return Closest(sameName, entry.Length);
        }

        foreach (var description in new[] { entry.Description, Path.GetFileNameWithoutExtension(entry.Path) })
        {
            if (string.IsNullOrWhiteSpace(description))
            {
                continue;
            }

            var key = Simplify(description);
            var byInfo = library.Tracks.Where(t => Simplify($"{t.Artist} - {t.Title}") == key).ToList();
            if (byInfo.Count > 0)
            {
                return Closest(byInfo, entry.Length);
            }
        }

        return null;
    }

    // Of several songs that fit, the one closest in length (the first one when the length isn't known).
    private static Track Closest(List<Track> songs, TimeSpan? length) =>
        length is { } wanted ? songs.MinBy(t => (t.Duration - wanted).Duration())! : songs[0];

    private static string Simplify(string text) =>
        string.Join(' ', text.ToLowerInvariant().Replace('–', '-').Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static (TimeSpan? Length, string? Description) ExtInf(string rest)
    {
        // "245,Artist - Title"; some writers add attributes before the comma (tvg-name="..." and the like).
        var comma = rest.IndexOf(',');
        var number = (comma < 0 ? rest : rest[..comma]).Trim().Split(' ')[0];
        TimeSpan? length = double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : null;
        var description = comma < 0 ? null : rest[(comma + 1)..].Trim();
        return (length, string.IsNullOrEmpty(description) ? null : description);
    }

    // A line as an absolute file path; null for a web address or something that isn't a path.
    private static string? ToPath(string line, string folder)
    {
        try
        {
            if (line.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                return Uri.TryCreate(line, UriKind.Absolute, out var uri) && uri.IsFile ? Path.GetFullPath(uri.LocalPath) : null;
            }

            if (line.Contains("://", StringComparison.Ordinal))
            {
                return null; // http://, rtsp:// and so on
            }

            line = line.Replace('/', '\\');
            return Path.GetFullPath(Path.IsPathRooted(line) ? line : Path.Combine(folder, line));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException)
        {
            return null;
        }
    }

    // .m3u8 is UTF-8. A plain .m3u is UTF-8 when it reads as UTF-8 (most players write that now); older ones are in
    // Windows' own code page for the language.
    private static string Decode(byte[] bytes, string path)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        try
        {
            return utf8.GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException) when (!path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.UTF8.GetString(bytes); // broken UTF-8: the bad bytes become "?"
        }
    }

    // The song's path as written in the file: relative when it's in the playlist's folder or below.
    private static string Relative(string folder, string path)
    {
        var prefix = folder.TrimEnd('\\') + "\\";
        return folder.Length > 0 && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path[prefix.Length..] : path;
    }

    private static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ').Trim();
}
