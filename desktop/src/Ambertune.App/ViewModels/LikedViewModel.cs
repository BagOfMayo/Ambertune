using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Ambertune.App.Converters;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.ViewModels;

/// <summary>
/// "Liked" page: the playlists, albums and songs the user liked, most recently liked first, searchable. Playing a song
/// queues the visible liked songs.
/// </summary>
public sealed partial class LikedViewModel : TrackListViewModel, IAlbumActions
{
    private readonly LikeService _likes;
    private readonly PlaylistService _playlists;
    private readonly PlaylistViewModel _playlistPage;
    private readonly ListCollectionView _songsView;
    private readonly ListCollectionView _collectionsView;
    private readonly DispatcherTimer _searchDebounce;
    private string[] _terms = [];

    [ObservableProperty]
    private string _searchText = "";

    public LikedViewModel(TrackListServices services, LikeService likes, PlaylistService playlists, PlaylistViewModel playlistPage)
        : base(services)
    {
        _likes = likes;
        _playlists = playlists;
        _playlistPage = playlistPage;

        _songsView = (ListCollectionView)CollectionViewSource.GetDefaultView(Tracks);
        _songsView.Filter = item => _terms.Length == 0 || (item is Track track && TextSearch.Matches(track, _terms));
        SortByLikedTime();

        _collectionsView = (ListCollectionView)CollectionViewSource.GetDefaultView(Collections);
        _collectionsView.Filter = item => _terms.Length == 0 || item switch
        {
            Playlist playlist => _terms.All(term => TextSearch.Contains(playlist.Name, term)),
            AlbumGroup album => _terms.All(term => TextSearch.Contains(album.Title, term) || TextSearch.Contains(album.Artist, term)),
            _ => false,
        };

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _terms = TextSearch.SplitTerms(SearchText);
            _songsView.Refresh();
            _collectionsView.Refresh();
            RaiseCountsChanged();
        };

