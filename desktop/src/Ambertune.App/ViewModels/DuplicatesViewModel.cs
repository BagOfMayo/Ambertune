using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using Ambertune.App.Converters;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>
/// "Find duplicates" (a tool in the sidebar): songs that are in the library more than once. For each, the user picks
/// the copies to keep (one or more); the others go to the Recycle Bin, and their likes, playlist places and plays move
/// to a kept one (the suggested copy if it's kept, else the first kept).
/// "Keep all" remembers that a group isn't one to tidy.
/// </summary>
public sealed partial class DuplicatesViewModel : ObservableObject
{
    private readonly LibraryService _library;
    private readonly TrackRepository _tracks;
    private readonly KeptDuplicateRepository _kept;
    private readonly PlaylistService _playlists;
    private readonly DuplicateRemover _remover;
    private readonly PlayerService _player;
    private readonly IDialogService _dialogs;
    private readonly NotificationService _notifications;
    private readonly SongActions _actions;
    private readonly DispatcherTimer _refreshDebounce;
    private bool _isShown;
    private bool _stale = true;

    [ObservableProperty]
    private int _keptCount;

    [ObservableProperty]
    private int _waitingForFingerprints;

    public DuplicatesViewModel(LibraryService library, TrackRepository tracks, KeptDuplicateRepository kept, PlaylistService playlists,
        DuplicateRemover remover, PlayerService player, IDialogService dialogs, NotificationService notifications, SongActions actions)
    {
        _library = library;
        _tracks = tracks;
        _kept = kept;
        _playlists = playlists;
        _remover = remover;
        _player = player;
        _dialogs = dialogs;
        _notifications = notifications;
        _actions = actions;
        _refreshDebounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(800) };
        _refreshDebounce.Tick += (_, _) =>
        {
            _refreshDebounce.Stop();
            Refresh();
        };

