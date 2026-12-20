using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Converters;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>A playlist's page: play/shuffle, rename/delete, and its songs (drag to reorder, Delete to remove).</summary>
public sealed partial class PlaylistViewModel : ObservableObject, IEditableList
{
    private readonly TrackListServices _services;
    private readonly PlaylistService _playlists;
    private readonly IDialogService _dialogs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Entries), nameof(HasPlaylist), nameof(IsSmart), nameof(CanReorder), nameof(KindText), nameof(RulesText),
        nameof(UnsortText), nameof(EmptyTitle), nameof(EmptyText))]
    private Playlist? _playlist;

    private readonly PlaylistFileActions _files;

    // How each playlist was last sorted on its page while Ambertune runs (none: the playlist's own order).
    private readonly Dictionary<long, (string By, bool Descending)> _sorts = [];

    /// <summary>The column the songs are sorted by ("Title", "Artist", "Album", "Duration"), or null: the playlist's own order.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSorted), nameof(CanReorder), nameof(SortText), nameof(TitleArrow), nameof(ArtistArrow), nameof(AlbumArrow),
        nameof(TimeArrow), nameof(TitleActive), nameof(ArtistActive))]
    private string? _sortBy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortText), nameof(TitleArrow), nameof(ArtistArrow), nameof(AlbumArrow), nameof(TimeArrow))]
    private bool _sortDescending;

    [ObservableProperty]
    private ListCollectionView? _entriesView;

    public PlaylistViewModel(TrackListServices services, PlaylistService playlists, IDialogService dialogs, PlaylistFileActions files)
    {
        _files = files;
        _services = services;
        _playlists = playlists;
        _dialogs = dialogs;

        // A file went missing or came back: counts and duration may have changed (the playlist updates its own cover).
        playlists.EntriesRelinked += (_, _) => RaiseSummaryChanged();
    }

    public PlayerService Player => _services.Player;

    public SongActions Actions => _services.Actions;

    public ObservableCollection<PlaylistEntry>? Entries => Playlist?.Entries;

    /// <summary>The songs are shown sorted by a column (dragging to reorder is off then: it's the playlist's own order that's dragged).</summary>
    public bool IsSorted => SortBy is not null;

    /// <summary>Dragging and Alt+Up/Down reorder only the playlist's own order (a smart playlist's rules decide its order).</summary>
    public bool CanReorder => !IsSorted && !IsSmart;

    /// <summary>The playlist fills itself from its rules.</summary>
    public bool IsSmart => Playlist?.IsSmart == true;

    /// <summary>"PLAYLIST" or "SMART PLAYLIST" above the name.</summary>
    public string KindText => IsSmart ? "SMART PLAYLIST" : "PLAYLIST";

    /// <summary>A smart playlist's rules as a sentence ("Genre is “Rock” · most played first"); empty for others.</summary>
    public string RulesText => Playlist?.Rules is { } rules ? SmartRuleText.Describe(rules) : "";

    /// <summary>The link back from a column sort to the playlist's own order.</summary>
    public string UnsortText => IsSmart ? "Back to its rules' order" : "Back to your order";

    public string EmptyTitle => IsSmart ? "No songs match yet" : "This playlist is empty";

    public string EmptyText => IsSmart
        ? "Songs that match its rules show up here by themselves. Edit the rules to choose other songs."
        : "Right-click any song or album and choose Add to playlist.";

    /// <summary>"Sorted by artist (A to Z)" under the summary while sorted.</summary>
    public string SortText => SortBy is not { } by ? "" : $"Sorted by {Describe(by)} ({(by == "Duration" ? SortDescending ? "longest first" : "shortest first" : SortDescending ? "Z to A" : "A to Z")})";

    // The arrows on the column headers ("" where not sorted by it); Title and Artist each have their own header.
    public string TitleArrow => SortBy == "Title" ? Arrow : "";

    public string ArtistArrow => SortBy == "Artist" ? Arrow : "";

    public string AlbumArrow => SortBy == "Album" ? Arrow : "";

    public string TimeArrow => SortBy == "Duration" ? Arrow : "";

    public bool TitleActive => SortBy == "Title";

    public bool ArtistActive => SortBy == "Artist";

    private string Arrow => SortDescending ? "\uE70D" : "\uE70E";

    private static string Describe(string by) => by switch { "Duration" => "length", _ => by.ToLowerInvariant() };

    /// <summary>The songs in the order they show (sorted, or the playlist's own order).</summary>
    public IReadOnlyList<PlaylistEntry> ShownEntries =>
        EntriesView is { } view ? view.Cast<PlaylistEntry>().ToList() : Playlist?.Entries.ToList() ?? [];

    /// <summary>
    /// A column header: sorts by it (A to Z, shortest first), then the other way round, then back to the playlist's own
    /// order. Another column starts at A to Z again.
    /// </summary>
    [RelayCommand]
    private void Sort(string by)
    {
        if (SortBy != by)
        {
            ApplySort(by, descending: false);
        }
        else if (!SortDescending)
        {
            ApplySort(by, descending: true);
        }
        else
        {
            ApplySort(null, false);
        }
    }

    /// <summary>"Back to your order": the playlist's own order (which dragging changes) again.</summary>
    [RelayCommand]
    private void Unsort() => ApplySort(null, false);

    private void ApplySort(string? by, bool descending)
    {
        SortBy = by;
        SortDescending = descending;
        if (Playlist is { } playlist)
        {
            if (by is null)
            {
                _sorts.Remove(playlist.Id);
            }
            else
            {
                _sorts[playlist.Id] = (by, descending);
            }
        }

        if (EntriesView is not { } view)
        {
            return;
        }

        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            if (by is not null)
            {
                var direction = descending ? ListSortDirection.Descending : ListSortDirection.Ascending;
                view.SortDescriptions.Add(new SortDescription($"Track.{by}", direction));
                foreach (var then in by switch { "Artist" => new[] { "Album", "TrackNumber", "Title" }, "Album" => ["TrackNumber", "Title"], _ => ["Title"] })
                {
                    if (then != by)
                    {
                        view.SortDescriptions.Add(new SortDescription($"Track.{then}", ListSortDirection.Ascending));
                    }
                }
            }
        }
    }

    public bool HasPlaylist => Playlist is not null;

    public bool IsEmpty => Playlist is { Entries.Count: 0 };

    public string Summary
    {
        get
        {
            if (Playlist is not { } playlist || playlist.Entries.Count == 0)
            {
                return "No songs yet";
            }

            var count = playlist.Entries.Count;
            var text = $"{(count == 1 ? "1 song" : $"{count:N0} songs")} · {TimeFormat.FormatLong(playlist.Duration)}";
            var missing = playlist.Entries.Count(e => e.IsMissing);
            return missing > 0 ? $"{text} · {missing} missing" : text;
        }
    }

    public void PlayPlaylist(Playlist playlist, bool shuffle)
    {
        // The open playlist plays in the order it shows (sorted by a column, say).
        var tracks = ReferenceEquals(playlist, Playlist) && IsSorted
            ? ShownEntries.Where(e => !e.IsMissing).Select(e => e.Track).ToList()
            : playlist.PlayableTracks;
        if (tracks.Count == 0)
        {
            _services.Notifications.Show($"\"{playlist.Name}\" has no playable songs yet.");
            return;
        }

        Player.Shuffle = shuffle;
        _ = Player.PlayAsync(tracks, shuffle ? Random.Shared.Next(tracks.Count) : 0);
    }

    /// <summary>Changes the open smart playlist's rules (and name).</summary>
    [RelayCommand]
    private void EditRules()
    {
        if (Playlist is { IsSmart: true } playlist)
        {
            Actions.EditSmartPlaylist(playlist);
        }
    }

    public void RenamePlaylist(Playlist playlist)
    {
        var oldName = playlist.Name;
        var name = _dialogs.Prompt("Rename playlist", "Choose a new name.", playlist.Name, "Rename");
        if (name is null)
        {
            return;
        }

        _playlists.Rename(playlist, name);
        if (playlist.Name == oldName)
        {
            return;
        }

        var id = playlist.Id;
        var newName = playlist.Name;
        _services.Undo.Done($"Renamed \"{oldName}\" to \"{newName}\"", $"Rename “{oldName}” to “{newName}”", () =>
        {
            if (_playlists.Find(id) is not { } renamed)
            {
                return $"\"{newName}\" was deleted, so it can't get its old name back";
            }

            _playlists.Rename(renamed, oldName);
            return $"\"{newName}\" is called \"{oldName}\" again";
        });
    }

    public void DeletePlaylist(Playlist playlist)
    {
        if (!_dialogs.Confirm("Delete playlist?", $"\"{playlist.Name}\" will be deleted. Your music files are not affected.", "Delete"))
        {
            return;
        }

        if (_playlists.Delete(playlist) is not { } record)
        {
            _services.Notifications.Show($"Deleted \"{playlist.Name}\"");
            return;
        }

        _services.Undo.Done($"Deleted \"{record.Name}\"", $"Delete “{record.Name}”", () =>
        {
            _playlists.Restore(record);
            return $"\"{record.Name}\" is back, with its {(record.Paths.Count == 1 ? "song" : $"{record.Paths.Count} songs")}";
        });
    }

    void IEditableList.Activate(object item)
    {
        if (Playlist is not { } playlist || item is not PlaylistEntry entry)
        {
            return;
        }

        if (entry.IsMissing)
        {
            _services.Notifications.Show($"\"{entry.Track.Title}\" can't be played: the file is missing.", isError: true);
            return;
        }

        // Play the playlist from this song, in the order it shows (missing files are skipped).
        var playable = ShownEntries.Where(e => !e.IsMissing).ToList();
        _ = Player.PlayAsync(playable.Select(e => e.Track).ToList(), playable.IndexOf(entry));
    }

    bool IEditableList.CanReorder => CanReorder;

    bool IEditableList.MoveMany(IReadOnlyList<object> items, int insertAt) =>
        CanReorder && Playlist is { } playlist && _playlists.MoveMany(playlist, items.OfType<PlaylistEntry>().ToList(), insertAt);

    bool IEditableList.Move(object item, int newIndex) =>
        CanReorder && Playlist is { } playlist && item is PlaylistEntry entry && _playlists.Move(playlist, entry, newIndex);

    void IEditableList.Remove(IReadOnlyList<object> items) => Remove(items.OfType<PlaylistEntry>().ToList());

    /// <summary>Takes songs out of the open playlist, with a toast that can undo it.</summary>
    public void Remove(IReadOnlyList<PlaylistEntry> entries)
    {
        if (Playlist is not { } playlist)
        {
            return;
        }

        if (playlist.IsSmart)
        {
            _services.Notifications.Show($"\"{playlist.Name}\" chooses its songs by its rules: change them to leave songs out.");
            return;
        }

        var removed = _playlists.Remove(playlist, entries);
        if (removed.Count == 0)
        {
            return;
        }

        var what = removed.Count == 1 ? $"\"{entries.First(e => e.FilePath == removed[0].FilePath).Track.Title}\"" : $"{removed.Count} songs";
        var id = playlist.Id;
        var name = playlist.Name;
        _services.Undo.Done($"Removed {what} from \"{name}\"", $"Remove {what} from “{name}”", () =>
        {
            if (_playlists.Find(id) is not { } target)
            {
                return $"\"{name}\" was deleted, so the songs can't go back into it";
            }

            var back = _playlists.PutBack(target, removed);
            return back == removed.Count ? $"Put {what} back in \"{target.Name}\""
                : back == 0 ? $"{(removed.Count == 1 ? "It's" : "They're")} in \"{target.Name}\" already"
                : $"Put {back} of the {removed.Count} songs back in \"{target.Name}\"";
        });
    }

    public void Remove(PlaylistEntry entry) => Remove([entry]);

    public void Activate(PlaylistEntry entry) => ((IEditableList)this).Activate(entry);

    partial void OnPlaylistChanged(Playlist? oldValue, Playlist? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.Entries.CollectionChanged -= OnEntriesChanged;
            oldValue.PropertyChanged -= OnPlaylistPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.Entries.CollectionChanged += OnEntriesChanged;
            newValue.PropertyChanged += OnPlaylistPropertyChanged;
        }

        // Its own view (so sorting it leaves the playlist's order alone), sorted as it was last time on this page.
        EntriesView = newValue is null ? null : new ListCollectionView(newValue.Entries);
        var (by, descending) = newValue is not null && _sorts.TryGetValue(newValue.Id, out var sort) ? sort : (null, false);
        ApplySort(by, descending);
        RaiseSummaryChanged();
    }

    [RelayCommand]
    private void Play()
    {
        if (Playlist is { } playlist)
        {
            PlayPlaylist(playlist, shuffle: false);
        }
    }

    [RelayCommand]
    private void Shuffle()
    {
        if (Playlist is { } playlist)
        {
            PlayPlaylist(playlist, shuffle: true);
        }
    }

    [RelayCommand]
    private void Rename()
    {
        if (Playlist is { } playlist)
        {
            RenamePlaylist(playlist);
        }
    }

    [RelayCommand]
    private void Export()
    {
        if (Playlist is { } playlist)
        {
            _files.Export(playlist);
        }
    }

    [RelayCommand]
    private void Delete()
    {
        if (Playlist is { } playlist)
        {
            DeletePlaylist(playlist);
        }
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RaiseSummaryChanged();

    // The rules were edited: the sentence under the name follows.
    private void OnPlaylistPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Core.Models.Playlist.Rules) or nameof(Core.Models.Playlist.IsSmart))
        {
            OnPropertyChanged(nameof(RulesText));
        }
    }

    private void RaiseSummaryChanged()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
