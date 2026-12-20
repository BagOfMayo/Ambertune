using CommunityToolkit.Mvvm.ComponentModel;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

public enum TagGroupKind
{
    Genre,
    Year,

    /// <summary>Ten years ("1990s"): every song from 1990 to 1999.</summary>
    Decade,
}

/// <summary>
/// A genre, a year or a decade, for the Genres and Years pages: every song tagged with it, and the albums that mostly
/// are (an album's genre and year are those of most of its songs, so each album shows under one genre and one year).
/// </summary>
public sealed class TagGroup : ObservableObject
{
    private string? _coverId;
    private string? _ownCoverId;

    internal TagGroup(TagGroupKind kind, string key, string name, List<Track> tracks, IReadOnlyList<AlbumGroup> albums, bool isUnknown)
    {
        tracks.Sort(LibraryIndex.CompareBrowseOrder);
        Kind = kind;
        Key = key;
        Name = name;
        Tracks = tracks;
        Albums = albums;
        IsUnknown = isUnknown;
        Duration = TimeSpan.FromTicks(tracks.Sum(t => t.Duration.Ticks));
        RefreshCover();
    }

    public TagGroupKind Kind { get; }

    /// <summary>Stable identity across index rebuilds.</summary>
    public string Key { get; }

    /// <summary>"Rock", "1994", "1990s", "No genre", "No year".</summary>
    public string Name { get; }

    /// <summary>The songs, by artist, then album, then album order.</summary>
    public IReadOnlyList<Track> Tracks { get; }

    /// <summary>The albums from it, newest first.</summary>
    public IReadOnlyList<AlbumGroup> Albums { get; }

    /// <summary>Songs without a genre ("No genre") or without a year ("No year").</summary>
    public bool IsUnknown { get; }

    public bool IsDecade => Kind == TagGroupKind.Decade;

    public TimeSpan Duration { get; }

    /// <summary>Its own picture if it has one, else the first album's cover, else the first song's.</summary>
    public string? CoverId
    {
        get => _coverId;
        private set => SetProperty(ref _coverId, value);
    }

    /// <summary>A picture set for the genre or year itself in Ambertune (null when it comes from its albums and songs).</summary>
    public string? OwnCoverId
    {
        get => _ownCoverId;
        internal set
        {
            if (SetProperty(ref _ownCoverId, value))
            {
                RefreshCover();
            }
        }
    }

    /// <summary>Which pictures it keeps its own picture with: genres, or years and decades.</summary>
    public Data.ArtworkKind ArtworkKind => Kind == TagGroupKind.Genre ? Data.ArtworkKind.Genre : Data.ArtworkKind.Year;

    /// <summary>"genre", "year" or "decade", for menus and messages.</summary>
    public string KindName => Kind switch
    {
        TagGroupKind.Genre => "genre",
        TagGroupKind.Decade => "decade",
        _ => "year",
    };

    public string Summary
    {
        get
        {
            var songs = Tracks.Count == 1 ? "1 song" : $"{Tracks.Count:N0} songs";
            return Albums.Count switch
            {
                0 => songs,
                1 => $"1 album · {songs}",
                _ => $"{Albums.Count:N0} albums · {songs}",
            };
        }
    }

    /// <summary>Picks the cover again after album or song covers changed in place (refresh the albums first).</summary>
    internal void RefreshCover() =>
        CoverId = OwnCoverId
                  ?? Albums.Select(a => a.CoverId).FirstOrDefault(id => id is not null)
                  ?? Tracks.Select(t => t.CoverId).FirstOrDefault(id => id is not null);

    /// <summary>The part of a key that says what kind of group it is ("genre\u001F", "year\u001F", "decade\u001F").</summary>
    public static string KeyPrefix(string key) => key[..(key.IndexOf('\u001F') + 1)];

    public override string ToString() => Name;
}

public sealed partial class LibraryIndex
{
    public const string NoGenre = "No genre";
    public const string NoYear = "No year";

