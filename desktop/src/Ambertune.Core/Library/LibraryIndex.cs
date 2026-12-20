using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>The keys of albums (with artists' selections), artists, and genres and years (<see cref="TagGroup.Key"/>).</summary>
public sealed record GroupKeys(HashSet<string> Albums, HashSet<string> Artists, HashSet<string> Tags)
{
    public static GroupKeys None => new([], [], []);

    /// <summary>Adds the other's keys to these.</summary>
    public GroupKeys With(GroupKeys other)
    {
        Albums.UnionWith(other.Albums);
        Artists.UnionWith(other.Artists);
        Tags.UnionWith(other.Tags);
        return this;
    }

    /// <summary>Takes out the keys the other has.</summary>
    public GroupKeys Without(GroupKeys other)
    {
        Albums.ExceptWith(other.Albums);
        Artists.ExceptWith(other.Artists);
        Tags.ExceptWith(other.Tags);
        return this;
    }

    public bool Any => Albums.Count + Artists.Count + Tags.Count > 0;
}

/// <summary>An album: tracks sharing an album title and album artist, in disc/track order.</summary>
public sealed class AlbumGroup : ObservableObject
{
    private string? _coverId;
    private string? _ownCoverId;
    private long? _likedUtcTicks;

    internal AlbumGroup(string key, string title, string artist, List<Track> tracks, bool isUnknown)
    {
        tracks.Sort(LibraryIndex.CompareAlbumOrder);
        Key = key;
        Title = title;
        Artist = artist;
        Tracks = tracks;
        IsUnknown = isUnknown;
        Year = tracks.Where(t => t.Year > 0).GroupBy(t => t.Year).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).Select(g => g.Key).FirstOrDefault();
        RefreshCover();
        Duration = TimeSpan.FromTicks(tracks.Sum(t => t.Duration.Ticks));
        LatestAddedUtcTicks = tracks.Count == 0 ? 0 : tracks.Max(t => t.DateAddedUtcTicks);
    }

    /// <summary>Stable identity across index rebuilds (normalized album artist + title).</summary>
    public string Key { get; }

    public string Title { get; }

    /// <summary>Album artist, the single track artist, or "Various Artists".</summary>
    public string Artist { get; }

    public int Year { get; }

    public IReadOnlyList<Track> Tracks { get; }

    /// <summary>The album's own cover if it has one, else the first song's cover (in album order).</summary>
    public string? CoverId
    {
        get => _coverId;
        private set => SetProperty(ref _coverId, value);
    }

    /// <summary>A cover set for the album itself in Ambertune (null when the cover comes from its songs).</summary>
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

    public TimeSpan Duration { get; }

    public long LatestAddedUtcTicks { get; }

    /// <summary>When the user liked the album (UTC ticks), or null. Kept by the like service, by album key.</summary>
    public long? LikedUtcTicks
    {
        get => _likedUtcTicks;
        internal set
        {
            if (SetProperty(ref _likedUtcTicks, value))
            {
                OnPropertyChanged(nameof(IsLiked));
            }
        }
    }

    public bool IsLiked => LikedUtcTicks is not null;

    /// <summary>The catch-all group for songs without album information.</summary>
    public bool IsUnknown { get; }

    /// <summary>
    /// For an album on an artist's page made of that artist's songs (rather than a whole album credited to them): the
    /// album its first song belongs to in the Albums tab. Null for regular albums.
    /// </summary>
    public AlbumGroup? Source { get; internal init; }

    /// <summary>An artist's own selection of songs from an album (see <see cref="Source"/>).</summary>
    public bool IsArtistSelection => Source is not null;

    public string Subtitle => Year > 0 ? $"{Artist} · {Year}" : Artist;

    /// <summary>Picks the cover again after songs' covers changed in place.</summary>
    internal void RefreshCover() =>
        CoverId = OwnCoverId ?? Source?.OwnCoverId ?? Tracks.Select(t => t.CoverId).FirstOrDefault(id => id is not null);

    public override string ToString() => $"{Artist} - {Title}";
}

