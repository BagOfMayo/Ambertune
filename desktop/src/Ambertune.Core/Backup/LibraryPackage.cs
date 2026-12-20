using System.Text.Json;
using System.Text.Json.Serialization;
using Ambertune.Core.Models;

namespace Ambertune.Core.Backup;

/// <summary>
/// The "Ambertune library" file (<c>.ambertune</c>): a zip that holds a library's own data. Backups use it, and so does
/// sending between the PC and the phone (the library part of a send). Format version 1:
/// <list type="bullet">
/// <item><c>manifest.json</c>: what's inside (format, version, kind, when, counts), read first to show a backup before restoring it;</item>
/// <item><c>library.json</c>: the songs (path relative to the music folder, audio fingerprint), playlists, likes, pictures, plays and songs' own sound settings;</item>
/// <item><c>pictures/…</c>: the pictures Ambertune keeps itself (album, artist, genre and year pictures, playlist covers);</item>
/// <item><c>music/…</c>: the song files, at their place in the music folder (optional).</item>
/// </list>
/// Everything else refers to a song by its <see cref="PackageSong.Id"/>. Times are UTC, written as ISO 8601. See
/// docs/library-format.md.
/// </summary>
public static class LibraryPackage
{
    public const string FormatName = "Ambertune library";

    public const int FormatVersion = 1;

    public const string Extension = ".ambertune";

    /// <summary>For file dialogs: library files.</summary>
    public const string DialogPattern = "*" + Extension;

    public const string ManifestEntry = "manifest.json";

    public const string LibraryEntry = "library.json";

    public const string PicturesFolder = "pictures/";

    public const string MusicFolder = "music/";

