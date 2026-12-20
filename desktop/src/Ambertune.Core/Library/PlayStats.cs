using System.ComponentModel;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>The time span the Stats page looks at.</summary>
public enum StatsPeriod
{
    Week,
    Month,
    Year,
    AllTime,
}

/// <summary>A song and how often it was played (Stats page).</summary>
public sealed class SongPlays(Track track, int rank, int plays, long lastPlayedUtcTicks, TimeSpan listened) : LiveListened(listened), ITrackItem
{
    public Track Track { get; } = track;

    public int Rank { get; } = rank;

    public int Plays { get; } = plays;

    public long LastPlayedUtcTicks { get; } = lastPlayedUtcTicks;

    /// <summary>"Artist - Title": a list row's name (screen readers).</summary>
    public override string ToString() => Track.ToString();
}

/// <summary>An artist and how often their songs were played (Stats page).</summary>
public sealed class ArtistPlays(string name, ArtistGroup? artist, int rank, int plays, int songs, TimeSpan listened) : LiveListened(listened)
{
    public string Name { get; } = name;

    /// <summary>The artist in the library (for the picture and opening their page).</summary>
    public ArtistGroup? Artist { get; } = artist;

    public int Rank { get; } = rank;

    public int Plays { get; } = plays;

    /// <summary>How many different songs of theirs were played.</summary>
    public int Songs { get; } = songs;
}

/// <summary>An album and how often its songs were played (Stats page).</summary>
public sealed class AlbumPlays(AlbumGroup album, int rank, int plays, int songs, TimeSpan listened) : LiveListened(listened)
{
    public AlbumGroup Album { get; } = album;

    public int Rank { get; } = rank;

    public int Plays { get; } = plays;

    public int Songs { get; } = songs;
}

/// <summary>
/// A Stats row's time listened, which goes up while its song plays (<see cref="ShowLive"/>) without the stats being
/// worked out again.
/// </summary>
public abstract class LiveListened(TimeSpan listened) : INotifyPropertyChanged
{
    /// <summary>The time listened when the stats were worked out.</summary>
    public TimeSpan WorkedOut { get; } = listened;

    /// <summary>The time listened, with what was listened to since the stats were worked out.</summary>
    public TimeSpan Listened { get; private set; } = listened;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Shows <paramref name="since"/> more than when the stats were worked out.</summary>
    public void ShowLive(TimeSpan since)
    {
        var listened = WorkedOut + (since > TimeSpan.Zero ? since : TimeSpan.Zero);
        if (listened != Listened)
        {
            Listened = listened;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Listened)));
        }
    }
}

/// <summary>One play in the listening history (Stats page).</summary>
public sealed class HistoryEntry(Track track, long playedUtcTicks) : ITrackItem
{
    public Track Track { get; } = track;

    public long PlayedUtcTicks { get; } = playedUtcTicks;

    /// <summary>"Artist - Title": a list row's name (screen readers).</summary>
    public override string ToString() => Track.ToString();
}

/// <summary>
/// What was played in a period: the most played songs, artists and albums, and the history (newest first). Only songs
/// in the library right now are included (plays of a song that's away wait for it).
/// </summary>
public sealed class PlayStats
{
    private PlayStats(List<SongPlays> songs, List<ArtistPlays> artists, List<AlbumPlays> albums, List<HistoryEntry> history, TimeSpan listened)
    {
        Songs = songs;
        Artists = artists;
        Albums = albums;
        History = history;
        Listened = listened;
    }

    public static PlayStats Empty { get; } = new([], [], [], [], TimeSpan.Zero);

    /// <summary>Most played first.</summary>
    public IReadOnlyList<SongPlays> Songs { get; }

    public IReadOnlyList<ArtistPlays> Artists { get; }

    public IReadOnlyList<AlbumPlays> Albums { get; }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<HistoryEntry> History { get; }

    public int TotalPlays => History.Count;

    public TimeSpan Listened { get; }

    /// <summary>
    /// Where a period starts (local time): the last 7 or 30 days including today, this calendar year; null for all time.
    /// </summary>
    public static DateTime? PeriodStart(StatsPeriod period, DateTime now) => period switch
    {
        StatsPeriod.Week => now.Date.AddDays(-6),
        StatsPeriod.Month => now.Date.AddDays(-29),
        StatsPeriod.Year => new DateTime(now.Year, 1, 1, 0, 0, 0, now.Kind),
        _ => null,
    };

