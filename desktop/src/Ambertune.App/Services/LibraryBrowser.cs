using System.Windows.Threading;
using Ambertune.Core.Covers;
using Ambertune.Core.Library;

namespace Ambertune.App.Services;

/// <summary>
/// Keeps an up-to-date <see cref="LibraryIndex"/> (albums, artists, genres, years) for the browsing pages, including the
/// pictures set for them in Ambertune. While a scan streams in changes, the index is rebuilt at most a few times
/// per second.
/// </summary>
public sealed class LibraryBrowser
{
    private readonly LibraryService _library;
    private readonly ArtworkService _artwork;
    private readonly LikeService _likes;
    private readonly DispatcherTimer _rebuildTimer;

    public LibraryBrowser(LibraryService library, ArtworkService artwork, LikeService likes)
    {
        _library = library;
        _artwork = artwork;
        _likes = likes;
        likes.AlbumsChanged += (_, _) => Index.ApplyLikes(likes.AlbumLikes); // before any page reacts to the change
        _rebuildTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _rebuildTimer.Tick += (_, _) =>
        {
            _rebuildTimer.Stop();
            Rebuild();
        };
        library.Changed += OnLibraryChanged;

        // A new cover only changes which picture albums and artists show: update them in place, without a rebuild.
        library.CoversChanged += (_, _) =>
        {
            Index.RefreshCovers();
            CoversChanged?.Invoke(this, EventArgs.Empty);
        };
        artwork.Changed += (_, _) =>
        {
            Index.ApplyArtwork(artwork.AlbumCovers, artwork.ArtistPictures, artwork.GenreCovers, artwork.YearCovers);
            CoversChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public LibraryIndex Index { get; private set; } = LibraryIndex.Empty;

    public event EventHandler? IndexChanged;

    /// <summary>Raised after covers changed (album and artist covers are already updated by then).</summary>
    public event EventHandler? CoversChanged;

    public void Rebuild()
    {
        _rebuildTimer.Stop(); // any rebuild that was pending is covered by this one
        Index = LibraryIndex.Build(_library.Tracks);
        Index.ApplyArtwork(_artwork.AlbumCovers, _artwork.ArtistPictures, _artwork.GenreCovers, _artwork.YearCovers);
        Index.ApplyLikes(_likes.AlbumLikes);
        IndexChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        if (e.IsReset)
        {
            _rebuildTimer.Stop();
            Rebuild();
        }
        else if (!_rebuildTimer.IsEnabled)
        {
            _rebuildTimer.Start(); // throttle, don't debounce: a long scan still shows progress
        }
    }
}
