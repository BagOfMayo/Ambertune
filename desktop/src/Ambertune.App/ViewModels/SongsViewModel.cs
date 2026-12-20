using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Ambertune.App.Converters;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>"Songs" page: every track, searchable and sortable. Playing a song queues the visible list.</summary>
public sealed partial class SongsViewModel : TrackListViewModel
{
    private readonly LibraryService _library;
    private readonly ListCollectionView _view;
    private readonly DispatcherTimer _searchDebounce;
    private string[] _terms = [];

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private Track? _selectedTrack;

    public SongsViewModel(LibraryService library, TrackListServices services)
        : base(services)
    {
        _library = library;

        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(Tracks);
        _view.Filter = item => _terms.Length == 0 || (item is Track track && TextSearch.Matches(track, _terms));
        _view.SortDescriptions.Add(new SortDescription(nameof(Track.Title), ListSortDirection.Ascending));

        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            ApplySearch();
        };

        _library.Changed += OnLibraryChanged;
        _library.ScanStateChanged += (_, _) => OnPropertyChanged(nameof(ShowEmptyLibrary));
    }

    public BulkObservableCollection<Track> Tracks { get; } = new();

    /// <summary>Sorted and filtered view of <see cref="Tracks"/> that the list binds to.</summary>
    public ICollectionView TracksView => _view;

    public string CountText
    {
        get
        {
            if (Tracks.Count == 0)
            {
                return "";
            }

            if (_terms.Length > 0)
            {
                return $"{_view.Count:N0} of {Tracks.Count:N0} songs";
            }

            var length = TimeFormat.FormatLong(TimeSpan.FromTicks(Tracks.Sum(t => t.Duration.Ticks)));
            return Tracks.Count == 1 ? $"1 song · {length}" : $"{Tracks.Count:N0} songs · {length}";
        }
    }

    public bool ShowEmptyLibrary => Tracks.Count == 0 && !_library.IsScanning;

    public bool ShowNoMatches => Tracks.Count > 0 && _terms.Length > 0 && _view.Count == 0;

    public override IReadOnlyList<Track> GetPlayContext() => _view.Cast<Track>().ToList();

    /// <summary>Plays the visible list, honoring the current shuffle setting (Play pressed with an empty queue).</summary>
    public Task PlayFromStartAsync()
    {
        var visible = GetPlayContext();
        return visible.Count == 0
            ? Task.CompletedTask
            : Player.PlayAsync(visible, Player.Shuffle ? Random.Shared.Next(visible.Count) : 0);
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private void ApplySearch()
    {
        _terms = TextSearch.SplitTerms(SearchText);
        _view.Refresh();
        RaiseCountsChanged();
    }

    private void OnLibraryChanged(object? sender, LibraryChangedEventArgs e)
    {
        if (e.IsReset)
        {
            Tracks.ReplaceAll(_library.Tracks);
        }
        else
        {
            Tracks.RemoveRange(e.Removed);
            Tracks.AddRange(e.Added);
            if (e.Updated.Count > 0 && e.Added.Count == 0 && e.Removed.Count == 0)
            {
                _view.Refresh(); // tags changed: re-sort and re-filter
            }
        }

        RaiseCountsChanged();
    }

    private void RaiseCountsChanged()
    {
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ShowEmptyLibrary));
        OnPropertyChanged(nameof(ShowNoMatches));
    }
}
