using Microsoft.Data.Sqlite;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Data;

/// <summary>A song's cover ids and file state, saved after its cover changed.</summary>
public sealed record CoverState(string Path, long FileSize, long ModifiedUtcTicks, string? EmbeddedCoverId, string? CustomCoverId)
{
    public static CoverState Of(Track track) =>
        new(track.FilePath, track.FileSize, track.ModifiedUtcTicks, track.EmbeddedCoverId, track.CustomCoverId);
}

/// <summary>A song waiting for its audio fingerprint: its path and the file state the library knows.</summary>
public sealed record AudioHashWork(string Path, long FileSize, long ModifiedUtcTicks);

/// <summary>An MP3 song whose length is checked: its file as the library knows it, and the length stored.</summary>
public sealed record LengthWork(string Path, long FileSize, long ModifiedUtcTicks, TimeSpan Duration);

/// <summary>Reads and writes <see cref="Track"/> rows. Safe to call from background threads.</summary>
public sealed class TrackRepository
{
    private const string Columns =
        "id, path, file_size, modified_utc, title, artist, album, album_artist, track_number, disc_number, " +
        "year, genre, duration_ms, embedded_cover, custom_cover, date_added, loudness, peak, rating";

    // Moves a song's row from $old to $new with everything else the library keeps by a file's path: a cover or song info
    // waiting for the file, its like, plays, places in playlists and hidden mark. What an older file of the new name left
    // goes. (A song's own sound settings are moved by SongSoundService.)
    private const string MovePathSql = """
        DELETE FROM tracks WHERE path = $new AND id <> COALESCE((SELECT id FROM tracks WHERE path = $old), -1);
        UPDATE tracks SET path = $new WHERE path = $old;
        DELETE FROM pending_cover_writes WHERE path = $new AND path <> $old;
        UPDATE pending_cover_writes SET path = $new WHERE path = $old;
        DELETE FROM pending_tag_writes WHERE path = $new AND path <> $old;
        UPDATE pending_tag_writes SET path = $new WHERE path = $old;
        DELETE FROM liked_songs WHERE path = $new AND path <> $old;
        UPDATE liked_songs SET path = $new WHERE path = $old;
        UPDATE plays SET path = $new WHERE path = $old;
        INSERT INTO short_listening (path, day_utc, listened_ms)
            SELECT $new, day_utc, listened_ms FROM short_listening WHERE path = $old AND $new <> $old COLLATE NOCASE
            ON CONFLICT(path, day_utc) DO UPDATE SET listened_ms = listened_ms + excluded.listened_ms;
        DELETE FROM short_listening WHERE path = $old AND $new <> $old COLLATE NOCASE;
        UPDATE short_listening SET path = $new WHERE path = $old;
        UPDATE playlist_entries SET path = $new WHERE path = $old COLLATE NOCASE;
        DELETE FROM hidden_songs WHERE path = $new AND path <> $old;
        UPDATE hidden_songs SET path = $new WHERE path = $old;
        """;

    private readonly LibraryDatabase _database;

    public TrackRepository(LibraryDatabase database) => _database = database;

    public List<Track> GetAll()
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM tracks;";
        using var reader = command.ExecuteReader();
        var tracks = new List<Track>();
        while (reader.Read())
        {
            tracks.Add(ReadTrack(reader));
        }