    /// <summary>Works out the stats for the plays from <paramref name="sinceUtcTicks"/> on (all of them if null).</summary>
    /// <param name="shortListens">Listening that didn't become a play: it adds to the time listened (in all, and of
    /// songs that were played in the period), not to plays.</param>
    /// <param name="byTime">Rank by the time listened (songs listened to without a play counted come in too), not by plays.</param>
    public static PlayStats Compute(IEnumerable<PlayRecord> plays, long? sinceUtcTicks, Func<string, Track?> findTrack, LibraryIndex index,
        IEnumerable<ShortListen>? shortListens = null, bool byTime = false)
    {
        var history = new List<HistoryEntry>();
        var bySong = new Dictionary<Track, (int Plays, long Last, long Ms)>(ReferenceEqualityComparer.Instance);
        long totalMs = 0;
        foreach (var play in plays)
        {
            if ((sinceUtcTicks is { } since && play.PlayedUtcTicks < since) || findTrack(play.Path) is not { } track)
            {
                continue;
            }

            history.Add(new HistoryEntry(track, play.PlayedUtcTicks));
            totalMs += play.ListenedMs;
            var counts = bySong.GetValueOrDefault(track);
            bySong[track] = (counts.Plays + 1, Math.Max(counts.Last, play.PlayedUtcTicks), counts.Ms + play.ListenedMs);
        }

        foreach (var listen in shortListens ?? [])
        {
            if ((sinceUtcTicks is { } since && listen.DayUtcTicks < since) || findTrack(listen.Path) is not { } track)
            {
                continue;
            }

            totalMs += listen.ListenedMs;
            if (bySong.TryGetValue(track, out var counts))
            {
                bySong[track] = counts with { Ms = counts.Ms + listen.ListenedMs };
            }
            else if (byTime)
            {
                bySong[track] = (0, 0, listen.ListenedMs); // listened to, never long enough for a play
            }
        }

        history = history.OrderByDescending(h => h.PlayedUtcTicks).ToList();

        var songs = (byTime
                ? bySong.OrderByDescending(s => s.Value.Ms).ThenByDescending(s => s.Value.Plays)
                : bySong.OrderByDescending(s => s.Value.Plays).ThenByDescending(s => s.Value.Ms))
            .ThenByDescending(s => s.Value.Last)
            .Select((s, i) => new SongPlays(s.Key, i + 1, s.Value.Plays, s.Value.Last, TimeSpan.FromMilliseconds(s.Value.Ms)))
            .ToList();

        var artists = songs
            .GroupBy(s => LibraryIndex.MainArtist(s.Track), StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (Name: g.Key, Artist: index.FindArtist(g.Key), Plays: g.Sum(s => s.Plays), Songs: g.Count(), Ms: g.Sum(s => s.Listened.Ticks)))
            .OrderByDescending(a => byTime ? a.Ms : a.Plays)
            .ThenByDescending(a => byTime ? a.Plays : a.Ms)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select((a, i) => new ArtistPlays(a.Artist?.Name ?? a.Name, a.Artist, i + 1, a.Plays, a.Songs, TimeSpan.FromTicks(a.Ms)))
            .ToList();

        var albumSongs = new Dictionary<AlbumGroup, List<SongPlays>>(ReferenceEqualityComparer.Instance);
        foreach (var song in songs)
        {
            if (index.FindAlbumOf(song.Track) is { IsUnknown: false } album)
            {
                if (!albumSongs.TryGetValue(album, out var list))
                {
                    albumSongs[album] = list = [];
                }

                list.Add(song);
            }
        }

        var albums = albumSongs
            .Select(g => (Album: g.Key, Plays: g.Value.Sum(s => s.Plays), Songs: g.Value.Count, Ms: g.Value.Sum(s => s.Listened.Ticks)))
            .OrderByDescending(a => byTime ? a.Ms : a.Plays)
            .ThenByDescending(a => byTime ? a.Plays : a.Ms)
            .ThenBy(a => a.Album.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select((a, i) => new AlbumPlays(a.Album, i + 1, a.Plays, a.Songs, TimeSpan.FromTicks(a.Ms)))
            .ToList();

        return new PlayStats(songs, artists, albums, history, TimeSpan.FromMilliseconds(totalMs));
    }
}
