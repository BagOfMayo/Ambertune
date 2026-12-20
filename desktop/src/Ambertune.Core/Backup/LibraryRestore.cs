using System.IO.Compression;
using Microsoft.Data.Sqlite;
using Ambertune.Core.Data;
using Ambertune.Core.Import;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Backup;

/// <summary>What to bring back from a backup, and how.</summary>
public sealed record RestoreOptions
{
    public bool Playlists { get; init; } = true;

    public bool Likes { get; init; } = true;

    /// <summary>Album, artist, genre and year pictures (playlist covers come with the playlists).</summary>
    public bool Pictures { get; init; } = true;

    public bool Plays { get; init; } = true;

    /// <summary>Songs' own sound settings (the equalizer and mono saved for a single song).</summary>
    public bool SongSounds { get; init; } = true;

    /// <summary>
    /// Liked albums (with <see cref="Likes"/>) and album pictures (with <see cref="Pictures"/>). Off: what's here about
    /// albums stays as it is, also through a replace (sending from a phone can leave albums out).
    /// </summary>
    public bool Albums { get; init; } = true;

    /// <summary>Liked songs (with <see cref="Likes"/>; off: only albums' likes).</summary>
    public bool LikedSongs { get; init; } = true;

    /// <summary>Artist, genre and year pictures (with <see cref="Pictures"/>; off: only album pictures).</summary>
    public bool OtherPictures { get; init; } = true;

    internal bool Wants(ArtworkKind kind) => kind == ArtworkKind.Album ? Albums : OtherPictures;

    /// <summary>Copy the song files in the backup that aren't in the music folder (songs are never deleted).</summary>
    public bool Songs { get; init; } = true;

    /// <summary>
    /// Make the chosen parts exactly as in the backup (what's there now goes) instead of adding to them. The library as it
    /// was is backed up first, into <see cref="SafetyFolder"/>.
    /// </summary>
    public bool Replace { get; init; }

    /// <summary>Where the library as it was is backed up before a replace (the data folder's Backups folder).</summary>
    public string? SafetyFolder { get; init; }

    internal bool AnyData => Playlists || Likes || Pictures || Plays || SongSounds;
}

/// <summary>What a restore brought back.</summary>
public sealed record RestoreResult
{
    /// <summary>Playlists added (in "replace": all of the backup's).</summary>
    public int Playlists { get; init; }

    /// <summary>Playlists that were there already and got the backup's songs they were missing ("add" only).</summary>
    public int PlaylistsMerged { get; init; }

    public int LikedSongs { get; init; }

    public int LikedAlbums { get; init; }

    public int Pictures { get; init; }

    public int Plays { get; init; }

    /// <summary>Songs that got their own sound settings (equalizer, mono) from the backup.</summary>
    public int SongSounds { get; init; }

    /// <summary>Song files copied from the backup into the music folder.</summary>
    public int SongsCopied { get; init; }

    /// <summary>Songs the restored playlists, likes or plays point at that aren't in the music folder (they wait for the file).</summary>
    public int SongsMissing { get; init; }

    /// <summary>The backup of the library as it was before a replace (restore it to go back).</summary>
    public string? SafetyBackup { get; init; }
}

/// <summary>A stage of a restore that isn't copying files (for the progress text).</summary>
public enum RestoreStage
{
    WaitingForScan,
    SavingCurrent,
    CopyingSongs,
    Finishing,
}

public sealed partial class LibraryBackup
{
    private const long MaxLibraryJsonBytes = 1024L * 1024 * 1024;
    private const int SafetyBackupsKept = 5;