        // Songs came, went or changed: search again (now if the page is shown, else when it's shown next).
        library.Changed += (_, _) =>
        {
            _stale = true;
            if (_isShown)
            {
                _refreshDebounce.Stop();
                _refreshDebounce.Start();
            }
        };
    }

    public ObservableCollection<DuplicateGroupViewModel> Groups { get; } = new();

    public bool HasGroups => Groups.Count > 0;

    public bool ShowNoneFound => !HasGroups && _library.Tracks.Count > 0;

    public bool HasIdentical => Groups.Any(g => g.Group.Kind == DuplicateKind.Identical);

    /// <summary>"3 songs have copies · 4 extra copies · 25.3 MB".</summary>
    public string SummaryText
    {
        get
        {
            if (!HasGroups)
            {
                return "";
            }

            var extra = Groups.Sum(g => g.Copies.Count - 1);
            var bytes = Groups.Sum(g => g.ExtraBytes);
            var songs = Groups.Count == 1 ? "1 song has copies" : $"{Groups.Count:N0} songs have copies";
            var copies = extra == 1 ? "1 extra copy" : $"{extra:N0} extra copies";
            return $"{songs} · {copies} · {FormatSize(bytes)}";
        }
    }

    public string WaitingText => WaitingForFingerprints switch
    {
        0 => "",
        1 => "1 song is still being checked for exact copies; search again in a little while to include it.",
        var n => $"{n:N0} songs are still being checked for exact copies; search again in a little while to include them.",
    };

    public string NoneFoundText => KeptCount > 0
        ? "Apart from the groups you chose to keep, every song in your music folder is there once."
        : "Every song in your music folder is there once.";

    public string KeptText => KeptCount == 1 ? "Show the 1 group you kept" : $"Show the {KeptCount:N0} groups you kept";

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        _ => $"{Math.Max(1, bytes / 1024):N0} KB",
    };

    /// <summary>The page is shown: search (again if songs changed since).</summary>
    public void OnShown()
    {
        _isShown = true;
        if (_stale)
        {
            Refresh();
        }
    }

    public void OnHidden() => _isShown = false;

    [RelayCommand]
    private void SearchAgain() => Refresh();

    /// <summary>Keeps the selected copies; the others go to the Recycle Bin (after asking).</summary>
    [RelayCommand]
    private void RemoveOthers(DuplicateGroupViewModel? group)
    {
        if (group?.Kept is not { } keep || !group.CanRemove)
        {
            return;
        }

        var keeping = string.Join("\n", group.Copies.Where(c => c.IsKept).Select(c => "  " + c.Track.FilePath));
        var others = group.Copies.Where(c => !c.IsKept).Select(c => c.Track).ToList();
        var list = string.Join("\n", others.Select(t => "  " + t.FilePath));
        var what = others.Count == 1 ? "the copy that goes" : $"the {others.Count} copies that go";
        var onto = group.KeptCount == 1 ? "the copy you keep" : $"{Path.GetFileName(keep.Track.FilePath)}";
        if (!_dialogs.Confirm(
                others.Count == 1 ? "Move 1 copy to the Recycle Bin?" : $"Move {others.Count} copies to the Recycle Bin?",
                $"Keeping:\n{keeping}\n\nMoving to the Recycle Bin:\n{list}\n\n"
                + $"Likes, places in playlists and plays of {what} move to {onto}. You can get a file back from the Recycle Bin.",
                "Move to Recycle Bin"))
        {
            return;
        }

        Report(_remover.Remove(keep.Track, others));
        Refresh();
    }

    /// <summary>Not duplicates, or all wanted: the group isn't offered again (while its files stay the same).</summary>
    [RelayCommand]
    private void KeepAll(DuplicateGroupViewModel? group)
    {
        if (group is null)
        {
            return;
        }

        try
        {
            _kept.Add(group.Group.Signature);
        }
        catch (SqliteException ex)
        {
            Log.Error("Remembering a kept duplicate group failed.", ex);
            _dialogs.ShowError($"Ambertune couldn't remember this: {ex.Message}");
            return;
        }

        Groups.Remove(group);
        KeptCount++;
        RaiseListChanged();
        _notifications.Show($"Kept all copies of “{group.Title}”. They won't be offered again.");
    }

    /// <summary>For every group of identical copies: keeps the copy chosen there (the suggested one unless changed).</summary>
    [RelayCommand]
    private void RemoveAllIdentical()
    {
        var groups = Groups.Where(g => g.Group.Kind == DuplicateKind.Identical && g.CanRemove).ToList();
        var extra = groups.Sum(g => g.Copies.Count - g.KeptCount);
        if (extra == 0 || !_dialogs.Confirm(
                extra == 1 ? "Move 1 identical copy to the Recycle Bin?" : $"Move {extra:N0} identical copies to the Recycle Bin?",
                $"In each of the {groups.Count:N0} groups of identical copies, the copies marked Keep stay (the suggested one: the most "
                + "song info, liked, in playlists, added first, unless you picked another), and the others go to the Recycle Bin. "
                + "They sound exactly the same, so no music is lost. Their likes, places in playlists and plays move to the copy that stays.",
                "Move to Recycle Bin"))
        {
            return;
        }

        var removed = new List<Track>();
        var failed = new List<(Track, string)>();
        foreach (var group in groups)
        {
            var result = _remover.Remove(group.Kept!.Track, group.Copies.Where(c => !c.IsKept).Select(c => c.Track).ToList());
            removed.AddRange(result.Removed);
            failed.AddRange(result.Failed);
        }

        Report(new DuplicateRemoval(removed, failed));
        Refresh();
    }

    /// <summary>Offers the groups the user kept again.</summary>
    [RelayCommand]
    private void ShowKept()
    {
        try
        {
            _kept.Clear();
        }
        catch (SqliteException ex)
        {
            Log.Error("Forgetting kept duplicate groups failed.", ex);
        }

        Refresh();
    }

    [RelayCommand]
    private void PlayCopy(DuplicateCopyViewModel? copy)
    {
        if (copy is not null)
        {
            _ = _player.PlayAsync([copy.Track], 0);
        }
    }

    [RelayCommand]
    private void ShowInExplorer(DuplicateCopyViewModel? copy)
    {
        if (copy is not null)
        {
            _actions.ShowInExplorer(copy.Track);
        }
    }

    private void Report(DuplicateRemoval result)
    {
        if (result.Removed.Count > 0)
        {
            _notifications.Show(result.Removed.Count == 1
                ? "Moved 1 copy to the Recycle Bin. Its likes and playlist places are on the copy you kept."
                : $"Moved {result.Removed.Count:N0} copies to the Recycle Bin. Their likes and playlist places are on the copies you kept.");
        }

        if (result.Failed.Count > 0)
        {
            var lines = string.Join("\n", result.Failed.Take(10).Select(f => $"• {Path.GetFileName(f.Copy.FilePath)}: {f.Reason}"));
            var more = result.Failed.Count > 10 ? $"\n…and {result.Failed.Count - 10:N0} more." : "";
            _dialogs.ShowError((result.Failed.Count == 1 ? "This copy couldn't be moved to the Recycle Bin:" : "These copies couldn't be moved to the Recycle Bin:")
                + $"\n\n{lines}{more}");
        }
    }

    private void Refresh()
    {
        _refreshDebounce.Stop();
        _stale = false;
        IReadOnlyDictionary<string, string> hashes;
        HashSet<string> kept;
        try
        {
            hashes = _tracks.GetAudioHashes();
            kept = _kept.GetAll();
            WaitingForFingerprints = _tracks.CountWithoutAudioHash();
        }
        catch (SqliteException ex)
        {
            Log.Error("Reading the library for the duplicate finder failed.", ex);
            hashes = new Dictionary<string, string>();
            kept = [];
        }

        var playlistCounts = _playlists.PlaylistCounts();
        var groups = DuplicateFinder.Find(_library.Tracks, hashes, kept, playlistCounts);

        // Keep the user's choice of copies in groups that are still there.
        var chosen = Groups.ToDictionary(g => g.Group.Signature,
            g => g.Copies.Where(c => c.IsKept).Select(c => c.Track.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase));
        Groups.Clear();
        foreach (var group in groups)
        {
            var model = new DuplicateGroupViewModel(group, playlistCounts, _library.RootFolder, chosen.GetValueOrDefault(group.Signature));
            model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DuplicateGroupViewModel.ExtraBytes))
                {
                    OnPropertyChanged(nameof(SummaryText)); // the space freed depends on the copy kept
                }
            };
            Groups.Add(model);
        }

        // Kept groups whose files are all still in the library (the others can't come back as they were).
        KeptCount = kept.Count(signature => signature.Split('\n').All(path => _library.FindTrack(path) is not null));
        RaiseListChanged();
    }

    private void RaiseListChanged()
    {
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(ShowNoneFound));
        OnPropertyChanged(nameof(HasIdentical));
        OnPropertyChanged(nameof(SummaryText));
    }

    partial void OnWaitingForFingerprintsChanged(int value) => OnPropertyChanged(nameof(WaitingText));

    partial void OnKeptCountChanged(int value)
    {
        OnPropertyChanged(nameof(KeptText));
        OnPropertyChanged(nameof(NoneFoundText));
    }
}

