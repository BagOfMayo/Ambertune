using Microsoft.Data.Sqlite;

namespace Ambertune.Core.Data;

/// <param name="LikedUtcTicks">When the playlist was liked; null if it isn't.</param>
/// <param name="CoverId">The playlist's own cover picture (in the cover store); null shows its first song's cover.</param>
/// <param name="Uid">
/// The playlist's id everywhere (a GUID, made when it's created and never changed), unlike <paramref name="Id"/>, which
/// only counts up in this database: so a copy on another device can be recognised and updated instead of doubled.
/// </param>
/// <param name="SortOrder">Its place in the list of playlists (0 first); null when it has none yet.</param>
/// <param name="Smart">A smart playlist's rules (JSON, see SmartRules); null for a playlist of chosen songs.</param>
public sealed record PlaylistRecord(
    long Id, string Name, long CreatedUtcTicks, IReadOnlyList<string> Paths, long? LikedUtcTicks = null, string? CoverId = null,
    string? Uid = null, long ModifiedUtcTicks = 0, long? SortOrder = null, string? Smart = null);

/// <summary>Reads and writes playlists. Entries are saved as a whole list (playlists are small).</summary>
public sealed class PlaylistRepository
{
    private readonly LibraryDatabase _database;

    public PlaylistRepository(LibraryDatabase database) => _database = database;

    public List<PlaylistRecord> GetAll()
    {
        using var connection = _database.Open();
        var paths = new Dictionary<long, List<string>>();
        using (var entries = connection.CreateCommand())
        {
            entries.CommandText = "SELECT playlist_id, path FROM playlist_entries ORDER BY playlist_id, position;";
            using var reader = entries.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (!paths.TryGetValue(id, out var list))
                {
                    paths[id] = list = [];
                }

                list.Add(reader.GetString(1));
            }
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, created_utc, liked_utc, cover_id, uid, modified_utc, sort_order, smart FROM playlists;";
        using var rows = command.ExecuteReader();
        var result = new List<PlaylistRecord>();
        while (rows.Read())
        {
            var id = rows.GetInt64(0);
            result.Add(new PlaylistRecord(
                id,
                rows.GetString(1),
                rows.GetInt64(2),
                paths.GetValueOrDefault(id) ?? [],
                rows.IsDBNull(3) ? null : rows.GetInt64(3),
                rows.IsDBNull(4) ? null : rows.GetString(4),
                rows.IsDBNull(5) ? null : rows.GetString(5),
                rows.IsDBNull(6) ? rows.GetInt64(2) : rows.GetInt64(6),
                rows.IsDBNull(7) ? null : rows.GetInt64(7),
                rows.IsDBNull(8) ? null : rows.GetString(8)));
        }

        return result;
    }

    /// <summary>One playlist as stored (null if there's none with that id).</summary>
    public PlaylistRecord? Get(long id) => GetAll().FirstOrDefault(r => r.Id == id);

