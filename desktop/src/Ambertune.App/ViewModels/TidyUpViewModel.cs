using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core;
using Ambertune.Core.Covers;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.ViewModels;

/// <summary>The three parts of Tidy up.</summary>
public enum TidySection
{
    Capitalisation,
    Covers,
    Organise,
}

/// <summary>
/// "Tidy up" (a tool in the sidebar): fixes song info written in capitals or small letters (a preview to tick and edit,
/// then undo), lists the albums and songs without a cover (choose, paste or drop a picture, or find one online), and
/// moves the files into Artist\Album folders in the music folder (a preview, then undo; likes, plays and playlists follow).
/// </summary>
public sealed partial class TidyUpViewModel : ObservableObject
{
    private readonly LibraryService _library;
    private readonly LibraryBrowser _browser;
    private readonly SongInfoActions _songInfo;
    private readonly CoverActions _covers;
    private readonly FileMoveService _mover;
    private readonly NavigationService _navigation;
    private readonly IDialogService _dialogs;
    private readonly NotificationService _notifications;
    private readonly UndoActions _undo;
    private readonly DispatcherTimer _refreshDebounce;
    private bool _isShown;
    private bool _stale = true;
    private int _organiseVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCapitalisation), nameof(IsCovers), nameof(IsOrganise), nameof(ShowNoCaseFixes), nameof(ShowNoMissingCovers), nameof(ShowAllTidy))]
    private TidySection _section;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FixChosenCommand), nameof(MoveFilesCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isPlanning;

    public TidyUpViewModel(LibraryService library, LibraryBrowser browser, SongInfoActions songInfo, CoverActions covers, FileMoveService mover,
        NavigationService navigation, IDialogService dialogs, NotificationService notifications, UndoActions undo)
    {
        _library = library;
        _browser = browser;
        _songInfo = songInfo;
        _covers = covers;
        _mover = mover;
        _navigation = navigation;
        _dialogs = dialogs;
        _notifications = notifications;
        _undo = undo;
        _refreshDebounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(800) };
        _refreshDebounce.Tick += (_, _) =>
        {
            _refreshDebounce.Stop();
            Refresh();
        };

        // Songs came, went, changed or got covers: look again (now if the page shows, else when it shows next).
        browser.IndexChanged += (_, _) => MarkStale();
        browser.CoversChanged += (_, _) => MarkStale();
    }

    public bool IsCapitalisation => Section == TidySection.Capitalisation;

    public bool IsCovers => Section == TidySection.Covers;

    public bool IsOrganise => Section == TidySection.Organise;

    // ---------------------------------------------------------------- Capitalisation

    public ObservableCollection<CaseFixViewModel> CaseFixes { get; } = new();

    public bool HasCaseFixes => CaseFixes.Count > 0;

    public bool ShowNoCaseFixes => IsCapitalisation && !HasCaseFixes && _library.Tracks.Count > 0;

    public int ChosenCount => CaseFixes.Count(f => f.IsChosen && f.CanFix);

    /// <summary>"8 fixes for 23 songs · 6 ticked".</summary>
    public string CaseSummary
    {
        get
        {
            if (!HasCaseFixes)
            {
                return "";
            }

            var songs = CaseFixes.SelectMany(f => f.Fix.Tracks).Distinct().Count();
            var fixes = CaseFixes.Count == 1 ? "1 fix" : $"{CaseFixes.Count:N0} fixes";
            return $"{fixes} for {Songs(songs)} · {ChosenCount:N0} ticked";
        }
    }

    public string FixText => ChosenCount == 1 ? "Fix 1 ticked" : $"Fix {ChosenCount:N0} ticked";

    [RelayCommand]
    private void ChooseAllFixes() => SetChosen(true);

    [RelayCommand]
    private void ChooseNoFixes() => SetChosen(false);

    /// <summary>Writes the ticked fixes into the files (after asking), with undo.</summary>
    [RelayCommand(CanExecute = nameof(CanFix))]
    private async Task FixChosenAsync()
    {
        var chosen = CaseFixes.Where(f => f.IsChosen && f.CanFix).ToList();
        if (chosen.Count == 0)
        {
            return;
        }

        // One set of changes per song (a song may get its artist and its title fixed).
        var changes = new Dictionary<Track, TagChanges>(ReferenceEqualityComparer.Instance);
        foreach (var fix in chosen)
        {
            var to = Capitalization.Spaced(fix.To);
            foreach (var track in fix.Fix.Tracks.Where(t => ReferenceEquals(_library.FindTrack(t.FilePath), t)))
            {
                var current = changes.GetValueOrDefault(track) ?? new TagChanges();
                changes[track] = fix.Fix.Field switch
                {
                    CaseField.Artist => current with { Artist = to },
                    CaseField.AlbumArtist => current with { AlbumArtist = to },
                    CaseField.Album => current with { Album = to },
                    _ => current with { Title = to },
                };
            }
        }

        if (changes.Count == 0)
        {
            Refresh();
            return;
        }

        var what = Songs(changes.Count);
        if (!_dialogs.Confirm($"Change the info of {what}?",
                $"The {(chosen.Count == 1 ? "ticked fix is" : $"{chosen.Count:N0} ticked fixes are")} written into the music files of {what}. "
                + "You can undo it afterwards (Ctrl+Z).",
                "Fix"))
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _songInfo.SaveChangesAsync(changes.Select(c => (c.Key, c.Value)).ToList(), what, $"Fix the capitals of {what}");
        }
        finally
        {
            IsBusy = false;
        }

        Refresh();
    }

    private void SetChosen(bool chosen)
    {
        foreach (var fix in CaseFixes)
        {
            fix.IsChosen = chosen;
        }
    }

    // ---------------------------------------------------------------- Missing covers

    public ObservableCollection<MissingCoverViewModel> MissingCovers { get; } = new();

    public bool HasMissingCovers => MissingCovers.Count > 0;

    public bool ShowNoMissingCovers => IsCovers && !HasMissingCovers && _library.Tracks.Count > 0;

    /// <summary>"4 albums and 2 songs have no cover · 31 songs".</summary>
    public string CoversSummary
    {
        get
        {
            if (!HasMissingCovers)
            {
                return "";
            }

            var albums = MissingCovers.Count(m => m.IsAlbum);
            var loose = MissingCovers.Count - albums;
            var parts = new List<string>();
            if (albums > 0)
            {
                parts.Add(albums == 1 ? "1 album" : $"{albums:N0} albums");
            }

            if (loose > 0)
            {
                parts.Add(loose == 1 ? "1 song without an album" : $"{loose:N0} songs without an album");
            }

            return $"{string.Join(" and ", parts)} · {Songs(MissingCovers.Sum(m => m.Tracks.Count))} without a cover";
        }
    }

    [RelayCommand]
    private Task ChoosePicture(MissingCoverViewModel? row) => row is null ? Task.CompletedTask : _covers.ChooseImageAsync(row.Target);

    [RelayCommand]
    private Task PastePicture(MissingCoverViewModel? row) => row is null ? Task.CompletedTask : _covers.PasteImageAsync(row.Target);

    [RelayCommand]
    private Task FindCoverOnline(MissingCoverViewModel? row) =>
        row is null ? Task.CompletedTask : _songInfo.EditAsync(row.Tracks, row.IsAlbum ? $"\"{row.Title}\"" : null, findOnline: true);

    [RelayCommand]
    private void OpenMissing(MissingCoverViewModel? row)
    {
        if (row?.AlbumKey is { } key)
        {
            _navigation.ShowAlbum(key);
        }
        else if (row is not null)
        {
            _navigation.ShowSong(row.Tracks[0]);
        }
    }

    // ---------------------------------------------------------------- Organise files

    public ObservableCollection<FileMoveViewModel> Moves { get; } = new();

    /// <summary>
    /// The other way: every song right in the music folder, out of its folders (a change of mind, or another app that
    /// doesn't look into folders). Off: into Artist\Album folders.
    /// </summary>
    [ObservableProperty]
    private bool _flatten;

    partial void OnFlattenChanged(bool value)
    {
        OnPropertyChanged(nameof(AllTidyText));
        Refresh();
    }

    /// <summary>Under "Your files are tidy".</summary>
    public string AllTidyText => Flatten
        ? "Every song is right in your music folder, in no folder of its own."
        : "Every song is in its artist's folder, and its album's folder.";

    public bool HasMoves => Moves.Count > 0;

    public bool ShowAllTidy => IsOrganise && !HasMoves && !IsPlanning && _library.Tracks.Count > 0 && _library.RootFolder is not null;

    /// <summary>The music folder, as the folders' example starts.</summary>
    public string MusicFolder => _library.RootFolder ?? "";

    /// <summary>"120 of 2,345 songs would move".</summary>
    public string OrganiseSummary => !HasMoves ? "" : $"{Moves.Count:N0} of {Songs(_library.Tracks.Count)} would move";

    /// <summary>Capitalisation fixes are waiting: folders made now would get the names as they are.</summary>
    public bool ShowCaseTip => HasCaseFixes && HasMoves;

    [RelayCommand]
    private void ShowCapitalisation() => Section = TidySection.Capitalisation;

    public string MoveText => Moves.Count == 1 ? "Move 1 file" : $"Move {Moves.Count:N0} files";

    /// <summary>Moves every planned file (after asking), with undo.</summary>
    [RelayCommand(CanExecute = nameof(CanWork))]
    private async Task MoveFilesAsync()
    {
        var plan = Moves.Select(m => m.Move).Where(m => ReferenceEquals(_library.FindTrack(m.From), m.Track)).ToList();
        if (plan.Count == 0)
        {
            return;
        }

        var files = plan.Count == 1 ? "1 file" : $"{plan.Count:N0} files";
        var flatten = Flatten;
        if (!_dialogs.Confirm($"Move {files}?",
                flatten
                    ? $"Each song comes out of its folder, right into {MusicFolder}. File names stay the same (a name that's taken gets \" (2)\"). "
                      + "Likes, plays, star ratings and places in playlists stay with the songs; .lrc lyrics files go along, folders left empty "
                      + "are removed, and pictures stay in their folders. You can undo it afterwards (Ctrl+Z)."
                    : $"Each song goes into a folder named after its artist, and one for its album, in {MusicFolder}. File names stay the same. "
                      + "Likes, plays, star ratings and places in playlists stay with the songs; .lrc lyrics files and the pictures of an album's folder "
                      + "go along, and folders left empty are removed. You can undo it afterwards (Ctrl+Z).",
                "Move"))
        {
            return;
        }

        IsBusy = true;
        FileMoveResult result;
        try
        {
            var progress = new Progress<CoverProgress>(p =>
            {
                if (p.Total > 1 && p.Done < p.Total)
                {
                    _notifications.Show($"Moving files… {p.Done + 1} of {p.Total}");
                }
            });
            result = await _mover.MoveAsync(plan.Select(m => (m.From, m.To)).ToList(), progress, bringPictures: !flatten);
        }
        catch (Exception ex)
        {
            Log.Error("Organising files failed.", ex);
            _notifications.Show($"Couldn't move the files: {ex.Message}", isError: true);
            return;
        }
        finally
        {
            IsBusy = false;
        }

        _browser.Rebuild();
        ReportFailures(result.Failed, "moved");
        if (result.Moved.Count > 0)
        {
            var moved = result.Moved.ToList();
            var others = result.Others.ToList();
            var count = moved.Count == 1 ? "1 file" : $"{moved.Count:N0} files";
            _undo.Done(flatten ? $"Moved {count} out of their folders" : $"Moved {count} into Artist\\Album folders", $"Organise {count}", async () =>
            {
                var back = await _mover.MoveAsync(moved.Select(m => (m.To, m.From)).ToList(), others: others.Select(m => (m.To, m.From)).ToList());
                _browser.Rebuild();
                ReportFailures(back.Failed, "put back");
                return back.Moved.Count == 1 ? "Put 1 file back where it was" : $"Put {back.Moved.Count:N0} files back where they were";
            });
        }

        Refresh();
    }

    [RelayCommand]
    private void LookAgain() => Refresh();

    private bool CanWork() => !IsBusy;

    private bool CanFix() => !IsBusy && ChosenCount > 0;

    private void ReportFailures(IReadOnlyList<(string Path, string Reason)> failed, string verb)
    {
        if (failed.Count == 0)
        {
            return;
        }

        var lines = string.Join("\n", failed.Take(10).Select(f => $"• {Path.GetFileName(f.Path)}: {f.Reason}"));
        var more = failed.Count > 10 ? $"\n…and {failed.Count - 10:N0} more." : "";
        _dialogs.ShowError((failed.Count == 1 ? $"This file couldn't be {verb}:" : $"These {failed.Count:N0} files couldn't be {verb}:") + $"\n\n{lines}{more}");
    }

    // ---------------------------------------------------------------- Showing and refreshing

    /// <summary>The page is shown: look (again, if songs changed since).</summary>
    public void OnShown()
    {
        _isShown = true;
        if (_stale)
        {
            Refresh();
        }
    }

    public void OnHidden() => _isShown = false;

    private void MarkStale()
    {
        _stale = true;
        if (_isShown && !IsBusy)
        {
            _refreshDebounce.Stop();
            _refreshDebounce.Start();
        }
    }

    private void Refresh()
    {
        _refreshDebounce.Stop();
        _stale = false;
        var songs = _library.Tracks.ToList();
        var index = _browser.Index;

        // Capitalisation: keep what the user unticked or typed for fixes that are still there.
        var kept = CaseFixes.ToDictionary(f => (f.Fix.Field, f.Fix.From), f => (f.IsChosen, Typed: f.To, Proposed: f.Fix.To));
        CaseFixes.Clear();
        foreach (var fix in Capitalization.Find(songs).OrderBy(f => f.Field).ThenBy(f => f.From, StringComparer.CurrentCultureIgnoreCase))
        {
            var model = new CaseFixViewModel(fix);
            if (kept.TryGetValue((fix.Field, fix.From), out var was) && was.Proposed == fix.To)
            {
                model.IsChosen = was.IsChosen;
                model.To = was.Typed;
            }

            model.PropertyChanged += (_, _) => RaiseCaseChanged();
            CaseFixes.Add(model);
        }

        RaiseCaseChanged();

        // Missing covers: albums with songs without a cover, then songs without an album.
        MissingCovers.Clear();
        foreach (var album in index.Albums.Where(a => !a.IsUnknown).OrderBy(a => a.Artist, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var without = album.Tracks.Where(t => t.CoverId is null).ToList();
            if (without.Count > 0)
            {
                MissingCovers.Add(new MissingCoverViewModel(album.Title, album.Artist, without, album.Tracks.Count, album.Key, album.CoverId));
            }
        }

        foreach (var song in index.Albums.Where(a => a.IsUnknown).SelectMany(a => a.Tracks).Where(t => t.CoverId is null)
                     .OrderBy(t => t.Artist, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            MissingCovers.Add(new MissingCoverViewModel(song.Title, song.Artist, [song], 1, null, null));
        }

        OnPropertyChanged(nameof(HasMissingCovers));
        OnPropertyChanged(nameof(ShowNoMissingCovers));
        OnPropertyChanged(nameof(CoversSummary));

        _ = PlanMovesAsync(songs, index);
    }

    // Organise: where each song would go (off the UI thread: it looks at the folders on disk).
    private async Task PlanMovesAsync(List<Track> songs, LibraryIndex index)
    {
        var version = ++_organiseVersion;
        var root = _library.RootFolder;
        if (root is null)
        {
            Moves.Clear();
            RaiseMovesChanged();
            return;
        }

        IsPlanning = true;
        RaiseMovesChanged();
        var places = songs.Select(t => index.FindAlbumOf(t) is { IsUnknown: false } album
            ? (t, album.Artist, (string?)album.Title)
            : (t, LibraryIndex.MainArtist(t), (string?)null)).ToList();
        List<FileMove> plan;
        var flatten = Flatten;
        try
        {
            plan = await Task.Run(() => flatten ? FileOrganizer.PlanFlat(root, songs) : FileOrganizer.Plan(root, places));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Warn("Planning how to organise the files failed.", ex);
            plan = [];
        }

        if (version != _organiseVersion)
        {
            return; // a newer look is on its way
        }

        Moves.Clear();
        foreach (var move in plan)
        {
            Moves.Add(new FileMoveViewModel(move, root));
        }

        IsPlanning = false;
        RaiseMovesChanged();
    }

    private void RaiseCaseChanged()
    {
        OnPropertyChanged(nameof(HasCaseFixes));
        OnPropertyChanged(nameof(ShowNoCaseFixes));
        OnPropertyChanged(nameof(ChosenCount));
        OnPropertyChanged(nameof(CaseSummary));
        OnPropertyChanged(nameof(FixText));
        OnPropertyChanged(nameof(ShowCaseTip));
        FixChosenCommand.NotifyCanExecuteChanged();
    }

    private void RaiseMovesChanged()
    {
        OnPropertyChanged(nameof(HasMoves));
        OnPropertyChanged(nameof(ShowAllTidy));
        OnPropertyChanged(nameof(OrganiseSummary));
        OnPropertyChanged(nameof(MoveText));
        OnPropertyChanged(nameof(ShowCaseTip));
        OnPropertyChanged(nameof(MusicFolder));
    }

    private static string Songs(int count) => count == 1 ? "1 song" : $"{count:N0} songs";
}

/// <summary>One capitalisation fix: tick it, and change what it becomes if you like.</summary>
public sealed partial class CaseFixViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isChosen = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFix))]
    private string _to;

    public CaseFixViewModel(CaseFix fix)
    {
        Fix = fix;
        _to = fix.To;
    }

    public CaseFix Fix { get; }

    public string From => Fix.From;

    /// <summary>Something is typed, and it isn't what the songs have already.</summary>
    public bool CanFix => Capitalization.Spaced(To).Length > 0 && Capitalization.Spaced(To) != Fix.From;

    public string FieldText => Fix.Field switch
    {
        CaseField.Artist => "Artist",
        CaseField.AlbumArtist => "Album artist",
        CaseField.Album => "Album",
        _ => "Title",
    };

    public string ReasonText => Fix.Reason switch
    {
        CaseReason.AllCaps => "in capitals",
        CaseReason.AllLower => "in small letters",
        CaseReason.SpelledTwoWays => "written another way in other songs",
        _ => "extra spaces",
    };

    /// <summary>"by Nova" for one song's title, else "3 songs".</summary>
    public string SongsText => Fix.Tracks.Count == 1
        ? Fix.Field == CaseField.Title ? $"by {Fix.Tracks[0].Artist}" : $"1 song: {Fix.Tracks[0].Title}"
        : $"{Fix.Tracks.Count:N0} songs";

    public string ChooseName => $"Fix {FieldText.ToLowerInvariant()} {From}";
}

