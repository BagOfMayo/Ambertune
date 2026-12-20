using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Converters;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>How the Artists page orders its list.</summary>
public enum ArtistSortMode
{
    /// <summary>The artists with the most songs first (the default).</summary>
    MostSongs,

    /// <summary>The artists whose songs were played the most first (all their songs' plays together).</summary>
    MostPlayed,

    /// <summary>A to Z ("The" doesn't count).</summary>
    Name,
}

/// <summary>"Artists" page: artist list on the left; the selected artist's albums and songs on the right.</summary>
public sealed partial class ArtistsViewModel : TrackListViewModel, IAlbumActions
{
    private readonly BulkObservableCollection<ArtistGroup> _artists = new();
    private readonly ListCollectionView _view;
    private readonly DispatcherTimer _searchDebounce;
    private readonly DispatcherTimer _artistSearchDebounce;
    private string[] _terms = [];
    private string[] _artistTerms = [];
    private bool _restoring;
    private readonly GroupPlays _plays;

    [ObservableProperty]
    private string _searchText = "";

    /// <summary>The search on the selected artist's page: their albums (by title) and songs (by title or album).</summary>
    [ObservableProperty]
    private string _artistSearchText = "";

    [ObservableProperty]
    private ArtistSortMode _sortMode = ArtistSortMode.MostSongs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArtistSummary), nameof(ShowArtistDetail), nameof(ShowNoSelection), nameof(ArtistSearchHint), nameof(ShowCompactList))]
    private ArtistGroup? _selectedArtist;

    // The artist list narrowed to its pictures, so the artist's page has the room (a click on it opens it again).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCompactList))]
    private bool _isListCompact;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowArtistDetail))]
    private AlbumDetailViewModel? _albumDetail;

    public ArtistsViewModel(TrackListServices services, PlayHistoryService history)
        : base(services)
    {
        _plays = new GroupPlays(() => history.Plays);
        history.Changed += (_, _) =>
        {
            _plays.Reset();
            if (SortMode == ArtistSortMode.MostPlayed)
            {
                ApplySort(); // a new play can move an artist up
            }
        };
        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_artists);
        _view.Filter = item => _terms.Length == 0 || (item is ArtistGroup artist && _terms.All(t => TextSearch.Contains(artist.Name, t)));

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            ApplySearch();
        };
        _artistSearchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _artistSearchDebounce.Tick += (_, _) => ApplyArtistSearch();

        ApplySort();
        Browser.IndexChanged += (_, _) => OnIndexChanged();
        OnIndexChanged();
    }

    public ICollectionView ArtistsView => _view;

    public string CountText =>
        _artists.Count == 0 ? ""
        : _terms.Length > 0 ? $"{_view.Count:N0} of {_artists.Count:N0} artists"
        : _artists.Count == 1 ? "1 artist" : $"{_artists.Count:N0} artists";

    public string ArtistSummary =>
        SelectedArtist is { } artist ? $"{artist.Summary} · {TimeFormat.FormatLong(artist.Duration)}" : "";

    public bool ShowArtistDetail => SelectedArtist is not null && AlbumDetail is null;

    /// <summary>The list shows only the artists' pictures (an artist is open, and the list wasn't opened again).</summary>
    public bool ShowCompactList => IsListCompact && SelectedArtist is not null;

    /// <summary>A click on the open artist (or "Go to artist"): the list narrows to the pictures.</summary>
    public void CompactList() => IsListCompact = true;

    /// <summary>A click on the narrowed list: it opens to its full width again.</summary>
    public void ExpandList() => IsListCompact = false;

    public bool ShowNoSelection => SelectedArtist is null && _artists.Count > 0;

    public bool ShowNoMatches => _artists.Count > 0 && _terms.Length > 0 && _view.Count == 0;

    public string ArtistSearchHint => SelectedArtist is { } artist ? $"Search {artist.Name}'s albums and songs" : "Search";

    /// <summary>The artist has albums to show (with a search: albums whose title matches).</summary>
    public bool ShowArtistAlbums => SelectedArtist is { } artist && ShownCount(artist.Albums) > 0;

    /// <summary>The artist is featured on albums (or songs without one) to show (with a search: whose title matches).</summary>
    public bool ShowArtistFeatured => SelectedArtist is { } artist && ShownCount(artist.FeaturedAlbums) > 0;

    /// <summary>The artist has songs to show (with a search: songs that match).</summary>
    public bool ShowArtistSongs => SelectedArtist is { } artist && (_artistTerms.Length == 0 || ShownCount(artist.Tracks) > 0);

    /// <summary>"3 of 12" next to Songs while searching.</summary>
    public string ArtistSongsCountText =>
        SelectedArtist is { } artist && _artistTerms.Length > 0 ? $"{ShownCount(artist.Tracks):N0} of {artist.Tracks.Count:N0}" : "";

    public bool ShowArtistNoMatches => _artistTerms.Length > 0 && !ShowArtistAlbums && !ShowArtistFeatured && !ShowArtistSongs;

    /// <summary>The selected artist's songs in the order the list currently shows them (it can be re-sorted).</summary>
    public override IReadOnlyList<Track> GetPlayContext() =>
        SelectedArtist is { } artist ? CollectionViewSource.GetDefaultView(artist.Tracks).Cast<Track>().ToList() : [];

    /// <summary>Selects an artist by name (used by "Go to artist").</summary>
    public void ShowArtist(string name)
    {
        if (Browser.Index.FindArtist(name) is not { } artist)
        {
            return;
        }

        if (_terms.Length > 0)
        {
            SearchText = "";
            ApplySearch();
        }

        SelectedArtist = artist;
        AlbumDetail = null;
        IsListCompact = true; // the artist's page gets the room
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    partial void OnSelectedArtistChanged(ArtistGroup? oldValue, ArtistGroup? newValue)
    {
        if (oldValue is not null)
        {
            SetArtistFilters(oldValue, []);
        }

        if (!_restoring)
        {
            AlbumDetail = null;

            // Another artist: a new search.
            _artistSearchDebounce.Stop();
            _artistTerms = [];
            ArtistSearchText = "";
            _artistSearchDebounce.Stop();
        }

        if (newValue is not null)
        {
            SetArtistFilters(newValue, _artistTerms);
        }

        RaiseArtistSearchChanged();
    }

    partial void OnArtistSearchTextChanged(string value)
    {
        _artistSearchDebounce.Stop();
        _artistSearchDebounce.Start();
    }

    /// <summary>Esc in the artist's search box: clears it at once.</summary>
    public void ClearArtistSearch()
    {
        ArtistSearchText = "";
        ApplyArtistSearch();
    }

    private void ApplyArtistSearch()
    {
        _artistSearchDebounce.Stop();
        _artistTerms = TextSearch.SplitTerms(ArtistSearchText);
        if (SelectedArtist is { } artist)
        {
            SetArtistFilters(artist, _artistTerms);
        }

        RaiseArtistSearchChanged();
    }

    // The artist page's lists show the collections' default views, so filtering those filters the page (and what Play
    // plays: the songs shown).
    private static void SetArtistFilters(ArtistGroup artist, string[] terms)
    {
        var albums = CollectionViewSource.GetDefaultView(artist.Albums);
        var featured = CollectionViewSource.GetDefaultView(artist.FeaturedAlbums);
        var songs = CollectionViewSource.GetDefaultView(artist.Tracks);
        if (terms.Length == 0)
        {
            foreach (var view in new[] { albums, featured, songs })
            {
                if (view.Filter is not null)
                {
                    view.Filter = null;
                }
            }

            return;
        }

        Predicate<object> albumMatches = item => item is AlbumGroup album && terms.All(t => TextSearch.Contains(album.Title, t));
        albums.Filter = albumMatches;
        featured.Filter = albumMatches;
        songs.Filter = item => item is Track track
                               && terms.All(t => TextSearch.Contains(track.Title, t) || TextSearch.Contains(track.Album, t));
    }

    private static int ShownCount(System.Collections.IEnumerable items) =>
        CollectionViewSource.GetDefaultView(items).Cast<object>().Count();

    private void RaiseArtistSearchChanged()
    {
        OnPropertyChanged(nameof(ShowArtistAlbums));
        OnPropertyChanged(nameof(ShowArtistFeatured));
        OnPropertyChanged(nameof(ShowArtistSongs));
        OnPropertyChanged(nameof(ArtistSongsCountText));
        OnPropertyChanged(nameof(ShowArtistNoMatches));
    }

    /// <summary>Closes an album opened from the artist, back to the artist's page (clicking the artist again does this).</summary>
    public void CloseAlbum() => AlbumDetail = null;

    public void OpenAlbum(AlbumGroup album) =>
        AlbumDetail = new AlbumDetailViewModel(album, Services, () => AlbumDetail = null);

    public void PlayAlbum(AlbumGroup album) => AlbumPlayback.Play(Player, album);

    /// <summary>Plays all of an artist's songs (from a random one when shuffle is on).</summary>
    public void PlayArtist(ArtistGroup artist)
    {
        if (artist.Tracks.Count > 0)
        {
            _ = Player.PlayAsync(artist.Tracks, Player.Shuffle ? Random.Shared.Next(artist.Tracks.Count) : 0);
        }
    }

    public SongActions SongActions => Actions;

    partial void OnSortModeChanged(ArtistSortMode value) => ApplySort();

    // The index lists artists A to Z; "most songs" and "most played" sort the view instead.
    private void ApplySort() =>
        _view.CustomSort = SortMode switch
        {
            ArtistSortMode.MostSongs => Comparer<object>.Create((a, b) => LibraryIndex.CompareByMostSongs((ArtistGroup)a, (ArtistGroup)b)),
            ArtistSortMode.MostPlayed => Comparer<object>.Create((a, b) => _plays.CompareArtists((ArtistGroup)a, (ArtistGroup)b)),
            _ => null,
        };

    private void ApplySearch()
    {
        _searchDebounce.Stop();
        _terms = TextSearch.SplitTerms(SearchText);
        _view.Refresh();
        RaiseCountsChanged();
    }

    private void OnIndexChanged()
    {
        // Rebuilding replaces every group object; keep the user's place by matching keys.
        var selectedName = SelectedArtist?.Name;
        var albumKey = AlbumDetail?.Album.Key;
        _restoring = true;
        _plays.Reset(); // new groups
        try
        {
            _artists.ReplaceAll(Browser.Index.Artists);
            SelectedArtist = (selectedName is null ? null : Browser.Index.FindArtist(selectedName))
                             ?? _view.Cast<ArtistGroup>().FirstOrDefault();
            if (AlbumDetail is { } detail)
            {
                if (albumKey is not null && Browser.Index.FindAlbum(albumKey) is { } album)
                {
                    detail.Album = album;
                }
                else
                {
                    AlbumDetail = null;
                }
            }
        }
        finally
        {
            _restoring = false;
        }

        RaiseCountsChanged();
    }

    private void RaiseCountsChanged()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ShowNoMatches));
        OnPropertyChanged(nameof(ShowNoSelection));
    }
}