/// <summary>
/// An artist with every song they perform on (including features), their albums, and the albums they're only featured on.
/// </summary>
public sealed class ArtistGroup : ObservableObject
{
    private string? _coverId;
    private string? _ownCoverId;

    internal ArtistGroup(string key, string name, List<Track> tracks, IReadOnlyList<AlbumGroup> albums,
        IReadOnlyList<AlbumGroup> featuredAlbums, bool isUnknown)
    {
        tracks.Sort(LibraryIndex.CompareArtistOrder);
        Key = key;
        Name = name;
        Tracks = tracks;
        Albums = albums;
        FeaturedAlbums = featuredAlbums;
        IsUnknown = isUnknown;
        RefreshCover();
        Duration = TimeSpan.FromTicks(tracks.Sum(t => t.Duration.Ticks));
    }

    public string Key { get; }

    public string Name { get; }

    public IReadOnlyList<Track> Tracks { get; }

    /// <summary>
    /// The artist's albums, newest first: every album title among the songs where they're the main artist, whoever the
    /// album is credited to, and albums credited to them. An album credited to them that holds all of these songs is
    /// shown whole; otherwise the album shows just their songs. Their songs without an album come last, as an
    /// "Unknown Album" (<see cref="AlbumGroup.IsUnknown"/>), which isn't counted as an album.
    /// </summary>
    public IReadOnlyList<AlbumGroup> Albums { get; }

    /// <summary>
    /// The albums they're only featured on (none of the album's songs has them as the main artist, and it isn't
    /// credited to them), newest first, each with just the songs they're on; then their featured songs without an album,
    /// as an "Unknown Album". None of these count as their albums.
    /// </summary>
    public IReadOnlyList<AlbumGroup> FeaturedAlbums { get; }

    /// <summary>How many albums the artist has: <see cref="Albums"/> without the "Unknown Album" of loose songs.</summary>
    public int AlbumCount => Albums.Count(a => !a.IsUnknown);

    /// <summary>The artist's own picture if it has one, else the first album cover, else the first song cover.</summary>
    public string? CoverId
    {
        get => _coverId;
        private set => SetProperty(ref _coverId, value);
    }

    /// <summary>A picture set for the artist itself in Ambertune (null when it comes from their albums and songs).</summary>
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

    public TimeSpan Duration { get; }

    public bool IsUnknown { get; }

    public string Summary
    {
        get
        {
            var songs = Tracks.Count == 1 ? "1 song" : $"{Tracks.Count} songs";
            return AlbumCount switch
            {
                0 => songs,
                1 => $"1 album · {songs}",
                _ => $"{AlbumCount} albums · {songs}",
            };
        }
    }

    /// <summary>Picks the cover again after songs' covers changed in place (refresh the albums first).</summary>
    internal void RefreshCover() =>
        CoverId = OwnCoverId
                  ?? Albums.Select(a => a.CoverId).FirstOrDefault(id => id is not null)
                  ?? Tracks.Select(t => t.CoverId).FirstOrDefault(id => id is not null);

    public override string ToString() => Name;
}

/// <summary>
/// Groups the library into albums and artists. Immutable snapshot: rebuild it (cheaply) when the library changes.
/// </summary>
public sealed partial class LibraryIndex
{
    public const string VariousArtists = "Various Artists";
    public const string UnknownAlbumKey = "\u001Funknown";

    // Keys of whole albums (WholeAlbumOf): the prefix, the album's title, then its folders.
    private const string WholeAlbumPrefix = "\u001Fwhole\u001F";

    private static readonly string[] FeatureSeparators = [",", "&", " and ", ";"];
    private readonly Dictionary<string, ArtistGroup> _artistsByKey;
    private readonly Dictionary<string, AlbumGroup> _albumsByKey;
    private readonly Dictionary<Track, AlbumGroup> _albumByTrack;
    private readonly Dictionary<string, AlbumGroup> _wholeAlbums = new(StringComparer.Ordinal); // made on demand
    private readonly List<AlbumGroup> _artistSelections;
    private readonly Dictionary<string, TagGroup> _tagsByKey;

