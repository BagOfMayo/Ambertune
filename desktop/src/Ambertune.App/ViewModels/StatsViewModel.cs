using System.Collections;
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

/// <summary>The lists on the Stats page.</summary>
public enum StatsList
{
    Songs,
    Artists,
    Albums,
    History,
}

/// <summary>What the Stats lists rank by.</summary>
public enum StatsMeasure
{
    Plays,

    /// <summary>The time listened (plays and listening too short to count as one).</summary>
    TimePlayed,
}

/// <summary>
/// "Stats" page: the most played songs, artists and albums and the listening history, for the last 7 or 30 days, this
/// year or all time. Play counts are shown only here. Playing a song queues the songs of the list shown.
/// </summary>
public sealed partial class StatsViewModel : TrackListViewModel
{
    private readonly PlayHistoryService _history;
    private readonly LibraryService _library;
    private readonly IDialogService _dialogs;
    private readonly DispatcherTimer _refreshDebounce;
    private readonly ListCollectionView _songsView;
    private readonly ListCollectionView _historyView;
    private readonly ListCollectionView _artistsView;
    private readonly ListCollectionView _albumsView;
    private readonly DispatcherTimer _searchDebounce;
    private string[] _terms = [];

    /// <summary>The search box: only the list shown is searched (each list keeps the words when another is picked).</summary>
    [ObservableProperty]
    private string _searchText = "";
    private PlayStats _stats = PlayStats.Empty;

    // The song playing when the stats were worked out, its time played then, and how much it went up since: shown live
    // in its rows and the summary, without working everything out again each second.
    private Track? _liveTrack;
    private TimeSpan _liveAtWorkOut;
    private TimeSpan _liveSince;

    [ObservableProperty]
    private StatsPeriod _period = StatsPeriod.AllTime;

    [ObservableProperty]
    private StatsList _list = StatsList.Songs;

    [ObservableProperty]
    private StatsMeasure _measure = StatsMeasure.Plays;

