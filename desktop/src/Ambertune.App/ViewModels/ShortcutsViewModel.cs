using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Infrastructure;
using Ambertune.Core.Settings;

namespace Ambertune.App.ViewModels;

/// <summary>A piece of a shortcut as shown: a key ("Ctrl", drawn as a key cap) or the "+" between keys.</summary>
public sealed record ShortcutToken(string Text, bool IsKey);

/// <summary>One key combination ("Ctrl + Z"), kept on one line; <see cref="ShowOr"/> puts "or" before it (an alternative).</summary>
public sealed record ShortcutCombo(IReadOnlyList<ShortcutToken> Tokens, bool ShowOr);

/// <summary>One shortcut: its key combinations (alternatives) and what it does.</summary>
public sealed class Shortcut
{
    /// <param name="keys">The combinations: "Ctrl+Z", or several separated by " / " ("Delete / Ctrl+X").</param>
    public Shortcut(string keys, string text)
    {
        Keys = keys;
        Text = text;
        Combos = keys.Split(" / ")
            .Select((combo, i) => new ShortcutCombo(
                combo.Split('+').SelectMany((key, k) => k == 0 ? [new ShortcutToken(key, true)] : new[] { new ShortcutToken("+", false), new ShortcutToken(key, true) }).ToList(),
                ShowOr: i > 0))
            .ToList();
    }

    public string Keys { get; }

    public string Text { get; }

    /// <summary>The key combinations, alternatives after the first one shown with "or".</summary>
    public IReadOnlyList<ShortcutCombo> Combos { get; }

    /// <summary>For screen readers: "Ctrl+Z: Undo the last change".</summary>
    public string SpokenText => $"{Keys.Replace(" / ", " or ")}: {Text}";

    public bool Matches(string search) =>
        Text.Contains(search, StringComparison.CurrentCultureIgnoreCase) || Keys.Contains(search, StringComparison.CurrentCultureIgnoreCase);
}

/// <summary>A group of shortcuts ("Playback") and where they work; <see cref="CanChange"/>: a Change button (global shortcuts).</summary>
public sealed record ShortcutGroup(string Title, string? Where, IReadOnlyList<Shortcut> Shortcuts, bool CanChange = false);

/// <summary>
/// The "Keyboard shortcuts" page (F1, or the keyboard button next to Settings): every shortcut in Ambertune, grouped,
/// with a box to find one.
/// </summary>
public sealed partial class ShortcutsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly GlobalHotkeys _hotkeys;

    public ShortcutsViewModel(AppSettings settings, GlobalHotkeys hotkeys)
    {
        _settings = settings;
        _hotkeys = hotkeys;
        All = Build();
        _groups = All;
        hotkeys.Changed += (_, _) =>
        {
            All = Build();
            OnSearchTextChanged(SearchText);
        };
    }

    /// <summary>Opens Settings at a section (set by the main view model).</summary>
    public Action<string>? OpenSettings { get; set; }

    /// <summary>The global shortcuts' Change button: Settings, at Global shortcuts.</summary>
    /// <summary>Starts the short tour (the main window shows it).</summary>
    public Action? StartTour { get; set; }

    [RelayCommand]
    private void TakeTour() => StartTour?.Invoke();

    [RelayCommand]
    private void ChangeGlobalShortcuts() => OpenSettings?.Invoke("Global shortcuts");

    /// <summary>Every group, the global shortcuts as set now included.</summary>
    public IReadOnlyList<ShortcutGroup> All { get; private set; }

    private List<ShortcutGroup> Build()
    {
        var global = GlobalShortcuts.All(_settings)
            .Where(p => p.Value is not null)
            .Select(p => new Shortcut(p.Value!.DisplayText, GlobalShortcuts.Describe(p.Key)
                                                            + (_hotkeys.Failed.Contains(p.Key) ? " (not working: another program uses these keys)" : "")))
            .ToList();
        if (global.Count == 0)
        {
            global.Add(new Shortcut("Change", "None set: press Change to choose them"));
        }

        var groups = Fixed.ToList();
        groups.Insert(1, new ShortcutGroup("Global shortcuts", "From any app, also while Ambertune is in the background, minimized or in the mini player", global, CanChange: true));
        return groups;
    }

    private static IReadOnlyList<ShortcutGroup> Fixed { get; } =
    [
        new("Playback", "Anywhere in Ambertune, except while you type in a box", [
            new("Space", "Play or pause"),
            new("Ctrl+→", "Next song"),
            new("Ctrl+←", "Previous song (after its first 3 seconds: back to the start of this one)"),
            new("Play/Pause / Next / Previous", "The media keys on your keyboard do the same, also while Ambertune is in the background"),
            new("Ctrl+L", "Show the playing song's lyrics, or go back"),
            new("Ctrl+M", "Switch to the mini player"),
        ]),
        new("Getting around", null, [
            new("F1", "Show this page, or go back"),
            new("Ctrl+F", "Go to the search box of the page"),
            new("Esc", "Clear the search on an artist's page"),
            new("Ctrl+Z", "Undo the last change; press again for the one before it. Works for removing songs from a playlist or the queue, Clear queue, adding songs to a playlist, likes, song info edits (and the renamed files), and renaming or deleting a playlist"),
        ]),
        new("Song lists", "Songs, albums, artists, genres, years, Liked, Stats, playlists and the queue", [
            new("Enter", "Play the selected song (in a playlist or the queue: play from there)"),
            new("Ctrl+A", "Select every song"),
            new("Ctrl+Click / Shift+Click", "Select several songs, or a range of them"),
            new("Ctrl+C", "Copy the selected songs as text (\"Artist - Title\", one per line); in the Artists, Genres and Years lists: the name"),
            new("F2", "Edit the info of the selected songs"),
            new("Shift+F10 / Menu", "Open the song menu (the Menu key is next to the right Ctrl key on many keyboards)"),
        ]),
        new("Queue and playlists", null, [
            new("Delete", "Remove the selected songs (Ctrl+Z puts them back)"),
            new("Alt+↑ / Alt+↓", "Move the selected song up or down"),
        ]),
        new("Playlists", "In the sidebar and on the Playlists page", [
            new("F2", "Rename the selected playlist"),
            new("Delete", "Delete the selected playlist (Ctrl+Z brings it back)"),
            new("Alt+↑ / Alt+↓", "In the sidebar: move the selected playlist up or down the list (or drag it)"),
        ]),
        new("Windows", "Settings, Edit song info and other windows", [
            new("Enter", "Save, or OK"),
            new("Esc", "Close without saving (Cancel); a click on Ambertune behind Settings does the same"),
        ]),
    ];

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    private IReadOnlyList<ShortcutGroup> _groups;

    /// <summary>A search found nothing.</summary>
    public bool ShowNoMatches => Groups.Count == 0;

    partial void OnSearchTextChanged(string value)
    {
        var search = value.Trim();
        Groups = search.Length == 0
            ? All
            : All.Select(g => g with
                {
                    Shortcuts = g.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) ? g.Shortcuts : g.Shortcuts.Where(s => s.Matches(search)).ToList(),
                })
                .Where(g => g.Shortcuts.Count > 0)
                .ToList();
        OnPropertyChanged(nameof(ShowNoMatches));
    }
}