    /// <summary>
    /// The genre songs are grouped by: letters and digits only, lowercase, so "Hip-Hop", "Hip Hop" and "hip hop" are one
    /// genre. Empty for a song without a genre.
    /// </summary>
    public static string GenreKey(string? genre) =>
        string.IsNullOrWhiteSpace(genre) ? "" : new string(genre.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>By artist (ignoring a leading "The"), then album, then album order.</summary>
    internal static int CompareBrowseOrder(Track a, Track b)
    {
        var result = string.Compare(SortName(MainArtist(a)), SortName(MainArtist(b)), StringComparison.CurrentCultureIgnoreCase);
        return result != 0 ? result : CompareArtistOrder(a, b);
    }

    // A song's genres as (key, spelling) pairs; one empty pair for a song without a genre.
    private static IEnumerable<(string Key, string Name)> GenresOf(Track track)
    {
        var genres = SongGenres.Split(track.Genre).Select(g => (Key: GenreKey(g), Name: g)).Where(g => g.Key.Length > 0).DistinctBy(g => g.Key).ToList();
        return genres.Count > 0 ? genres : [("", "")];
    }

    // Genres by name, "No genre" last. Each is spelled the way most of its songs spell it. A song with several genres
    // ("Rock; Pop") is in each; an album is in every genre at least half its songs have (else its most common one).
    private static List<TagGroup> BuildGenres(List<Track> tracks, List<AlbumGroup> albums)
    {
        var albumsByKey = albums
            .Where(a => !a.IsUnknown)
            .SelectMany(a =>
            {
                var counts = a.Tracks.SelectMany(t => GenresOf(t).Select(g => g.Key)).GroupBy(k => k).ToList();
                var keys = counts.Where(c => c.Count() * 2 >= a.Tracks.Count).Select(c => c.Key).ToList();
                return (keys.Count > 0 ? keys : [MostCommon(a.Tracks.Select(t => GenresOf(t).First().Key))]).Select(key => (Key: key, Album: a));
            })
            .GroupBy(x => x.Key, x => x.Album)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<AlbumGroup>)NewestFirst(g));
        return tracks
            .SelectMany(t => GenresOf(t).Select(g => (g.Key, g.Name, Track: t)))
            .GroupBy(x => x.Key)
            .Select(g =>
            {
                var unknown = g.Key.Length == 0;
                var name = unknown
                    ? NoGenre
                    : g.GroupBy(x => x.Name)
                        .OrderByDescending(s => s.Count())
                        .ThenBy(s => s.Key, StringComparer.CurrentCulture)
                        .First().Key;
                return new TagGroup(TagGroupKind.Genre, "genre\u001F" + g.Key, name, g.Select(x => x.Track).ToList(),
                    albumsByKey.GetValueOrDefault(g.Key) ?? [], unknown);
            })
            .OrderBy(g => g.IsUnknown)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // Newest decade first, each followed by its years (newest first); "No year" last.
    private static List<TagGroup> BuildYears(List<Track> tracks, List<AlbumGroup> albums)
    {
        var known = albums.Where(a => !a.IsUnknown).ToList();
        var result = new List<TagGroup>();
        foreach (var decade in tracks.Where(t => t.Year > 0).GroupBy(t => t.Year / 10 * 10).OrderByDescending(g => g.Key))
        {
            result.Add(new TagGroup(TagGroupKind.Decade, $"decade\u001F{decade.Key}", $"{decade.Key}s", decade.ToList(),
                NewestFirst(known.Where(a => a.Year > 0 && a.Year / 10 * 10 == decade.Key)), isUnknown: false));
            foreach (var year in decade.GroupBy(t => t.Year).OrderByDescending(g => g.Key))
            {
                result.Add(new TagGroup(TagGroupKind.Year, $"year\u001F{year.Key}", year.Key.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    year.ToList(), NewestFirst(known.Where(a => a.Year == year.Key)), isUnknown: false));
            }
        }

        var undated = tracks.Where(t => t.Year <= 0).ToList();
        if (undated.Count > 0)
        {
            result.Add(new TagGroup(TagGroupKind.Year, "year\u001F0", NoYear, undated, NewestFirst(known.Where(a => a.Year <= 0)), isUnknown: true));
        }

        return result;
    }

    // The most common value; a tie goes to the value that comes first, but a known (non-empty) value beats an empty one.
    private static string MostCommon(IEnumerable<string> values)
    {
        var counts = new Dictionary<string, int>();
        var order = new List<string>();
        foreach (var value in values)
        {
            if (counts.TryGetValue(value, out var count))
            {
                counts[value] = count + 1;
            }
            else
            {
                counts[value] = 1;
                order.Add(value);
            }
        }

        var best = "";
        var bestCount = 0;
        foreach (var value in order)
        {
            var count = counts[value];
            if (count > bestCount || (count == bestCount && best.Length == 0 && value.Length > 0))
            {
                best = value;
                bestCount = count;
            }
        }

        return best;
    }

    private static List<AlbumGroup> NewestFirst(IEnumerable<AlbumGroup> albums) =>
        albums.OrderByDescending(a => a.Year).ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
}
