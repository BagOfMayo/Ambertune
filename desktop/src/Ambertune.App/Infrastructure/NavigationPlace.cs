namespace Ambertune.App.Infrastructure;

/// <summary>
/// Where the navigation (library tabs, playlists, tools, profile) is: the side panel (the default) or a compact bar at
/// the top; and whether the song playing's cover shows big on the left. Settings › Appearance › Navigation switches
/// them; the main window follows at once.
/// </summary>
public static class NavigationPlace
{
    /// <summary>The navigation is the bar at the top.</summary>
    public static bool IsOnTop { get; private set; }

    /// <summary>The song playing's cover shows big on the left.</summary>
    public static bool ShowsBigCover { get; private set; }

    /// <summary>Either changed.</summary>
    public static event EventHandler? Changed;

    public static void SetOnTop(bool onTop) => Set(onTop, ShowsBigCover);

    public static void SetBigCover(bool show) => Set(IsOnTop, show);

    public static void Apply(Core.Settings.AppSettings settings)
    {
        var off = new HashSet<string>(settings.BigCoverOffTabs, StringComparer.OrdinalIgnoreCase);
        if (!off.SetEquals(BigCoverOff) || BigCoverOnSongPage != settings.BigCoverOnSongPage)
        {
            BigCoverOff = off;
            BigCoverOnSongPage = settings.BigCoverOnSongPage;
            Changed?.Invoke(null, EventArgs.Empty);
        }

        Set(settings.NavigationOnTop, settings.ShowBigCover);
    }

    /// <summary>The big cover shows on a song's page too (off unless turned on: the page has the song's cover).</summary>
    public static bool BigCoverOnSongPage { get; private set; }

    /// <summary>The tabs (<see cref="BigCoverTabs"/> keys) the big cover is turned off on.</summary>
    public static IReadOnlySet<string> BigCoverOff { get; private set; } = new HashSet<string>();

    /// <summary>The big cover shows on this page (by its tab, ticked in Settings; pages of no tab: always).</summary>
    public static bool BigCoverOn(object? page) => BigCoverTabs.KeyOf(page) is not { } key || !BigCoverOff.Contains(key);

    private static void Set(bool onTop, bool bigCover)
    {
        if (IsOnTop != onTop || ShowsBigCover != bigCover)
        {
            IsOnTop = onTop;
            ShowsBigCover = bigCover;
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }
}

/// <summary>The tabs the big cover can be turned on or off for (Settings › Appearance › Navigation), and which tab a page belongs to.</summary>
public static class BigCoverTabs
{
    /// <summary>Each tab's key (saved in the settings) and name, in the order Settings lists them.</summary>
    public static readonly IReadOnlyList<(string Key, string Name)> All =
    [
        ("Songs", "Songs"), ("Artists", "Artists"), ("Albums", "Albums"), ("Genres", "Genres"), ("Years", "Years"),
        ("Liked", "Liked"), ("Stats", "Stats"), ("Queue", "Queue"), ("Playlists", "Playlists"), ("Tools", "Tools"),
    ];

    /// <summary>The tab <paramref name="page"/> (a page's view model) belongs to, or null.</summary>
    public static string? KeyOf(object? page) => page switch
    {
        ViewModels.SongsViewModel => "Songs",
        ViewModels.ArtistsViewModel => "Artists",
        ViewModels.AlbumsViewModel => "Albums",
        ViewModels.GenresViewModel => "Genres",
        ViewModels.YearsViewModel => "Years",
        ViewModels.LikedViewModel => "Liked",
        ViewModels.StatsViewModel => "Stats",
        ViewModels.QueueViewModel => "Queue",
        ViewModels.PlaylistViewModel or ViewModels.PlaylistsViewModel => "Playlists",
        ViewModels.ConvertViewModel or ViewModels.DuplicatesViewModel or ViewModels.TidyUpViewModel or ViewModels.HiddenSongsViewModel or ViewModels.ShortcutsViewModel => "Tools",
        _ => null,
    };
}
