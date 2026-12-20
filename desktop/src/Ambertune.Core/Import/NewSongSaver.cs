using TagLib;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Import;

/// <summary>Song info written into a new MP3. Null fields are left out.</summary>
public sealed record NewSongTags(string? Title, string? Artist, string? Album = null, int? Year = null, string? Genre = null,
    string? Comment = null, byte[]? Cover = null)
{
    /// <summary>The sound's loudness, written as ReplayGain tags (other players use them too).</summary>
    public Playback.LoudnessInfo? Loudness { get; init; }
}

/// <summary>What the import steps are doing, for progress bars.</summary>
public enum ImportStage
{
    Converting,
    Saving,
}

/// <summary>Progress of a conversion: the stage, how far (0..1, null when unknown) and optional details.</summary>
public sealed record ImportProgress(ImportStage Stage, double? Fraction = null, string? Detail = null);

/// <summary>Turns a picture into a cover (decoded, scaled down, re-encoded); null when it isn't a picture. Lives in the app.</summary>
public interface ICoverImageProcessor
{
    /// <param name="cropToSquare">Cut the largest centred square out of it first (for 16:9 video thumbnails).</param>
    byte[]? MakeCover(byte[] image, bool cropToSquare);
}

/// <summary>
/// The last step of every import: writes the song info into the finished MP3, puts it in the music folder (or the
/// folder chosen for new songs inside it) and adds it to the library right away.
/// </summary>
public sealed class NewSongSaver
{
    private readonly LibraryService _library;
    private readonly LibraryScanner _scanner;
    private readonly TrackRepository _tracks;
    private readonly AppSettings _settings;

    public NewSongSaver(LibraryService library, LibraryScanner scanner, TrackRepository tracks, AppSettings settings)
    {
        _library = library;
        _scanner = scanner;
        _tracks = tracks;
        _settings = settings;
    }

    /// <summary>The folder new songs go into. Throws <see cref="ImportException"/> when there's no music folder.</summary>
    public string TargetFolder()
    {
        var root = _library.RootFolder ?? _settings.MusicFolder;
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new ImportException(ImportFailure.NoMusicFolder, "Choose your music folder first: new songs are saved there.");
        }

        if (!Directory.Exists(root))
        {
            throw new ImportException(ImportFailure.NoMusicFolder, $"Your music folder ({root}) isn't there. Reconnect its drive or choose another folder.");
        }

        return ResolveFolder(root, _settings.NewSongsFolder);
    }

    /// <summary>The folder for new songs: <paramref name="subfolder"/> inside the music folder, or the music folder itself.</summary>
    public static string ResolveFolder(string musicFolder, string? subfolder)
    {
        var root = Path.GetFullPath(musicFolder);
        if (string.IsNullOrWhiteSpace(subfolder))
        {
            return root;
        }

        var full = Path.GetFullPath(Path.Combine(root, subfolder));
        return IsInside(full, root) ? full : root; // never outside the library
    }

    /// <summary>A folder's path relative to the music folder, or null if it isn't inside it.</summary>
    public static string? RelativeFolder(string musicFolder, string folder)
    {
        var root = Path.GetFullPath(musicFolder);
        var full = Path.GetFullPath(folder);
        if (!IsInside(full, root))
        {
            return null;
        }

        var relative = Path.GetRelativePath(root, full);
        return relative == "." ? "" : relative;
    }

    /// <summary>
    /// Tags the finished MP3, places it under a free name based on <paramref name="baseName"/> and adds it to the
    /// library. Call on the UI thread: library listeners update the screen. The file work runs in the background.
    /// </summary>
    public async Task<Track> SaveAsync(string finishedFile, string baseName, NewSongTags tags, CancellationToken cancellationToken)
    {
        var folder = TargetFolder();
        var path = await Task.Run(() =>
        {
            WriteTags(finishedFile, tags);
            cancellationToken.ThrowIfCancellationRequested(); // last chance: after this the song is in the music folder
            return SongFiles.Place(finishedFile, folder, baseName);
        }, cancellationToken);

        var track = await Task.Run(() =>
        {
            var scanned = _scanner.ReadTrack(new FileInfo(path), protectCover: true);
            _tracks.Upsert([scanned]);
            return scanned;
        }, CancellationToken.None);
        _library.ApplyScanned([track]);
        Log.Info($"Added new song '{path}'.");
        return _library.FindTrack(path) ?? track;
    }

    /// <summary>Writes the info as the MP3's only tag (ID3v2.3, which every player and Windows Explorer read).</summary>
    internal static void WriteTags(string mp3, NewSongTags tags)
    {
        using var file = TagLib.File.Create(mp3, "taglib/mp3", ReadStyle.Average);
        file.RemoveTags(TagTypes.AllTags & ~TagTypes.Id3v2);
        var tag = (TagLib.Id3v2.Tag)file.GetTag(TagTypes.Id3v2, create: true);
        tag.Version = 3;
        tag.Clear();
        tag.Title = Clean(tags.Title);
        tag.Performers = Clean(tags.Artist) is { } artist ? [artist] : [];
        tag.Album = Clean(tags.Album);
        tag.Year = tags.Year is > 0 and < 10000 ? (uint)tags.Year.Value : 0;
        tag.Genres = SongGenres.Split(tags.Genre).ToArray();
        tag.Comment = Clean(tags.Comment);
        if (tags.Loudness is { } loudness)
        {
            tag.ReplayGainTrackGain = Math.Round(Playback.Loudness.ToReplayGain(loudness.Lufs), 2);
            tag.ReplayGainTrackPeak = loudness.Peak;
        }

        if (tags.Cover is { Length: > 0 } cover)
        {
            tag.Pictures =
            [
                new Picture(new ByteVector(cover)) { Type = PictureType.FrontCover, MimeType = TagWriter.ImageMimeType(cover), Description = "" },
            ];
        }

        file.Save();
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsInside(string path, string root)
    {
        var withSlash = root.EndsWith('\\') ? root : root + '\\';
        return string.Equals(path.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(withSlash, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Private scratch folders for imports in progress, under the data folder's "work" folder.</summary>
public static class WorkFolders
{
    public static string Create(AppPaths paths)
    {
        var folder = Path.Combine(paths.WorkDirectory, Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Deletes a scratch folder (retrying briefly: a stopped program may still hold a file for a moment).</summary>
    public static void Delete(string folder)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }

                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 4)
                {
                    Log.Warn($"Could not delete the scratch folder '{folder}'.", ex);
                    return;
                }

                Thread.Sleep(200);
            }
        }
    }

    /// <summary>Removes what an earlier run left behind (after a crash). Call at startup, before any import.</summary>
    public static void CleanAll(AppPaths paths)
    {
        if (Directory.Exists(paths.WorkDirectory))
        {
            Delete(paths.WorkDirectory);
        }
    }
}
