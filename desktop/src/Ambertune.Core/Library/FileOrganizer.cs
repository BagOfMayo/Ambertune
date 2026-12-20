using Microsoft.Data.Sqlite;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Import;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>A song file to move: where it is, and where it goes.</summary>
public sealed record FileMove(Track Track, string From, string To);

/// <summary>What happened when files were moved.</summary>
/// <param name="Moved">Song files now in their new place (the place they really got: "Name (2)" when the name was taken).</param>
/// <param name="Others">Other files that went along (an album folder's pictures), for undo.</param>
/// <param name="Failed">Song files that stayed, and why.</param>
public sealed record FileMoveResult(
    IReadOnlyList<(string From, string To)> Moved,
    IReadOnlyList<(string From, string To)> Others,
    IReadOnlyList<(string Path, string Reason)> Failed);

/// <summary>
/// Plans tidying the music folder into "Artist\Album\song" folders (songs without an album: "Artist\song"). File names stay
/// as they are; a name already taken in the new folder gets " (2)". Songs already in place, and songs outside the music
/// folder, aren't moved. A folder that already exists with other capitals ("daft punk") is used as it is.
/// </summary>
public static class FileOrganizer
{
    public static List<FileMove> Plan(string root, IEnumerable<(Track Track, string Artist, string? Album)> songs)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // a folder → how it's written
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moves = new List<FileMove>();
        foreach (var (track, artist, album) in songs.OrderBy(s => s.Track.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            var from = track.FilePath;
            if (!from.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var folder = Folder(folders, root, SongFiles.SafeName(artist, Track.UnknownArtist));
            if (album is not null)
            {
                folder = Folder(folders, folder, SongFiles.SafeName(album, Track.UnknownAlbum));
            }

            var name = Path.GetFileNameWithoutExtension(from);
            var extension = Path.GetExtension(from);
            var to = Path.Combine(folder, name + extension);
            if (string.Equals(to, from, StringComparison.OrdinalIgnoreCase))
            {
                continue; // already in place
            }

            for (var n = 2; taken.Contains(to) || File.Exists(to); n++)
            {
                to = Path.Combine(folder, $"{name} ({n}){extension}");
            }

            taken.Add(to);
            moves.Add(new FileMove(track, from, to));
        }

        return moves;
    }

    /// <summary>
    /// The way back from folders: every song in a folder inside the music folder moves right into the music folder
    /// (for another app that doesn't look into folders, or a change of mind). File names stay; a name already taken
    /// gets " (2)". Songs already there, and songs outside the music folder, aren't moved.
    /// </summary>
    public static List<FileMove> PlanFlat(string root, IEnumerable<Track> songs)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moves = new List<FileMove>();
        foreach (var track in songs.OrderBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            var from = track.FilePath;
            if (!from.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetDirectoryName(from), root, StringComparison.OrdinalIgnoreCase))
            {
                continue; // outside the music folder, or in it already
            }

            var name = Path.GetFileNameWithoutExtension(from);
            var extension = Path.GetExtension(from);
            var to = Path.Combine(root, name + extension);
            for (var n = 2; taken.Contains(to) || File.Exists(to); n++)
            {
                to = Path.Combine(root, $"{name} ({n}){extension}");
            }

            taken.Add(to);
            moves.Add(new FileMove(track, from, to));
        }