    /// <summary>The kind of a library file: a backup (also what a send between the PC and the phone carries).</summary>
    public const string BackupKind = "backup";

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// A song's path as stored in the file: relative to the music folder with "/" separators, or the full path for a
    /// file outside it (or when there's no music folder).
    /// </summary>
    public static string ToPackagePath(string path, string? root)
    {
        if (root is null)
        {
            return path;
        }

        try
        {
            var full = Path.GetFullPath(path);
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
            return full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && full.Length > folder.Length
                ? full[folder.Length..].Replace(Path.DirectorySeparatorChar, '/')
                : path;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    /// <summary>
    /// Where a stored path is on this PC: under <paramref name="root"/> for a relative path, the path itself for a full
    /// one (a file that was outside the music folder). Null when a relative path isn't safe (it would lead outside the
    /// music folder, or has characters Windows doesn't allow).
    /// </summary>
    public static string? ToLocalPath(string packagePath, string root)
    {
        if (string.IsNullOrWhiteSpace(packagePath))
        {
            return null;
        }

        if (Path.IsPathFullyQualified(packagePath))
        {
            return packagePath;
        }

        var parts = packagePath.Split('/', '\\');
        var invalid = Path.GetInvalidFileNameChars();
        if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.IndexOfAny(invalid) >= 0 || p.EndsWith('.') || p.EndsWith(' ')))
        {
            return null;
        }

        try
        {
            var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var full = Path.GetFullPath(Path.Combine([folder, .. parts]));
            return full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    internal static DateTime ToTime(long utcTicks) => new(Math.Clamp(utcTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Utc);

    internal static long ToTicks(DateTime time) => time.Kind == DateTimeKind.Local ? time.ToUniversalTime().Ticks : time.Ticks;
}

/// <summary><c>manifest.json</c>: what a library file holds.</summary>
public sealed record PackageManifest
{
    public string Format { get; init; } = LibraryPackage.FormatName;

    public int Version { get; init; } = LibraryPackage.FormatVersion;

    /// <summary>"backup".</summary>
    public string Kind { get; init; } = LibraryPackage.BackupKind;

    public DateTime Created { get; init; }

    /// <summary>"Ambertune 1.0.0".</summary>
    public string? CreatedBy { get; init; }

    /// <summary>The library it came from (<c>library_info.library_id</c>).</summary>
    public string? LibraryId { get; init; }

    /// <summary>The rules the audio fingerprints were made by (see <see cref="Library.AudioHash.Version"/>).</summary>
    public int AudioHashVersion { get; init; }

    public PackageCounts Counts { get; init; } = new();
}

public sealed record PackageCounts
{
    /// <summary>Songs listed (the library's, and files that playlists, likes or plays point at).</summary>
    public int Songs { get; init; }

    /// <summary>Song files inside (<c>music/…</c>), and their size.</summary>
    public int SongFiles { get; init; }

    public long SongBytes { get; init; }

    public int Playlists { get; init; }

    public int LikedSongs { get; init; }

    public int LikedAlbums { get; init; }

    /// <summary>Album, artist, genre and year pictures (playlist covers come with their playlists).</summary>
    public int Pictures { get; init; }

    public int Plays { get; init; }

    public int KeptDuplicates { get; init; }

    /// <summary>Songs with sound settings of their own (equalizer, mono).</summary>
    public int SongSounds { get; init; }
}

/// <summary><c>library.json</c>.</summary>
public sealed record PackageLibrary
{
    public IReadOnlyList<PackageSong> Songs { get; init; } = [];

    public IReadOnlyList<PackagePlaylist> Playlists { get; init; } = [];

    /// <summary>Songs' own sound settings (the equalizer and mono saved for a single song).</summary>
    public IReadOnlyList<PackageSongSound> SongSounds { get; init; } = [];

    /// <summary>
    /// True when <see cref="Playlists"/> are in the user's order (backups made before playlists could be ordered
    /// list them in no particular order: those are put in name order).
    /// </summary>
    public bool PlaylistsInOrder { get; init; }

    public IReadOnlyList<PackageLike> Likes { get; init; } = [];

    public IReadOnlyList<PackageAlbumLike> AlbumLikes { get; init; } = [];

    public IReadOnlyList<PackagePicture> Pictures { get; init; } = [];

    public IReadOnlyList<PackagePlay> Plays { get; init; } = [];

    /// <summary>Listening that didn't become a play, per song and day (missing in backups from before 2026-11-30: none).</summary>
    public IReadOnlyList<PackageShortListen> ShortListens { get; init; } = [];

    public IReadOnlyList<PackageKeptDuplicate> KeptDuplicates { get; init; } = [];
}

/// <summary>A song. Other parts of the file refer to it by <see cref="Id"/> (its index in the list).</summary>
public sealed record PackageSong
{
    public int Id { get; init; }

    /// <summary>Relative to the music folder, with "/" (see <see cref="LibraryPackage.ToPackagePath"/>).</summary>
    public string Path { get; init; } = "";

    /// <summary>The audio fingerprint (see <see cref="Library.AudioHash"/>), when it was known.</summary>
    public string? AudioHash { get; init; }

    public string? Title { get; init; }

    public string? Artist { get; init; }

    public string? Album { get; init; }

    public long DurationMs { get; init; }

    public long Size { get; init; }

    /// <summary>When the song was added to the library.</summary>
    public DateTime? Added { get; init; }

    /// <summary>The file inside the package (<c>music/…</c>), when the songs are included.</summary>
    public string? File { get; init; }

    /// <summary>True for a file that wasn't in the library (a playlist or a like still points at it).</summary>
    public bool? Missing { get; init; }
}

public sealed record PackagePlaylist
{
    /// <summary>The playlist's id everywhere (<c>playlists.uid</c>).</summary>
    public string? Uid { get; init; }

    public string Name { get; init; } = "";

    public DateTime Created { get; init; }

    public DateTime Modified { get; init; }

    public DateTime? Liked { get; init; }

    /// <summary>Its own cover (<c>pictures/…</c>), if it has one.</summary>
    public string? Cover { get; init; }

    /// <summary>
    /// A smart playlist's rules (it has no <see cref="Songs"/>: they're picked from the library). Missing in backups made
    /// before smart playlists; an Ambertune from before them restores such a playlist as an empty one.
    /// </summary>
    public SmartRules? Smart { get; init; }

    public IReadOnlyList<int> Songs { get; init; } = [];
}

public sealed record PackageLike(int Song, DateTime Liked);

/// <summary>A liked album, by album key (see LibraryIndex).</summary>
public sealed record PackageAlbumLike(string Key, DateTime Liked);

/// <summary>An album's, artist's, genre's or year's own picture: <see cref="Kind"/> is "Album", "Artist", "Genre" or "Year".</summary>
public sealed record PackagePicture(string Kind, string Key, string File);

public sealed record PackagePlay(int Song, DateTime Played, long ListenedMs);

/// <summary>A song's listening on one day that didn't become a play (<see cref="Day"/>: that day's local midnight, in UTC).</summary>
public sealed record PackageShortListen(int Song, DateTime Day, long ListenedMs);

/// <summary>A song's own sound settings: the equalizer (on, ten gains in dB) and mono.</summary>
public sealed record PackageSongSound(int Song, bool EqualizerOn, IReadOnlyList<double> Gains, bool Mono);

/// <summary>A group of copies the user chose to keep all of in the duplicate finder.</summary>
public sealed record PackageKeptDuplicate(IReadOnlyList<int> Songs, DateTime Kept);

/// <summary>A file that isn't an Ambertune library file, or can't be used (a newer version, damaged...).</summary>
public sealed class BackupException(string message, Exception? innerException = null) : Exception(message, innerException);
