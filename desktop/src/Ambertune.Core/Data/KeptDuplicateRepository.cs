namespace Ambertune.Core.Data;

/// <summary>
/// Groups of copies the user chose to keep all of in the duplicate finder, by signature (the group's files, sorted):
/// they aren't offered again while the group stays the same. A new copy, or a renamed one, makes it a new group.
/// </summary>
public sealed class KeptDuplicateRepository(LibraryDatabase database)
{
    public HashSet<string> GetAll()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT signature FROM kept_duplicates;";
        using var reader = command.ExecuteReader();
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            signatures.Add(reader.GetString(0));
        }

        return signatures;
    }

    /// <summary>The kept groups and when each was kept (ticks, UTC), for backups.</summary>
    public Dictionary<string, long> GetAllWithTimes()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT signature, kept_utc FROM kept_duplicates;";
        using var reader = command.ExecuteReader();
        var kept = new Dictionary<string, long>(StringComparer.Ordinal);
        while (reader.Read())
        {
            kept[reader.GetString(0)] = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
        }

        return kept;
    }

    public void Add(string signature)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO kept_duplicates (signature, kept_utc) VALUES ($signature, $when) ON CONFLICT(signature) DO NOTHING;";
        command.Parameters.AddWithValue("$signature", signature);
        command.Parameters.AddWithValue("$when", DateTime.UtcNow.Ticks);
        command.ExecuteNonQuery();
    }

    /// <summary>Offers every kept group again.</summary>
    public int Clear()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM kept_duplicates;";
        return command.ExecuteNonQuery();
    }
}