/// <summary>One song with copies, on the duplicate finder page.</summary>
public sealed partial class DuplicateGroupViewModel : ObservableObject
{
    private static int _nextId;

    /// <summary>The kept copy the removed ones' likes, playlist places and plays move to: the suggested one if it's
    /// kept, else the first kept; null when none is kept.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    private DuplicateCopyViewModel? _kept;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemove))]
    private int _keptCount;

    public DuplicateGroupViewModel(DuplicateGroup group, IReadOnlyDictionary<string, int> playlistCounts, string? musicFolder, ISet<string>? chosenPaths)
    {
        Group = group;
        Id = $"duplicates-{Interlocked.Increment(ref _nextId)}";
        Copies = group.Copies.Select(t => new DuplicateCopyViewModel(this, t, group, playlistCounts.GetValueOrDefault(t.FilePath), musicFolder)).ToList();
        var chosen = chosenPaths is null ? new List<DuplicateCopyViewModel>() : Copies.Where(c => chosenPaths.Contains(c.Track.FilePath)).ToList();
        foreach (var copy in chosen.Count > 0 ? chosen : new List<DuplicateCopyViewModel> { Copies[0] })
        {
            copy.IsKept = true;
        }
    }

    public DuplicateGroup Group { get; }

    /// <summary>Ties the group's Keep buttons together.</summary>
    public string Id { get; }

    public IReadOnlyList<DuplicateCopyViewModel> Copies { get; }

    public string Title => Group.Suggested.Title;

    public string Subtitle => $"{Group.Suggested.Artist} · {Copies.Count} copies";

    public string KindText => Group.Kind == DuplicateKind.Identical
        ? "Identical copies: exactly the same sound, only the tags or the file differ"
        : "Probably the same song: same title and artist, about the same length";