    public StatsViewModel(TrackListServices services, PlayHistoryService history, LibraryService library, IDialogService dialogs)
        : base(services)
    {
        _history = history;
        _library = library;
        _dialogs = dialogs;
        _refreshDebounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _refreshDebounce.Tick += (_, _) =>
        {
            _refreshDebounce.Stop();
            Refresh();
        };

        history.Changed += (_, _) => ScheduleRefresh(); // a play was counted
        history.Listening += (_, _) => ShowLive(); // about every second while a song plays
        library.Changed += (_, _) => ScheduleRefresh(); // songs came, went or changed
        Browser.IndexChanged += (_, _) => ScheduleRefresh(); // artists and albums were rebuilt

        _songsView = (ListCollectionView)CollectionViewSource.GetDefaultView(Songs);
        _historyView = (ListCollectionView)CollectionViewSource.GetDefaultView(History);
        _artistsView = (ListCollectionView)CollectionViewSource.GetDefaultView(Artists);
        _albumsView = (ListCollectionView)CollectionViewSource.GetDefaultView(Albums);
        // Every word somewhere in the row (as the other pages' search: accents and capitals don't matter).
        _songsView.Filter = item => _terms.Length == 0 || (item is SongPlays song && TextSearch.Matches(song.Track, _terms));
        _historyView.Filter = item => _terms.Length == 0 || (item is HistoryEntry entry && TextSearch.Matches(entry.Track, _terms));
        _artistsView.Filter = item => _terms.Length == 0 || (item is ArtistPlays artist && _terms.All(t => TextSearch.Contains(artist.Name, t)));
        _albumsView.Filter = item => _terms.Length == 0
                                     || (item is AlbumPlays album && _terms.All(t => TextSearch.Contains(album.Album.Title, t) || TextSearch.Contains(album.Album.Artist, t)));
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _terms = TextSearch.SplitTerms(SearchText);
            _songsView.Refresh();
            _historyView.Refresh();
            _artistsView.Refresh();
            _albumsView.Refresh();
            OnPropertyChanged(nameof(ShowNoMatches));
        };
        SortSongs(SongsDefaultSort, ListSortDirection.Descending);
        SortHistory(HistoryDefaultSort, ListSortDirection.Descending);
        Refresh();
    }

    /// <summary>The most played songs' own order: most plays first (or the most time played, by time).</summary>
    public string SongsDefaultSort => Measure == StatsMeasure.TimePlayed ? nameof(SongPlays.Listened) : nameof(SongPlays.Plays);

    public bool ByTime => Measure == StatsMeasure.TimePlayed;

    /// <summary>The measures to choose from, in menu order.</summary>
    public static IReadOnlyList<StatsMeasure> Measures { get; } = [StatsMeasure.Plays, StatsMeasure.TimePlayed];

    public static string Describe(StatsMeasure measure) => measure == StatsMeasure.TimePlayed ? "By time listened" : "By plays";

    public string MeasureText => Describe(Measure);

    /// <summary>The history's own order: newest first.</summary>
    public const string HistoryDefaultSort = nameof(HistoryEntry.PlayedUtcTicks);

    /// <summary>What the song list is sorted by (a column's sort path) and which way.</summary>
    public string SongsSort { get; private set; } = nameof(SongPlays.Plays);

    public ListSortDirection SongsSortDirection { get; private set; } = ListSortDirection.Descending;

    public string HistorySort { get; private set; } = HistoryDefaultSort;

    public ListSortDirection HistorySortDirection { get; private set; } = ListSortDirection.Descending;

    /// <summary>
    /// Sorts the most played songs by a column: "Track.Title", "Track.Artist", "Track.Album", "Plays" or
    /// "LastPlayedUtcTicks". Ties go to the song played more, then the one played more recently. Stays across refreshes.
    /// </summary>
    public void SortSongs(string by, ListSortDirection direction)
    {
        Comparison<SongPlays> byPlays = (a, b) => a.Plays.CompareTo(b.Plays);
        Comparison<SongPlays> byListened = (a, b) => a.Listened.CompareTo(b.Listened);
        Comparison<SongPlays> main = ByTime ? byListened : byPlays;
        Comparison<SongPlays> byLastPlayed = (a, b) => a.LastPlayedUtcTicks.CompareTo(b.LastPlayedUtcTicks);
        Comparison<SongPlays> first = by switch
        {
            "Track.Title" => (a, b) => CompareText(a.Track.Title, b.Track.Title),
            "Track.Artist" => (a, b) => CompareText(a.Track.Artist, b.Track.Artist),
            "Track.Album" => (a, b) => CompareText(a.Track.Album, b.Track.Album),
            nameof(SongPlays.LastPlayedUtcTicks) => byLastPlayed,
            nameof(SongPlays.Listened) => byListened,
            nameof(SongPlays.Plays) => byPlays,
            _ => main,
        };

        SongsSort = first == main ? SongsDefaultSort : by;
        SongsSortDirection = direction;
        var descending = direction == ListSortDirection.Descending;
        _songsView.CustomSort = new ItemComparer<SongPlays>((a, b) =>
        {
            var order = descending ? first(b, a) : first(a, b);
            if (order == 0) order = main(b, a);
            if (order == 0) order = ByTime ? byPlays(b, a) : byListened(b, a);
            if (order == 0) order = byLastPlayed(b, a);
            return order != 0 ? order : CompareText(a.Track.Title, b.Track.Title);
        });
    }

    /// <summary>Sorts the history by "Track.Title", "Track.Artist", "Track.Album" or "PlayedUtcTicks" (ties: newest first).</summary>
    public void SortHistory(string by, ListSortDirection direction)
    {
        Comparison<HistoryEntry> byPlayed = (a, b) => a.PlayedUtcTicks.CompareTo(b.PlayedUtcTicks);
        Comparison<HistoryEntry> first = by switch
        {
            "Track.Title" => (a, b) => CompareText(a.Track.Title, b.Track.Title),
            "Track.Artist" => (a, b) => CompareText(a.Track.Artist, b.Track.Artist),
            "Track.Album" => (a, b) => CompareText(a.Track.Album, b.Track.Album),
            _ => byPlayed,
        };

        HistorySort = first == byPlayed ? HistoryDefaultSort : by;
        HistorySortDirection = direction;
        var descending = direction == ListSortDirection.Descending;
        _historyView.CustomSort = new ItemComparer<HistoryEntry>((a, b) =>
        {
            var order = descending ? first(b, a) : first(a, b);
            return order != 0 ? order : byPlayed(b, a);
        });
    }

    private static int CompareText(string? a, string? b) => StringComparer.CurrentCultureIgnoreCase.Compare(a ?? "", b ?? "");

    private sealed class ItemComparer<T>(Comparison<T> compare) : IComparer
    {
        public int Compare(object? x, object? y) => x is T a && y is T b ? compare(a, b) : 0;
    }

    /// <summary>Most played songs first.</summary>
    public BulkObservableCollection<SongPlays> Songs { get; } = new();

    public BulkObservableCollection<ArtistPlays> Artists { get; } = new();

    public BulkObservableCollection<AlbumPlays> Albums { get; } = new();

    /// <summary>Every play in the period, newest first.</summary>
    public BulkObservableCollection<HistoryEntry> History { get; } = new();

    /// <summary>The periods to choose from, in menu order.</summary>
    public static IReadOnlyList<StatsPeriod> Periods { get; } = [StatsPeriod.Week, StatsPeriod.Month, StatsPeriod.Year, StatsPeriod.AllTime];

    public string PeriodText => Describe(Period);

    /// <summary>"42 plays · 2 hr 10 min listened · 18 songs", or empty when nothing was played in the period.</summary>
    public string SummaryText
    {
        get
        {
            if (_stats.TotalPlays == 0)
            {
                return "";
            }

            var plays = _stats.TotalPlays == 1 ? "1 play" : $"{_stats.TotalPlays:N0} plays";
            var songs = _stats.Songs.Count == 1 ? "1 song" : $"{_stats.Songs.Count:N0} songs";
            return $"{plays} · {TimeFormat.FormatLong(_stats.Listened + _liveSince)} listened · {songs}";
        }
    }

    /// <summary>Nothing has been counted yet at all: the page explains when a song counts.</summary>
    public bool ShowNoPlaysYet => _history.Plays.Count == 0;

    public bool HasPlays => _history.Plays.Count > 0;

    /// <summary>There are plays, but none in this period (or only of songs that are away).</summary>
    public bool ShowNothingInPeriod => HasPlays && _stats.TotalPlays == 0;

    /// <summary>Words are in the search box and nothing in the list shown matches them.</summary>
    public bool ShowNoMatches => _terms.Length > 0 && _stats.TotalPlays > 0 && List switch
    {
        StatsList.Songs => _songsView.Count == 0,
        StatsList.Artists => _artistsView.Count == 0,
        StatsList.Albums => _albumsView.Count == 0 && _stats.Albums.Count > 0,
        _ => _historyView.Count == 0,
    };

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    public string NothingInPeriodText => Period switch
    {
        StatsPeriod.Week => "Nothing played in the last 7 days.",
        StatsPeriod.Month => "Nothing played in the last 30 days.",
        StatsPeriod.Year => "Nothing played this year.",
        _ => "None of the songs played so far are in your music folder right now.",
    };

    public bool ShowSongs => List == StatsList.Songs && _stats.TotalPlays > 0;

    public bool ShowArtists => List == StatsList.Artists && _stats.TotalPlays > 0;

    public bool ShowAlbums => List == StatsList.Albums && _stats.TotalPlays > 0;

    public bool ShowHistory => List == StatsList.History && _stats.TotalPlays > 0;

    /// <summary>The played songs don't belong to any album (all "Unknown Album").</summary>
    public bool ShowNoAlbums => List == StatsList.Albums && _stats.TotalPlays > 0 && _stats.Albums.Count == 0;

    public static string Describe(StatsPeriod period) => period switch
    {
        StatsPeriod.Week => "Last 7 days",
        StatsPeriod.Month => "Last 30 days",
        StatsPeriod.Year => "This year",
        _ => "All time",
    };

    /// <summary>
    /// The history plays its songs in the order shown (each once); the other lists play the most played songs, in the
    /// order shown on the song list.
    /// </summary>
    public override IReadOnlyList<Track> GetPlayContext() => List == StatsList.History
        ? _historyView.Cast<HistoryEntry>().Select(h => h.Track).Distinct(ReferenceEqualityComparer.Instance).Cast<Track>().ToList()
        : _songsView.Cast<SongPlays>().Select(s => s.Track).ToList();

    /// <summary>Whether the page is the one shown (the time played goes up live only then).</summary>
    public bool IsShown { get; set; }

    /// <summary>The page is shown: "Today" and the period may have moved on since it was last worked out.</summary>
    public void OnShown()
    {
        _refreshDebounce.Stop();
        Refresh();
    }

    partial void OnPeriodChanged(StatsPeriod value) => Refresh();

    // By plays or by time played: the lists are ranked again, and the song list goes back to its own order.
    partial void OnMeasureChanged(StatsMeasure value)
    {
        OnPropertyChanged(nameof(MeasureText));
        OnPropertyChanged(nameof(ByTime));
        SortSongs(SongsDefaultSort, ListSortDirection.Descending);
        Refresh();
    }

    partial void OnListChanged(StatsList value) => RaiseShownChanged();

    [RelayCommand]
    private void OpenArtist(ArtistPlays? artist)
    {
        if (artist is not null)
        {
            Navigation.ShowArtist(artist.Artist?.Name ?? artist.Name);
        }
    }

    [RelayCommand]
    private void OpenAlbum(AlbumPlays? album)
    {
        if (album is not null)
        {
            Navigation.ShowAlbum(album.Album.Key);
        }
    }

    [RelayCommand]
    private void ClearHistory()
    {
        var count = _history.Plays.Count;
        if (count == 0 || !_dialogs.Confirm(
                "Clear the play history?",
                $"Ambertune forgets the {(count == 1 ? "1 play" : $"{count:N0} plays")} counted so far, and every count starts again "
                + "from zero. Your songs, likes and playlists aren't touched.",
                "Clear history"))
        {
            return;
        }

        _history.Clear();
        Services.Notifications.Show("The play history is cleared.");
    }

    private void ScheduleRefresh()
    {
        _refreshDebounce.Stop();
        _refreshDebounce.Start();
    }

    private void Refresh()
    {
        var since = PlayStats.PeriodStart(Period, DateTime.Now) is { } start ? start.ToUniversalTime().Ticks : (long?)null;
        // With the listening going on now that isn't saved yet: the time played as it stands.
        var unsaved = _history.Unsaved;
        var shortListens = unsaved is null ? _history.ShortListens : _history.ShortListens.Append(unsaved);
        _stats = PlayStats.Compute(_history.Plays, since, _library.FindTrack, Browser.Index, shortListens, ByTime);
        _liveTrack = Player.CurrentTrack;
        _liveAtWorkOut = _liveTrack is null ? TimeSpan.Zero : _history.ListenedTo(_liveTrack);
        _liveSince = TimeSpan.Zero;
        Songs.ReplaceAll(_stats.Songs);
        Artists.ReplaceAll(_stats.Artists);
        Albums.ReplaceAll(_stats.Albums);
        History.ReplaceAll(_stats.History);
        OnPropertyChanged(nameof(PeriodText));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ShowNoPlaysYet));
        OnPropertyChanged(nameof(HasPlays));
        OnPropertyChanged(nameof(ShowNothingInPeriod));
        OnPropertyChanged(nameof(NothingInPeriodText));
        RaiseShownChanged();
    }

    // While the page is shown: the playing song's rows (song, artist, album) and the summary show its time played as it
    // goes up. The order stays until the stats are worked out again (a play counted, the song ends, the page opens).
    private void ShowLive()
    {
        if (!IsShown || Player.CurrentTrack is not { } track)
        {
            return;
        }

        if (!ReferenceEquals(track, _liveTrack))
        {
            Refresh(); // another song: worked out again, once
            return;
        }

        var since = _history.ListenedTo(track) - _liveAtWorkOut;
        if (since <= _liveSince)
        {
            return;
        }

        _liveSince = since;
        foreach (var song in Songs)
        {
            if (ReferenceEquals(song.Track, track))
            {
                song.ShowLive(since);
            }
        }

        var artist = Browser.Index.FindArtist(LibraryIndex.MainArtist(track))?.Name ?? LibraryIndex.MainArtist(track);
        foreach (var row in Artists)
        {
            if (string.Equals(row.Name, artist, StringComparison.CurrentCultureIgnoreCase))
            {
                row.ShowLive(since);
            }
        }

        if (Browser.Index.FindAlbumOf(track) is { } album)
        {
            foreach (var row in Albums)
            {
                if (ReferenceEquals(row.Album, album))
                {
                    row.ShowLive(since);
                }
            }
        }

        OnPropertyChanged(nameof(SummaryText));
    }

    private void RaiseShownChanged()
    {
        OnPropertyChanged(nameof(ShowSongs));
        OnPropertyChanged(nameof(ShowArtists));
        OnPropertyChanged(nameof(ShowAlbums));
        OnPropertyChanged(nameof(ShowHistory));
        OnPropertyChanged(nameof(ShowNoAlbums));
        OnPropertyChanged(nameof(ShowNoMatches));
    }
}
