using Ambertune.Core.Data;
using Ambertune.Core.Models;

namespace Ambertune.Core.Library;

/// <summary>
/// The user's liked songs. Each library song's <see cref="Track.LikedUtcTicks"/> is kept in sync: songs that come into
/// the library get their like back (a like is stored by file path, so it waits while a file is away), and a file renamed
/// in Ambertune keeps it. Every change is saved immediately. Use from the UI thread.
/// </summary>
public sealed class LikeService
{
    private readonly LikeRepository _repository;
    private readonly LibraryService _library;
    private readonly Dictionary<string, long> _liked = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _albums = new(StringComparer.Ordinal);

    public LikeService(LikeRepository repository, LibraryService library)
    {
        _repository = repository;
        _library = library;
        library.Changed += OnLibraryChanged;
        library.TrackRenamed += OnTrackRenamed;
    }

    /// <summary>Raised after songs were liked or unliked, or liked songs came into or left the library.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised after an album was liked or unliked (or its like moved to a new name).</summary>
    public event EventHandler? AlbumsChanged;

    /// <summary>Liked albums: album key → when it was liked (UTC ticks). Albums not in the library keep their like.</summary>
    public IReadOnlyDictionary<string, long> AlbumLikes => _albums;

    /// <summary>The liked songs that are in the library, most recently liked first.</summary>
    public IReadOnlyList<Track> LikedTracks =>
        _library.Tracks.Where(t => t.IsLiked).OrderByDescending(t => t.LikedUtcTicks).ToList();

    public async Task LoadAsync()
    {
        var (rows, albums) = await Task.Run(() => (_repository.GetAll(), _repository.GetAlbums()));
        _albums.Clear();
        foreach (var (key, ticks) in albums)
        {
            _albums[key] = ticks;
        }

        _liked.Clear();
        foreach (var (path, ticks) in rows)
        {
            _liked[path] = ticks;
        }

        foreach (var track in _library.Tracks)
        {
            Apply(track);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        AlbumsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Likes an album (remembering when) or unlikes it.</summary>
    public void SetLiked(AlbumGroup album, bool liked)
    {
        if (album.IsLiked == liked && _albums.ContainsKey(album.Key) == liked)
        {
            return;
        }

        if (liked)
        {
            var now = DateTime.UtcNow.Ticks;
            _repository.AddAlbum(album.Key, now);
            _albums[album.Key] = now;
            album.LikedUtcTicks = now;
        }
        else
        {
            _repository.RemoveAlbum(album.Key);
            _albums.Remove(album.Key);
            album.LikedUtcTicks = null;
        }

        AlbumsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Sets when the album (by its key) was liked, null = not liked; undo uses it to bring back the old time.</summary>
    public void SetAlbumLikedTime(string key, long? ticks)
    {
        if (_albums.TryGetValue(key, out var now) ? now == ticks : ticks is null)
        {
            return;
        }

        if (ticks is { } liked)
        {
            _repository.RemoveAlbum(key);
            _repository.AddAlbum(key, liked);
            _albums[key] = liked;
        }
        else
        {
            _repository.RemoveAlbum(key);
            _albums.Remove(key);
        }

        AlbumsChanged?.Invoke(this, EventArgs.Empty); // the library browser applies it to the album
    }

    /// <summary>An album got a new name (its songs were edited together): its like follows, unless the new one is liked.</summary>
    public void RenameAlbum(string oldKey, string newKey)
    {
        if (oldKey == newKey || !_albums.TryGetValue(oldKey, out var ticks))
        {
            return;
        }

        _repository.RenameAlbum(oldKey, newKey);
        _albums.Remove(oldKey);
        _albums.TryAdd(newKey, ticks);
        AlbumsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// A copy of a song is going away (a duplicate): its like moves to the copy that stays (which keeps its own like
    /// time if it's liked too).
    /// </summary>
    public void MoveLike(Track from, Track to)
    {
        if (from.LikedUtcTicks is not { } ticks || ReferenceEquals(from, to))
        {
            return;
        }

        _repository.Remove([from.FilePath]);
        _liked.Remove(from.FilePath);
        from.LikedUtcTicks = null;
        if (to.LikedUtcTicks is null)
        {
            _repository.Add([KeyValuePair.Create(to.FilePath, ticks)]);
            _liked[to.FilePath] = ticks;
            to.LikedUtcTicks = ticks;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Likes or unlikes songs (songs already in that state are left as they are).</summary>
    /// <returns>How many songs changed.</returns>
    public int SetLiked(IReadOnlyList<Track> tracks, bool liked)
    {
        var changing = tracks.Where(t => t.IsLiked != liked).Distinct().ToList();
        if (changing.Count == 0)
        {
            return 0;
        }

        if (liked)
        {
            // Liked together, they still sort in the order given (the first one counts as the most recent).
            var now = DateTime.UtcNow.Ticks;
            var likes = changing.Select((t, i) => KeyValuePair.Create(t.FilePath, now - i)).ToList();
            _repository.Add(likes);
            for (var i = 0; i < changing.Count; i++)
            {
                _liked[changing[i].FilePath] = likes[i].Value;
                changing[i].LikedUtcTicks = likes[i].Value;
            }
        }
        else
        {
            _repository.Remove(changing.Select(t => t.FilePath).ToList());
            foreach (var track in changing)
            {
                _liked.Remove(track.FilePath);
                track.LikedUtcTicks = null;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return changing.Count;
    }

    /// <summary>
    /// Sets when each song was liked (null = not liked), as they were before a change: undo brings back the old times,
    /// so the Liked list keeps its order.
    /// </summary>
    public void SetLikedTimes(IReadOnlyList<(Track Track, long? LikedUtcTicks)> likes)
    {
        var changing = likes.Where(l => l.Track.LikedUtcTicks != l.LikedUtcTicks).DistinctBy(l => l.Track).ToList();
        if (changing.Count == 0)
        {
            return;
        }

        _repository.Remove(changing.Select(l => l.Track.FilePath).ToList());
        _repository.Add(changing.Where(l => l.LikedUtcTicks is not null).Select(l => KeyValuePair.Create(l.Track.FilePath, l.LikedUtcTicks!.Value)).ToList());
        foreach (var (track, ticks) in changing)
        {
            if (ticks is { } liked)
            {
                _liked[track.FilePath] = liked;
            }
            else
            {
                _liked.Remove(track.FilePath);
            }

            track.LikedUtcTicks = ticks;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Apply(Track track) =>
        track.LikedUtcTicks = _liked.TryGetValue(track.FilePath, out var ticks) ? ticks : null;

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        if (e.IsReset)
        {
            foreach (var track in _library.Tracks)
            {
                Apply(track);
            }

            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        var affected = e.Removed.Any(t => t.IsLiked);
        foreach (var track in e.Added)
        {
            Apply(track);
            affected |= track.IsLiked;
        }

        if (affected)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // A file renamed in Ambertune keeps its like (the database row was moved along with the rename).
    private void OnTrackRenamed(object? sender, TrackRenamedEventArgs e)
    {
        var newPath = e.Track.FilePath;
        if (string.Equals(e.OldPath, newPath, StringComparison.OrdinalIgnoreCase))
        {
            return; // only the letter case changed: same key
        }

        _liked.Remove(newPath); // a like left by an older file of that name doesn't carry over
        if (_liked.Remove(e.OldPath, out var ticks))
        {
            _liked[newPath] = ticks;
        }

        Apply(e.Track);
    }
}
