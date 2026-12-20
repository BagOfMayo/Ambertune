using Ambertune.Core.Models;

namespace Ambertune.Core.Data;

/// <summary>
/// Counted plays (see <see cref="Playback.PlayHistoryService"/>), stored by file path like likes: they wait while a file
/// is away and follow a rename made in Ambertune (<see cref="TrackRepository.RenamePath"/>).
/// </summary>
public sealed class PlayRepository(LibraryDatabase database)
{
    /// <summary>Every play, oldest first.</summary>
    public List<PlayRecord> GetAll()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, path, played_utc, listened_ms FROM plays ORDER BY played_utc, id;";
        using var reader = command.ExecuteReader();
        var plays = new List<PlayRecord>();
        while (reader.Read())
        {
            plays.Add(new PlayRecord(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3)));
        }

        return plays;
    }

    /// <summary>Stores a play and returns its id.</summary>
    public long Add(string path, long playedUtcTicks, long listenedMs)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO plays (path, played_utc, listened_ms) VALUES ($path, $played, $listened);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$played", playedUtcTicks);
        command.Parameters.AddWithValue("$listened", listenedMs);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    /// <summary>Every song's short listening (listening that didn't become a play), per day.</summary>
    public List<ShortListen> GetShortListens()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, day_utc, listened_ms FROM short_listening;";
        using var reader = command.ExecuteReader();
        var listens = new List<ShortListen>();
        while (reader.Read())
        {
            listens.Add(new ShortListen(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2)));
        }

        return listens;
    }

    /// <summary>Adds <paramref name="deltaMs"/> (taken off when below zero) to a song's short listening on a day.</summary>
    public void AddShortListen(string path, long dayUtcTicks, long deltaMs) => Execute("""
        INSERT INTO short_listening (path, day_utc, listened_ms) VALUES ($path, $day, MAX(0, $delta))
            ON CONFLICT(path, day_utc) DO UPDATE SET listened_ms = MAX(0, listened_ms + $delta);
        DELETE FROM short_listening WHERE path = $path AND day_utc = $day AND listened_ms <= 0;
        """, ("$path", path), ("$day", dayUtcTicks), ("$delta", deltaMs));

    public void UpdateListened(long id, long listenedMs) =>
        Execute("UPDATE plays SET listened_ms = $listened WHERE id = $id;", ("$id", id), ("$listened", listenedMs));

    /// <summary>Moves a song's plays and short listening to another file (short listening of the same day is added up).</summary>
    public void RenamePath(string oldPath, string newPath) => Execute("""
        UPDATE plays SET path = $new WHERE path = $old;
        INSERT INTO short_listening (path, day_utc, listened_ms)
            SELECT $new, day_utc, listened_ms FROM short_listening WHERE path = $old AND $new <> $old COLLATE NOCASE
            ON CONFLICT(path, day_utc) DO UPDATE SET listened_ms = listened_ms + excluded.listened_ms;
        DELETE FROM short_listening WHERE path = $old AND $new <> $old COLLATE NOCASE;
        UPDATE short_listening SET path = $new WHERE path = $old;
        """, ("$old", oldPath), ("$new", newPath));

    /// <summary>Forgets every play and all short listening.</summary>
    public void Clear() => Execute("DELETE FROM plays; DELETE FROM short_listening;");

    private void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }
}