    /// <summary>
    /// Restores from a backup file. Songs are found in the music folder by their place in it, or else (moved or
    /// renamed) by their audio fingerprint; missing ones are copied from the backup when it has them and
    /// <see cref="RestoreOptions.Songs"/> is on. Playlists, likes and plays of songs that are still missing point at
    /// where the song should be, and come to life when it's there (as they always do). Afterwards the caller reloads
    /// what it shows (playlists, likes, pictures, plays). What's kept about hidden songs stays, also through a replace:
    /// backups never have it.
    /// Throws <see cref="BackupException"/> for a file it can't use.
    /// </summary>
    public async Task<RestoreResult> RestoreAsync(string path, RestoreOptions options, IProgress<BackupProgress>? progress = null,
        IProgress<RestoreStage>? stage = null, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? songFiles = null)
    {
        // songFiles: song files that came separately (from a phone), by their place in the package ("Artist/Song.mp3").
        if (_library.RootFolder is not { } root)
        {
            throw new BackupException("Choose your music folder first: the songs in the backup are looked for there.");
        }

        if (_library.IsScanning)
        {
            stage?.Report(RestoreStage.WaitingForScan); // songs the scan hasn't reached yet would look missing
            while (_library.IsScanning)
            {
                await Task.Delay(200, cancellationToken);
            }
        }

        var (manifest, package) = await Task.Run(() =>
        {
            using var zip = OpenPackage(path);
            return (ReadManifest(zip), ReadJson<PackageLibrary>(zip, LibraryPackage.LibraryEntry, MaxLibraryJsonBytes));
        }, cancellationToken);

        string? safety = null;
        if (options.Replace && options.AnyData)
        {
            stage?.Report(RestoreStage.SavingCurrent);
            var folder = options.SafetyFolder ?? throw new ArgumentException("A replace needs a folder for the backup of the library as it is.");
            safety = SongFiles.FreePath(folder, $"Before restore {DateTime.Now:yyyy-MM-dd HH-mm-ss}", LibraryPackage.Extension); // never over an earlier one
            await CreateAsync(safety, includeSongs: false, cancellationToken: cancellationToken);
            PruneSafetyBackups(folder);
        }

        // Where each song is on this PC: its place in the music folder, or the same audio somewhere else in it.
        var byHash = await Task.Run(() => _tracks.GetAudioHashes()
            .GroupBy(h => h.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(h => h.Key).ToList(), StringComparer.Ordinal), cancellationToken);
        var sameRules = manifest.AudioHashVersion == AudioHash.Version;
        var targets = new Dictionary<int, string>();
        var toCopy = new List<(PackageSong Song, string Target)>();
        foreach (var song in package.Songs.DistinctBy(s => s.Id))
        {
            if (LibraryPackage.ToLocalPath(song.Path, root) is not { } local || !AudioFormats.IsSupported(local))
            {
                continue; // not a safe place, or not a song: left out
            }

            if (_library.FindTrack(local) is { } track)
            {
                targets[song.Id] = track.FilePath;
            }
            else if (sameRules && song.AudioHash is { } hash && byHash.TryGetValue(hash, out var paths)
                     && paths.Select(_library.FindTrack).FirstOrDefault(t => t is not null) is { } moved)
            {
                targets[song.Id] = moved.FilePath;
            }
            else
            {
                targets[song.Id] = local;
                if (options.Songs && (song.File is not null || songFiles?.ContainsKey(song.Path) == true) && !Path.IsPathFullyQualified(song.Path))
                {
                    toCopy.Add((song, local));
                }
            }
        }

        // Song files that aren't here, from the backup into the music folder; then into the library.
        var copied = new List<(int Song, string Path)>();
        if (toCopy.Count > 0)
        {
            stage?.Report(RestoreStage.CopyingSongs);
            copied = await Task.Run(() => CopySongs(path, toCopy, songFiles, progress, cancellationToken), cancellationToken);
            foreach (var (song, file) in copied)
            {
                targets[song] = file;
            }

            var fresh = copied.Where(c => _library.FindTrack(c.Path) is null).Select(c => c.Path).ToList();
            var scanned = await Task.Run(() => ReadNewSongs(fresh), CancellationToken.None);
            if (scanned.Count > 0)
            {
                _library.ApplyScanned(scanned);
            }
        }

        stage?.Report(RestoreStage.Finishing);
        cancellationToken.ThrowIfCancellationRequested(); // from here on it runs to the end: all or nothing
        var pictures = await Task.Run(() => ImportPictures(path, package, options), CancellationToken.None);
        var hidden = Hidden();
        var (counts, added) = await Task.Run(() => ApplyToDatabase(package, targets, pictures, options, hidden), CancellationToken.None);

        // When each song was added (the earlier of the two), in the library shown too.
        var updated = new List<Track>();
        foreach (var (file, ticks) in added)
        {
            if (_library.FindTrack(file) is { } track && track.DateAddedUtcTicks > ticks)
            {
                track.DateAddedUtcTicks = ticks;
                updated.Add(track);
            }
        }

        _library.NotifyUpdated(updated);

        var referenced = new HashSet<int>();
        if (options.Playlists)
        {
            referenced.UnionWith(package.Playlists.SelectMany(p => p.Songs));
        }

        if (options.Likes && options.LikedSongs)
        {
            referenced.UnionWith(package.Likes.Select(l => l.Song));
        }

        if (options.Plays)
        {
            referenced.UnionWith(package.Plays.Select(p => p.Song));
            referenced.UnionWith(package.ShortListens.Select(s => s.Song));
        }

        if (options.SongSounds)
        {
            referenced.UnionWith(package.SongSounds.Select(s => s.Song));
        }

        var result = counts with
        {
            SongsCopied = copied.Count,
            SongsMissing = referenced.Count(id => targets.TryGetValue(id, out var target) && _library.FindTrack(target) is null
                                                  && !_library.IsHidden(target)),
            SafetyBackup = safety,
        };
        Log.Info($"Restored from '{path}' ({(options.Replace ? "replace" : "add")}): {result}");
        return result;
    }