    private LibraryIndex(List<ArtistGroup> artists, List<AlbumGroup> albums, List<TagGroup> genres, List<TagGroup> years)
    {
        Artists = artists;
        Albums = albums;
        Genres = genres;
        Years = years;
        _tagsByKey = genres.Concat(years).ToDictionary(g => g.Key);
        _artistsByKey = artists.ToDictionary(a => a.Key);
        _albumsByKey = albums.ToDictionary(a => a.Key);
        _artistSelections = artists.SelectMany(a => a.Albums.Concat(a.FeaturedAlbums)).Where(a => a.IsArtistSelection).ToList();
        foreach (var selection in _artistSelections)
        {
            _albumsByKey[selection.Key] = selection;
        }

        _albumByTrack = new Dictionary<Track, AlbumGroup>(ReferenceEqualityComparer.Instance);
        foreach (var album in albums)
        {
            foreach (var track in album.Tracks)
            {
                _albumByTrack[track] = album;
            }
        }
    }

    public static LibraryIndex Empty { get; } = new([], [], [], []);

    /// <summary>Artists sorted by name (ignoring a leading "The"), "Unknown Artist" last.</summary>
    public IReadOnlyList<ArtistGroup> Artists { get; }

    /// <summary>Albums sorted by title, "Unknown Album" last.</summary>
    public IReadOnlyList<AlbumGroup> Albums { get; }

    /// <summary>Genres by name, "No genre" last.</summary>
    public IReadOnlyList<TagGroup> Genres { get; }

    /// <summary>Decades, newest first, each followed by its years; "No year" last.</summary>
    public IReadOnlyList<TagGroup> Years { get; }

    /// <summary>A genre, year or decade by key.</summary>
    public TagGroup? FindTagGroup(string key) => _tagsByKey.GetValueOrDefault(key);

    public ArtistGroup? FindArtist(string name) => _artistsByKey.GetValueOrDefault(Normalize(name));

    /// <summary>An album by key: a regular album, an artist's selection of songs from one, or a whole album (<see cref="WholeAlbumOf"/>).</summary>
    public AlbumGroup? FindAlbum(string key) =>
        _albumsByKey.GetValueOrDefault(key)
        ?? (key.StartsWith(WholeAlbumPrefix, StringComparison.Ordinal) ? _wholeAlbums.GetValueOrDefault(key) ?? BuildWholeAlbum(key) : null);

    /// <summary>
    /// The album <paramref name="track"/> is on, with every song on it: the songs with the album's title in the album's
    /// folders, whatever their album artist (songs tagged with their own artist as the album artist make several
    /// albums of one otherwise). Usually that's just <see cref="FindAlbumOf"/>; null for a song without an album.
    /// </summary>
    public AlbumGroup? WholeAlbumOf(Track track)
    {
        if (FindAlbumOf(track) is not { IsUnknown: false } album)
        {
            return null;
        }

        var folders = album.Tracks.Select(FolderOf).Distinct().Order(StringComparer.Ordinal);
        return FindAlbum(WholeAlbumPrefix + Normalize(album.Title) + "\u001F" + string.Join("\u001E", folders)) ?? album;
    }

    private static string FolderOf(Track track) => Normalize(Path.GetDirectoryName(track.FilePath) ?? "");

