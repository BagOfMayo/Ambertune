using System.Text.Json;

namespace Ambertune.Core.Playback;

/// <summary>
/// What was playing when Ambertune closed: the queue in play order (file paths), the current song, shuffle's
/// original order and the position in the song. Saved as playback.json, so the next start picks up there.
/// </summary>
public sealed class PlaybackSession
{
    /// <summary>The queue's songs in play order, by file path (a song can be in it twice).</summary>
    public List<string> Songs { get; set; } = [];

    /// <summary>Index of the current song in <see cref="Songs"/>; -1 for none.</summary>
    public int Current { get; set; } = -1;

    public bool Shuffle { get; set; }

    /// <summary>With shuffle on: the order to go back to when it's turned off, as indexes into <see cref="Songs"/>.</summary>
    public List<int>? OriginalOrder { get; set; }

    /// <summary>How far into the current song playback was, in seconds.</summary>
    public double PositionSeconds { get; set; }

    /// <summary>
    /// The listen of the current song that was going on (null: none): picked up again when the song resumes from
    /// <see cref="PositionSeconds"/>, so it isn't counted as a second play.
    /// </summary>
    public ListenState? Listen { get; set; }
}

/// <summary>A listen going on: its song, when it started, how long it has been listened to, and its play if it counted.</summary>
public sealed class ListenState
{
    public string Path { get; set; } = "";

    public long StartedUtcTicks { get; set; }

    public long ListenedMs { get; set; }

    /// <summary>The stored play it became (0: it hasn't counted yet).</summary>
    public long PlayId { get; set; }

    /// <summary>How much of it is stored as short listening (before it counted).</summary>
    public long ShortSavedMs { get; set; }
}

/// <summary>Loads and saves <see cref="PlaybackSession"/>. A missing or damaged file means "nothing to resume".</summary>
public sealed class PlaybackSessionStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public PlaybackSession? Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<PlaybackSession>(File.ReadAllText(path), JsonOptions) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Warn($"Could not read the last session from '{path}'.", ex);
            return null;
        }
    }

    public void Save(PlaybackSession session)
    {
        try
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(session, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not save the session to '{path}'.", ex);
        }
    }
}
