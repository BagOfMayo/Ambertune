using System.Text.Json;
using Ambertune.Core.Library;

namespace Ambertune.Core.Data;

/// <summary>Song info edits waiting to be written into a file that was in use. Safe to call from background threads.</summary>
public sealed class PendingTagWriteRepository(LibraryDatabase database)
{
    public List<(string Path, TagChanges Changes)> GetAll()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, changes FROM pending_tag_writes ORDER BY rowid;";
        using var reader = command.ExecuteReader();
        var rows = new List<(string, TagChanges)>();
        while (reader.Read())
        {
            if (Parse(reader.GetString(1)) is { } changes)
            {
                rows.Add((reader.GetString(0), changes));
            }
        }

        return rows;
    }

    public TagChanges? Get(string path)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT changes FROM pending_tag_writes WHERE path = $path;";
        command.Parameters.AddWithValue("$path", path);
        return command.ExecuteScalar() is string json ? Parse(json) : null;
    }

    public void Save(string path, TagChanges changes)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO pending_tag_writes (path, changes) VALUES ($path, $changes)
            ON CONFLICT(path) DO UPDATE SET changes = excluded.changes;
            """;
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$changes", JsonSerializer.Serialize(changes));
        command.ExecuteNonQuery();
    }

    public void Delete(string path)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM pending_tag_writes WHERE path = $path;";
        command.Parameters.AddWithValue("$path", path);
        command.ExecuteNonQuery();
    }

    private static TagChanges? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<TagChanges>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