        likes.Changed += (_, _) => SyncSongs();
        likes.AlbumsChanged += (_, _) => SyncCollections();
        Browser.IndexChanged += (_, _) => SyncCollections(); // albums are rebuilt as the library changes
        playlists.LikedChanged += (_, _) => SyncCollections();
        playlists.Playlists.CollectionChanged += (_, _) => SyncCollections(); // loaded, created or deleted
        SyncSongs();
        SyncCollections();
    }

    /// <summary>The liked songs in the library (the list shows them through <see cref="TracksView"/>).</summary>
    public BulkObservableCollection<Track> Tracks { get; } = new();

    /// <summary>Liked playlists and albums together, most recently liked first (shown through <see cref="CollectionsView"/>).</summary>
    public ObservableCollection<object> Collections { get; } = new();

    public ICollectionView TracksView => _songsView;

    public ICollectionView CollectionsView => _collectionsView;

    /// <summary>"Playlists", "Albums" or "Playlists and albums", for the row of tiles.</summary>
    public string CollectionsTitle
    {
        get
        {
            var playlists = Collections.OfType<Playlist>().Any();
            var albums = Collections.OfType<AlbumGroup>().Any();
            return playlists && albums ? "Playlists and albums" : albums ? "Albums" : "Playlists";
        }
    }

    public string CountText
    {
        get
        {
            if (Tracks.Count == 0 && Collections.Count == 0)
            {
                return "";
            }

            var parts = new List<string>();
            if (Tracks.Count > 0)
            {
                parts.Add(_terms.Length > 0
                    ? $"{_songsView.Count:N0} of {Tracks.Count:N0} songs"
                    : $"{Count(Tracks.Count, "song")} · {TimeFormat.FormatLong(TimeSpan.FromTicks(Tracks.Sum(t => t.Duration.Ticks)))}");
            }

            var albums = Collections.OfType<AlbumGroup>().Count();
            var playlists = Collections.OfType<Playlist>().Count();
            if (albums > 0)
            {
                parts.Add(Count(albums, "album"));
            }

            if (playlists > 0)
            {
                parts.Add(Count(playlists, "playlist"));
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>Liked playlists or albums are shown (some are liked, and the search doesn't hide them all).</summary>
    public bool ShowCollections => _collectionsView.Count > 0;

    /// <summary>Nothing is liked yet: the page explains how to like things.</summary>
    public bool ShowNothingLiked => Tracks.Count == 0 && Collections.Count == 0;

    /// <summary>Playlists or albums are liked but no songs: the song list says so.</summary>
    public bool ShowNoLikedSongs => Tracks.Count == 0 && Collections.Count > 0 && _terms.Length == 0;

    public bool ShowNoMatches => _terms.Length > 0 && !ShowNothingLiked && _songsView.Count == 0 && _collectionsView.Count == 0;

    public SongActions SongActions => Actions;

    public override IReadOnlyList<Track> GetPlayContext() => _songsView.Cast<Track>().ToList();

    /// <summary>The list's own order: most recently liked first (also after sorting by a column).</summary>
    public void SortByLikedTime()
    {
        using (_songsView.DeferRefresh())
        {
            _songsView.SortDescriptions.Clear();
            _songsView.SortDescriptions.Add(new SortDescription(nameof(Track.LikedUtcTicks), ListSortDirection.Descending));
        }
    }

    /// <summary>Opens a liked playlist's page.</summary>
    public void OpenPlaylist(Playlist playlist) => Navigation.ShowPlaylist(playlist);

    public void PlayPlaylist(Playlist playlist, bool shuffle) => _playlistPage.PlayPlaylist(playlist, shuffle);

    /// <summary>Opens a liked album (in the Albums tab).</summary>
    public void OpenAlbum(AlbumGroup album) => Navigation.ShowAlbum(album.Key);

    public void PlayAlbum(AlbumGroup album) => AlbumPlayback.Play(Player, album);

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count:N0} {what}s";

    // Adds and removes only what changed, so after a click on a heart the list keeps its selection and scroll position
    // (the view sorts new songs into place). Big changes (a library reload) go in one batch.
    private void SyncSongs()
    {
        var liked = _likes.LikedTracks.ToHashSet();
        var gone = Tracks.Where(t => !liked.Contains(t)).ToList();
        var shown = Tracks.ToHashSet();
        var added = liked.Where(t => !shown.Contains(t)).ToList();
        if (gone.Count + added.Count > 20)
        {
            Tracks.RemoveRange(gone);
            Tracks.AddRange(added);
        }
        else
        {
            foreach (var track in gone)
            {
                Tracks.Remove(track);
            }

            foreach (var track in added)
            {
                Tracks.Add(track);
            }
        }

        RaiseCountsChanged();
    }

    // Playlists and albums in one row, most recently liked first. Albums come from the current index (rebuilt as the
    // library changes); a liked album that's away right now (its files are gone) waits and comes back with them.
    private void SyncCollections()
    {
        var liked = _playlists.Playlists.Where(p => p.IsLiked).Select(p => (Item: (object)p, Ticks: p.LikedUtcTicks!.Value))
            .Concat(Browser.Index.AllAlbums.Where(a => a.IsLiked).Select(a => (Item: (object)a, Ticks: a.LikedUtcTicks!.Value)))
            .OrderByDescending(x => x.Ticks)
            .Select(x => x.Item)
            .ToList();
        if (!liked.SequenceEqual(Collections))
        {
            Collections.Clear();
            foreach (var item in liked)
            {
                Collections.Add(item);
            }
        }

        RaiseCountsChanged();
    }

    private void RaiseCountsChanged()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(CollectionsTitle));
        OnPropertyChanged(nameof(ShowCollections));
        OnPropertyChanged(nameof(ShowNothingLiked));
        OnPropertyChanged(nameof(ShowNoLikedSongs));
        OnPropertyChanged(nameof(ShowNoMatches));
    }
}