    // Background thread: copies song files out of the backup. A file already at the place with the same size counts as
    // the song; a different file there makes it "Name (2)". Returns where each song went.
    private static List<(int Song, string Path)> CopySongs(string path, List<(PackageSong Song, string Target)> songs,
        IReadOnlyDictionary<string, string>? songFiles, IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        using var zip = OpenPackage(path);
        var entries = new List<(PackageSong Song, string Target, SongSource Entry)>();
        foreach (var (song, target) in songs)
        {
            if (songFiles?.GetValueOrDefault(song.Path) is { } file && File.Exists(file))
            {
                entries.Add((song, target, new SongSource(null, file)));
            }
            else if (song.File is { } name && name.StartsWith(LibraryPackage.MusicFolder, StringComparison.Ordinal) && zip.GetEntry(name) is { } entry)
            {
                entries.Add((song, target, new SongSource(entry, null)));
            }
        }

        var total = entries.Sum(e => e.Entry!.Length);
        long done = 0;
        var placed = new List<(int, string)>();
        foreach (var (song, target, entry) in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = Path.GetDirectoryName(target)!;
            var destination = target;
            if (File.Exists(target))
            {
                if (new FileInfo(target).Length == entry!.Length)
                {
                    placed.Add((song.Id, target)); // it's there already (the library just didn't have it yet)
                    done += entry.Length;
                    continue;
                }

                destination = SongFiles.FreePath(folder, Path.GetFileNameWithoutExtension(target), Path.GetExtension(target));
            }

            progress?.Report(new BackupProgress(done, total, Path.GetFileName(target)));
            Directory.CreateDirectory(folder);
            var temp = Path.Combine(folder, $".{Guid.NewGuid():N}.ambertune-restore");
            try
            {
                using (var input = entry.Open())
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBuffer))
                {
                    var buffer = new byte[CopyBuffer];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.Write(buffer, 0, read);
                        done += read;
                        progress?.Report(new BackupProgress(done, total, Path.GetFileName(target)));
                    }
                }