/// <summary>An album (or a song without an album) with songs that have no cover.</summary>
public sealed class MissingCoverViewModel(string title, string artist, IReadOnlyList<Track> tracks, int total, string? albumKey, string? shownCoverId)
{
    public string Title { get; } = title;

    public string Artist { get; } = artist;

    /// <summary>The songs without a cover (a picture goes into these files).</summary>
    public IReadOnlyList<Track> Tracks { get; } = tracks;

    public string? AlbumKey { get; } = albumKey;

    public bool IsAlbum => AlbumKey is not null;

    public string OpenToolTip => IsAlbum ? "Open the album" : "Open the song's page";

    /// <summary>What the album shows now (its own picture, or another song's cover), if anything.</summary>
    public string? ShownCoverId { get; } = shownCoverId;

    public SongsCoverTarget Target => new(Tracks, IsAlbum ? $"\"{Title}\"" : null);

    /// <summary>"Album · all 10 songs", "Album · 3 of 10 songs", "Song without an album".</summary>
    public string Details => !IsAlbum ? "Song without an album"
        : Tracks.Count == total ? (total == 1 ? "Album · its 1 song" : $"Album · all {total:N0} songs")
        : $"Album · {Tracks.Count:N0} of {total:N0} songs";
}

/// <summary>One file the organiser would move: from where to where (from the music folder).</summary>
public sealed class FileMoveViewModel(FileMove move, string root)
{
    public FileMove Move { get; } = move;

    public string From { get; } = Relative(move.From, root);

    public string To { get; } = Relative(move.To, root);

    private static string Relative(string path, string root) => Path.GetRelativePath(root, path);
}
