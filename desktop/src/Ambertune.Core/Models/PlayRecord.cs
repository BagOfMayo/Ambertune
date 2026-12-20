namespace Ambertune.Core.Models;

/// <summary>One counted play of a song: its file, when the play started (UTC ticks) and how long it was listened to.</summary>
public sealed class PlayRecord(long id, string path, long playedUtcTicks, long listenedMs)
{
    public long Id { get; } = id;

    /// <summary>The song's file (plays follow a rename made in Ambertune).</summary>
    public string Path { get; internal set; } = path;

    public long PlayedUtcTicks { get; } = playedUtcTicks;

    public long ListenedMs { get; internal set; } = listenedMs;
}

/// <summary>
/// Listening that didn't become a play (less than half the song, or 4 minutes): a song's time listened on one day,
/// all such listens of that day added up. It counts in the song's time played, not in its plays.
/// </summary>
public sealed class ShortListen(string path, long dayUtcTicks, long listenedMs)
{
    /// <summary>The song's file (follows a rename, like plays).</summary>
    public string Path { get; internal set; } = path;

    /// <summary>The day (local midnight, as UTC ticks) the listening started.</summary>
    public long DayUtcTicks { get; } = dayUtcTicks;

    public long ListenedMs { get; internal set; } = listenedMs;
}

/// <summary>A list row that stands for a song (a play count, a history entry), so song lists can play it and show its menu.</summary>
public interface ITrackItem
{
    Track Track { get; }
}
