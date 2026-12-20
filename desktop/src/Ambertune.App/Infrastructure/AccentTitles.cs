namespace Ambertune.App.Infrastructure;

/// <summary>
/// Settings › Appearance › "Song titles in the accent colour": where song titles are gold (the playing song's row in
/// song lists; the title on a song's page). Bound from XAML as static properties.
/// </summary>
public static class AccentTitles
{
    private static bool _songLists = true;
    private static bool _songPage = true;

    public static event EventHandler<System.ComponentModel.PropertyChangedEventArgs>? StaticPropertyChanged;

    /// <summary>The playing song's row in song lists, playlists and the queue is gold.</summary>
    public static bool SongLists
    {
        get => _songLists;
        private set => Set(ref _songLists, value, nameof(SongLists));
    }

    /// <summary>The title on a song's page is gold.</summary>
    public static bool SongPage
    {
        get => _songPage;
        private set => Set(ref _songPage, value, nameof(SongPage));
    }

    /// <summary>Takes the switch and its ticks from the settings.</summary>
    public static void Apply(Core.Settings.AppSettings settings)
    {
        SongLists = settings.AccentTitles && settings.AccentTitlesSongLists;
        SongPage = settings.AccentTitles && settings.AccentTitlesSongPage;
    }

    private static void Set(ref bool field, bool value, string name)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        StaticPropertyChanged?.Invoke(null, new System.ComponentModel.PropertyChangedEventArgs(name));
    }
}
