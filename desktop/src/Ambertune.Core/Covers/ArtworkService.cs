using Ambertune.Core.Data;

namespace Ambertune.Core.Covers;

/// <summary>
/// Pictures for albums, artists, genres and years themselves: an album cover, an artist photo, a genre's picture. They
/// are shown instead of the picture taken from the songs, live only in Ambertune's library, and never change the songs
/// or their files (an album's songs can each keep a different cover). Use from the UI thread.
/// </summary>
public sealed class ArtworkService
{
    private readonly CoverStore _store;
    private readonly ArtworkRepository _repository;
    private readonly Dictionary<string, string> _albums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _artists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _genres = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _years = new(StringComparer.Ordinal);

    public ArtworkService(CoverStore store, ArtworkRepository repository)
    {
        _store = store;
        _repository = repository;
    }

    /// <summary>Raised after a picture was set or removed (or all were loaded).</summary>
    public event EventHandler? Changed;

    /// <summary>Album key → cover id.</summary>
    public IReadOnlyDictionary<string, string> AlbumCovers => _albums;

    /// <summary>Artist key → cover id.</summary>
    public IReadOnlyDictionary<string, string> ArtistPictures => _artists;

    /// <summary>Genre key → cover id.</summary>
    public IReadOnlyDictionary<string, string> GenreCovers => _genres;

    /// <summary>Year or decade key → cover id.</summary>
    public IReadOnlyDictionary<string, string> YearCovers => _years;

    public async Task LoadAsync()
    {
        var rows = await Task.Run(_repository.GetAll);
        _albums.Clear();
        _artists.Clear();
        _genres.Clear();
        _years.Clear();
        foreach (var row in rows)
        {
            Map(row.Kind)[row.Key] = row.CoverId;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Stores <paramref name="image"/> as the album's, artist's, genre's or year's own picture and returns its cover id.</summary>
    public async Task<string> SetAsync(ArtworkKind kind, string key, byte[] image)
    {
        var coverId = await Task.Run(() =>
        {
            var id = _store.Save(image);
            _repository.Set(kind, key, id);
            return id;
        });

        Map(kind)[key] = coverId;
        Changed?.Invoke(this, EventArgs.Empty);
        return coverId;
    }

    /// <summary>Removes the own picture, so it shows its songs' cover again.</summary>
    public void Clear(ArtworkKind kind, string key)
    {
        if (Map(kind).Remove(key))
        {
            _repository.Delete(kind, key);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Lets a picture follow its album, artist, genre or year to a new key after a rename (if the new key has none yet).</summary>
    public void Rename(ArtworkKind kind, string oldKey, string newKey)
    {
        var map = Map(kind);
        if (oldKey == newKey || !map.TryGetValue(oldKey, out var coverId) || map.ContainsKey(newKey))
        {
            return;
        }

        if (_repository.Rename(kind, oldKey, newKey))
        {
            map.Remove(oldKey);
            map[newKey] = coverId;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private Dictionary<string, string> Map(ArtworkKind kind) => kind switch
    {
        ArtworkKind.Album => _albums,
        ArtworkKind.Genre => _genres,
        ArtworkKind.Year => _years,
        _ => _artists,
    };
}
