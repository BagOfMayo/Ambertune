using System.Globalization;
using Microsoft.Data.Sqlite;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Data;

/// <summary>
/// Songs' own sound settings (equalizer and mono), by file path like likes: kept in Ambertune only (never written into
/// the music file), and waiting while a file is away.
/// </summary>
public sealed class SongSoundRepository(LibraryDatabase database)
{
    public Dictionary<string, SoundSettings> GetAll()
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, equalizer_on, gains, mono FROM song_sound;";
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, SoundSettings>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            result[reader.GetString(0)] = new SoundSettings(reader.GetInt64(1) != 0, ParseGains(reader.GetString(2)), reader.GetInt64(3) != 0);
        }

        return result;
    }

    public void Set(string path, SoundSettings settings)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO song_sound (path, equalizer_on, gains, mono, saved_utc) VALUES ($path, $on, $gains, $mono, $now)
            ON CONFLICT(path) DO UPDATE SET equalizer_on = $on, gains = $gains, mono = $mono, saved_utc = $now;
            """;
        command.Parameters.AddWithValue("$path", path);
        command.Parameters.AddWithValue("$on", settings.EqualizerOn ? 1 : 0);
        command.Parameters.AddWithValue("$gains", FormatGains(settings));
        command.Parameters.AddWithValue("$mono", settings.Mono ? 1 : 0);
        command.Parameters.AddWithValue("$now", DateTime.UtcNow.Ticks);
        command.ExecuteNonQuery();
    }

    public void Remove(string path)
    {
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM song_sound WHERE path = $path;";
        command.Parameters.AddWithValue("$path", path);
        command.ExecuteNonQuery();
    }

    /// <summary>A file renamed in Ambertune keeps its settings (one left by an older file of the new name goes).</summary>
    public void Repoint(string oldPath, string newPath)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM song_sound WHERE path = $new AND path <> $old;";
            delete.Parameters.AddWithValue("$new", newPath);
            delete.Parameters.AddWithValue("$old", oldPath);
            delete.ExecuteNonQuery();
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = "UPDATE song_sound SET path = $new WHERE path = $old;";
            update.Parameters.AddWithValue("$new", newPath);
            update.Parameters.AddWithValue("$old", oldPath);
            update.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>"0;1.5;-3;…" (ten values, invariant culture).</summary>
    public static string FormatGains(SoundSettings settings) =>
        string.Join(';', Enumerable.Range(0, 10).Select(i => settings.Gain(i).ToString(CultureInfo.InvariantCulture)));

    public static double[] ParseGains(string text)
    {
        var parts = text.Split(';');
        return Enumerable.Range(0, 10)
            .Select(i => i < parts.Length && double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var gain) ? Equalizer.Clamp(gain) : 0)
            .ToArray();
    }
}
