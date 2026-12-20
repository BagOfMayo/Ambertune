using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Converters;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.App.ViewModels;

/// <summary>A song on the Hidden songs page. <see cref="Track"/> is null while its file isn't in the music folder.</summary>
public sealed class HiddenSongItem
{
    public HiddenSongItem(string filePath, Track? track, DateTime? hiddenUtc)
    {
        FilePath = filePath;
        Track = track;
        HiddenUtc = hiddenUtc ?? DateTime.MinValue;
        Title = track?.Title is { Length: > 0 } title ? title : Path.GetFileNameWithoutExtension(filePath);
        Details = track is null ? "Its file isn't in the music folder right now" : $"{track.Artist} · {track.Album}";
        HiddenText = hiddenUtc is { } utc ? Describe(utc.ToLocalTime(), DateTime.Now) : "";
    }

    public string FilePath { get; }

    public Track? Track { get; }

    public DateTime HiddenUtc { get; }

    public string Title { get; }

    /// <summary>"Artist · Album", or that the file is away.</summary>
    public string Details { get; }

    /// <summary>"Hidden today", "Hidden on Monday", "Hidden on 17 Nov".</summary>
    public string HiddenText { get; }

    /// <summary>For screen readers: "Ocean Drive, Kai Rivers · Paper Planets, hidden today".</summary>
    public string SpokenText => HiddenText.Length == 0 ? $"{Title}, {Details}" : $"{Title}, {Details}, {HiddenText.ToLowerInvariant()}";

    public static string Describe(DateTime hidden, DateTime now) => PlayedAtConverter.Describe(hidden, now, withTime: false) switch
    {
        "Today" => "Hidden today",
        "Yesterday" => "Hidden yesterday",
        var day => $"Hidden on {day}",
    };
}

/// <summary>
/// The "Hidden songs" page (the eye button at the bottom left, under Change music folder): the songs hidden from
/// Ambertune, the newest first, each with a button that brings it back with its likes, plays and playlist places.
/// </summary>
public sealed partial class HiddenSongsViewModel : ObservableObject
{
    private readonly LibraryService _library;
    private readonly UndoActions _undo;
    private readonly NotificationService _notifications;

    public HiddenSongsViewModel(LibraryService library, UndoActions undo, NotificationService notifications)
    {
        _library = library;
        _undo = undo;
        _notifications = notifications;
        library.HiddenChanged += (_, _) => Refresh();
        Refresh();
    }

    public BulkObservableCollection<HiddenSongItem> Songs { get; } = new();

    public bool HasSongs => Songs.Count > 0;

    /// <summary>"3 hidden songs".</summary>
    public string SummaryText => Songs.Count == 1 ? "1 hidden song" : $"{Songs.Count:N0} hidden songs";

    /// <summary>The eye button's tooltip: "Hidden songs (3)".</summary>
    public string ButtonToolTip => Songs.Count == 0 ? "Hidden songs (none)" : $"Hidden songs ({Songs.Count:N0})";

    [RelayCommand]
    private void Unhide(HiddenSongItem? song)
    {
        if (song is not null)
        {
            Unhide([song]);
        }
    }

    [RelayCommand]
    private void UnhideAll() => Unhide([.. Songs]);

    /// <summary>Brings songs back into the library, with a toast that can hide them again.</summary>
    public void Unhide(IReadOnlyList<HiddenSongItem> songs)
    {
        if (songs.Count == 0)
        {
            return;
        }

        var back = _library.Unhide(songs.Select(s => s.FilePath));
        var what = songs.Count == 1 ? $"\"{songs[0].Title}\"" : $"{songs.Count:N0} songs";
        if (back.Count == 0)
        {
            // Only songs whose files are away: they just stop being hidden (they come back with their files).
            _notifications.Show(songs.Count == 1 ? $"{what} isn't hidden any more" : $"{what} aren't hidden any more");
            return;
        }

        _undo.Done($"Brought back {what}", $"Bring back {what}", () =>
        {
            var again = _library.Hide(back);
            return again.Count == 0 ? $"{what} {(songs.Count == 1 ? "isn't" : "aren't")} in the library any more" : $"Hid {what} again";
        });
    }

    // The hidden songs changed (hidden, brought back, or a file came or went): the list follows, the newest first.
    private void Refresh()
    {
        var tracks = _library.HiddenTracks.ToDictionary(t => t.FilePath, StringComparer.OrdinalIgnoreCase);
        var items = _library.HiddenPaths
            .Select(path => tracks.GetValueOrDefault(path) is { } track
                ? new HiddenSongItem(track.FilePath, track, _library.HiddenSinceUtc(path))
                : new HiddenSongItem(path, null, _library.HiddenSinceUtc(path)))
            .OrderByDescending(s => s.HiddenUtc)
            .ThenBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        Songs.ReplaceAll(items);
        OnPropertyChanged(nameof(HasSongs));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(ButtonToolTip));
    }
}
