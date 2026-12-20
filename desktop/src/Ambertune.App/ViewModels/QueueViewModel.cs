using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Converters;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>"Queue" page: the song playing now and everything coming up next, which can be reordered or removed.</summary>
public sealed partial class QueueViewModel : ObservableObject, IEditableList
{
    private readonly TrackListServices _services;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent), nameof(IsEmpty))]
    private QueueItem? _current;

    /// <summary>Narrows Next up down to the songs that match (title, artist, album...); empty: every song.</summary>
    [ObservableProperty]
    private string _searchText = "";

    public QueueViewModel(TrackListServices services)
    {
        _services = services;
        Player.Queue.Changed += (_, _) => Refresh();
        Refresh();
    }

    public PlayerService Player => _services.Player;

    public SongActions Actions => _services.Actions;

    /// <summary>Songs after the current one, in the order they will play (only those matching the search, while there's one).</summary>
    public BulkObservableCollection<QueueItem> UpNext { get; } = new();

    public bool HasCurrent => Current is not null;

    /// <summary>The song that plays after the current one (whatever the search), for the big cover; null if none.</summary>
    public QueueItem? NextUp => Player.Queue.UpNext.FirstOrDefault();

    /// <summary>"Open queue (24 more)" under the big cover's next song, or "Open queue".</summary>
    public string OpenQueueText
    {
        get
        {
            var more = Player.Queue.UpNext.Count() - 1;
            return more > 0 ? $"Open queue ({more:N0} more)" : "Open queue";
        }
    }

    /// <summary>Next up shows songs (matching the search, while there's one).</summary>
    public bool HasUpNext => UpNext.Count > 0;

    /// <summary>Songs come after the current one (whether or not they match the search).</summary>
    public bool HasQueuedSongs => AllUpNext.Count > 0;

    // Every song after the current one, whatever the search.
    private List<QueueItem> AllUpNext => Player.Queue.UpNext.ToList();

    /// <summary>A search narrows Next up down now.</summary>
    public bool IsSearching => _terms.Length > 0;

    /// <summary>What Next up says when it shows no songs.</summary>
    public string UpNextEmptyText => IsSearching && HasQueuedSongs
        ? $"No songs in the queue match \"{SearchText.Trim()}\"."
        : "Nothing else is queued. Right-click any song or album and choose Add to queue.";

    public bool IsEmpty => Current is null && !HasQueuedSongs;

    /// <summary>The queue holds other songs than the current one (coming up, or played before it).</summary>
    public bool CanClear => Player.Queue.Count > (Current is null ? 0 : 1);

    public string UpNextTitle => Player.Shuffle ? "Next up (shuffled)" : "Next up";

    public string UpNextSummary
    {
        get
        {
            var all = AllUpNext;
            if (IsSearching)
            {
                return $"{UpNext.Count:N0} of {all.Count:N0} {(all.Count == 1 ? "song" : "songs")} match";
            }

            var songs = all.Count == 1 ? "1 song" : $"{all.Count:N0} songs";
            return $"{songs} · {TimeFormat.FormatLong(TimeSpan.FromTicks(all.Sum(i => i.Track.Duration.Ticks)))}";
        }
    }

    /// <summary>Moves an upcoming song to a new position in "Next up".</summary>
    public bool Move(QueueItem item, int upNextIndex) => Player.MoveInQueue(item, upNextIndex);

    void IEditableList.Activate(object item)
    {
        if (item is QueueItem queued)
        {
            _ = Player.PlayQueueItemAsync(queued);
        }
    }

    bool IEditableList.Move(object item, int newIndex) => item is QueueItem queued && Move(queued, newIndex);

    bool IEditableList.MoveMany(IReadOnlyList<object> items, int insertAt) => Player.MoveManyInQueue(items.OfType<QueueItem>().ToList(), insertAt);

    bool IEditableList.TakesSongs(DraggedSongs songs) => !songs.FromQueue;

    // Rows keep their place while a search shows only some of them (where would a moved one go among the hidden ones?).
    bool IEditableList.CanReorder => !IsSearching;

    // While searching, a place in the list shown is the place of that song in the whole of Next up (past the end: the end).
    bool IEditableList.InsertSongs(IReadOnlyList<Core.Models.Track> songs, int insertAt) =>
        InsertSongs(songs, !IsSearching ? insertAt
            : insertAt < UpNext.Count ? Math.Max(0, AllUpNext.IndexOf(UpNext[insertAt])) : AllUpNext.Count);

    /// <summary>Songs dragged onto the queue: they go into Next up at <paramref name="upNextIndex"/> (past the end: at the end).</summary>
    public bool InsertSongs(IReadOnlyList<Core.Models.Track> songs, int upNextIndex)
    {
        if (songs.Count == 0)
        {
            return false;
        }

        Player.InsertInQueue(songs, upNextIndex);
        return true;
    }

    void IEditableList.Remove(IReadOnlyList<object> items) => Remove(items.OfType<QueueItem>().ToList());

    /// <summary>Removes songs from the queue (not the one playing), with a toast that can undo it.</summary>
    public void Remove(IReadOnlyList<QueueItem> items)
    {
        var removed = Player.RemoveFromQueue(items);
        if (removed.Count == 0)
        {
            return;
        }

        var what = removed.Count == 1 ? $"\"{removed[0].Item.Track.Title}\"" : $"{removed.Count} songs";
        _services.Undo.Done($"Removed {what} from the queue", $"Remove {what} from the queue", () => PutBack(removed, what));
    }

    private string PutBack(IReadOnlyList<RemovedQueueItem> removed, string what)
    {
        var back = Player.PutBackInQueue(removed);
        return back == 0 ? $"{Capitalized(what)} {(removed.Count == 1 ? "is" : "are")} in the queue already"
            : back == removed.Count ? $"Put {what} back in the queue" : $"Put {back} of the {removed.Count} songs back in the queue";
    }

    private static string Capitalized(string text) => text.Length > 0 && char.IsLower(text[0]) ? char.ToUpper(text[0]) + text[1..] : text;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayItemAsync(QueueItem? item) => item is null ? Task.CompletedTask : Player.PlayQueueItemAsync(item);

    [RelayCommand]
    private void Remove(QueueItem? item)
    {
        if (item is not null)
        {
            Remove([item]);
        }
    }

    [RelayCommand]
    private void MoveToTop(QueueItem? item)
    {
        if (item is not null)
        {
            Move(item, 0);
        }
    }

    [RelayCommand]
    private void MoveToBottom(QueueItem? item)
    {
        if (item is not null)
        {
            Move(item, AllUpNext.Count - 1);
        }
    }

    [RelayCommand]
    private void ClearQueue()
    {
        var removed = Player.ClearQueue();
        if (removed.Count > 0)
        {
            var what = removed.Count == 1 ? "1 song" : $"{removed.Count} songs";
            _services.Undo.Done($"Removed {what} from the queue", "Clear the queue", () => PutBack(removed, what));
        }
    }

    private string[] _terms = [];

    partial void OnSearchTextChanged(string value)
    {
        _terms = TextSearch.SplitTerms(value);
        Refresh();
    }

    private void Refresh()
    {
        Current = Player.Queue.Current;
        UpNext.ReplaceAll(IsSearching ? Player.Queue.UpNext.Where(i => TextSearch.Matches(i.Track, _terms)) : Player.Queue.UpNext);
        OnPropertyChanged(nameof(HasUpNext));
        OnPropertyChanged(nameof(HasQueuedSongs));
        OnPropertyChanged(nameof(NextUp));
        OnPropertyChanged(nameof(OpenQueueText));
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(UpNextEmptyText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(UpNextTitle));
        OnPropertyChanged(nameof(UpNextSummary));
    }
}
