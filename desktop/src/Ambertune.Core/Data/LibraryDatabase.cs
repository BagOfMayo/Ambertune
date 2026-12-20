using Microsoft.Data.Sqlite;
using Ambertune.Core.Library;

namespace Ambertune.Core.Data;

/// <summary>
/// The SQLite file that caches the library so startup does not have to re-read every file's tags.
/// Schema changes are applied in <see cref="Migrate"/> using PRAGMA user_version.
/// </summary>
public sealed class LibraryDatabase
{
    private const int SchemaVersion = 20;
    private readonly string _connectionString;

    public LibraryDatabase(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = true,
        }.ToString();

        Migrate();
        LibraryId = GetInfo("library_id")!;
    }

    /// <summary>
    /// This library's own id (a GUID made once, when the library was created or upgraded to schema 11, and never
    /// changed), so another device can tell which library a copy came from.
    /// </summary>
    public string LibraryId { get; }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    internal static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        command.ExecuteNonQuery();
    }

    private void Migrate()
    {
        using var connection = Open();

        // WAL lets the UI read while a background scan writes.
        Execute(connection, "PRAGMA journal_mode = WAL;");

        using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(versionCommand.ExecuteScalar());
        if (version < SchemaVersion)
        {
            Upgrade(connection, version);
        }

        // Fingerprints made by other rules than this version's are worked out again (in the background).
        if (GetInfo(connection, "audio_hash_version") != AudioHash.Version.ToString())
        {
            using var transaction = connection.BeginTransaction();
            Execute(connection, "UPDATE tracks SET audio_hash = NULL WHERE audio_hash IS NOT NULL;", transaction);
            SetInfo(connection, "audio_hash_version", AudioHash.Version.ToString(), transaction);
            transaction.Commit();
        }
    }

    /// <summary>A value from the library_info table (library_id, audio_hash_version), or null.</summary>
    public string? GetInfo(string key)
    {
        using var connection = Open();
        return GetInfo(connection, key);
    }

    /// <summary>Stores a value in the library_info table.</summary>
    public void SetInfo(string key, string value)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        SetInfo(connection, key, value, transaction);
        transaction.Commit();
    }

    private static string? GetInfo(SqliteConnection connection, string key, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM library_info WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    private static void SetInfo(SqliteConnection connection, string key, string value, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO library_info (key, value) VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    // ALTER TABLE ... ADD COLUMN, unless the column is there already.
    private static void AddColumn(SqliteConnection connection, SqliteTransaction transaction, string table, string column, string type)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}';";
        if (Convert.ToInt64(command.ExecuteScalar()) == 0)
        {
            Execute(connection, $"ALTER TABLE {table} ADD COLUMN {column} {type};", transaction);
        }
    }

    private static void Upgrade(SqliteConnection connection, int version)
    {
        using var transaction = connection.BeginTransaction();
        if (version < 1)
        {
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS tracks (
                    id             INTEGER PRIMARY KEY AUTOINCREMENT,
                    path           TEXT    NOT NULL UNIQUE COLLATE NOCASE,
                    file_size      INTEGER NOT NULL,
                    modified_utc   INTEGER NOT NULL,
                    title          TEXT    NOT NULL,
                    artist         TEXT    NOT NULL,
                    album          TEXT    NOT NULL,
                    album_artist   TEXT,
                    track_number   INTEGER NOT NULL DEFAULT 0,
                    disc_number    INTEGER NOT NULL DEFAULT 0,
                    year           INTEGER NOT NULL DEFAULT 0,
                    genre          TEXT,
                    duration_ms    INTEGER NOT NULL DEFAULT 0,
                    embedded_cover TEXT,
                    custom_cover   TEXT,
                    date_added     INTEGER NOT NULL
                );
                """, transaction);
        }

        if (version < 2)
        {
            // Playlist entries point at file paths (not track ids), so playlists survive a file being missing for a
            // while or the music folder changing, and re-link when the file is back.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS playlists (
                    id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    name         TEXT    NOT NULL,
                    created_utc  INTEGER NOT NULL,
                    modified_utc INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS playlist_entries (
                    playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE,
                    position    INTEGER NOT NULL,
                    path        TEXT    NOT NULL,
                    PRIMARY KEY (playlist_id, position)
                );
                """, transaction);
        }

        if (version < 3)
        {
            // Covers waiting to be written into music files (for example the song that was playing at the time).
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS pending_cover_writes (
                    path     TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                    cover_id TEXT NOT NULL
                );
                """, transaction);
        }

        if (version < 4)
        {
            // An album's or an artist's own picture: shown instead of the songs' covers, never written to any file.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS artwork (
                    kind      TEXT NOT NULL,
                    group_key TEXT NOT NULL,
                    cover_id  TEXT NOT NULL,
                    PRIMARY KEY (kind, group_key)
                );
                """, transaction);
        }

        if (version < 5)
        {
            // Song info edits waiting for a file that was in use; and what the cover cleanup needs to remember:
            // since when a cover picture is unused, Ambertune-only covers of songs that left the library (restored if
            // the song comes back), and since when an album's or artist's picture has no album or artist to show on.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS pending_tag_writes (
                    path    TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                    changes TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS unused_covers (
                    cover_id  TEXT NOT NULL PRIMARY KEY,
                    since_utc INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS removed_track_covers (
                    path        TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                    cover_id    TEXT NOT NULL,
                    removed_utc INTEGER NOT NULL
                );
                ALTER TABLE artwork ADD COLUMN unused_since INTEGER;
                """, transaction);
        }

        if (version < 6)
        {
            // A song's cover now always lives in its file. Covers kept in Ambertune only are dropped (except ones still
            // waiting to be written into a file that was in use), and so is what was remembered for them.
            Execute(connection, """
                UPDATE tracks SET custom_cover = NULL
                WHERE custom_cover IS NOT NULL AND path NOT IN (SELECT path FROM pending_cover_writes);
                DROP TABLE IF EXISTS removed_track_covers;
                DROP TABLE IF EXISTS unused_covers;
                """, transaction);
        }

        if (version < 7)
        {
            // How loud each song is (LUFS) and its peak, for evening out the volume between songs.
            Execute(connection, """
                ALTER TABLE tracks ADD COLUMN loudness REAL;
                ALTER TABLE tracks ADD COLUMN peak REAL;
                """, transaction);
        }

        if (version < 8)
        {
            // Liked songs (by file path, like playlist entries, so a like survives the file being away for a while),
            // when a playlist was liked, and a playlist's own cover picture (kept in Ambertune only).
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS liked_songs (
                    path      TEXT    NOT NULL PRIMARY KEY COLLATE NOCASE,
                    liked_utc INTEGER NOT NULL
                );
                ALTER TABLE playlists ADD COLUMN liked_utc INTEGER;
                ALTER TABLE playlists ADD COLUMN cover_id TEXT;
                """, transaction);
        }

        if (version < 9)
        {
            // Liked albums, by album key (like album covers): the like waits while the album is away.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS liked_albums (
                    group_key TEXT    NOT NULL PRIMARY KEY,
                    liked_utc INTEGER NOT NULL
                );
                """, transaction);
        }

        if (version < 10)
        {
            // A blank artist is no longer filled in from the album artist, nor (in a file with a title tag) guessed
            // from the file name. Songs whose artist may have come from either are read again on the next scan
            // (only the cached file date changes; likes, loudness and the date added are kept).
            Execute(connection, """
                UPDATE tracks SET modified_utc = 0
                WHERE artist <> 'Unknown Artist'
                  AND ((album_artist IS NOT NULL AND artist = album_artist COLLATE NOCASE)
                       OR instr(lower(path), lower(artist || ' - ')) > 0
                       OR instr(lower(path), lower(artist || ' – ')) > 0);
                """, transaction);
        }

        if (version < 11)
        {
            // For sending the library to another device (the phone app): each song gets an audio
            // fingerprint to recognise it by on the other side (worked out in the background, see AudioHash), each
            // playlist an id that's the same everywhere, and the library an id of its own.
            AddColumn(connection, transaction, "tracks", "audio_hash", "TEXT");
            AddColumn(connection, transaction, "playlists", "uid", "TEXT");
            Execute(connection, """
                CREATE INDEX IF NOT EXISTS ix_tracks_audio_hash ON tracks(audio_hash);
                CREATE TABLE IF NOT EXISTS library_info (
                    key   TEXT NOT NULL PRIMARY KEY,
                    value TEXT NOT NULL
                );
                """, transaction);

            var ids = new List<long>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = "SELECT id FROM playlists WHERE uid IS NULL;";
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    ids.Add(reader.GetInt64(0));
                }
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = "UPDATE playlists SET uid = $uid WHERE id = $id;";
                var uid = update.Parameters.Add("$uid", SqliteType.Text);
                var id = update.Parameters.Add("$id", SqliteType.Integer);
                foreach (var playlistId in ids)
                {
                    uid.Value = Guid.NewGuid().ToString();
                    id.Value = playlistId;
                    update.ExecuteNonQuery();
                }
            }

            Execute(connection, "CREATE UNIQUE INDEX IF NOT EXISTS ix_playlists_uid ON playlists(uid);", transaction);
            if (GetInfo(connection, "library_id", transaction) is null)
            {
                SetInfo(connection, "library_id", Guid.NewGuid().ToString(), transaction);
            }
        }

        if (version < 12)
        {
            // Counted plays, for the Stats page: by file path (like likes), when the play started and how long it was
            // listened to.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS plays (
                    id          INTEGER PRIMARY KEY,
                    path        TEXT    NOT NULL COLLATE NOCASE,
                    played_utc  INTEGER NOT NULL,
                    listened_ms INTEGER NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_plays_path ON plays(path);
                CREATE INDEX IF NOT EXISTS ix_plays_played ON plays(played_utc);
                """, transaction);
        }

        if (version < 13)
        {
            // Groups of copies the user chose to keep all of in the duplicate finder (its files, sorted), so they
            // aren't offered again while they stay the same.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS kept_duplicates (
                    signature TEXT    NOT NULL PRIMARY KEY,
                    kept_utc  INTEGER NOT NULL
                );
                """, transaction);
        }

        if (version < 14)
        {
            // The order of the playlists in the sidebar (the user can drag them). Empty at first: they're put in
            // name order, as before, when they're next read.
            AddColumn(connection, transaction, "playlists", "sort_order", "INTEGER");
        }

        if (version < 15)
        {
            // Songs' own sound settings (equalizer and mono), by file path like likes; kept in Ambertune only.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS song_sound (
                    path         TEXT    NOT NULL PRIMARY KEY COLLATE NOCASE,
                    equalizer_on INTEGER NOT NULL,
                    gains        TEXT    NOT NULL,
                    mono         INTEGER NOT NULL,
                    saved_utc    INTEGER NOT NULL
                );
                """, transaction);
        }

        if (version < 16)
        {
            // When a song (by path) or a liked album left the library, so what's kept about it is forgotten after the
            // "keep for" days (GoneSongCleanup).
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS gone_items (
                    kind  TEXT    NOT NULL,
                    key   TEXT    NOT NULL COLLATE NOCASE,
                    since INTEGER NOT NULL,
                    PRIMARY KEY (kind, key)
                );
                """, transaction);
        }

        if (version < 17)
        {
            // Songs the user hid (by file path, like likes): their files stay, Ambertune leaves them out everywhere.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS hidden_songs (
                    path       TEXT    NOT NULL PRIMARY KEY COLLATE NOCASE,
                    hidden_utc INTEGER NOT NULL
                );
                """, transaction);
        }

        if (version < 18)
        {
            // Songs' star ratings (from their tags, like the genre).
            AddColumn(connection, transaction, "tracks", "rating", "INTEGER NOT NULL DEFAULT 0");
        }

        if (version < 19)
        {
            // Listening that didn't become a play, per song and day (by file path, like plays): it counts in a song's
            // time played and in the Stats page's time listened, not in play counts.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS short_listening (
                    path        TEXT    NOT NULL COLLATE NOCASE,
                    day_utc     INTEGER NOT NULL,
                    listened_ms INTEGER NOT NULL,
                    PRIMARY KEY (path, day_utc)
                );
                """, transaction);
        }

        if (version < 20)
        {
            // Smart playlists: their rules (JSON); they have no stored songs, they're worked out from the library.
            AddColumn(connection, transaction, "playlists", "smart", "TEXT");
        }

        Execute(connection, $"PRAGMA user_version = {SchemaVersion};", transaction);
        transaction.Commit();
    }
}
