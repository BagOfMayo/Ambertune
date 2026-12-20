using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Backup;

/// <summary>How far a backup or a restore is: bytes of files done of all, and the file now (null while doing the rest).</summary>
public sealed record BackupProgress(long Done, long Total, string? Current);

/// <summary>What a backup will hold (for the backup window), before it's made.</summary>
public sealed record BackupSummary(int Songs, long SongBytes, int Playlists, int LikedSongs, int LikedAlbums, int Pictures, int Plays);

/// <summary>A backup that was made: where, how big, what's in it.</summary>
public sealed record BackupResult(string Path, long Bytes, PackageCounts Counts);

/// <summary>A backup file's manifest (to show before restoring) and the file's size.</summary>
public sealed record BackupInfo(string Path, PackageManifest Manifest, long Bytes);

/// <summary>
/// Backs up the library's own data (playlists, likes, pictures, plays, songs' own sound settings, when each song was
/// added) into one <see cref="LibraryPackage"/> file, with the song files if asked, and restores from one (see
/// <c>LibraryRestore.cs</c>). The profile's settings aren't in it (they belong to the profile, not to the library), and
/// neither is anything about hidden songs: not the songs, their places in playlists, likes, plays, nor that they're hidden.
/// Call from the UI thread: it reads the library there, and does the file and database work in the background.
/// </summary>
public sealed partial class LibraryBackup
{
    // Pictures bigger than this in a backup file aren't taken in (no picture Ambertune stores is anywhere near this).
    private const long MaxPictureBytes = 64L * 1024 * 1024;
    private const int CopyBuffer = 1 << 20;

    private readonly LibraryDatabase _database;
    private readonly LibraryService _library;
    private readonly LibraryScanner _scanner;
    private readonly TrackRepository _tracks;
    private readonly PlaylistRepository _playlists;
    private readonly LikeRepository _likes;
    private readonly ArtworkRepository _artwork;
    private readonly PlayRepository _plays;
    private readonly KeptDuplicateRepository _kept;
    private readonly CoverStore _covers;

    public LibraryBackup(LibraryDatabase database, LibraryService library, LibraryScanner scanner, TrackRepository tracks,
        PlaylistRepository playlists, LikeRepository likes, ArtworkRepository artwork, PlayRepository plays,
        KeptDuplicateRepository kept, CoverStore covers)
    {
        _database = database;
        _library = library;
        _scanner = scanner;
        _tracks = tracks;
        _playlists = playlists;
        _likes = likes;
        _artwork = artwork;
        _plays = plays;
        _kept = kept;
        _covers = covers;
    }

    /// <summary>"Ambertune backup 2026-11-24.ambertune".</summary>
    public static string SuggestedFileName(DateTime localNow) => $"Ambertune backup {localNow:yyyy-MM-dd}{LibraryPackage.Extension}";

    /// <summary>What a backup would hold now.</summary>
    public async Task<BackupSummary> SummarizeAsync()
    {
        var songs = _library.Tracks.Count;
        var bytes = _library.Tracks.Sum(t => t.FileSize);
        var hidden = Hidden();
        return await Task.Run(() =>
        {
            var playlists = _playlists.GetAll();
            return new BackupSummary(songs, bytes, playlists.Count, _likes.GetAll().Keys.Count(p => !hidden.Paths.Contains(p)),
                _likes.GetAlbums().Keys.Count(k => !hidden.Groups.Albums.Contains(k)),
                _artwork.GetAll().Count(a => _covers.Exists(a.CoverId) && !IsHiddenGroup(a.Kind, a.Key, hidden.Groups)),
                _plays.GetAll().Count(p => !hidden.Paths.Contains(p.Path)));
        });
    }

    // What a backup leaves out: the hidden songs (also ones whose files are away), and the albums, artists, genres and
    // years only they have.
    private sealed record HiddenSnapshot(HashSet<string> Paths, GroupKeys Groups);

    private HiddenSnapshot Hidden() =>
        new(_library.HiddenPaths.ToHashSet(StringComparer.OrdinalIgnoreCase), _library.HiddenOnlyGroups());

