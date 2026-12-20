using Microsoft.Data.Sqlite;

namespace Ambertune.Core.Data;

/// <summary>
/// The user's liked songs, stored by file path (like playlist entries): a like stays while the file is away and applies
/// again when it's back. A rename made in Ambertune moves the like along (<see cref="TrackRepository.RenamePath"/>).
/// </summary>
public sealed class LikeRepository(LibraryDatabase database)
{
    /// <summary>Every liked path and when it was liked (UTC ticks).</summary>
    public Dictionary<string, long> GetAll()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, liked_utc FROM liked_songs;";
        using var reader = command.ExecuteReader();
        var liked = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            liked[reader.GetString(0)] = reader.GetInt64(1);
        }

        return liked;
    }

    /// <summary>Likes songs: path → when it was liked (UTC ticks). Songs liked already keep their original time.</summary>
    public void Add(IReadOnlyCollection<KeyValuePair<string, long>> likes) =>
        Run(likes, "INSERT INTO liked_songs (path, liked_utc) VALUES ($path, $when) ON CONFLICT(path) DO NOTHING;");

    public void Remove(IReadOnlyCollection<string> paths) =>
        Run(paths.Select(p => KeyValuePair.Create(p, 0L)).ToList(), "DELETE FROM liked_songs WHERE path = $path;");

    /// <summary>Every liked album key and when it was liked (UTC ticks).</summary>
    public Dictionary<string, long> GetAlbums()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT group_key, liked_utc FROM liked_albums;";
        using var reader = command.ExecuteReader();
        var liked = new Dictionary<string, long>(StringComparer.Ordinal);
        while (reader.Read())
        {
            liked[reader.GetString(0)] = reader.GetInt64(1);
        }

        return liked;
    }

    public void AddAlbum(string key, long likedUtcTicks) =>
        Execute("INSERT INTO liked_albums (group_key, liked_utc) VALUES ($key, $when) ON CONFLICT(group_key) DO NOTHING;", key, likedUtcTicks);

    public void RemoveAlbum(string key) => Execute("DELETE FROM liked_albums WHERE group_key = $key;", key);

    /// <summary>Moves an album's like to its new key (the album was renamed), unless the new key is liked already.</summary>
    public void RenameAlbum(string oldKey, string newKey) =>
        Execute("""
            UPDATE liked_albums SET group_key = $new
            WHERE group_key = $key AND NOT EXISTS (SELECT 1 FROM liked_albums WHERE group_key = $new);
            DELETE FROM liked_albums WHERE group_key = $key;
            """, oldKey, newKey: newKey);

    private void Execute(string sql, string key, long? when = null, string? newKey = null)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$key", key);
        if (when is { } ticks)
        {
            command.Parameters.AddWithValue("$when", ticks);
        }

        if (newKey is not null)
        {
            command.Parameters.AddWithValue("$new", newKey);
        }

        command.ExecuteNonQuery();
    }

    private void Run(IReadOnlyCollection<KeyValuePair<string, long>> rows, string sql)
    {
        if (rows.Count == 0)
        {
            return;
        }

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var path = command.Parameters.Add("$path", SqliteType.Text);
        var when = command.Parameters.Add("$when", SqliteType.Integer);
        foreach (var (value, ticks) in rows)
        {
            path.Value = value;
            when.Value = ticks;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }
}
