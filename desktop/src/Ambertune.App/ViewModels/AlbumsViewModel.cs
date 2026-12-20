using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

public enum AlbumSortMode
{
    Title,

    /// <summary>The albums whose songs were played the most first (all their songs' plays together).</summary>
    MostPlayed,
    Artist,
    Year,
    Recent,
}

/// <summary>"Albums" page: a cover grid that opens an album's tracklist.</summary>
public sealed partial class AlbumsViewModel : ObservableObject, IAlbumActions
{
    private static readonly StringComparer Text = StringComparer.CurrentCultureIgnoreCase;
    private readonly TrackListServices _services;
    private readonly LibraryBrowser _browser;
    private readonly BulkObservableCollection<AlbumGroup> _albums = new();
    private readonly ListCollectionView _view;
    private readonly DispatcherTimer _searchDebounce;
    private string[] _terms = [];
    private readonly GroupPlays _plays;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private AlbumSortMode _sortMode = AlbumSortMode.Title;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShowingGrid))]
    private AlbumDetailViewModel? _detail;

    public AlbumsViewModel(TrackListServices services, PlayHistoryService history)
    {
        _services = services;
        _browser = services.Browser;
        _plays = new GroupPlays(() => history.Plays);
        history.Changed += (_, _) =>
        {
            _plays.Reset();
            if (SortMode == AlbumSortMode.MostPlayed)
            {
                ApplySort(); // a new play can move an album up
            }
        };

        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_albums);
        _view.Filter = item => _terms.Length == 0 || (item is AlbumGroup album && Matches(album));
        ApplySort();

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _terms = TextSearch.SplitTerms(SearchText);
            _view.Refresh();
            RaiseCountsChanged();
        };

        _browser.IndexChanged += (_, _) => OnIndexChanged();
        OnIndexChanged();
    }

    public ICollectionView AlbumsView => _view;

    public bool IsShowingGrid => Detail is null;

    public string CountText =>
        _albums.Count == 0 ? ""
        : _terms.Length > 0 ? $"{_view.Count:N0} of {_albums.Count:N0} albums"
        : _albums.Count == 1 ? "1 album" : $"{_albums.Count:N0} albums";

    public bool ShowEmpty => _albums.Count == 0;

    public bool ShowNoMatches => _albums.Count > 0 && _terms.Length > 0 && _view.Count == 0;

    /// <summary>
    /// Opens an album by key (used by "Go to album"), scrolled to <paramref name="song"/> when given. Its Back button
    /// runs <paramref name="back"/> when given (back to the page it was opened from), else shows the album grid.
    /// </summary>
    public void ShowAlbum(string albumKey, Track? song = null, Action? back = null)
    {
        if (_browser.Index.FindAlbum(albumKey) is { } album)
        {
            OpenAlbum(album, back);
            Detail!.RevealTrack = song;
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    partial void OnSortModeChanged(AlbumSortMode value) => ApplySort();

    /// <summary>Back to the album grid (clicking the Albums tab again does this).</summary>
    public void ShowGrid() => Detail = null;

    public void OpenAlbum(AlbumGroup album) => OpenAlbum(album, null);

    private void OpenAlbum(AlbumGroup album, Action? back) =>
        Detail = new AlbumDetailViewModel(album, _services, () =>
        {
            Detail = null;
            back?.Invoke();
        });

    public void PlayAlbum(AlbumGroup album) => AlbumPlayback.Play(_services.Player, album);

    public SongActions SongActions => _services.Actions;

    private void OnIndexChanged()
    {
        _plays.Reset(); // new groups
        _albums.ReplaceAll(_browser.Index.Albums);
        if (Detail is { } detail)
        {
            if (_browser.Index.FindAlbum(detail.Album.Key) is { } updated)
            {
                detail.Album = updated;
            }
            else
            {
                Detail = null; // the album's songs were all removed
            }
        }

        RaiseCountsChanged();
    }

    private bool Matches(AlbumGroup album) =>
        _terms.All(term => TextSearch.Contains(album.Title, term) || TextSearch.Contains(album.Artist, term));

    private void ApplySort()
    {
        Comparison<AlbumGroup> byMode = SortMode switch
        {
            AlbumSortMode.Artist => (a, b) => FirstNonZero(
                Text.Compare(LibraryIndex.SortName(a.Artist), LibraryIndex.SortName(b.Artist)),
                b.Year.CompareTo(a.Year),
                Text.Compare(a.Title, b.Title)),
            AlbumSortMode.MostPlayed => _plays.CompareAlbums,
            AlbumSortMode.Year => (a, b) => FirstNonZero(b.Year.CompareTo(a.Year), Text.Compare(a.Title, b.Title)),
            AlbumSortMode.Recent => (a, b) => FirstNonZero(b.LatestAddedUtcTicks.CompareTo(a.LatestAddedUtcTicks), Text.Compare(a.Title, b.Title)),
            _ => (a, b) => FirstNonZero(Text.Compare(a.Title, b.Title), Text.Compare(a.Artist, b.Artist)),
        };

        // "Unknown Album" always goes last.
        _view.CustomSort = Comparer<AlbumGroup>.Create((a, b) => FirstNonZero(a.IsUnknown.CompareTo(b.IsUnknown), byMode(a, b)));
    }

    private static int FirstNonZero(params int[] results) => results.FirstOrDefault(r => r != 0);

    private void RaiseCountsChanged()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowNoMatches));
    }
}
