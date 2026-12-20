using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>"More by ARTIST" on a song's page: the artist's other songs, the most played first.</summary>
public static class MoreByArtist
{
    /// <summary>How many songs the song page lists (the artist's page has them all).</summary>
    public const int Shown = 10;

    /// <summary>
    /// The artist's songs without <paramref name="song"/>, the most played first; songs played as often go newest
    /// album first (songs without a year after those with one), then in the album's own order.
    /// </summary>
    public static IReadOnlyList<Track> Order(IReadOnlyList<Track> artistTracks, Track song, IReadOnlyDictionary<string, int> plays) =>
        artistTracks
            .Where(t => !ReferenceEquals(t, song) && !string.Equals(t.FilePath, song.FilePath, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => plays.GetValueOrDefault(t.FilePath))
            .ThenByDescending(t => t.Year)
            .ThenBy(t => t.Album, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.DiscNumber)
            .ThenBy(t => t.TrackNumber)
            .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>
    /// The artist's other albums for a song's page: the most played first (all their songs' plays together); albums
    /// played as often keep their order (the artist's page: newest first).
    /// </summary>
    public static IReadOnlyList<AlbumGroup> OrderAlbums(IEnumerable<AlbumGroup> albums, IReadOnlyDictionary<string, int> plays) =>
        albums.OrderByDescending(a => a.Tracks.Sum(t => plays.GetValueOrDefault(t.FilePath))).ToList();

    /// <summary>
    /// "More like it" on a song's page: every album <paramref name="artist"/> is on, whole (all of its songs, whoever
    /// sings them, as the album's own page has them): their own albums, albums they're featured on ("feat." in the
    /// artist or the title), and albums credited to them. The song's own album isn't among them. The most played first;
    /// played as often: the newest first, then by title.
    /// </summary>
    public static IReadOnlyList<AlbumGroup> AlbumsLikeIt(LibraryIndex index, ArtistGroup artist, Track song, IReadOnlyDictionary<string, int> plays)
    {
        var songAlbum = index.WholeAlbumOf(song);
        var albums = artist.Tracks
            .Select(index.WholeAlbumOf)
            .Concat(index.Albums
                .Where(a => !a.IsUnknown && a.Tracks.Count > 0 && LibraryIndex.Normalize(a.Artist) == artist.Key)
                .Select(a => index.WholeAlbumOf(a.Tracks[0])))
            .OfType<AlbumGroup>()
            .Where(a => !a.IsUnknown && a != songAlbum && !a.Tracks.Contains(song))
            .Distinct()
            .OrderByDescending(a => a.Year)
            .ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase);
        return OrderAlbums(albums, plays);
    }

    /// <summary>"More like it" lists at least this many albums when other albums share the song's genre.</summary>
    public const int FewAlbums = 3;

    /// <summary>At most this many same-genre albums fill a short "More like it".</summary>
    public const int MaxSameGenre = 2;

    /// <summary>
    /// "More like it" with fewer than <see cref="FewAlbums"/> albums: <paramref name="albums"/> plus albums with songs
    /// of the song's genre (any of its genres), the most played first, up to <see cref="FewAlbums"/> in all and never
    /// more than <see cref="MaxSameGenre"/> added. The song's own album and those already listed aren't added again;
    /// a song without a genre gets none.
    /// </summary>
    public static IReadOnlyList<AlbumGroup> WithSameGenre(
        IReadOnlyList<AlbumGroup> albums, LibraryIndex index, Track song, IReadOnlyDictionary<string, int> plays)
    {
        var wanted = Math.Min(MaxSameGenre, FewAlbums - albums.Count);
        var genres = SongGenres.Split(song.Genre).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (wanted <= 0 || genres.Count == 0)
        {
            return albums;
        }

        var songAlbum = index.WholeAlbumOf(song);
        var added = index.Albums
            .Where(a => !a.IsUnknown && a.Tracks.Count > 0)
            .Select(a => index.WholeAlbumOf(a.Tracks[0]))
            .OfType<AlbumGroup>()
            .Where(a => !a.IsUnknown && a != songAlbum && !a.Tracks.Contains(song) && !albums.Contains(a))
            .Distinct()
            .Where(a => a.Tracks.Any(t => SongGenres.Split(t.Genre).Any(genres.Contains)))
            .OrderByDescending(a => a.Year)
            .ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase);
        return [.. albums, .. OrderAlbums(added, plays).Take(wanted)];
    }

    /// <summary>How many times each file was played (paths compared without case).</summary>
    public static IReadOnlyDictionary<string, int> CountPlays(IEnumerable<PlayRecord> plays)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var play in plays)
        {
            counts[play.Path] = counts.GetValueOrDefault(play.Path) + 1;
        }

        return counts;
    }
}