        return tracks;
    }

    /// <summary>
    /// Inserts new tracks or updates existing ones (matched by path) in one transaction.
    /// Fills in <see cref="Track.Id"/>, keeps the original date added and returns a cover still waiting to be written.
    /// </summary>
    public void Upsert(IReadOnlyCollection<Track> tracks)
    {
        if (tracks.Count == 0)
        {
            return;
        }

        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO tracks (path, file_size, modified_utc, title, artist, album, album_artist, track_number,
                                disc_number, year, genre, duration_ms, embedded_cover, date_added, loudness, peak, rating)
            VALUES ($path, $size, $modified, $title, $artist, $album, $albumArtist, $trackNumber,
                    $discNumber, $year, $genre, $duration, $cover, $added, $loudness, $peak, $rating)
            ON CONFLICT(path) DO UPDATE SET
                -- The audio fingerprint stays only while the file is the same; it's worked out again otherwise.
                audio_hash = CASE WHEN excluded.file_size = file_size AND excluded.modified_utc = modified_utc
                                  THEN audio_hash END,
                file_size = excluded.file_size,
                modified_utc = excluded.modified_utc,
                title = excluded.title,
                artist = excluded.artist,
                album = excluded.album,
                album_artist = excluded.album_artist,
                track_number = excluded.track_number,
                disc_number = excluded.disc_number,
                year = excluded.year,
                genre = excluded.genre,
                rating = excluded.rating,
                embedded_cover = excluded.embedded_cover,
                -- A measured loudness survives tag edits; it's dropped when the sound itself changed (another length).
                loudness = CASE WHEN excluded.loudness IS NOT NULL THEN excluded.loudness
                                WHEN ABS(excluded.duration_ms - duration_ms) > 1000 THEN NULL ELSE loudness END,
                peak = CASE WHEN excluded.loudness IS NOT NULL THEN excluded.peak
                            WHEN ABS(excluded.duration_ms - duration_ms) > 1000 THEN NULL ELSE peak END,
                duration_ms = excluded.duration_ms
            RETURNING id, date_added, custom_cover, loudness, peak;
            """;

        var path = command.Parameters.Add("$path", SqliteType.Text);
        var size = command.Parameters.Add("$size", SqliteType.Integer);
        var modified = command.Parameters.Add("$modified", SqliteType.Integer);
        var title = command.Parameters.Add("$title", SqliteType.Text);
        var artist = command.Parameters.Add("$artist", SqliteType.Text);
        var album = command.Parameters.Add("$album", SqliteType.Text);
        var albumArtist = command.Parameters.Add("$albumArtist", SqliteType.Text);
        var trackNumber = command.Parameters.Add("$trackNumber", SqliteType.Integer);
        var discNumber = command.Parameters.Add("$discNumber", SqliteType.Integer);
        var year = command.Parameters.Add("$year", SqliteType.Integer);
        var genre = command.Parameters.Add("$genre", SqliteType.Text);
        var duration = command.Parameters.Add("$duration", SqliteType.Integer);
        var cover = command.Parameters.Add("$cover", SqliteType.Text);
        var added = command.Parameters.Add("$added", SqliteType.Integer);
        var loudness = command.Parameters.Add("$loudness", SqliteType.Real);
        var peak = command.Parameters.Add("$peak", SqliteType.Real);
        var rating = command.Parameters.Add("$rating", SqliteType.Integer);

        foreach (var track in tracks)
        {
            path.Value = track.FilePath;
            size.Value = track.FileSize;
            modified.Value = track.ModifiedUtcTicks;
            title.Value = track.Title;
            artist.Value = track.Artist;
            album.Value = track.Album;
            albumArtist.Value = (object?)track.AlbumArtist ?? DBNull.Value;
            trackNumber.Value = track.TrackNumber;
            discNumber.Value = track.DiscNumber;
            year.Value = track.Year;
            genre.Value = (object?)track.Genre ?? DBNull.Value;
            rating.Value = track.Rating;
            duration.Value = (long)track.Duration.TotalMilliseconds;
            cover.Value = (object?)track.EmbeddedCoverId ?? DBNull.Value;
            added.Value = track.DateAddedUtcTicks;
            loudness.Value = (object?)track.Loudness ?? DBNull.Value;
            peak.Value = (object?)track.Peak ?? DBNull.Value;

            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                track.Id = reader.GetInt64(0);
                track.DateAddedUtcTicks = reader.GetInt64(1);
                track.CustomCoverId = reader.IsDBNull(2) ? null : reader.GetString(2);
                track.Loudness = reader.IsDBNull(3) ? null : reader.GetDouble(3);
                track.Peak = reader.IsDBNull(4) ? null : reader.GetDouble(4);
            }

        }

        transaction.Commit();
    }

    /// <summary>Saves a song's measured loudness (LUFS) and peak.</summary>
    public void SaveLoudness(string path, double lufs, double peak)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE tracks SET loudness = $loudness, peak = $peak WHERE path = $path;";
        command.Parameters.AddWithValue("$loudness", lufs);
        command.Parameters.AddWithValue("$peak", peak);
        command.Parameters.AddWithValue("$path", path);
        command.ExecuteNonQuery();
    }

    /// <summary>The library's MP3 songs, with their stored lengths (for checking the lengths once).</summary>
    public List<LengthWork> GetMp3Lengths()
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT path, file_size, modified_utc, duration_ms FROM tracks
            WHERE path LIKE '%.mp3' OR path LIKE '%.mp2' ORDER BY id;
            """;
        using var reader = command.ExecuteReader();
        var songs = new List<LengthWork>();
        while (reader.Read())
        {
            songs.Add(new LengthWork(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), TimeSpan.FromMilliseconds(reader.GetInt64(3))));
        }

        return songs;
    }

    /// <summary>Saves a song's measured length, if its file is still the one the library knows; false otherwise.</summary>
    public bool SaveDuration(string path, long fileSize, long modifiedUtcTicks, TimeSpan duration)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE tracks SET duration_ms = $duration
            WHERE path = $path AND file_size = $size AND modified_utc = $modified;
            """;
        command.Parameters.AddWithValue("$duration", (long)duration.TotalMilliseconds);
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$size", fileSize);
        command.Parameters.AddWithValue("$modified", modifiedUtcTicks);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>Songs without an audio fingerprint yet (new, or read again after their file changed).</summary>
    public List<AudioHashWork> GetWithoutAudioHash()
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, file_size, modified_utc FROM tracks WHERE audio_hash IS NULL ORDER BY id;";
        using var reader = command.ExecuteReader();
        var waiting = new List<AudioHashWork>();
        while (reader.Read())
        {
            waiting.Add(new AudioHashWork(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2)));
        }

        return waiting;
    }

    /// <summary>
    /// Stores a song's audio fingerprint (see <see cref="Library.AudioHash"/>), if the library still knows its file
    /// as it was when it was read (same size and time). Returns false when it doesn't.
    /// </summary>
    public bool SaveAudioHash(string path, long fileSize, long modifiedUtcTicks, string hash)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE tracks SET audio_hash = $hash
            WHERE path = $path AND file_size = $size AND modified_utc = $modified;
            """;
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$size", fileSize);
        command.Parameters.AddWithValue("$modified", modifiedUtcTicks);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>A song's audio fingerprint; null when it isn't worked out yet (or the song isn't in the library).</summary>
    public string? GetAudioHash(string path)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT audio_hash FROM tracks WHERE path = $path;";
        command.Parameters.AddWithValue("$path", path);
        return command.ExecuteScalar() as string;
    }

    /// <summary>
    /// Moves a song's row to the file's new path after a rename, with everything else kept by its path (a cover or song
    /// info waiting for the file, its like, plays, playlist places and hidden mark).
    /// </summary>
    public void RenamePath(string oldPath, string newPath)
    {
        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = MovePathSql;
        command.Parameters.AddWithValue("$old", oldPath);
        command.Parameters.AddWithValue("$new", newPath);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    /// <summary>
    /// Files a scan found renamed or moved outside Ambertune: each song still stored under its old name moves to the new
    /// one as in <see cref="RenamePath"/> (all in one transaction), then the files' info is stored. A song that isn't
    /// stored under its old name any more (Ambertune renamed it meanwhile) isn't moved again.
    /// </summary>
    public void FollowRenames(IReadOnlyList<RenamedFile> renamed)
    {
        if (renamed.Count == 0)
        {
            return;
        }

        using (var connection = _database.Open())
        using (var transaction = connection.BeginTransaction())
        {
            using var stored = connection.CreateCommand();
            stored.Transaction = transaction;
            stored.CommandText = "SELECT 1 FROM tracks WHERE path = $old;";
            var storedPath = stored.Parameters.Add("$old", SqliteType.Text);
            using var move = connection.CreateCommand();
            move.Transaction = transaction;
            move.CommandText = MovePathSql;
            var oldPath = move.Parameters.Add("$old", SqliteType.Text);
            var newPath = move.Parameters.Add("$new", SqliteType.Text);
            foreach (var file in renamed)
            {
                storedPath.Value = file.OldPath;
                if (stored.ExecuteScalar() is null)
                {
                    continue;
                }

                oldPath.Value = file.OldPath;
                newPath.Value = file.Track.FilePath;
                move.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        Upsert(renamed.Select(r => r.Track).ToList());
        foreach (var file in renamed)
        {
            if (file.AudioHash is { } hash)
            {
                SaveAudioHash(file.Track.FilePath, file.Track.FileSize, file.Track.ModifiedUtcTicks, hash);
            }
        }
    }

    /// <summary>Every song's audio fingerprint that is known so far: path → fingerprint.</summary>
    public Dictionary<string, string> GetAudioHashes()
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, audio_hash FROM tracks WHERE audio_hash IS NOT NULL;";
        using var reader = command.ExecuteReader();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            hashes[reader.GetString(0)] = reader.GetString(1);
        }

        return hashes;
    }

    /// <summary>How many songs have no fingerprint yet.</summary>
    public int CountWithoutAudioHash()
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM tracks WHERE audio_hash IS NULL;";
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Forgets files that were deleted on purpose (a duplicate removed): the song, and covers or song info still
    /// waiting to be written into it. Its like and plays are moved by their own services first.
    /// </summary>
    public void ForgetFiles(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM tracks WHERE path = $path;
            DELETE FROM pending_cover_writes WHERE path = $path;
            DELETE FROM pending_tag_writes WHERE path = $path;
            """;
        var path = command.Parameters.Add("$path", SqliteType.Text);
        foreach (var p in paths)
        {
            path.Value = p;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public void DeleteByPaths(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM tracks WHERE path = $path;";
        var path = command.Parameters.Add("$path", SqliteType.Text);
        foreach (var p in paths)
        {
            path.Value = p;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Sets or clears the cover shown for a song while its new cover waits to be written into the file.</summary>
    public void SetCustomCover(string path, string? coverId)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE tracks SET custom_cover = $cover WHERE path = $path;";
        command.Parameters.Add("$cover", SqliteType.Text).Value = (object?)coverId ?? DBNull.Value;
        command.Parameters.Add("$path", SqliteType.Text).Value = path;
        command.ExecuteNonQuery();
    }

    /// <summary>Sets or clears the cover shown for songs while a cover waits to be written into their files.</summary>
    public void SetCustomCover(IReadOnlyCollection<long> trackIds, string? coverId)
    {
        if (trackIds.Count == 0)
        {
            return;
        }

        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE tracks SET custom_cover = $cover WHERE id = $id;";
        command.Parameters.Add("$cover", SqliteType.Text).Value = (object?)coverId ?? DBNull.Value;
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        foreach (var trackId in trackIds)
        {
            id.Value = trackId;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>
    /// Saves cover changes made in place: both cover ids, and the file's new size and time after its tags were
    /// written (so the next scan doesn't read the file again).
    /// </summary>
    public void SaveCoverStates(IReadOnlyCollection<CoverState> states)
    {
        if (states.Count == 0)
        {
            return;
        }

        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE tracks
            SET file_size = $size, modified_utc = $modified, embedded_cover = $embedded, custom_cover = $custom
            WHERE path = $path;
            """;
        var path = command.Parameters.Add("$path", SqliteType.Text);
        var size = command.Parameters.Add("$size", SqliteType.Integer);
        var modified = command.Parameters.Add("$modified", SqliteType.Integer);
        var embedded = command.Parameters.Add("$embedded", SqliteType.Text);
        var custom = command.Parameters.Add("$custom", SqliteType.Text);
        foreach (var state in states)
        {
            path.Value = state.Path;
            size.Value = state.FileSize;
            modified.Value = state.ModifiedUtcTicks;
            embedded.Value = (object?)state.EmbeddedCoverId ?? DBNull.Value;
            custom.Value = (object?)state.CustomCoverId ?? DBNull.Value;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    private static Track ReadTrack(SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        FilePath = reader.GetString(1),
        FileSize = reader.GetInt64(2),
        ModifiedUtcTicks = reader.GetInt64(3),
        Title = reader.GetString(4),
        Artist = reader.GetString(5),
        Album = reader.GetString(6),
        AlbumArtist = reader.IsDBNull(7) ? null : reader.GetString(7),
        TrackNumber = reader.GetInt32(8),
        DiscNumber = reader.GetInt32(9),
        Year = reader.GetInt32(10),
        Genre = reader.IsDBNull(11) ? null : reader.GetString(11),
        Duration = TimeSpan.FromMilliseconds(reader.GetInt64(12)),
        EmbeddedCoverId = reader.IsDBNull(13) ? null : reader.GetString(13),
        CustomCoverId = reader.IsDBNull(14) ? null : reader.GetString(14),
        DateAddedUtcTicks = reader.GetInt64(15),
        Loudness = reader.IsDBNull(16) ? null : reader.GetDouble(16),
        Peak = reader.IsDBNull(17) ? null : reader.GetDouble(17),
        Rating = reader.IsDBNull(18) ? 0 : reader.GetInt32(18),
    };
}