    // A whole album by its key (kept, so the same album is found again until the index is rebuilt).
    private AlbumGroup? BuildWholeAlbum(string key)
    {
        var parts = key[WholeAlbumPrefix.Length..].Split('\u001F');
        if (parts.Length != 2)
        {
            return null;
        }

        var folders = parts[1].Split('\u001E').ToHashSet(StringComparer.Ordinal);
        var pieces = Albums.Where(a => !a.IsUnknown && Normalize(a.Title) == parts[0])
            .Select(a => (Album: a, Tracks: a.Tracks.Where(t => folders.Contains(FolderOf(t))).ToList()))
            .Where(p => p.Tracks.Count > 0)
            .ToList();
        if (pieces.Count == 0)
        {
            return null;
        }

        if (pieces.Count == 1 && pieces[0].Tracks.Count == pieces[0].Album.Tracks.Count)
        {
            return pieces[0].Album; // one album already has them all
        }

        var artists = pieces.Select(p => p.Album.Artist).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var whole = new AlbumGroup(key, pieces[0].Album.Title, artists.Count == 1 ? artists[0] : VariousArtists,
            pieces.SelectMany(p => p.Tracks).ToList(), isUnknown: false);
        _wholeAlbums[key] = whole; // not among the keys pictures and likes are kept by
        return whole;
    }

    /// <summary>Keys of every album that can show a picture: regular albums and artists' selections.</summary>
    public IEnumerable<string> AllAlbumKeys => _albumsByKey.Keys;

    /// <summary>The keys pictures and likes are kept by: every album (with artists' selections), artist, genre and year.</summary>
    public GroupKeys Keys => new(
        AllAlbumKeys.ToHashSet(StringComparer.Ordinal),
        Artists.Select(a => a.Key).ToHashSet(StringComparer.Ordinal),
        Genres.Concat(Years).Select(g => g.Key).ToHashSet(StringComparer.Ordinal));

    public AlbumGroup? FindAlbumOf(Track track) => _albumByTrack.GetValueOrDefault(track);

    /// <summary>Gives albums and artists the pictures set for them in Ambertune (by key); the others use their songs' covers.</summary>
    public void ApplyArtwork(IReadOnlyDictionary<string, string> albumCovers, IReadOnlyDictionary<string, string> artistPictures,
        IReadOnlyDictionary<string, string>? genreCovers = null, IReadOnlyDictionary<string, string>? yearCovers = null)
    {
        foreach (var genre in Genres)
        {
            genre.OwnCoverId = genreCovers?.GetValueOrDefault(genre.Key);
        }

        foreach (var year in Years)
        {
            year.OwnCoverId = yearCovers?.GetValueOrDefault(year.Key);
        }

        foreach (var album in Albums.Concat(_artistSelections))
        {
            album.OwnCoverId = albumCovers.GetValueOrDefault(album.Key);
        }

        foreach (var artist in Artists)
        {
            artist.OwnCoverId = artistPictures.GetValueOrDefault(artist.Key);
        }

        RefreshCovers(); // artists without a picture of their own may show a changed album cover
    }

    /// <summary>Marks the liked albums (album key → when it was liked); the others aren't liked.</summary>
    public void ApplyLikes(IReadOnlyDictionary<string, long> albumLikes)
    {
        foreach (var album in Albums.Concat(_artistSelections))
        {
            album.LikedUtcTicks = albumLikes.TryGetValue(album.Key, out var ticks) ? ticks : null;
        }
    }

    /// <summary>Every album that can be liked: regular albums and artists' selections.</summary>
    public IEnumerable<AlbumGroup> AllAlbums => Albums.Concat(_artistSelections);

    /// <summary>Re-picks album and artist covers after songs' covers changed in place (no rebuild needed).</summary>
    public void RefreshCovers()
    {
        foreach (var album in Albums.Concat(_artistSelections)) // regular albums first: selections fall back to them
        {
            album.RefreshCover();
        }

        foreach (var artist in Artists)
        {
            artist.RefreshCover();
        }

        foreach (var group in Genres.Concat(Years))
        {
            group.RefreshCover();
        }
    }