    /// <summary>
    /// Puts a deleted playlist back as it was (the same id and uid, name, likes, cover and songs), for undo. Nothing
    /// happens if a playlist with that id exists.
    /// </summary>
    public void Restore(PlaylistRecord record)
    {
        using (var connection = _database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                INSERT OR IGNORE INTO playlists (id, name, created_utc, modified_utc, liked_utc, cover_id, uid, sort_order, smart)
                VALUES ($id, $name, $created, $now, $liked, $cover, $uid, $order, $smart);
                """;
            command.Parameters.AddWithValue("$id", record.Id);
            command.Parameters.AddWithValue("$name", record.Name);
            command.Parameters.AddWithValue("$created", record.CreatedUtcTicks);
            command.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
            command.Parameters.AddWithValue("$liked", (object?)record.LikedUtcTicks ?? DBNull.Value);
            command.Parameters.AddWithValue("$cover", (object?)record.CoverId ?? DBNull.Value);
            command.Parameters.AddWithValue("$uid", (object?)record.Uid ?? Guid.NewGuid().ToString());
            command.Parameters.AddWithValue("$order", (object?)record.SortOrder ?? DBNull.Value);
            command.Parameters.AddWithValue("$smart", (object?)record.Smart ?? DBNull.Value);
            if (command.ExecuteNonQuery() == 0)
            {
                return;
            }
        }

        SaveEntries(record.Id, record.Paths);
    }

    /// <param name="smart">A smart playlist's rules (JSON); null for a playlist of chosen songs.</param>
    public long Create(string name, string? smart = null)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO playlists (name, created_utc, modified_utc, uid, smart) VALUES ($name, $now, $now, $uid, $smart) RETURNING id;
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$smart", (object?)smart ?? DBNull.Value);
        command.Parameters.AddWithValue("$uid", Guid.NewGuid().ToString());
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    public void Rename(long id, string name)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE playlists SET name = $name, modified_utc = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Likes (with the time it was liked) or unlikes (null) a playlist.</summary>
    public void SetLiked(long id, long? likedUtcTicks) =>
        SetColumn(id, "liked_utc", likedUtcTicks is { } ticks ? ticks : DBNull.Value);

    /// <summary>A smart playlist's new rules (JSON).</summary>
    public void SetSmart(long id, string smart)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE playlists SET smart = $smart, modified_utc = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$smart", smart);
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Sets the playlist's own cover picture, or removes it (null).</summary>
    public void SetCover(long id, string? coverId) => SetColumn(id, "cover_id", (object?)coverId ?? DBNull.Value);

    /// <summary>Deletes the playlist and (via ON DELETE CASCADE) its entries. Music files are never touched.</summary>
    public void Delete(long id)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM playlists WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Saves the order of the playlists: the first id gets place 0, the next 1, and so on.</summary>
    public void SaveOrder(IReadOnlyList<long> ids)
    {
        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE playlists SET sort_order = $order WHERE id = $id;";
        var order = update.Parameters.Add("$order", SqliteType.Integer);
        var id = update.Parameters.Add("$id", SqliteType.Integer);
        for (var i = 0; i < ids.Count; i++)
        {
            order.Value = i;
            id.Value = ids[i];
            update.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>Points every playlist entry for a renamed file at its new path.</summary>
    public void RepointPaths(string oldPath, string newPath)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE playlist_entries SET path = $new WHERE path = $old COLLATE NOCASE;";
        command.Parameters.AddWithValue("$old", oldPath);
        command.Parameters.AddWithValue("$new", newPath);
        command.ExecuteNonQuery();
    }

    private void SetColumn(long id, string column, object value)
    {
        using var connection = _database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"UPDATE playlists SET {column} = $value WHERE id = $id;";
        command.Parameters.AddWithValue("$value", value);
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    /// <summary>Replaces the playlist's entries with <paramref name="paths"/>, in order.</summary>
    public void SaveEntries(long id, IReadOnlyList<string> paths)
    {
        using var connection = _database.Open();
        using var transaction = connection.BeginTransaction();
        LibraryDatabase.Execute(connection, $"DELETE FROM playlist_entries WHERE playlist_id = {id};", transaction);

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = "INSERT INTO playlist_entries (playlist_id, position, path) VALUES ($id, $position, $path);";
        insert.Parameters.AddWithValue("$id", id);
        var position = insert.Parameters.Add("$position", SqliteType.Integer);
        var path = insert.Parameters.Add("$path", SqliteType.Text);
        for (var i = 0; i < paths.Count; i++)
        {
            position.Value = i;
            path.Value = paths[i];
            insert.ExecuteNonQuery();
        }

        using var touch = connection.CreateCommand();
        touch.Transaction = transaction;
        touch.CommandText = "UPDATE playlists SET modified_utc = $now WHERE id = $id;";
        touch.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
        touch.Parameters.AddWithValue("$id", id);
        touch.ExecuteNonQuery();
        transaction.Commit();
    }
}
