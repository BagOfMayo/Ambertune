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
/// The Genres and Years pages: the list on the left, the selected genre, year or decade on the right (its albums in a
/// row of tiles, then its songs).
/// </summary>
public abstract partial class TagBrowseViewModel : TrackListViewModel, IAlbumActions
{
    private readonly BulkObservableCollection<TagGroup> _groups = new();
    private readonly ListCollectionView _view;
    private readonly DispatcherTimer _searchDebounce;
    private string[] _terms = [];
    private bool _restoring;

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GroupSummary), nameof(GroupLabel), nameof(ShowDetail), nameof(ShowNoSelection), nameof(SelectedTracks))]
    private TagGroup? _selectedGroup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetail))]
    private AlbumDetailViewModel? _albumDetail;

    protected TagBrowseViewModel(TrackListServices services)
        : base(services)
    {
        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_groups);
        _view.Filter = item => _terms.Length == 0 || (item is TagGroup group && _terms.All(t => TextSearch.Contains(group.Name, t)));

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            ApplySearch();
        };

        Browser.IndexChanged += (_, _) => OnIndexChanged();
    }

    /// <summary>"Genres" or "Years".</summary>
    public abstract string PageTitle { get; }

    public abstract string SearchHint { get; }

    /// <summary>The list's name for screen readers: "Genre list", "Year list".</summary>
    public abstract string ListName { get; }

    public abstract string NoSelectionText { get; }

    public ICollectionView GroupsView => _view;

    public string CountText
    {
        get
        {
            var total = _groups.Count(CountsAsOne);
            if (total == 0)
            {
                return "";
            }

            return _terms.Length > 0 ? $"{_view.Cast<TagGroup>().Count(CountsAsOne):N0} of {total:N0} {Noun(2)}" : $"{total:N0} {Noun(total)}";
        }
    }

    /// <summary>"GENRE", "YEAR", "DECADE" above the name.</summary>
    public string GroupLabel => SelectedGroup?.Kind switch
    {
        TagGroupKind.Genre => "GENRE",
        TagGroupKind.Decade => "DECADE",
        TagGroupKind.Year => "YEAR",
        _ => "",
    };

    public string GroupSummary =>
        SelectedGroup is { } group ? $"{group.Summary} · {TimeFormat.FormatLong(group.Duration)}" : "";

    /// <summary>The selected group's songs, sortable by a column header (a view of its own per group).</summary>
    public ICollectionView? SelectedTracks => SelectedGroup is { } group ? CollectionViewSource.GetDefaultView(group.Tracks) : null;

    public bool ShowDetail => SelectedGroup is not null && AlbumDetail is null;

    public bool ShowNoSelection => SelectedGroup is null && _groups.Count > 0;

    public bool ShowNoMatches => _groups.Count > 0 && _terms.Length > 0 && _view.Count == 0;

    /// <summary>The library has no songs: nothing to group.</summary>
    public bool ShowEmpty => _groups.Count == 0;

    public SongActions SongActions => Actions;

    /// <summary>The selected group's songs in the order the list shows them.</summary>
    public override IReadOnlyList<Track> GetPlayContext() => SelectedTracks?.Cast<Track>().ToList() ?? [];

    /// <summary>Plays a genre's, year's or decade's songs (from a random one when shuffle is on).</summary>
    public void PlayGroup(TagGroup group)
    {
        if (group.Tracks.Count > 0)
        {
            _ = Player.PlayAsync(group.Tracks, Player.Shuffle ? Random.Shared.Next(group.Tracks.Count) : 0);
        }
    }

    public void OpenAlbum(AlbumGroup album) =>
        AlbumDetail = new AlbumDetailViewModel(album, Services, () => AlbumDetail = null);

    public void PlayAlbum(AlbumGroup album) => AlbumPlayback.Play(Player, album);

    /// <summary>Closes an album opened from the page (clicking the selected genre or year again does this).</summary>
    public void CloseAlbum() => AlbumDetail = null;

    /// <summary>Fills the list (the pages are created before the library is indexed).</summary>
    public void Initialize() => OnIndexChanged();

    protected abstract IReadOnlyList<TagGroup> GroupsOf(LibraryIndex index);

    /// <summary>"genre"/"genres", "year"/"years".</summary>
    protected abstract string Noun(int count);

    /// <summary>What the count counts (the Years page counts years, not decades or "No year").</summary>
    protected virtual bool CountsAsOne(TagGroup group) => true;

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    partial void OnSelectedGroupChanged(TagGroup? value)
    {
        if (!_restoring)
        {
            AlbumDetail = null;
        }
    }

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
        var selectedKey = SelectedGroup?.Key;
        var albumKey = AlbumDetail?.Album.Key;
        _restoring = true;
        try
        {
            _groups.ReplaceAll(GroupsOf(Browser.Index));
            SelectedGroup = (selectedKey is null ? null : Browser.Index.FindTagGroup(selectedKey))
                            ?? _view.Cast<TagGroup>().FirstOrDefault();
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
        OnPropertyChanged(nameof(ShowEmpty));
    }
}

/// <summary>"Genres" page.</summary>
public sealed class GenresViewModel : TagBrowseViewModel
{
    public GenresViewModel(TrackListServices services)
        : base(services) => Initialize();

    public override string PageTitle => "Genres";

    public override string SearchHint => "Search genres";

    public override string ListName => "Genre list";

    public override string NoSelectionText => "Select a genre";

    protected override IReadOnlyList<TagGroup> GroupsOf(LibraryIndex index) => index.Genres;

    protected override string Noun(int count) => count == 1 ? "genre" : "genres";

    protected override bool CountsAsOne(TagGroup group) => !group.IsUnknown;
}

/// <summary>"Years" page: decades, each followed by its years.</summary>
public sealed class YearsViewModel : TagBrowseViewModel
{
    public YearsViewModel(TrackListServices services)
        : base(services) => Initialize();

    public override string PageTitle => "Years";

    public override string SearchHint => "Search years";

    public override string ListName => "Year list";

    public override string NoSelectionText => "Select a year";

    protected override IReadOnlyList<TagGroup> GroupsOf(LibraryIndex index) => index.Years;

    protected override string Noun(int count) => count == 1 ? "year" : "years";

    protected override bool CountsAsOne(TagGroup group) => group.Kind == TagGroupKind.Year && !group.IsUnknown;
}