        return moves;
    }

    // The subfolder as it's written on disk if it's there, else as the first song named it.
    private static string Folder(Dictionary<string, string> folders, string parent, string name)
    {
        var path = Path.Combine(parent, name);
        if (folders.TryGetValue(path, out var known))
        {
            return known;
        }

        try
        {
            if (Directory.Exists(path) && new DirectoryInfo(parent).GetDirectories(name).FirstOrDefault() is { } existing)
            {
                path = existing.FullName;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        folders[Path.Combine(parent, name)] = path;
        return path;
    }
}

/// <summary>
/// Moves song files to other folders in the music folder. Each song keeps its likes, plays, playlist places, star rating
/// and the rest (as when a file is renamed in Ambertune), its .lrc lyrics file goes along, and so do the pictures of a
/// folder all of whose songs went to the same new folder. Folders left empty are removed. Use from the UI thread.
/// </summary>
public sealed class FileMoveService
{
    private static readonly string[] PictureExtensions = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp"];
    private static readonly string[] JunkFiles = ["thumbs.db", "desktop.ini", ".ds_store"];

    private readonly LibraryService _library;
    private readonly LibraryScanner _scanner;
    private readonly TrackRepository _tracks;
    private readonly PlaylistRepository _playlists;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileMoveService(LibraryService library, LibraryScanner scanner, TrackRepository tracks, PlaylistRepository playlists)
    {
        _library = library;
        _scanner = scanner;
        _tracks = tracks;
        _playlists = playlists;
    }

    /// <summary>
    /// Moves the songs (library songs only). <paramref name="others"/> are other files to move first, as they are (undo
    /// puts an album's pictures back with them). <paramref name="bringPictures"/>: a folder whose songs all went to one
    /// new folder sends its pictures there too.
    /// </summary>
    public async Task<FileMoveResult> MoveAsync(IReadOnlyList<(string From, string To)> songs, IProgress<CoverProgress>? progress = null,
        IReadOnlyList<(string From, string To)>? others = null, bool bringPictures = false)
    {
        var work = songs.Where(m => _library.FindTrack(m.From) is not null).ToList();
        var moved = new List<(string From, string To)>();
        var failed = new List<(string Path, string Reason)>();
        var otherMoved = new List<(string From, string To)>();
        var renames = new List<(string OldPath, Track Scanned)>();
        var root = _library.RootFolder;
        await _gate.WaitAsync();
        try
        {
            if (others is { Count: > 0 })
            {
                otherMoved.AddRange(await Task.Run(() => MoveOthers(others)));
            }

            for (var i = 0; i < work.Count; i++)
            {
                progress?.Report(new CoverProgress(i, work.Count));
                var (from, to) = work[i];
                var (scanned, target, error) = await Task.Run(() => MoveOne(from, to));
                if (error is not null)
                {
                    failed.Add((from, error));
                    continue;
                }

                moved.Add((from, target!));
                if (scanned is not null)
                {
                    renames.Add((from, scanned));
                }
            }

            progress?.Report(new CoverProgress(work.Count, work.Count));
            if (bringPictures)
            {
                otherMoved.AddRange(await Task.Run(() => MoveOthers(PicturesToBring(moved))));
            }

            if (root is not null)
            {
                var left = moved.Select(m => Path.GetDirectoryName(m.From)).Concat(otherMoved.Select(m => Path.GetDirectoryName(m.From)));
                await Task.Run(() => RemoveEmptyFolders(left.OfType<string>(), root));
            }
        }
        finally
        {
            try
            {
                _library.ApplyRenames(renames);
            }
            finally
            {
                _gate.Release();
            }
        }

        return new FileMoveResult(moved, otherMoved, failed);
    }

    // Background thread: the file, its lyrics file, then the database (plays, likes, playlists... follow the new path).
    private (Track? Scanned, string? To, string? Error) MoveOne(string from, string to)
    {
        try
        {
            if (!File.Exists(from))
            {
                return (null, null, "the file isn't there any more");
            }

            var folder = Path.GetDirectoryName(to)!;
            Directory.CreateDirectory(folder);
            if (File.Exists(to))
            {
                to = SongFiles.FreePath(folder, Path.GetFileNameWithoutExtension(to), Path.GetExtension(to));
            }

            File.Move(from, to);
            if (LyricsReader.LrcFileFor(from) is { } lrc && !File.Exists(Path.ChangeExtension(to, ".lrc")))
            {
                try
                {
                    File.Move(lrc, Path.ChangeExtension(to, ".lrc"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Couldn't move the lyrics file '{lrc}' along with its song.", ex);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, null, ex switch
            {
                UnauthorizedAccessException => "Windows didn't allow moving it",
                PathTooLongException => "the new place would be a path too long for Windows",
                IOException io when (io.HResult & 0xFFFF) is 32 or 33 => "it's in use (probably playing)",
                _ => ex.Message,
            });
        }

        try
        {
            _tracks.RenamePath(from, to);
            _playlists.RepointPaths(from, to);
            var scanned = _scanner.ReadTrack(new FileInfo(to), protectCover: true);
            _tracks.Upsert([scanned]);
            return (scanned, to, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            // The file moved; the next scan finds it there (and keeps its plays and likes: it's the same file).
            Log.Warn($"Moved '{from}' to '{to}', but updating the library failed.", ex);
            return (null, to, null);
        }
    }

    // The pictures of each folder whose songs all went to one other folder (and that has no songs left).
    private static List<(string From, string To)> PicturesToBring(List<(string From, string To)> moved)
    {
        var list = new List<(string From, string To)>();
        foreach (var group in moved.GroupBy(m => Path.GetDirectoryName(m.From)!, StringComparer.OrdinalIgnoreCase))
        {
            var targets = group.Select(m => Path.GetDirectoryName(m.To)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            try
            {
                if (targets.Count != 1 || !Directory.Exists(group.Key) || Directory.EnumerateFiles(group.Key).Any(AudioFormats.IsSupported))
                {
                    continue;
                }

                list.AddRange(Directory.EnumerateFiles(group.Key)
                    .Where(f => PictureExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .Select(f => (f, Path.Combine(targets[0], Path.GetFileName(f)))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return list;
    }

    private static List<(string From, string To)> MoveOthers(IReadOnlyList<(string From, string To)> files)
    {
        var done = new List<(string From, string To)>();
        foreach (var (from, to) in files)
        {
            try
            {
                if (File.Exists(from) && !File.Exists(to))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Move(from, to);
                    done.Add((from, to));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Couldn't move '{from}' along with its songs.", ex);
            }
        }

        return done;
    }

    // Removes the folders (and then their parents) that are empty now, up to the music folder (never it).
    private static void RemoveEmptyFolders(IEnumerable<string> folders, string root)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        foreach (var start in folders.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(f => f.Length))
        {
            var folder = start;
            while (folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (!Directory.Exists(folder))
                    {
                        folder = Path.GetDirectoryName(folder)!;
                        continue;
                    }

                    var entries = Directory.EnumerateFileSystemEntries(folder).ToList();
                    if (entries.Any(e => !JunkFiles.Contains(Path.GetFileName(e).ToLowerInvariant()) || Directory.Exists(e)))
                    {
                        break;
                    }

                    foreach (var junk in entries)
                    {
                        File.SetAttributes(junk, FileAttributes.Normal);
                        File.Delete(junk);
                    }

                    Directory.Delete(folder);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Couldn't remove the empty folder '{folder}'.", ex);
                    break;
                }

                folder = Path.GetDirectoryName(folder)!;
            }
        }
    }
}
