using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Import;

/// <summary>What adding dropped files did.</summary>
/// <param name="Songs">Every dropped song now in the library, in the order dropped (new ones and ones that were there).</param>
/// <param name="Added">Songs new to the library (most of them copied into the music folder).</param>
/// <param name="AlreadyThere">Songs that were in the library already (the same file, or a copy with the same name and size).</param>
/// <param name="Videos">Video files among them, for the converter.</param>
/// <param name="Other">Files that are neither songs nor videos (pictures, documents...).</param>
/// <param name="Failed">Songs that couldn't be copied or read.</param>
public sealed record FileImportResult(
    IReadOnlyList<Track> Songs,
    int Added,
    int AlreadyThere,
    IReadOnlyList<string> Videos,
    int Other,
    IReadOnlyList<string> Failed);

/// <summary>
/// Adds music files and folders dropped on Ambertune to the library. Files from outside the music folder are copied
/// into the folder for new songs (a dropped folder keeps its name and subfolders there); files already in the music
/// folder are just picked up. A song that's already there (same name and size) isn't copied again.
/// </summary>
public sealed class FileImporter
{
    private readonly LibraryService _library;
    private readonly LibraryScanner _scanner;
    private readonly TrackRepository _tracks;
    private readonly NewSongSaver _saver;

    public FileImporter(LibraryService library, LibraryScanner scanner, TrackRepository tracks, NewSongSaver saver)
    {
        _library = library;
        _scanner = scanner;
        _tracks = tracks;
        _saver = saver;
    }

    /// <summary>One song to add: the file, and the subfolder (of the folder for new songs) it's copied into.</summary>
    public sealed record PlannedSong(string Path, string Subfolder);

    /// <summary>What a drop holds: songs (with dropped folders searched), videos, and how many other files.</summary>
    public sealed record Plan(IReadOnlyList<PlannedSong> Songs, IReadOnlyList<string> Videos, int Other)
    {
        public bool IsEmpty => Songs.Count == 0 && Videos.Count == 0;
    }

    /// <summary>True when the dropped paths hold something Ambertune can take: a song, a video or a folder.</summary>
    public static bool CanTake(IEnumerable<string> paths) =>
        paths.Any(p => Directory.Exists(p) || AudioFormats.IsSupported(p) || VideoFormats.IsVideo(p));

    /// <summary>
    /// Sorts the dropped paths. Songs inside a dropped folder keep the folder's name and their subfolders; videos only
    /// count when dropped as files (a folder of songs may well hold a music video that wasn't meant to be converted).
    /// </summary>
    public static Plan MakePlan(IEnumerable<string> paths)
    {
        var songs = new List<PlannedSong>();
        var videos = new List<string>();
        var other = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Select(Path.TrimEndingDirectorySeparator))
        {
            if (Directory.Exists(path))
            {
                var parent = Path.GetDirectoryName(path);
                foreach (var file in AudioFilesIn(path).Where(seen.Add))
                {
                    var folder = Path.GetDirectoryName(file)!;
                    songs.Add(new PlannedSong(file, parent is null ? Path.GetFileName(path) : Path.GetRelativePath(parent, folder)));
                }
            }
            else if (!File.Exists(path))
            {
                continue;
            }
            else if (AudioFormats.IsSupported(path))
            {
                if (seen.Add(path))
                {
                    songs.Add(new PlannedSong(path, ""));
                }
            }
            else if (VideoFormats.IsVideo(path))
            {
                videos.Add(path);
            }
            else
            {
                other++;
            }
        }

        return new Plan(songs, videos, other);
    }

    /// <summary>
    /// Adds the dropped songs to the library (copying them into the music folder where needed). Call on the UI thread:
    /// library listeners update the screen; the file work runs in the background. Throws <see cref="ImportException"/>
    /// when there's no music folder.
    /// </summary>
    public async Task<FileImportResult> ImportAsync(Plan plan, CancellationToken cancellationToken = default)
    {
        if (plan.Songs.Count == 0)
        {
            return new FileImportResult([], 0, 0, plan.Videos, plan.Other, []);
        }

        var root = Path.GetFullPath(_library.RootFolder ?? throw new ImportException(ImportFailure.NoMusicFolder,
            "Choose your music folder first: songs you add are saved there."));
        var target = _saver.TargetFolder();
        var known = new HashSet<string>(_library.Tracks.Select(t => t.FilePath), StringComparer.OrdinalIgnoreCase);

        var (paths, copied, failed) = await Task.Run(() => Place(plan.Songs, root, target, cancellationToken), cancellationToken);

        // Read the songs that are new to the library; the others are there already.
        var fresh = paths.Where(p => !known.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var scanned = await Task.Run(() =>
        {
            var tracks = new List<Track>();
            foreach (var path in fresh)
            {
                try
                {
                    tracks.Add(_scanner.ReadTrack(new FileInfo(path), protectCover: true));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log.Warn($"Could not read the added song '{path}'.", ex);
                    failed.Add(path);
                }
            }

            _tracks.Upsert(tracks);
            return tracks;
        }, CancellationToken.None);
        if (scanned.Count > 0)
        {
            _library.ApplyScanned(scanned);
            Log.Info($"Added {scanned.Count} dropped songs ({copied} copied into '{target}').");
        }

        var songs = paths
            .Select(p => _library.FindTrack(p))
            .OfType<Track>()
            .Distinct()
            .ToList();
        return new FileImportResult(songs, scanned.Count, Math.Max(0, songs.Count - scanned.Count), plan.Videos, plan.Other, failed);
    }

    // Background thread: copies the songs from outside the music folder. Returns each song's path in the library.
    private static (List<string> Paths, int Copied, List<string> Failed) Place(IReadOnlyList<PlannedSong> songs, string root,
        string target, CancellationToken cancellationToken)
    {
        var paths = new List<string>();
        var failed = new List<string>();
        var copied = 0;
        foreach (var song in songs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = Path.GetFullPath(song.Path);
            if (IsInside(source, root))
            {
                paths.Add(source); // already in the music folder: nothing to copy
                continue;
            }

            try
            {
                var folder = song.Subfolder.Length == 0 ? target : Path.Combine(target, SafeFolder(song.Subfolder));
                var name = Path.GetFileName(source);
                var existing = Path.Combine(folder, name);
                if (File.Exists(existing) && new FileInfo(existing).Length == new FileInfo(source).Length)
                {
                    paths.Add(existing); // copied before
                    continue;
                }

                paths.Add(SongFiles.Place(source, folder, Path.GetFileNameWithoutExtension(name)));
                copied++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Could not copy the dropped song '{source}'.", ex);
                failed.Add(source);
            }
        }

        return (paths, copied, failed);
    }

    // Every song in a folder and its subfolders (in name order; folders that can't be read are skipped).
    private static IEnumerable<string> AudioFilesIn(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        try
        {
            return Directory.EnumerateFiles(folder, "*", options)
                .Where(AudioFormats.IsSupported)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not read the dropped folder '{folder}'.", ex);
            return [];
        }
    }

    // A dropped folder's path below the folder for new songs, with each part made a valid name.
    private static string SafeFolder(string relative) =>
        Path.Combine(relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Select(part => SongFiles.SafeName(part, "Songs")).ToArray());

    private static bool IsInside(string path, string root)
    {
        var withSlash = root.EndsWith('\\') ? root : root + '\\';
        return path.StartsWith(withSlash, StringComparison.OrdinalIgnoreCase);
    }
}