    public static LibraryIndex Build(IEnumerable<Track> tracks)
    {
        var all = tracks.ToList();
        var albums = BuildAlbums(all);
        var artists = BuildArtists(all, albums);
        var genres = BuildGenres(all, albums);
        var years = BuildYears(all, albums);

        albums.Sort((a, b) => a.IsUnknown != b.IsUnknown
            ? a.IsUnknown.CompareTo(b.IsUnknown)
            : string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase));
        return new LibraryIndex(artists, albums, genres, years);
    }

    /// <summary>The performer a song belongs to, without featured guests ("A feat. B" or "A starring B" → "A").</summary>
    public static string MainArtist(Track track)
    {
        var artist = track.Artist.Trim();
        var match = FeaturingInArtist().Match(artist);
        var main = match.Success ? match.Groups["main"].Value.Trim() : artist;
        return main.Length > 0 ? main : Track.UnknownArtist;
    }

    /// <summary>
    /// Main artist first, then featured artists from the artist field and from "(feat. X)" or "(Starring X)" in the title.
    /// </summary>
    public static IReadOnlyList<string> ArtistNames(Track track)
    {
        var names = new List<string> { MainArtist(track) };
        var artistMatch = FeaturingInArtist().Match(track.Artist.Trim());
        if (artistMatch.Success)
        {
            AddFeatured(names, artistMatch.Groups["rest"].Value);
        }

        foreach (Match titleMatch in FeaturingInTitle().Matches(track.Title))
        {
            AddFeatured(names, titleMatch.Groups["rest"].Value);
        }

        return names;
    }

    /// <summary>Name used for sorting: case-insensitive and without a leading "The ".</summary>
    public static string SortName(string name) =>
        name.StartsWith("The ", StringComparison.OrdinalIgnoreCase) && name.Length > 4 ? name[4..] : name;

    /// <summary>The Artists page's default order: the artists with the most songs first (ties by name), Unknown Artist last.</summary>
    public static int CompareByMostSongs(ArtistGroup a, ArtistGroup b)
    {
        if (a.IsUnknown != b.IsUnknown)
        {
            return a.IsUnknown ? 1 : -1;
        }

        var bySongs = b.Tracks.Count.CompareTo(a.Tracks.Count);
        return bySongs != 0 ? bySongs : string.Compare(SortName(a.Name), SortName(b.Name), StringComparison.CurrentCultureIgnoreCase);
    }

    internal static string Normalize(string value) => value.Trim().ToLowerInvariant();

    internal static int CompareAlbumOrder(Track a, Track b)
    {
        var result = Math.Max(a.DiscNumber, 1).CompareTo(Math.Max(b.DiscNumber, 1));
        if (result != 0)
        {
            return result;
        }

        result = NumberOrLast(a.TrackNumber).CompareTo(NumberOrLast(b.TrackNumber));
        if (result != 0)
        {
            return result;
        }

        result = string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
        return result != 0 ? result : string.Compare(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase);
    }

    internal static int CompareArtistOrder(Track a, Track b)
    {
        var aUnknown = IsUnknownAlbum(a);
        var bUnknown = IsUnknownAlbum(b);
        if (aUnknown != bUnknown)
        {
            return aUnknown.CompareTo(bUnknown);
        }

        var result = string.Compare(a.Album, b.Album, StringComparison.CurrentCultureIgnoreCase);
        return result != 0 ? result : CompareAlbumOrder(a, b);
    }

    private static List<AlbumGroup> BuildAlbums(List<Track> tracks)
    {
        // Pass 1: decide each track's album artist. Without an album-artist tag, look at the other tracks with the
        // same album title in the same folder: one artist → theirs; several with distinct track numbers → a
        // compilation ("Various Artists"); otherwise they are different albums that share a title.
        var effectiveArtist = new Dictionary<Track, string>(ReferenceEqualityComparer.Instance);
        var unknown = new List<Track>();
        var untaggedBuckets = new Dictionary<string, List<Track>>();
        foreach (var track in tracks)
        {
            if (IsUnknownAlbum(track))
            {
                unknown.Add(track);
            }
            else if (!string.IsNullOrWhiteSpace(track.AlbumArtist))
            {
                effectiveArtist[track] = track.AlbumArtist.Trim();
            }
            else
            {
                var bucketKey = Normalize(Path.GetDirectoryName(track.FilePath) ?? "") + "\u001F" + Normalize(track.Album);
                if (!untaggedBuckets.TryGetValue(bucketKey, out var bucket))
                {
                    untaggedBuckets[bucketKey] = bucket = [];
                }

                bucket.Add(track);
            }
        }

        foreach (var bucket in untaggedBuckets.Values)
        {
            var artistCount = bucket.Select(t => Normalize(MainArtist(t))).Distinct().Count();
            var isCompilation = artistCount > 1 && HasDistinctTrackNumbers(bucket);
            foreach (var track in bucket)
            {
                effectiveArtist[track] = isCompilation ? VariousArtists : MainArtist(track);
            }
        }

        // Pass 2: group by (album artist, title). This also merges albums split across folders (CD1/CD2).
        var albums = effectiveArtist
            .GroupBy(pair => Normalize(pair.Value) + "\u001F" + Normalize(pair.Key.Album))
            .Select(group =>
            {
                var first = group.First();
                return new AlbumGroup(group.Key, first.Key.Album.Trim(), first.Value, group.Select(p => p.Key).ToList(), isUnknown: false);
            })
            .ToList();

        if (unknown.Count > 0)
        {
            var artists = unknown.Select(MainArtist).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            albums.Add(new AlbumGroup(UnknownAlbumKey, Track.UnknownAlbum, artists.Count == 1 ? artists[0] : VariousArtists, unknown, isUnknown: true));
        }

        return albums;
    }

    private static List<ArtistGroup> BuildArtists(List<Track> tracks, List<AlbumGroup> albums)
    {
        var byKey = new Dictionary<string, (string Name, List<Track> Tracks)>();
        foreach (var track in tracks)
        {
            // ArtistNames never repeats a name for one track, so each track is added to an artist at most once.
            foreach (var name in ArtistNames(track))
            {
                var key = Normalize(name);
                if (!byKey.TryGetValue(key, out var entry))
                {
                    byKey[key] = entry = (name, []);
                }

                entry.Tracks.Add(track);
            }
        }

        var credited = albums
            .Where(a => !a.IsUnknown)
            .GroupBy(a => Normalize(a.Artist))
            .ToDictionary(g => g.Key, g => g.ToList());
        var albumOf = new Dictionary<Track, AlbumGroup>(ReferenceEqualityComparer.Instance);
        foreach (var album in albums)
        {
            foreach (var track in album.Tracks)
            {
                albumOf[track] = album;
            }
        }

        var unknownKey = Normalize(Track.UnknownArtist);
        return byKey
            .Select(pair =>
            {
                var (own, featured) = ArtistAlbums(pair.Key, pair.Value.Name, pair.Value.Tracks, albumOf, credited.GetValueOrDefault(pair.Key) ?? []);
                return new ArtistGroup(pair.Key, pair.Value.Name, pair.Value.Tracks, own, featured, pair.Key == unknownKey);
            })
            .OrderBy(a => a.IsUnknown)
            .ThenBy(a => SortName(a.Name), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    // An artist's albums: their songs grouped by album title. When one album credited to the artist holds all of a
    // title's songs, that whole album is shown; otherwise (songs spread over albums, or an album credited to someone
    // else, like a game or a compilation) an album of just their songs. Albums credited to them without any of their
    // own performances are shown whole too. A title where they're only featured (no song of it has them as the main
    // artist, and it isn't credited to them) goes to the featured albums instead. Songs without an album come last in
    // each list, as an "Unknown Album": their own ones, and the ones they're featured on.
    private static (List<AlbumGroup> Own, List<AlbumGroup> Featured) ArtistAlbums(string artistKey, string artistName, List<Track> tracks,
        Dictionary<Track, AlbumGroup> albumOf, List<AlbumGroup> credited)
    {
        var own = new List<AlbumGroup>();
        var featured = new List<AlbumGroup>();
        bool IsMain(Track track) => Normalize(MainArtist(track)) == artistKey;
        foreach (var title in tracks.Where(t => !IsUnknownAlbum(t)).GroupBy(t => Normalize(t.Album)))
        {
            var songs = title.ToList();
            var homes = songs.Select(t => albumOf.GetValueOrDefault(t)).Distinct().ToList();
            var source = homes.FirstOrDefault(h => h is not null);
            var key = $"\u001Eartist\u001F{artistKey}\u001F{title.Key}";
            if (homes is [{ } home] && Normalize(home.Artist) == artistKey)
            {
                own.Add(home);
            }
            else if (songs.Any(IsMain) || homes.Any(h => h is not null && Normalize(h.Artist) == artistKey))
            {
                own.Add(new AlbumGroup(key, songs[0].Album.Trim(), artistName, songs, isUnknown: false) { Source = source });
            }
            else
            {
                // Only featured: the album shows who it's by, with just the songs they're on.
                featured.Add(new AlbumGroup(key, songs[0].Album.Trim(), source?.Artist ?? MainArtist(songs[0]), songs, isUnknown: false) { Source = source });
            }
        }

        var titles = own.Concat(featured).Select(a => Normalize(a.Title)).ToHashSet();
        own.AddRange(credited.Where(a => !titles.Contains(Normalize(a.Title))));
        own = NewestFirst(own);
        featured = NewestFirst(featured);

        var loose = tracks.Where(IsUnknownAlbum).ToList();
        var ownLoose = loose.Where(IsMain).ToList();
        var featuredLoose = loose.Where(t => !IsMain(t)).ToList();
        if (ownLoose.Count > 0)
        {
            own.Add(new AlbumGroup($"\u001Eartist\u001F{artistKey}\u001F{UnknownAlbumKey}", Track.UnknownAlbum, artistName, ownLoose, isUnknown: true)
            {
                Source = albumOf.GetValueOrDefault(ownLoose[0]),
            });
        }

        if (featuredLoose.Count > 0)
        {
            var by = featuredLoose.Select(MainArtist).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            featured.Add(new AlbumGroup($"\u001Eartist\u001F{artistKey}\u001Ffeatured{UnknownAlbumKey}", Track.UnknownAlbum,
                by.Count == 1 ? by[0] : VariousArtists, featuredLoose, isUnknown: true)
            {
                Source = albumOf.GetValueOrDefault(featuredLoose[0]),
            });
        }

        return (own, featured);
    }

    private static void AddFeatured(List<string> names, string featured)
    {
        foreach (var part in featured.Split(FeatureSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var name = part.Trim('(', ')', '[', ']', ' ');
            if (name.Length > 0 && !names.Any(n => Normalize(n) == Normalize(name)))
            {
                names.Add(name);
            }
        }
    }

    private static bool HasDistinctTrackNumbers(List<Track> tracks) =>
        tracks.All(t => t.TrackNumber > 0)
        && tracks.Select(t => (Math.Max(t.DiscNumber, 1), t.TrackNumber)).Distinct().Count() == tracks.Count;

    private static bool IsUnknownAlbum(Track track) =>
        string.IsNullOrWhiteSpace(track.Album) || track.Album == Track.UnknownAlbum;

    private static int NumberOrLast(int number) => number > 0 ? number : int.MaxValue;

    // "A feat. B", "A ft B", "A featuring B", "A featured B", "A starring B", "A (feat. B)"
    [GeneratedRegex(@"^(?<main>.+?)\s*[\(\[]?\s*\b(?:featuring|featured|feat\.?|ft\.?|starring)\s+(?<rest>.+?)[\)\]]?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex FeaturingInArtist();

    // "Song (feat. B)", "Song [ft. B & C]", "Song (Starring B)"
    [GeneratedRegex(@"[\(\[]\s*(?:featuring|featured|feat\.?|ft\.?|starring)\s+(?<rest>[^\)\]]+)[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex FeaturingInTitle();
}