                File.SetLastWriteTime(temp, entry.LastWriteTime);
                File.Move(temp, destination);
                placed.Add((song.Id, destination));
            }
            catch (InvalidDataException ex)
            {
                TryDelete(temp);
                Log.Warn($"Restore: the backup's copy of '{song.Path}' is damaged; it's left out.", ex);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }
        }

        return placed;
    }

    // A song file to copy: out of the package, or a file of its own (sent from a phone).
    private sealed record SongSource(System.IO.Compression.ZipArchiveEntry? Entry, string? File)
    {
        public long Length => Entry?.Length ?? new FileInfo(File!).Length;

        public DateTime LastWriteTime => Entry?.LastWriteTime.LocalDateTime ?? System.IO.File.GetLastWriteTime(File!);

        public Stream Open() => Entry?.Open() ?? new FileStream(File!, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
    }

    private List<Track> ReadNewSongs(List<string> paths)
    {
        var tracks = new List<Track>();
        foreach (var file in paths)
        {
            try
            {
                tracks.Add(_scanner.ReadTrack(new FileInfo(file), protectCover: true));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Restore: couldn't read the copied song '{file}'.", ex);
            }
        }

        _tracks.Upsert(tracks);
        return tracks;
    }

    // Background thread: the backup's pictures (album, artist, genre, year; playlist covers) into the cover store.
    // Returns entry name → cover id.
    private Dictionary<string, string> ImportPictures(string path, PackageLibrary package, RestoreOptions options)
    {
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        if (options.Pictures)
        {
            wanted.UnionWith(package.Pictures.Where(p => options.Wants(p.Kind == nameof(ArtworkKind.Album) ? ArtworkKind.Album : ArtworkKind.Artist)).Select(p => p.File));
        }

        if (options.Playlists)
        {
            wanted.UnionWith(package.Playlists.Select(p => p.Cover).OfType<string>());
        }

        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        if (wanted.Count == 0)
        {
            return ids;
        }

        using var zip = OpenPackage(path);
        foreach (var name in wanted)
        {
            if (!name.StartsWith(LibraryPackage.PicturesFolder, StringComparison.Ordinal) || zip.GetEntry(name) is not { } entry
                || entry.Length is 0 or > MaxPictureBytes)
            {
                continue;
            }

            try
            {
                using var input = entry.Open();
                using var memory = new MemoryStream((int)entry.Length);
                input.CopyTo(memory);
                ids[name] = _covers.Save(memory.ToArray());
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                Log.Warn($"Restore: couldn't take in the picture '{name}'.", ex);
            }
        }

        return ids;
    }

    // Deletes the rows whose key (from keySql) keep() doesn't want kept, one by one (deleteSql takes $key).
    private static void DeleteKeysExcept(SqliteConnection connection, SqliteTransaction transaction, string keySql, string deleteSql,
        Func<string, bool> keep)
    {
        var keys = new List<string>();
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = keySql;
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                keys.Add(reader.GetString(0));
            }
        }

        using var delete = connection.CreateCommand();
        delete.Transaction = transaction;
        delete.CommandText = deleteSql;
        var parameter = delete.Parameters.Add("$key", SqliteType.Text);
        foreach (var key in keys.Where(k => !keep(k)))
        {
            parameter.Value = key;
            delete.ExecuteNonQuery();
        }
    }

    // Background thread: the restored data into the library database, in one transaction. Returns the counts, and when
    // each song was added (path → time) for the songs found here.
    private (RestoreResult Counts, List<(string Path, long Ticks)> Added) ApplyToDatabase(PackageLibrary package,
        Dictionary<int, string> targets, Dictionary<string, string> pictures, RestoreOptions options, HiddenSnapshot hidden)
    {
        string? Target(int song) => targets.GetValueOrDefault(song);
        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        SqliteCommand Command(string sql)
        {
            var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command;
        }

        // A playlist that's here and in the backup (the same uid) keeps its id here through a replace, so a playlist
        // that's open stays open; and it keeps its hidden songs (at the end), which a backup never has.
        var localIds = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var hiddenEntries = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (options.Replace)
        {
            // What's kept about hidden songs stays (their likes, plays and sound settings, and the pictures and likes of
            // albums, artists, genres and years only they have).
            const string NotHidden = "lower(path) NOT IN (SELECT lower(path) FROM hidden_songs)";
            if (options.Playlists)
            {
                using (var select = Command("SELECT id, uid FROM playlists WHERE uid IS NOT NULL;"))
                using (var reader = select.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        localIds[reader.GetString(1)] = reader.GetInt64(0);
                    }
                }

                foreach (var (uid, id) in localIds)
                {
                    if (ReadEntries(connection, transaction, id).Where(hidden.Paths.Contains).ToList() is { Count: > 0 } kept)
                    {
                        hiddenEntries[uid] = kept;
                    }
                }

                LibraryDatabase.Execute(connection, "DELETE FROM playlists;", transaction); // entries go with them
            }

            if (options.Likes)
            {
                if (options.LikedSongs)
                {
                    LibraryDatabase.Execute(connection, $"DELETE FROM liked_songs WHERE {NotHidden};", transaction);
                }

                if (options.Albums)
                {
                    DeleteKeysExcept(connection, transaction, "SELECT group_key FROM liked_albums;", "DELETE FROM liked_albums WHERE group_key = $key;",
                        hidden.Groups.Albums.Contains);
                }
            }

            if (options.Pictures)
            {
                DeleteKeysExcept(connection, transaction, "SELECT kind || char(31) || group_key FROM artwork;",
                    "DELETE FROM artwork WHERE kind || char(31) || group_key = $key;",
                    key => key.Split('\u001F', 2) is [var kind, var groupKey] && Enum.TryParse<ArtworkKind>(kind, out var parsed)
                                && (IsHiddenGroup(parsed, groupKey, hidden.Groups) || !options.Wants(parsed)));
            }

            if (options.Plays)
            {
                LibraryDatabase.Execute(connection, $"DELETE FROM plays WHERE {NotHidden};", transaction);
                LibraryDatabase.Execute(connection, $"DELETE FROM short_listening WHERE {NotHidden};", transaction);
            }

            if (options.SongSounds)
            {
                LibraryDatabase.Execute(connection, $"DELETE FROM song_sound WHERE {NotHidden};", transaction);
            }
        }

        int playlists = 0, merged = 0, likedSongs = 0, likedAlbums = 0, artwork = 0, plays = 0, sounds = 0;
        var now = DateTime.UtcNow.Ticks;

        if (options.Playlists)
        {
            var existing = new List<(long Id, string? Uid, string Name, long? Liked, string? Cover, bool Smart)>();
            using (var select = Command("SELECT id, uid, name, liked_utc, cover_id, smart IS NOT NULL FROM playlists;"))
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    existing.Add((reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetInt64(5) != 0));
                }
            }

            // New playlists come after the ones here, in the backup's order.
            long nextOrder;
            using (var max = Command("SELECT COALESCE(MAX(sort_order) + 1, 0) FROM playlists;"))
            {
                nextOrder = Convert.ToInt64(max.ExecuteScalar());
            }

            // A playlist in both (by its id everywhere, or else by name) is merged, each one here at most once.
            var uids = existing.Select(e => e.Uid).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var merging = new HashSet<long>();
            foreach (var playlist in package.Playlists)
            {
                var smart = playlist.Smart;
                var paths = smart is not null ? [] : playlist.Songs.Select(Target).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var cover = playlist.Cover is { } file && pictures.TryGetValue(file, out var id) ? id : null;
                var name = PlaylistService.CleanName(playlist.Name ?? "");
                var match = existing.FirstOrDefault(e => !merging.Contains(e.Id) && playlist.Uid is not null
                                                         && string.Equals(e.Uid, playlist.Uid, StringComparison.OrdinalIgnoreCase));
                if (match.Id == 0)
                {
                    // By name only a playlist of the same kind (a smart one and one of chosen songs are different playlists).
                    match = existing.FirstOrDefault(e => !merging.Contains(e.Id) && e.Smart == (smart is not null)
                                                         && string.Equals(e.Name, name, StringComparison.CurrentCultureIgnoreCase));
                }

                if (match.Id != 0)
                {
                    merging.Add(match.Id);
                    // In both: it keeps its songs and gets the backup's ones it doesn't have (at the end). A smart one
                    // keeps its own rules.
                    if (!match.Smart && smart is null)
                    {
                        var current = ReadEntries(connection, transaction, match.Id);
                        var missing = paths.Where(p => !current.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
                        if (missing.Count > 0)
                        {
                            WriteEntries(connection, transaction, match.Id, [.. current, .. missing], now);
                        }
                    }

                    using var update = Command("UPDATE playlists SET liked_utc = COALESCE(liked_utc, $liked), cover_id = COALESCE(cover_id, $cover) WHERE id = $id;");
                    update.Parameters.AddWithValue("$liked", playlist.Liked is { } liked ? LibraryPackage.ToTicks(liked) : DBNull.Value);
                    update.Parameters.AddWithValue("$cover", (object?)cover ?? DBNull.Value);
                    update.Parameters.AddWithValue("$id", match.Id);
                    update.ExecuteNonQuery();
                    merged++;
                    continue;
                }

                var uid = playlist.Uid is { Length: > 0 } given && Guid.TryParse(given, out _) && uids.Add(given) ? given : NewUid(uids);
                using var insert = Command("""
                    INSERT INTO playlists (id, name, created_utc, modified_utc, liked_utc, cover_id, uid, sort_order, smart)
                    VALUES ($id, $name, $created, $modified, $liked, $cover, $uid, $order, $smart) RETURNING id;
                    """);
                insert.Parameters.AddWithValue("$id", localIds.TryGetValue(uid, out var localId) ? localId : DBNull.Value); // null: a new id
                insert.Parameters.AddWithValue("$name", name);
                insert.Parameters.AddWithValue("$created", LibraryPackage.ToTicks(playlist.Created));
                insert.Parameters.AddWithValue("$modified", LibraryPackage.ToTicks(playlist.Modified));
                insert.Parameters.AddWithValue("$liked", playlist.Liked is { } likedAt ? LibraryPackage.ToTicks(likedAt) : DBNull.Value);
                insert.Parameters.AddWithValue("$cover", (object?)cover ?? DBNull.Value);
                insert.Parameters.AddWithValue("$uid", uid);
                insert.Parameters.AddWithValue("$order", package.PlaylistsInOrder ? nextOrder++ : DBNull.Value); // none: by name
                insert.Parameters.AddWithValue("$smart", smart is null ? DBNull.Value : smart.ToJson());
                var newId = Convert.ToInt64(insert.ExecuteScalar());
                if (smart is null && hiddenEntries.TryGetValue(uid, out var hiddenHere))
                {
                    paths.AddRange(hiddenHere.Where(h => !paths.Contains(h, StringComparer.OrdinalIgnoreCase)));
                }

                WriteEntries(connection, transaction, newId, paths, touch: null);
                playlists++;
            }
        }

        if (options.Likes)
        {
            using var like = Command("INSERT INTO liked_songs (path, liked_utc) VALUES ($path, $when) ON CONFLICT(path) DO NOTHING;");
            var path = like.Parameters.Add("$path", SqliteType.Text);
            var when = like.Parameters.Add("$when", SqliteType.Integer);
            foreach (var entry in options.LikedSongs ? package.Likes : [])
            {
                if (Target(entry.Song) is { } target)
                {
                    path.Value = target;
                    when.Value = LibraryPackage.ToTicks(entry.Liked);
                    likedSongs += like.ExecuteNonQuery();
                }
            }

            using var album = Command("INSERT INTO liked_albums (group_key, liked_utc) VALUES ($key, $when) ON CONFLICT(group_key) DO NOTHING;");
            var key = album.Parameters.Add("$key", SqliteType.Text);
            var albumWhen = album.Parameters.Add("$when", SqliteType.Integer);
            foreach (var entry in package.AlbumLikes.Where(a => options.Albums && !string.IsNullOrEmpty(a.Key)))
            {
                key.Value = entry.Key;
                albumWhen.Value = LibraryPackage.ToTicks(entry.Liked);
                likedAlbums += album.ExecuteNonQuery();
            }
        }

        if (options.Pictures)
        {
            using var picture = Command("""
                INSERT INTO artwork (kind, group_key, cover_id, unused_since) VALUES ($kind, $key, $cover, NULL)
                ON CONFLICT(kind, group_key) DO NOTHING;
                """);
            var kind = picture.Parameters.Add("$kind", SqliteType.Text);
            var key = picture.Parameters.Add("$key", SqliteType.Text);
            var cover = picture.Parameters.Add("$cover", SqliteType.Text);
            foreach (var entry in package.Pictures)
            {
                if (Enum.TryParse<ArtworkKind>(entry.Kind, ignoreCase: false, out var parsed) && Enum.IsDefined(parsed)
                    && options.Wants(parsed) && !string.IsNullOrEmpty(entry.Key) && pictures.TryGetValue(entry.File, out var id))
                {
                    kind.Value = parsed.ToString();
                    key.Value = entry.Key;
                    cover.Value = id;
                    artwork += picture.ExecuteNonQuery();
                }
            }
        }

        if (options.Plays)
        {
            var have = new HashSet<(string, long)>();
            using (var select = Command("SELECT path, played_utc FROM plays;"))
            using (var reader = select.ExecuteReader())
            {
                while (reader.Read())
                {
                    have.Add((reader.GetString(0).ToLowerInvariant(), reader.GetInt64(1)));
                }
            }

            using var play = Command("INSERT INTO plays (path, played_utc, listened_ms) VALUES ($path, $when, $listened);");
            var path = play.Parameters.Add("$path", SqliteType.Text);
            var when = play.Parameters.Add("$when", SqliteType.Integer);
            var listened = play.Parameters.Add("$listened", SqliteType.Integer);
            foreach (var entry in package.Plays)
            {
                var ticks = LibraryPackage.ToTicks(entry.Played);
                if (Target(entry.Song) is { } target && have.Add((target.ToLowerInvariant(), ticks)))
                {
                    path.Value = target;
                    when.Value = ticks;
                    listened.Value = Math.Max(0, entry.ListenedMs);
                    plays += play.ExecuteNonQuery();
                }
            }

            // Short listening: per song and day; restoring the same backup twice doesn't add it up twice.
            using var listen = Command("""
                INSERT INTO short_listening (path, day_utc, listened_ms) VALUES ($path, $day, $listened)
                    ON CONFLICT(path, day_utc) DO UPDATE SET listened_ms = MAX(listened_ms, excluded.listened_ms);
                """);
            var listenPath = listen.Parameters.Add("$path", SqliteType.Text);
            var day = listen.Parameters.Add("$day", SqliteType.Integer);
            var listenMs = listen.Parameters.Add("$listened", SqliteType.Integer);
            foreach (var entry in package.ShortListens)
            {
                if (entry.ListenedMs > 0 && Target(entry.Song) is { } target)
                {
                    listenPath.Value = target;
                    day.Value = LibraryPackage.ToTicks(entry.Day);
                    listenMs.Value = entry.ListenedMs;
                    listen.ExecuteNonQuery();
                }
            }
        }

        // Groups of copies kept whole in the duplicate finder: by their files here.
        using (var kept = Command("INSERT INTO kept_duplicates (signature, kept_utc) VALUES ($signature, $when) ON CONFLICT(signature) DO NOTHING;"))
        {
            var signature = kept.Parameters.Add("$signature", SqliteType.Text);
            var when = kept.Parameters.Add("$when", SqliteType.Integer);
            foreach (var group in package.KeptDuplicates)
            {
                var files = group.Songs.Select(Target).ToList();
                if (files.Count > 1 && files.All(f => f is not null))
                {
                    signature.Value = string.Join("\n", files.Select(f => f!.ToLowerInvariant()).Order(StringComparer.Ordinal));
                    when.Value = LibraryPackage.ToTicks(group.Kept);
                    kept.ExecuteNonQuery();
                }
            }
        }

        // Songs' own sound settings; a song here that has its own keeps them ("add").
        if (options.SongSounds)
        {
            using var sound = Command("""
                INSERT INTO song_sound (path, equalizer_on, gains, mono, saved_utc) VALUES ($path, $on, $gains, $mono, $now)
                ON CONFLICT(path) DO NOTHING;
                """);
            var path = sound.Parameters.Add("$path", SqliteType.Text);
            var on = sound.Parameters.Add("$on", SqliteType.Integer);
            var gains = sound.Parameters.Add("$gains", SqliteType.Text);
            var mono = sound.Parameters.Add("$mono", SqliteType.Integer);
            sound.Parameters.AddWithValue("$now", now);
            foreach (var entry in package.SongSounds)
            {
                if (Target(entry.Song) is { } target)
                {
                    var settings = new Playback.SoundSettings(entry.EqualizerOn, entry.Gains ?? [], entry.Mono);
                    path.Value = target;
                    on.Value = settings.EqualizerOn ? 1 : 0;
                    gains.Value = SongSoundRepository.FormatGains(settings);
                    mono.Value = settings.Mono ? 1 : 0;
                    sounds += sound.ExecuteNonQuery();
                }
            }
        }

        // When each song was added: the earlier of the two.
        var added = new List<(string, long)>();
        using (var date = Command("UPDATE tracks SET date_added = $when WHERE path = $path AND date_added > $when;"))
        {
            var path = date.Parameters.Add("$path", SqliteType.Text);
            var when = date.Parameters.Add("$when", SqliteType.Integer);
            foreach (var song in package.Songs)
            {
                if (song.Added is { } at && Target(song.Id) is { } target)
                {
                    path.Value = target;
                    when.Value = LibraryPackage.ToTicks(at);
                    if (date.ExecuteNonQuery() > 0)
                    {
                        added.Add((target, LibraryPackage.ToTicks(at)));
                    }
                }
            }
        }

        transaction.Commit();
        return (new RestoreResult
        {
            Playlists = playlists,
            PlaylistsMerged = merged,
            LikedSongs = likedSongs,
            LikedAlbums = likedAlbums,
            Pictures = artwork,
            Plays = plays,
            SongSounds = sounds,
        }, added);
    }

    private static List<string> ReadEntries(SqliteConnection connection, SqliteTransaction transaction, long playlistId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT path FROM playlist_entries WHERE playlist_id = $id ORDER BY position;";
        command.Parameters.AddWithValue("$id", playlistId);
        using var reader = command.ExecuteReader();
        var paths = new List<string>();
        while (reader.Read())
        {
            paths.Add(reader.GetString(0));
        }

        return paths;
    }

    private static void WriteEntries(SqliteConnection connection, SqliteTransaction transaction, long playlistId, IReadOnlyList<string> paths, long? touch)
    {
        LibraryDatabase.Execute(connection, $"DELETE FROM playlist_entries WHERE playlist_id = {playlistId};", transaction);
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO playlist_entries (playlist_id, position, path) VALUES ($id, $position, $path);";
        insert.Parameters.AddWithValue("$id", playlistId);
        var position = insert.Parameters.Add("$position", SqliteType.Integer);
        var path = insert.Parameters.Add("$path", SqliteType.Text);
        for (var i = 0; i < paths.Count; i++)
        {
            position.Value = i;
            path.Value = paths[i];
            insert.ExecuteNonQuery();
        }

        if (touch is { } ticks)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = "UPDATE playlists SET modified_utc = $now WHERE id = $id;";
            update.Parameters.AddWithValue("$now", ticks);
            update.Parameters.AddWithValue("$id", playlistId);
            update.ExecuteNonQuery();
        }
    }

    private static string NewUid(HashSet<string> taken)
    {
        string uid;
        do
        {
            uid = Guid.NewGuid().ToString();
        }
        while (!taken.Add(uid));

        return uid;
    }

    // Only the newest few "Before restore" backups are kept.
    private static void PruneSafetyBackups(string folder)
    {
        try
        {
            var backups = new DirectoryInfo(folder);
            foreach (var old in backups.GetFiles($"Before restore *{LibraryPackage.Extension}")
                         .OrderByDescending(f => f.LastWriteTimeUtc).Skip(SafetyBackupsKept))
            {
                TryDelete(old.FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("Couldn't tidy up the backups made before restoring.", ex);
        }
    }
}
