using Microsoft.Data.Sqlite;

namespace Ambertune.Core.Data;

/// <summary>Whose picture an artwork row is.</summary>
public enum ArtworkKind
{
    Album,
    Artist,

    /// <summary>A genre on the Genres page (by its <see cref="Library.TagGroup.Key"/>).</summary>
    Genre,

    /// <summary>A year or a decade on the Years page (by its <see cref="Library.TagGroup.Key"/>).</summary>
    Year,
}

/// <summary>A picture chosen for an album, artist, genre or year itself (by its library key).</summary>
public sealed record ArtworkRecord(ArtworkKind Kind, string Key, string CoverId);

/// <summary>Album covers, artist pictures and genre and year covers set in Ambertune. Safe to call from background threads.</summary>
public sealed class ArtworkRepository(LibraryDatabase database)
{
    public List<ArtworkRecord> GetAll()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT kind, group_key, cover_id FROM artwork;";
        using var reader = command.ExecuteReader();
        var rows = new List<ArtworkRecord>();
        while (reader.Read())
        {
            if (Enum.TryParse<ArtworkKind>(reader.GetString(0), out var kind))
            {
                rows.Add(new ArtworkRecord(kind, reader.GetString(1), reader.GetString(2)));
            }
        }

        return rows;
    }

    public void Set(ArtworkKind kind, string key, string coverId)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO artwork (kind, group_key, cover_id, unused_since) VALUES ($kind, $key, $cover, NULL)
            ON CONFLICT(kind, group_key) DO UPDATE SET cover_id = excluded.cover_id, unused_since = NULL;
            """;
        command.Parameters.AddWithValue("$kind", kind.ToString());
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$cover", coverId);
        command.ExecuteNonQuery();
    }

    /// <summary>Moves a picture to a new key (an album or artist was renamed), unless the new key has one already.</summary>
    public bool Rename(ArtworkKind kind, string oldKey, string newKey)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE artwork SET group_key = $new, unused_since = NULL
            WHERE kind = $kind AND group_key = $old
              AND NOT EXISTS (SELECT 1 FROM artwork WHERE kind = $kind AND group_key = $new);
            """;
        command.Parameters.AddWithValue("$kind", kind.ToString());
        command.Parameters.AddWithValue("$old", oldKey);
        command.Parameters.AddWithValue("$new", newKey);
        return command.ExecuteNonQuery() > 0;
    }

    public void Delete(ArtworkKind kind, string key)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM artwork WHERE kind = $kind AND group_key = $key;";
        command.Parameters.AddWithValue("$kind", kind.ToString());
        command.Parameters.AddWithValue("$key", key);
        command.ExecuteNonQuery();
    }
}