    private static bool IsHiddenGroup(ArtworkKind kind, string key, GroupKeys hidden) => kind switch
    {
        ArtworkKind.Album => hidden.Albums.Contains(key),
        ArtworkKind.Artist => hidden.Artists.Contains(key),
        _ => hidden.Tags.Contains(key),
    };

    /// <summary>
    /// Writes a backup to <paramref name="path"/> (replacing a file there; nothing is left behind if it fails or is
    /// cancelled). With <paramref name="includeSongs"/>, the song files go in too.
    /// </summary>
    public async Task<BackupResult> CreateAsync(string path, bool includeSongs, IProgress<BackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var root = _library.RootFolder;
        var songs = _library.Tracks
            .Select(t => new SongSnapshot(t.FilePath, t.Title, t.Artist, t.Album, (long)t.Duration.TotalMilliseconds, t.FileSize, t.DateAddedUtcTicks))
            .ToList();
        var hidden = Hidden();
        return await Task.Run(() => Write(path, root, songs, hidden, includeSongs, progress, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// The library's songs for sending to a phone: where each is in the music folder (as in a library file), its audio
    /// fingerprint and size, and the file. Null when no music folder is chosen.
    /// </summary>
    public async Task<IReadOnlyList<(string Path, string? Hash, long Size, string File)>?> SongFilesAsync()
    {
        if (_library.RootFolder is not { } root)
        {
            return null;
        }

        var songs = _library.Tracks.Select(t => (t.FilePath, t.FileSize)).ToList();
        return await Task.Run(() =>
        {
            var hashes = _tracks.GetAudioHashes();
            return (IReadOnlyList<(string, string?, long, string)>)songs
                .Where(s => !Path.IsPathFullyQualified(LibraryPackage.ToPackagePath(s.FilePath, root)))
                .Select(s => (LibraryPackage.ToPackagePath(s.FilePath, root), hashes.GetValueOrDefault(s.FilePath), s.FileSize, s.FilePath))
                .ToList();
        });
    }

    /// <summary>Reads a library file's manifest. Throws <see cref="BackupException"/> when it isn't one Ambertune can use.</summary>
    public static Task<BackupInfo> ReadInfoAsync(string path) => Task.Run(() =>
    {
        using var zip = OpenPackage(path);
        return new BackupInfo(path, ReadManifest(zip), new FileInfo(path).Length);
    });

    private sealed record SongSnapshot(string Path, string Title, string Artist, string Album, long DurationMs, long Size, long AddedUtcTicks);

    // Background thread.
    private BackupResult Write(string path, string? root, List<SongSnapshot> librarySongs, HiddenSnapshot hidden, bool includeSongs,
        IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        // Nothing about hidden songs goes in (the library's songs are only the ones not hidden already).
        bool Shown(string songPath) => !hidden.Paths.Contains(songPath);
        var playlists = _playlists.GetAll().Select(p => p with { Paths = p.Paths.Where(Shown).ToList() }).ToList();
        var likes = _likes.GetAll().Where(l => Shown(l.Key)).ToList();
        var albumLikes = _likes.GetAlbums().Where(l => !hidden.Groups.Albums.Contains(l.Key)).ToList();
        var artwork = _artwork.GetAll().Where(a => !IsHiddenGroup(a.Kind, a.Key, hidden.Groups)).ToList();
        var plays = _plays.GetAll().Where(p => Shown(p.Path)).ToList();
        var shortListens = _plays.GetShortListens().Where(s => Shown(s.Path)).ToList();
        var kept = _kept.GetAllWithTimes()
            .Select(k => (Songs: k.Key.Split('\n').Where(Shown).ToList(), Kept: k.Value))
            .Where(k => k.Songs.Count > 1)
            .ToList();
        var sounds = new SongSoundRepository(_database).GetAll().Where(s => Shown(s.Key)).ToList();
        var hashes = _tracks.GetAudioHashes();

        // The songs: the library's first, then files that something still points at.
        var songs = new List<PackageSong>();
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var song in librarySongs)
        {
            ids[song.Path] = songs.Count;
            songs.Add(new PackageSong
            {
                Id = songs.Count,
                Path = LibraryPackage.ToPackagePath(song.Path, root),
                AudioHash = hashes.GetValueOrDefault(song.Path),
                Title = song.Title,
                Artist = song.Artist,
                Album = song.Album,
                DurationMs = song.DurationMs,
                Size = song.Size,
                Added = LibraryPackage.ToTime(song.AddedUtcTicks),
            });
        }

        int Song(string songPath)
        {
            if (!ids.TryGetValue(songPath, out var id))
            {
                id = songs.Count;
                ids[songPath] = id;
                songs.Add(new PackageSong
                {
                    Id = id,
                    Path = LibraryPackage.ToPackagePath(songPath, root),
                    Title = Path.GetFileNameWithoutExtension(songPath),
                    Missing = true,
                });
            }

            return id;
        }

        // Pictures Ambertune keeps itself, each file once.
        var pictureFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // cover id → entry
        string? Picture(string? coverId)
        {
            if (coverId is null || !_covers.Exists(coverId))
            {
                return null;
            }

            if (!pictureFiles.TryGetValue(coverId, out var entry))
            {
                entry = LibraryPackage.PicturesFolder + coverId;
                pictureFiles[coverId] = entry;
            }

            return entry;
        }

        var package = new PackageLibrary
        {
            PlaylistsInOrder = true,
            // In the user's order (the list's order is the playlists' order).
            Playlists = playlists.OrderBy(p => p.SortOrder ?? long.MaxValue).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new PackagePlaylist
            {
                Uid = p.Uid,
                Name = p.Name,
                Created = LibraryPackage.ToTime(p.CreatedUtcTicks),
                Modified = LibraryPackage.ToTime(p.ModifiedUtcTicks),
                Liked = p.LikedUtcTicks is { } liked ? LibraryPackage.ToTime(liked) : null,
                Cover = Picture(p.CoverId),
                Smart = SmartRules.FromJson(p.Smart),
                Songs = p.Smart is null ? p.Paths.Select(Song).ToList() : [],
            }).ToList(),
            Likes = likes.Select(l => new PackageLike(Song(l.Key), LibraryPackage.ToTime(l.Value))).ToList(),
            AlbumLikes = albumLikes.Select(l => new PackageAlbumLike(l.Key, LibraryPackage.ToTime(l.Value))).ToList(),
            Pictures = artwork.Select(a => (a, File: Picture(a.CoverId))).Where(x => x.File is not null)
                .Select(x => new PackagePicture(x.a.Kind.ToString(), x.a.Key, x.File!)).ToList(),
            Plays = plays.Select(p => new PackagePlay(Song(p.Path), LibraryPackage.ToTime(p.PlayedUtcTicks), p.ListenedMs)).ToList(),
            ShortListens = shortListens.Select(s => new PackageShortListen(Song(s.Path), LibraryPackage.ToTime(s.DayUtcTicks), s.ListenedMs)).ToList(),
            KeptDuplicates = kept.Select(k => new PackageKeptDuplicate(k.Songs.Select(Song).ToList(), LibraryPackage.ToTime(k.Kept))).ToList(),
            SongSounds = sounds.Select(s => new PackageSongSound(Song(s.Key), s.Value.EqualizerOn,
                Enumerable.Range(0, 10).Select(s.Value.Gain).ToList(), s.Value.Mono)).ToList(),
        };

        // The song files go in with their place in the music folder (files outside it aren't the library's).
        var files = includeSongs
            ? librarySongs.Select(s => (Song: ids[s.Path], s.Path)).Where(s => !Path.IsPathFullyQualified(songs[s.Song].Path) && File.Exists(s.Path)).ToList()
            : [];
        var total = files.Sum(f => SizeOf(f.Path)) + pictureFiles.Keys.Sum(id => SizeOf(_covers.GetPath(id)));
        long done = 0;
        long songBytes = 0;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var partial = path + ".partial";
        PackageCounts counts;
        try
        {
            using (var stream = new FileStream(partial, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8))
            {
                foreach (var (id, file) in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entryName = LibraryPackage.MusicFolder + songs[id].Path;
                    progress?.Report(new BackupProgress(done, total, Path.GetFileName(file)));
                    var copied = AddFile(zip, entryName, file, ref done, total, progress, cancellationToken);
                    if (copied >= 0)
                    {
                        songs[id] = songs[id] with { File = entryName };
                        songBytes += copied;
                    }
                }

                foreach (var (coverId, entryName) in pictureFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AddFile(zip, entryName, _covers.GetPath(coverId), ref done, total, progress, cancellationToken);
                }

                package = package with { Songs = songs };
                counts = new PackageCounts
                {
                    Songs = songs.Count,
                    SongFiles = songs.Count(s => s.File is not null),
                    SongBytes = songBytes,
                    Playlists = package.Playlists.Count,
                    LikedSongs = package.Likes.Count,
                    LikedAlbums = package.AlbumLikes.Count,
                    Pictures = package.Pictures.Count,
                    Plays = package.Plays.Count,
                    KeptDuplicates = package.KeptDuplicates.Count,
                    SongSounds = package.SongSounds.Count,
                };
                AddJson(zip, LibraryPackage.LibraryEntry, package);
                AddJson(zip, LibraryPackage.ManifestEntry, new PackageManifest
                {
                    Created = DateTime.UtcNow,
                    CreatedBy = $"Ambertune {typeof(LibraryBackup).Assembly.GetName().Version?.ToString(3)}",
                    LibraryId = _database.LibraryId,
                    AudioHashVersion = AudioHash.Version,
                    Counts = counts,
                });
            }

            File.Move(partial, path, overwrite: true);
            var result = new BackupResult(path, new FileInfo(path).Length, counts);
            Log.Info($"Backed up the library to '{path}' ({result.Bytes:N0} bytes, {result.Counts.SongFiles} song files).");
            return result;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    // Copies a file into the zip (stored as it is: songs and pictures are compressed already). Returns its size, or -1
    // when the file can't be read (it's left out).
    private static long AddFile(ZipArchive zip, string entryName, string file, ref long done, long total,
        IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        FileStream input;
        try
        {
            input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, CopyBuffer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Backup: couldn't read '{file}'; it's left out.", ex);
            return -1;
        }

        using (input)
        {
            var entry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
            entry.LastWriteTime = File.GetLastWriteTime(file);
            using var output = entry.Open();
            var buffer = new byte[CopyBuffer];
            long copied = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
                copied += read;
                done += read;
                progress?.Report(new BackupProgress(done, total, Path.GetFileName(file)));
            }

            return copied;
        }
    }

    private static void AddJson<T>(ZipArchive zip, string entryName, T value)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var output = entry.Open();
        JsonSerializer.Serialize(output, value, LibraryPackage.Json);
    }

    private static ZipArchive OpenPackage(string path)
    {
        try
        {
            return ZipFile.OpenRead(path);
        }
        catch (InvalidDataException ex)
        {
            throw new BackupException("This file isn't an Ambertune backup (or it's damaged).", ex);
        }
    }

    private static PackageManifest ReadManifest(ZipArchive zip)
    {
        var manifest = ReadJson<PackageManifest>(zip, LibraryPackage.ManifestEntry, maxBytes: 1024 * 1024);
        if (manifest.Format != LibraryPackage.FormatName)
        {
            throw new BackupException("This file isn't an Ambertune backup.");
        }

        if (manifest.Version > LibraryPackage.FormatVersion)
        {
            throw new BackupException("This backup was made by a newer version of Ambertune. Update Ambertune to restore it.");
        }

        return manifest;
    }

    private static T ReadJson<T>(ZipArchive zip, string entryName, long maxBytes)
    {
        var entry = zip.GetEntry(entryName) ?? throw new BackupException("This file isn't an Ambertune backup (or it's damaged).");
        if (entry.Length > maxBytes)
        {
            throw new BackupException("This backup is damaged (a part of it is far too big).");
        }

        try
        {
            using var input = entry.Open();
            return JsonSerializer.Deserialize<T>(input, LibraryPackage.Json) ?? throw new BackupException("This backup is damaged.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        {
            throw new BackupException("This backup is damaged and can't be read.", ex);
        }
    }

    private static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Couldn't delete '{path}'.", ex);
        }
    }
}
