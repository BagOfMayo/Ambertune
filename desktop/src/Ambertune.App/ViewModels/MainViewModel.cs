using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core.Backup;
using Ambertune.Core.Covers;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;
using Ambertune.Core.Profiles;
using Ambertune.Core.Settings;

namespace Ambertune.App.ViewModels;

/// <summary>Shell: sidebar navigation (library pages and playlists), music folder selection and library status.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly LibraryService _library;
    private readonly PlaylistService _playlists;
    private readonly ArtworkService _artwork;
    private readonly CoverCleanup _cleanup;
    private readonly AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly IDialogService _dialogs;
    private readonly NavigationService _navigation;
    private readonly SongActions _actions;
    private readonly LoudnessService _loudness;
    private readonly AudioHashService _audioHashes;
    private readonly TrackLengthService _lengths;
    private readonly LikeService _likes;
    private readonly PlaybackSessionStore _sessionStore;
    private readonly PlayHistoryService _history;
    private readonly StatsViewModel _stats;
    private readonly GenresViewModel _genres;
    private readonly YearsViewModel _years;
    private readonly DuplicatesViewModel _duplicates;
    private readonly TidyUpViewModel _tidyUp;
    private readonly DispatcherTimer _sessionSaveTimer;
    private bool _sessionReady; // the last session was put back (or there was none): saving now can't overwrite it
    private readonly NavItem _songsItem;
    private readonly NavItem _artistsItem;
    private readonly NavItem _albumsItem;
    private readonly NavItem _queueItem;

    /// <summary>The queue, for the queue panel (the same as the Queue page's).</summary>
    public QueueViewModel QueueList { get; }
    private readonly AlbumsViewModel _albums;
    private readonly ArtistsViewModel _artists;
    private readonly NavItem _playlistItem;
    private readonly NavItem _playlistsItem;
    private readonly NavItem _convertItem;
    private readonly NavItem _lyricsItem;
    private readonly NavItem _shortcutsItem;
    private readonly NavItem _hiddenSongsItem;
    private readonly BackupActions _backup;
    private readonly CurrentProfile _profile;
    private long? _playlistToReopen; // open when a restore began
    private readonly LyricsViewModel _lyrics;
    private NavItem? _currentPage;
    private NavItem? _pageBeforeQueue; // the page the queue or the lyrics were opened from (their buttons toggle back)
    private Playlist? _playlistBeforeQueue;
    private readonly NavItem _songItem; // a song's own page (the playing song's name in the player bar)
    private readonly SongPageViewModel _songPage;
    private NavItem? _pageBeforeSong; // where the song's page was opened from (its Back button goes there)
    private Playlist? _playlistBeforeSong;
    private ScanProgress? _lastProgress;

    /// <summary>The selected library page in the sidebar; null while a playlist is shown.</summary>
    [ObservableProperty]
    private NavItem? _selectedNavItem;

    /// <summary>The selected tool page in the sidebar (Video to MP3, Find duplicates); null otherwise.</summary>
    [ObservableProperty]
    private NavItem? _selectedToolItem;

    /// <summary>The selected playlist in the sidebar; null while a library page is shown.</summary>
    [ObservableProperty]
    private Playlist? _selectedPlaylist;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMusicFolder), nameof(MusicFolderName), nameof(MusicFolderLabel))]
    private string? _musicFolder;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private double _scanProgress;

    [ObservableProperty]
    private string _libraryStatus = "";

    public MainViewModel(
        LibraryService library,
        PlaylistService playlists,
        ArtworkService artwork,
        CoverCleanup cleanup,
        AppSettings settings,
        SettingsStore settingsStore,
        IDialogService dialogs,
        NotificationService notifications,
        NavigationService navigation,
        SongActions actions,
        SongsViewModel songs,
        ArtistsViewModel artists,
        AlbumsViewModel albums,
        QueueViewModel queue,
        PlaylistViewModel playlistPage,
        NowPlayingViewModel nowPlaying,
        ConvertViewModel convert,
        LoudnessService loudness,
        LikedViewModel liked,
        LikeService likes,
        AudioHashService audioHashes,
        TrackLengthService lengths,
        PlaybackSessionStore sessionStore,
        PlayHistoryService history,
        StatsViewModel stats,
        GenresViewModel genres,
        YearsViewModel years,
        DuplicatesViewModel duplicates,
        TidyUpViewModel tidyUp,
        PlaylistsViewModel playlistsPage,
        LyricsViewModel lyrics,
        ShortcutsViewModel shortcuts,
        HiddenSongsViewModel hiddenSongs,
        SongPageViewModel songPage,
        BackupActions backup,
        CurrentProfile profile,
        ProfileMenuViewModel profileMenu,
        BigCoverViewModel bigCover,
        SmartPlaylistUpdates smartPlaylists,
        DiscordUpdates discord)
    {
        _discord = discord;
        BigCover = bigCover;
        _profile = profile;
        ProfileMenu = profileMenu;
        _lyrics = lyrics;
        _backup = backup;
        _library = library;
        _playlists = playlists;
        _artwork = artwork;
        _cleanup = cleanup;
        _settings = settings;
        _settingsStore = settingsStore;
        _dialogs = dialogs;
        _navigation = navigation;
        _actions = actions;
        _loudness = loudness;
        _audioHashes = audioHashes;
        _lengths = lengths;
        _likes = likes;
        _sessionStore = sessionStore;
        _history = history;
        _stats = stats;
        _genres = genres;
        _years = years;
        _duplicates = duplicates;
        _tidyUp = tidyUp;
        Notifications = notifications;
        Songs = songs;
        PlaylistPage = playlistPage;
        NowPlaying = nowPlaying;

        _albums = albums;
        _artists = artists;
        _songsItem = new NavItem("Songs", "", songs);
        _artistsItem = new NavItem("Artists", "", artists);
        _albumsItem = new NavItem("Albums", "", albums);
        var genresItem = new NavItem("Genres", "\uE8D6", genres);
        var yearsItem = new NavItem("Years", "\uE787", years);
        var likedItem = new NavItem("Liked", "\uEB51", liked);
        var statsItem = new NavItem("Stats", "\uE9D2", stats); // play counts and history: shown only here
        _queueItem = new NavItem("Queue", "\uE8FD", queue);
        QueueList = queue;
        _playlistItem = new NavItem("Playlist", "", playlistPage);
        _playlistsItem = new NavItem("Playlists", "", playlistsPage); // PLAYLISTS in the sidebar opens it
        NavItems = new ObservableCollection<NavItem> { _songsItem, _artistsItem, _albumsItem, genresItem, yearsItem, likedItem, statsItem, _queueItem };
        _convertItem = new NavItem("Video to MP3", "", convert);
        ToolItems = new ObservableCollection<NavItem>
        {
            _convertItem,
            new NavItem("Find duplicates", "\uE8C8", duplicates),
            new NavItem("Tidy up", "\uE90F", tidyUp),
        };
        _lyricsItem = new NavItem("Lyrics", "\uE720", lyrics); // the player bar's microphone button (or Ctrl+L) opens it
        _shortcutsItem = new NavItem("Keyboard shortcuts", "\uE765", shortcuts); // F1, or the keyboard button next to Settings
        shortcuts.OpenSettings = OpenSettingsAt; // the global shortcuts' Change button
        HiddenSongs = hiddenSongs;
        _hiddenSongsItem = new NavItem("Hidden songs", "", hiddenSongs); // the eye button at the bottom left
        _songPage = songPage;
        _songItem = new NavItem("Song", "", songPage);
        songPage.BackRequested += (_, _) => GoBackFromSong();
        songPage.SongGone += (_, _) =>
        {
            if (CurrentPage == _songItem)
            {
                GoBackFromSong(); // its song was removed or hidden
            }
        };
        Pages = [.. NavItems, .. ToolItems, _playlistItem, _playlistsItem, _lyricsItem, _shortcutsItem, _hiddenSongsItem, _songItem];
        foreach (var item in ToolItems.Where(i => i.Page is IToolPage))
        {
            var jobs = ((IToolPage)item.Page).Queue;
            jobs.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ImportQueue.ActiveCount))
                {
                    item.Badge = jobs.ActiveCount > 0 ? jobs.ActiveCount.ToString() : null;
                    OnPropertyChanged(nameof(HasActiveImports));
                }
            };
        }

        SelectedNavItem = _songsItem;
        MusicFolder = settings.MusicFolder;

        // Restore playback preferences from the last session.
        var player = nowPlaying.Player;
        player.Volume = settings.Volume;
        player.IsMuted = settings.IsMuted;
        player.Shuffle = settings.Shuffle;
        player.Repeat = settings.Repeat;
        player.NormalizeLoudness = settings.NormalizeLoudness;
        player.SkipSilence = settings.SkipSilence;
        player.SkipSpikes = settings.SkipSpikes;
        player.SilenceLevelDb = settings.SilenceLevelDb;
        player.SilenceFollowsVolume = settings.SilenceFollowsVolume;
        player.KeepAlbumsWhole = settings.CrossfadeKeepAlbums;
        player.Crossfade = TimeSpan.FromSeconds(settings.CrossfadeSeconds);
        loudness.Enabled = settings.NormalizeLoudness;
        Controls.CoverGlow.Apply(settings);
        Controls.StarRating.Apply(settings);
        Controls.LikeButton.Apply(settings);
        Infrastructure.NavigationPlace.Apply(settings);

        // The queue and the song are saved a moment after they change, so the next start can pick up there.
        _sessionSaveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _sessionSaveTimer.Tick += (_, _) =>
        {
            _sessionSaveTimer.Stop();
            SaveSession();
        };
        player.Queue.Changed += (_, _) => ScheduleSessionSave();
        nowPlaying.SleepTimer.Finished += (_, _) => notifications.Show("Sleep timer: the music is paused.");

        // Even out the volume: the song playing and the next ones are measured first; a fresh measurement fades in.
        loudness.Measured += (_, track) =>
        {
            if (ReferenceEquals(track, player.CurrentTrack))
            {
                player.UpdateGain();
            }
        };

        _library.Changed += (_, _) => UpdateLibraryStatus();
        _library.ScanStateChanged += OnScanStateChanged;
        _library.ScanProgressChanged += OnScanProgressChanged;
        _playlists.Playlists.CollectionChanged += OnPlaylistsChanged;
        backup.Restoring += (_, _) => _playlistToReopen = CurrentPage == _playlistItem ? PlaylistPage.Playlist?.Id : null;
        backup.Restored += (_, _) => OnRestored();
        player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerService.State))
            {
                ScheduleSessionSave(); // paused: remember the spot
            }

            if (e.PropertyName == nameof(PlayerService.CurrentTrack))
            {
                OnPropertyChanged(nameof(WindowTitle));
                ScheduleSessionSave();
                if (player.CurrentTrack is { } current)
                {
                    loudness.Prioritize([current, .. player.Queue.UpNext.Take(3).Select(i => i.Track)]);
                }
            }
        };
        player.PlaybackError += (_, e) =>
            notifications.Show($"Couldn't play \"{e.Track.Title}\": {DescribePlaybackError(e.Error)}", isError: true);
        nowPlaying.PlayRequestedWithEmptyQueue += async (_, _) => await songs.PlayFromStartAsync();

        navigation.ArtistRequested += (_, name) =>
        {
            SelectedNavItem = _artistsItem;
            artists.ShowArtist(name);
        };
        navigation.AlbumRequested += (_, request) =>
        {
            // From a song's page, the album's Back button goes back to it.
            var fromSongPage = CurrentPage == _songItem;
            SelectedNavItem = _albumsItem;
            albums.ShowAlbum(request.AlbumKey, request.Song, fromSongPage ? () => ShowOutsideTheSidebar(_songItem) : null);
        };
        navigation.QueueToggleRequested += (_, _) => ToggleQueue();
        navigation.SongRequested += (_, song) => ShowSongPage(song);
        navigation.LyricsToggleRequested += (_, _) => ToggleLyrics();
        navigation.VideosToConvert += (_, videos) =>
        {
            SelectedToolItem = _convertItem;
            convert.AddFiles(videos);
        };
        navigation.PlaylistRequested += (_, playlist) =>
        {
            if (Playlists.Contains(playlist))
            {
                SelectedPlaylist = playlist;
            }
        };
    }

    /// <summary>Library pages in the sidebar.</summary>
    public ObservableCollection<NavItem> NavItems { get; }

    /// <summary>Tool pages in the sidebar: converting videos, finding duplicates.</summary>
    public ObservableCollection<NavItem> ToolItems { get; }

    /// <summary>A conversion is waiting or running.</summary>
    public bool HasActiveImports => ToolItems.Select(i => i.Page).OfType<IToolPage>().Any(p => p.Queue.ActiveCount > 0);

    /// <summary>Stops every conversion (the app is closing).</summary>
    public void CancelImports()
    {
        foreach (var page in ToolItems.Select(i => i.Page).OfType<IToolPage>())
        {
            page.Queue.CancelAll();
        }
    }

    /// <summary>The Playlists page (every playlist as a tile); its <see cref="NavItem.IsSelected"/> lights up PLAYLISTS in the sidebar.</summary>
    public NavItem PlaylistsItem => _playlistsItem;

    /// <summary>Puts a playlist elsewhere in the list (dragged in the sidebar, or Alt+Up/Down there).</summary>
    public bool MovePlaylist(Playlist playlist, int newIndex) => _playlists.Move(playlist, newIndex);

    /// <summary>True while the playlists are in name order (nothing to sort).</summary>
    public bool PlaylistsInNameOrder => _playlists.IsInNameOrder;

    /// <summary>Puts the playlists back in name order.</summary>
    public void SortPlaylistsByName() => _playlists.SortByName();

    /// <summary>The keyboard shortcuts page; its <see cref="NavItem.IsSelected"/> lights up the keyboard button in the sidebar.</summary>
    public NavItem ShortcutsItem => _shortcutsItem;

    /// <summary>The Hidden songs page; its <see cref="NavItem.IsSelected"/> lights up the eye button at the bottom left.</summary>
    public NavItem HiddenSongsItem => _hiddenSongsItem;

    /// <summary>The hidden songs (the eye button's tooltip tells how many).</summary>
    public HiddenSongsViewModel HiddenSongs { get; }

    /// <summary>Every page, including the playlist page (which is reached through <see cref="Playlists"/>).</summary>
    public IReadOnlyList<NavItem> Pages { get; }

    /// <summary>The user's playlists, sorted by name.</summary>
    public ObservableCollection<Playlist> Playlists => _playlists.Playlists;

    /// <summary>The page that is visible right now.</summary>
    public NavItem? CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    public SongsViewModel Songs { get; }

    public PlaylistViewModel PlaylistPage { get; }

    public NowPlayingViewModel NowPlaying { get; }

    /// <summary>What the big cover column shows under the cover of the song playing.</summary>
    public BigCoverViewModel BigCover { get; }

    public NotificationService Notifications { get; }

    /// <summary>The open profile at the bottom of the sidebar, and its menu.</summary>
    public ProfileMenuViewModel ProfileMenu { get; }

    public bool HasMusicFolder => !string.IsNullOrWhiteSpace(MusicFolder);

    /// <summary>
    /// The music folder under the profile in the sidebar: its name with a "\" in front ("\Music"), so it reads as a folder
    /// and not as some name. A whole drive ("D:\") already looks like one.
    /// </summary>
    public string MusicFolderLabel => FolderLabel(HasMusicFolder ? MusicFolderName : null) ?? MusicFolderName;

    /// <summary>"\Music" for a folder's name; a drive or path ("D:\") as it is; null for none.</summary>
    public static string? FolderLabel(string? folderName) =>
        string.IsNullOrEmpty(folderName) ? null : folderName.IndexOfAny(['\\', '/', ':']) >= 0 ? folderName : "\\" + folderName;

    public string MusicFolderName
    {
        get
        {
            if (!HasMusicFolder)
            {
                return "No folder selected";
            }

            var name = Path.GetFileName(MusicFolder!.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(name) ? MusicFolder! : name;
        }
    }

    public string WindowTitle =>
        NowPlaying.Player.CurrentTrack is { } track ? $"{track.Title} – {track.Artist} · Ambertune" : "Ambertune";

    /// <summary>Loads the cached library and playlists, then scans the music folder for changes in the background.</summary>
    public async Task InitializeAsync()
    {
        UpdateLibraryStatus();
        await _artwork.LoadAsync(); // album covers and artist pictures set in Ambertune
        await _likes.LoadAsync(); // before the library, so its songs show their hearts right away
        await NowPlaying.Equalizer.LoadSongsAsync(); // and the marks of songs with their own sound settings
        await _library.LoadCacheAsync();
        await _playlists.LoadAsync(); // after the library, so entries link to its songs
        await _history.LoadAsync(); // plays counted before, for the Stats page
        _playlists.RefreshSmart(); // now with plays: smart playlists that go by them (SmartPlaylistUpdates keeps them up to date)
        RestoreSession(); // the queue and song from last time, paused where they were
        if (HasMusicFolder)
        {
            await _library.SetRootFolderAsync(MusicFolder!);
        }

        UpdateLibraryStatus();
        _loudness.Start(); // measures songs' loudness in the background (once each), for evening out the volume
        _audioHashes.Start(); // fingerprints songs' audio in the background (once each), for copying to another device
        _lengths.Start(); // once: measures MP3s whose stored length was only a guess (variable bitrate, no header)
        await _actions.Covers.RetryWaitingAsync(); // covers and song info left waiting for a file last time
        await _actions.Info.RetryWaitingAsync();
    }

    /// <summary>Persists playback preferences and the queue (window placement is stored by the window itself).</summary>
    public void SaveState()
    {
        var player = NowPlaying.Player;
        _settings.Volume = player.Volume;
        _settings.IsMuted = player.IsMuted;
        _settings.Shuffle = player.Shuffle;
        _settings.Repeat = player.Repeat;
        _settingsStore.Save(_settings);
        _sessionSaveTimer.Stop();
        SaveSession();
        _history.Flush(); // the song playing now keeps the time listened so far (if it counted)
    }

    private void RestoreSession()
    {
        var player = NowPlaying.Player;
        if (_settings.ResumePlayback && player.Queue.Count == 0 && _sessionStore.Load() is { Songs.Count: > 0 } session)
        {
            player.RestoreSession(session, _library.FindTrack);
            _history.ResumeListen(session.Listen); // the same listen goes on when the song picks up where it was
        }

        _sessionReady = true;
    }

    private void ScheduleSessionSave()
    {
        if (_sessionReady && _settings.ResumePlayback)
        {
            _sessionSaveTimer.Stop();
            _sessionSaveTimer.Start();
        }
    }

    private void SaveSession()
    {
        if (_sessionReady && _settings.ResumePlayback)
        {
            var session = NowPlaying.Player.CaptureSession();
            session.Listen = _history.CaptureListen();
            _sessionStore.Save(session);
        }
    }

    /// <summary>
    /// The tab that is already open was clicked again: go back to its main view (the album grid, or the artist's page
    /// instead of an album opened from it), like a Back button, with its search cleared (the window then scrolls it to
    /// the top). True when it was the open tab.
    /// </summary>
    public bool ReturnToStart(NavItem item)
    {
        if (item != CurrentPage)
        {
            return false;
        }

        switch (item.Page)
        {
            case SongsViewModel songs: songs.SearchText = ""; break;
            case AlbumsViewModel albums: albums.SearchText = ""; break;
            case ArtistsViewModel artists: artists.SearchText = ""; break;
            case LikedViewModel liked: liked.SearchText = ""; break;
            case PlaylistsViewModel playlists: playlists.SearchText = ""; break;
            case TagBrowseViewModel tags: tags.SearchText = ""; break;
        }

        if (item == _albumsItem)
        {
            _albums.ShowGrid();
        }
        else if (item == _artistsItem)
        {
            _artists.CloseAlbum();
        }
        else if (item.Page is TagBrowseViewModel browse)
        {
            browse.CloseAlbum();
        }

        return true;
    }

    partial void OnSelectedNavItemChanged(NavItem? value)
    {
        if (value is null)
        {
            return;
        }

        SelectedPlaylist = null;
        SelectedToolItem = null;
        ShowPage(value);
    }

    partial void OnSelectedToolItemChanged(NavItem? value)
    {
        if (value is null)
        {
            return;
        }

        SelectedPlaylist = null;
        SelectedNavItem = null;
        ShowPage(value);
    }

    partial void OnSelectedPlaylistChanged(Playlist? value)
    {
        if (value is null)
        {
            return;
        }

        PlaylistPage.Playlist = value;
        SelectedNavItem = null;
        SelectedToolItem = null;
        ShowPage(_playlistItem);
    }

    private void ShowPage(NavItem page)
    {
        var old = CurrentPage;
        if (old == page)
        {
            return;
        }

        // Pages stay alive while hidden (scroll position, open album...); only visibility changes.
        if (old is not null)
        {
            old.IsSelected = false;
        }

        page.IsSelected = true;
        if (old?.Page is IToolPage hidden)
        {
            hidden.IsShown = false;
        }

        if (page.Page is IToolPage shown)
        {
            shown.IsShown = true;
            _ = shown.OnShownAsync();
        }

        if (old?.Page == _duplicates)
        {
            _duplicates.OnHidden();
        }

        if (page.Page == _duplicates)
        {
            _duplicates.OnShown();
        }

        if (old?.Page == _tidyUp)
        {
            _tidyUp.OnHidden();
        }

        if (page.Page == _tidyUp)
        {
            _tidyUp.OnShown();
        }

        // Remember where the user came from, so the queue, lyrics and shortcuts buttons can toggle back.
        if (IsTogglePage(page) && old is not null && !IsTogglePage(old))
        {
            _pageBeforeQueue = old;
            _playlistBeforeQueue = old == _playlistItem ? PlaylistPage.Playlist : null;
        }

        CurrentPage = page;
        _navigation.IsQueueOpen = page == _queueItem; // the queue panel hides on it, and comes back on the next page
        _navigation.IsLyricsOpen = page == _lyricsItem;
        _lyrics.IsShown = page == _lyricsItem;
        _stats.IsShown = page.Page == _stats;
        if (page.Page == _stats)
        {
            _stats.OnShown(); // "Today" and the period may have moved on
        }
    }

    private void ToggleQueue()
    {
        if (CurrentPage != _queueItem)
        {
            SelectedNavItem = _queueItem;
        }
        else
        {
            GoBackFromQueueOrLyrics();
        }
    }

    private void ToggleLyrics() => TogglePage(_lyricsItem);

    /// <summary>Opens the keyboard shortcuts page (F1, or the keyboard button), or goes back if it's open.</summary>
    [RelayCommand]
    private void ToggleShortcuts() => TogglePage(_shortcutsItem);

    /// <summary>Opens the Hidden songs page (the eye button at the bottom left), or goes back if it's open.</summary>
    [RelayCommand]
    private void ToggleHiddenSongs() => TogglePage(_hiddenSongsItem);

    // Pages outside the sidebar lists, whose button toggles back to where the user was.
    private bool IsTogglePage(NavItem page) =>
        page == _queueItem || page == _lyricsItem || page == _shortcutsItem || page == _hiddenSongsItem;

    private void TogglePage(NavItem page)
    {
        if (CurrentPage != page)
        {
            SelectedNavItem = null;
            SelectedToolItem = null;
            SelectedPlaylist = null;
            ShowPage(page);
        }
        else
        {
            GoBackFromQueueOrLyrics();
        }
    }

    // Back to the page the queue or the lyrics were opened from.
    private void GoBackFromQueueOrLyrics() => GoBackTo(_pageBeforeQueue, _playlistBeforeQueue);

    /// <summary>Opens <paramref name="song"/>'s own page; its Back button returns to the page it was opened from.</summary>
    public void ShowSongPage(Track song)
    {
        _songPage.Show(song);
        if (CurrentPage == _songItem)
        {
            return; // another song on the page that's open: Back still goes where it went
        }

        _pageBeforeSong = CurrentPage;
        _playlistBeforeSong = CurrentPage == _playlistItem ? PlaylistPage.Playlist : null;
        ShowOutsideTheSidebar(_songItem);
    }

    private void GoBackFromSong() => GoBackTo(_pageBeforeSong, _playlistBeforeSong);

    // Back to a page: through the sidebar for its own pages (they light up there), directly for the others.
    private void GoBackTo(NavItem? page, Playlist? playlist)
    {
        if (page == _playlistItem && playlist is not null && Playlists.Contains(playlist))
        {
            SelectedPlaylist = playlist;
        }
        else if (page == _playlistsItem)
        {
            ShowAllPlaylists();
        }
        else if (page is not null && ToolItems.Contains(page))
        {
            SelectedToolItem = page;
        }
        else if (page is not null && page != _playlistItem && !NavItems.Contains(page))
        {
            ShowOutsideTheSidebar(page); // the lyrics, the shortcuts, the hidden songs or a song's page
        }
        else
        {
            SelectedNavItem = page is not null && page != _playlistItem ? page : _songsItem;
        }
    }

    // A page that isn't in the sidebar's lists: nothing there is selected while it shows.
    private void ShowOutsideTheSidebar(NavItem page)
    {
        SelectedNavItem = null;
        SelectedToolItem = null;
        SelectedPlaylist = null;
        ShowPage(page);
    }

    // The shown playlist was deleted: go back to Songs.
    private void OnPlaylistsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (PlaylistPage.Playlist is { } shown && !Playlists.Contains(shown))
        {
            if (CurrentPage == _playlistItem)
            {
                SelectedNavItem = _songsItem;
            }

            PlaylistPage.Playlist = null;
        }
    }

    [RelayCommand]
    private void OpenSettings() => OpenSettingsAt(null);

    /// <summary>Opens Settings with <paramref name="section"/> unfolded and in view ("Global shortcuts").</summary>
    public void OpenSettingsAt(string? section)
    {
        // The volume as it is now (it's saved when Ambertune closes): the silence level's tone plays at it.
        _settings.Volume = NowPlaying.Player.Volume;
        _settings.IsMuted = NowPlaying.Player.IsMuted;
        if (_dialogs.EditSettings(_settings, _cleanup, _loudness.Remaining, _backup, section))
        {
            ApplySettings();
        }
    }

    // The settings changed: they're saved, and what depends on them follows.
    /// <summary>The settings were changed and saved (Settings window).</summary>
    public event EventHandler? SettingsApplied;

    private readonly DiscordUpdates _discord;

    private void ApplySettings()
    {
        try
        {
            ApplySettingsNow();
        }
        finally
        {
            SettingsApplied?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplySettingsNow()
    {
        _discord.Apply();
        _settingsStore.Save(_settings);
        NowPlaying.Player.NormalizeLoudness = _settings.NormalizeLoudness;
        NowPlaying.Player.SkipSilence = _settings.SkipSilence;
        NowPlaying.Player.SkipSpikes = _settings.SkipSpikes;
        NowPlaying.Player.SilenceLevelDb = _settings.SilenceLevelDb;
        NowPlaying.Player.SilenceFollowsVolume = _settings.SilenceFollowsVolume;
        NowPlaying.Player.KeepAlbumsWhole = _settings.CrossfadeKeepAlbums;
        NowPlaying.Player.Crossfade = TimeSpan.FromSeconds(_settings.CrossfadeSeconds);
        Controls.CoverGlow.Apply(_settings);
        Controls.StarRating.Apply(_settings);
        Controls.LikeButton.Apply(_settings);
        Infrastructure.NavigationPlace.Apply(_settings);
        _loudness.Enabled = _settings.NormalizeLoudness;
        NowPlaying.Equalizer.ApplySettings();
        ScheduleSessionSave(); // picking up where you left off may just have been turned on
        _cleanup.Schedule(); // a shorter waiting period may apply now
    }

    // A restore changed the library's own data (read again by now); the settings stay as they are (they're the
    // profile's, and backups don't have them).
    private void OnRestored()
    {
        if (_playlistToReopen is { } id && Playlists.FirstOrDefault(p => p.Id == id) is { } playlist)
        {
            SelectedPlaylist = playlist; // it was open: it stays open
        }

        _playlistToReopen = null;
    }

    /// <summary>PLAYLISTS in the sidebar: the page with every playlist.</summary>
    [RelayCommand]
    private void ShowAllPlaylists()
    {
        SelectedNavItem = null;
        SelectedToolItem = null;
        SelectedPlaylist = null;
        ShowPage(_playlistsItem);
    }

    [RelayCommand]
    private void NewPlaylist()
    {
        if (_actions.CreatePlaylist(offerSmart: true) is { } playlist)
        {
            SelectedPlaylist = playlist;
        }
    }

    /// <summary>A new playlist with "Smart playlist" chosen already.</summary>
    [RelayCommand]
    private void NewSmartPlaylist()
    {
        if (_actions.CreatePlaylist(offerSmart: true, smart: true) is { } playlist)
        {
            SelectedPlaylist = playlist;
        }
    }

    [RelayCommand]
    private async Task ChooseFolderAsync()
    {
        var folder = _dialogs.PickFolder("Choose your music folder", MusicFolder);
        if (folder is null)
        {
            return;
        }

        // Another profile uses this folder too (or one inside it, or around it): its files would change for both.
        if (FolderSharing.Describe(_profile.SharingWith(folder)) is { } sharing
            && !_dialogs.Confirm("Use a folder another profile uses?", sharing, "Use this folder"))
        {
            return;
        }

        MusicFolder = folder;
        _settings.MusicFolder = folder;
        _settingsStore.Save(_settings);
        await _library.SetRootFolderAsync(folder);
    }

    [RelayCommand]
    private Task RescanAsync() => _library.ScanAsync();

    /// <summary>Plain-language reason for a playback failure (details stay in the log).</summary>
    private static string DescribePlaybackError(Exception error) => error switch
    {
        FileNotFoundException or DirectoryNotFoundException => "the file was moved or deleted.",
        UnauthorizedAccessException => "Windows denied access to the file.",
        System.Runtime.InteropServices.COMException => "the file is damaged or in a format Windows can't decode.",
        IOException => "the file could not be read (it may be in use or damaged).",
        _ => error.Message,
    };

    private void OnScanStateChanged(object? sender, EventArgs e)
    {
        IsScanning = _library.IsScanning;
        _lastProgress = null;
        ScanProgress = 0;
        UpdateLibraryStatus();
    }

    private void OnScanProgressChanged(object? sender, ScanProgress progress)
    {
        _lastProgress = progress;
        ScanProgress = progress.Total == 0 ? 0 : (double)progress.Processed / progress.Total;
        UpdateLibraryStatus();
    }

    private void UpdateLibraryStatus()
    {
        var count = _library.Tracks.Count;
        if (!HasMusicFolder)
        {
            LibraryStatus = "Choose a folder to start";
        }
        else if (_library.IsScanning)
        {
            LibraryStatus = _lastProgress is { Total: > 0 } p
                ? $"Reading tags… {p.Processed:N0} of {p.Total:N0}"
                : "Looking for music…";
        }
        else if (_library.LastError is { } error)
        {
            LibraryStatus = error;
        }
        else
        {
            LibraryStatus = count == 1 ? "1 song" : $"{count:N0} songs";
        }
    }
}
