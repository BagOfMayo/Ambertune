using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>
/// How many times an artist's or album's songs were played, all together ("Most played" on the Artists and Albums
/// pages). Counted once per group and kept until <see cref="Reset"/> (after new plays, or a rebuilt library).
/// </summary>
public sealed class GroupPlays(Func<IEnumerable<PlayRecord>> plays)
{
    private readonly Dictionary<object, int> _byGroup = new(ReferenceEqualityComparer.Instance);
    private IReadOnlyDictionary<string, int>? _byPath;

    /// <summary>Forgets the counts (they're counted again when asked for).</summary>
    public void Reset()
    {
        _byPath = null;
        _byGroup.Clear();
    }

    public int Of(ArtistGroup artist) => Of(artist, artist.Tracks);

    public int Of(AlbumGroup album) => Of(album, album.Tracks);

    /// <summary>The most played first; "Unknown Artist" last; as often: the most songs, then A to Z.</summary>
    public int CompareArtists(ArtistGroup a, ArtistGroup b)
    {
        if (a.IsUnknown != b.IsUnknown)
        {
            return a.IsUnknown ? 1 : -1;
        }

        var byPlays = Of(b).CompareTo(Of(a));
        return byPlays != 0 ? byPlays : LibraryIndex.CompareByMostSongs(a, b);
    }

    /// <summary>The most played first; as often: by name.</summary>
    public int CompareAlbums(AlbumGroup a, AlbumGroup b)
    {
        var byPlays = Of(b).CompareTo(Of(a));
        return byPlays != 0 ? byPlays : StringComparer.CurrentCultureIgnoreCase.Compare(a.Title, b.Title);
    }

    private int Of(object group, IReadOnlyList<Track> tracks)
    {
        if (!_byGroup.TryGetValue(group, out var count))
        {
            _byPath ??= MoreByArtist.CountPlays(plays());
            count = tracks.Sum(t => _byPath.GetValueOrDefault(t.FilePath));
            _byGroup[group] = count;
        }

        return count;
    }
}