    public bool IsIdentical => Group.Kind == DuplicateKind.Identical;

    public string RemoveText => "Keep selected";

    /// <summary>At least one copy is kept and at least one goes.</summary>
    public bool CanRemove => KeptCount > 0 && KeptCount < Copies.Count;

    /// <summary>The space the copies that wouldn't be kept take.</summary>
    public long ExtraBytes => Copies.Where(c => !c.IsKept).Sum(c => Math.Max(0, c.Track.FileSize));

    internal void KeptChanged()
    {
        if (Copies is null)
        {
            return; // still being built
        }

        var kept = Copies.Where(c => c.IsKept).ToList();
        KeptCount = kept.Count;
        Kept = kept.FirstOrDefault(c => c.IsSuggested) ?? kept.FirstOrDefault();
        OnPropertyChanged(nameof(ExtraBytes));
    }
}

/// <summary>One copy of a song: where it is and what it is like.</summary>
public sealed partial class DuplicateCopyViewModel : ObservableObject
{
    private readonly DuplicateGroupViewModel _group;

    [ObservableProperty]
    private bool _isKept;

    // From the file's size and length; copies that sound the same show the same number (a cover doesn't add sound).
    private readonly int _bitrate;

    public DuplicateCopyViewModel(DuplicateGroupViewModel group, Track track, DuplicateGroup duplicates, int playlists, string? musicFolder)
    {
        _group = group;
        Track = track;
        IsSuggested = ReferenceEquals(track, duplicates.Suggested);
        Playlists = playlists;
        SoundsIdentical = duplicates.Kind == DuplicateKind.Likely && duplicates.SoundsIdenticalToAnother(track);
        _bitrate = duplicates.SoundBitrate(track);
        Location = musicFolder is not null && track.FilePath.StartsWith(musicFolder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
            ? track.FilePath[(musicFolder.TrimEnd('\\').Length + 1)..]
            : track.FilePath;
    }

    public Track Track { get; }

    public string GroupId => _group.Id;

    public bool IsSuggested { get; }

    public int Playlists { get; }

    public bool SoundsIdentical { get; }

    /// <summary>The file, from the music folder.</summary>
    public string Location { get; }

    /// <summary>"Title — Artist".</summary>
    public string Heading => $"{Track.Title} — {Track.Artist}";

    /// <summary>"MP3 · about 320 kbps · 3:45 · 8.6 MB".</summary>
    public string FileDetails
    {
        get
        {
            var parts = new List<string> { DuplicateFinder.FormatOf(Track) };
            if (_bitrate > 0 && !DuplicateFinder.IsLossless(Track))
            {
                parts.Add($"about {_bitrate:N0} kbps");
            }

            parts.Add(TimeFormat.Format(Track.Duration));
            parts.Add(DuplicatesViewModel.FormatSize(Track.FileSize));
            return string.Join(" · ", parts);
        }
    }

    /// <summary>"Album · 2019 · Rock · cover" (what song info the copy has).</summary>
    public string InfoDetails
    {
        get
        {
            var parts = new List<string> { string.IsNullOrWhiteSpace(Track.Album) ? Track.UnknownAlbum : Track.Album };
            if (Track.Year > 0)
            {
                parts.Add(Track.Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            if (!string.IsNullOrWhiteSpace(Track.Genre))
            {
                parts.Add(Track.Genre);
            }

            parts.Add(Track.CoverId is null ? "no cover" : "cover");
            parts.Add($"added {new DateTime(Math.Max(Track.DateAddedUtcTicks, 0), DateTimeKind.Utc).ToLocalTime():d MMM yyyy}");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>"Liked · in 2 playlists · suggested" and the like; empty when there's nothing to say.</summary>
    public string Badges
    {
        get
        {
            var parts = new List<string>();
            if (IsSuggested)
            {
                parts.Add("suggested");
            }

            if (Track.IsLiked)
            {
                parts.Add("liked");
            }

            if (Playlists > 0)
            {
                parts.Add(Playlists == 1 ? "in 1 playlist" : $"in {Playlists} playlists");
            }

            if (SoundsIdentical)
            {
                parts.Add("same sound as another copy");
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>"Keep Lanterns (Music\Lanterns.mp3)" for screen readers.</summary>
    public string KeepName => $"Keep {Location}";

    partial void OnIsKeptChanged(bool value) => _group.KeptChanged();
}
