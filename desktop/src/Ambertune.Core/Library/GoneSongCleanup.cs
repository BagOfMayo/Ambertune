using Microsoft.Data.Sqlite;
using Ambertune.Core.Data;

namespace Ambertune.Core.Library;

/// <summary>What <see cref="GoneSongCleanup"/> forgot.</summary>
/// <param name="Songs">The songs (file paths) everything was forgotten for; their playlist entries are gone too.</param>
public sealed record GoneSongReport(
    IReadOnlyList<string> Songs, int Likes, int SoundSettings, int Plays, int PlaylistEntries, int AlbumLikes)
{
    public bool Any => Songs.Count + AlbumLikes > 0;
}

/// <summary>
/// Forgets everything Ambertune kept about songs that left the library (likes, their own sound settings, play history,
/// playlist entries, "keep all" duplicate groups, edits and covers waiting for the file, the hidden mark; a hidden song
/// whose file is still there hasn't left: it's in the tracks table like any other) and about albums that left
/// (likes), after the same "keep for" time as album and artist pictures: if a song comes back in that time it gets all
/// of it back. When each one left is recorded in <c>gone_items</c>. Run only after a completed scan. The caller takes
/// the forgotten songs out of the playlists in memory too (<see cref="GoneSongReport.Songs"/>).
/// </summary>
public sealed class GoneSongCleanup(LibraryDatabase database)
{
    /// <param name="albumKeys">Keys of the albums in the library now.</param>
    /// <param name="dryRun">Only count what would be forgotten (with a zero <paramref name="keepFor"/>: everything that
    /// is waiting); change nothing.</param>
    public GoneSongReport Run(TimeSpan keepFor, IReadOnlySet<string> albumKeys, DateTime nowUtc, bool dryRun = false)
    {
        var now = nowUtc.Ticks;
        var cutoff = (nowUtc - keepFor).Ticks;
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();

        // Songs: anything kept for a path the library doesn't have.
        Execute(connection, transaction, """
            CREATE TEMP TABLE IF NOT EXISTS gone_now (path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE);
            DELETE FROM gone_now;
            INSERT OR IGNORE INTO gone_now (path)
                SELECT path FROM liked_songs UNION SELECT path FROM song_sound UNION SELECT path FROM plays UNION SELECT path FROM short_listening
                UNION SELECT path FROM playlist_entries UNION SELECT path FROM pending_tag_writes
                UNION SELECT path FROM pending_cover_writes UNION SELECT path FROM hidden_songs;
            DELETE FROM gone_now WHERE path IN (SELECT path FROM tracks);
            DELETE FROM gone_items WHERE kind = 'song' AND key NOT IN (SELECT path FROM gone_now);
            INSERT OR IGNORE INTO gone_items (kind, key, since) SELECT 'song', path, $now FROM gone_now;
            """, now);

        // Albums: liked albums not in the library.
        var albumLikes = new List<string>();
        using (var read = Command(connection, transaction, "SELECT group_key FROM liked_albums;"))
        using (var reader = read.ExecuteReader())
        {
            while (reader.Read())
            {
                albumLikes.Add(reader.GetString(0));
            }
        }

        foreach (var key in albumLikes)
        {
            Execute(connection, transaction, albumKeys.Contains(key)
                ? "DELETE FROM gone_items WHERE kind = 'album' AND key = $key;"
                : "INSERT OR IGNORE INTO gone_items (kind, key, since) VALUES ('album', $key, $now);", now, key);
        }

        // Past their time: forgotten.
        var songs = new List<string>();
        using (var read = Command(connection, transaction, "SELECT key FROM gone_items WHERE kind = 'song' AND since <= $cutoff;"))
        {
            read.Parameters.AddWithValue("$cutoff", cutoff);
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                songs.Add(reader.GetString(0));
            }
        }

        const string GoneSongs = "(SELECT lower(key) FROM gone_items WHERE kind = 'song' AND since <= $cutoff)";
        var entries = Execute(connection, transaction, $"DELETE FROM playlist_entries WHERE lower(path) IN {GoneSongs};", cutoff);
        Execute(connection, transaction, $"DELETE FROM pending_tag_writes WHERE lower(path) IN {GoneSongs};", cutoff);
        Execute(connection, transaction, $"DELETE FROM pending_cover_writes WHERE lower(path) IN {GoneSongs};", cutoff);
        ForgetKeptDuplicates(connection, transaction, songs);
        var likes = Execute(connection, transaction,
            "DELETE FROM liked_songs WHERE path IN (SELECT key FROM gone_items WHERE kind = 'song' AND since <= $cutoff);", cutoff);
        var sounds = Execute(connection, transaction,
            "DELETE FROM song_sound WHERE path IN (SELECT key FROM gone_items WHERE kind = 'song' AND since <= $cutoff);", cutoff);
        var plays = Execute(connection, transaction,
            "DELETE FROM plays WHERE path IN (SELECT key FROM gone_items WHERE kind = 'song' AND since <= $cutoff);", cutoff);
        Execute(connection, transaction,
            "DELETE FROM short_listening WHERE path IN (SELECT key FROM gone_items WHERE kind = 'song' AND since <= $cutoff);", cutoff);
        Execute(connection, transaction,
            "DELETE FROM hidden_songs WHERE path IN (SELECT key FROM gone_items WHERE kind = 'song' AND since <= $cutoff);", cutoff);
        var albums = Execute(connection, transaction,
            "DELETE FROM liked_albums WHERE group_key IN (SELECT key FROM gone_items WHERE kind = 'album' AND since <= $cutoff);", cutoff);
        Execute(connection, transaction, "DELETE FROM gone_items WHERE since <= $cutoff;", cutoff);
        if (dryRun)
        {
            transaction.Rollback();
            return new GoneSongReport(songs, likes, sounds, plays, entries, albums);
        }

        transaction.Commit();

        var report = new GoneSongReport(songs, likes, sounds, plays, entries, albums);
        if (report.Any)
        {
            Log.Info($"Forgot {songs.Count} gone songs: {likes} likes, {sounds} sound settings, {plays} plays, "
                     + $"{entries} playlist entries; {albums} album likes.");
        }

        return report;
    }

    // A "keep all" group (its signature is the lower-case paths, one per line) that includes a forgotten song.
    private static void ForgetKeptDuplicates(SqliteConnection connection, SqliteTransaction transaction, List<string> songs)
    {
        if (songs.Count == 0)
        {
            return;
        }

        var gone = songs.Select(p => p.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var stale = new List<string>();
        using (var read = Command(connection, transaction, "SELECT signature FROM kept_duplicates;"))
        using (var reader = read.ExecuteReader())
        {
            while (reader.Read())
            {
                var signature = reader.GetString(0);
                if (signature.Split('\n').Any(gone.Contains))
                {
                    stale.Add(signature);
                }
            }
        }

        foreach (var signature in stale)
        {
            using var delete = Command(connection, transaction, "DELETE FROM kept_duplicates WHERE signature = $s;");
            delete.Parameters.AddWithValue("$s", signature);
            delete.ExecuteNonQuery();
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, long time, string? key = null)
    {
        using var command = Command(connection, transaction, sql);
        command.Parameters.AddWithValue(sql.Contains("$cutoff") ? "$cutoff" : "$now", time);
        if (key is not null)
        {
            command.Parameters.AddWithValue("$key", key);
        }

        return command.ExecuteNonQuery();
    }
}
