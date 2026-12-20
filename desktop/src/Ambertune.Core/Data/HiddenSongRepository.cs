using Microsoft.Data.Sqlite;

namespace Ambertune.Core.Data;

/// <summary>
/// Songs the user hid, by file path like likes: the files stay where they are, but Ambertune leaves them out of every list
/// (see <see cref="Library.LibraryService.Hide"/>). A mark waits while its file is away, follows Ambertune's renames, and
/// is forgotten with the rest of a song that's been gone for the "keep for" days.
/// </summary>
public sealed class HiddenSongRepository(LibraryDatabase database)
{
    /// <summary>Every hidden song: path → when it was hidden (UTC ticks).</summary>
    public Dictionary<string, long> GetAll()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, hidden_utc FROM hidden_songs;";
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            result[reader.GetString(0)] = reader.GetInt64(1);
        }

        return result;
    }

    /// <summary>Hides songs (one hidden already keeps its time).</summary>
    public void Hide(IReadOnlyCollection<string> paths, long utcTicks)
    {
        Run(paths, "INSERT INTO hidden_songs (path, hidden_utc) VALUES ($path, $when) ON CONFLICT(path) DO NOTHING;", utcTicks);
    }

    public void Unhide(IReadOnlyCollection<string> paths)
    {
        Run(paths, "DELETE FROM hidden_songs WHERE path = $path;", null);
    }

    private void Run(IReadOnlyCollection<string> paths, string sql, long? utcTicks)
    {
        if (paths.Count == 0)
        {
            return;
        }

        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        var path = command.Parameters.Add("$path", SqliteType.Text);
        if (utcTicks is { } when)
        {
            command.Parameters.AddWithValue("$when", when);
        }

        foreach (var p in paths)
        {
            path.Value = p;
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }
}
