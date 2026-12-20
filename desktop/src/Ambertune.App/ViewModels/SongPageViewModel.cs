using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Converters;
using Ambertune.App.Infrastructure;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>
/// A song's own page (a click on the playing song's name in the player bar): its cover, title and artist, Play and the
/// song's buttons; the album it's on, with "More like it" (every album the artist is on, whole) to its right; then "More songs
/// by ARTIST", the artist's other songs, the most played first.
/// </summary>
public sealed partial class SongPageViewModel : TrackListViewModel, IAlbumActions
{
    private readonly LibraryService _library;
    private readonly PlayHistoryService _history;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArtistName), nameof(MoreByTitle), nameof(MoreSongsTitle), nameof(Details), nameof(IsThisPlaying), nameof(PlayText))]
    [NotifyCanExecuteChangedFor(nameof(OpenArtistCommand), nameof(OpenAlbumCommand))]
    private Track? _song;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAlbum), nameof(AlbumName), nameof(ShowAlbumsRow))]
    [NotifyCanExecuteChangedFor(nameof(OpenAlbumCommand))]
    private AlbumGroup? _album;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMoreBy), nameof(ShowAllByArtist), nameof(ShowAllText))]
    private int _moreByTotal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOtherAlbums), nameof(ShowAlbumsRow))]
    private int _otherAlbumsTotal;

    [ObservableProperty]
    private string _playsText = "";

    /// <summary>"12 min 5 s played", left of the plays (null before any listening); goes up while it plays.</summary>
    [ObservableProperty]
    private string? _timePlayedText;

    private static string? TimePlayed(TimeSpan listened) => listened.TotalSeconds < 1 ? null : SongFacts.ListenedText(listened) + " played";

    /// <summary>The song's waveform (how loud each slice is, 0-1); null while it's being read or when it can't be.</summary>
    [ObservableProperty]
    private float[]? _waveform;

    // Every song by the artist but this one, in the list's order (the list shows the first few): what plays from the list.
    private IReadOnlyList<Track> _allByArtist = [];
    private string? _waveformPath;
    private CancellationTokenSource? _waveformLoad;

    public SongPageViewModel(TrackListServices services, LibraryService library, PlayHistoryService history)
        : base(services)
    {
        _library = library;
        _history = history;
        Browser.IndexChanged += (_, _) => Refresh();
        history.Changed += (_, _) => Refresh();
        history.Listening += (_, _) =>
        {
            if (Song is { } song && ReferenceEquals(song, Player.CurrentTrack))
            {
                SongFacts.UpdateTimePlayed(FileDetails, _history.ListenedTo(song)); // goes up while it plays
                TimePlayedText = TimePlayed(_history.ListenedTo(song));
            }
        };
        Player.PropertyChanged += OnPlayerChanged;
    }

    /// <summary>The page's Back button (the main window goes back to where the page was opened from).</summary>
    public event EventHandler? BackRequested;

    /// <summary>The song was removed or hidden while its page showed: there's nothing left to show.</summary>
    public event EventHandler? SongGone;

    /// <summary>The album the song is on, as a tile (none for a song without an album).</summary>
    public ObservableCollection<AlbumGroup> AlbumTiles { get; } = [];

    /// <summary>The artist's other albums, the most played first, right of the song's album (a row that scrolls sideways).</summary>
    public ObservableCollection<AlbumGroup> OtherAlbums { get; } = [];

    public bool ShowOtherAlbums => OtherAlbumsTotal > 0;

    /// <summary>The row with the song's album and the artist's other albums (hidden when it has neither).</summary>
    public bool ShowAlbumsRow => ShowAlbum || ShowOtherAlbums;

    /// <summary>The artist's other songs, the most played first (the first <see cref="MoreByArtist.Shown"/>).</summary>
    public BulkObservableCollection<Track> MoreBy { get; } = new();

    /// <summary>Everything about the song and its file (the bottom of the page).</summary>
    public System.Collections.ObjectModel.ObservableCollection<SongFact> FileDetails { get; } = [];

    public string ArtistName => Song is { } song ? LibraryIndex.MainArtist(song) : "";

    public string AlbumName => Album?.Title ?? "";

    public bool ShowAlbum => Album is not null;

    /// <summary>"More like it": every album the artist is on, whole, right of the song's album.</summary>
    public string MoreByTitle => "More like it";

    /// <summary>"More songs by Neon Harbor": the artist's other songs.</summary>
    public string MoreSongsTitle => $"More songs by {ArtistName}";

    public bool ShowMoreBy => MoreByTotal > 0;

    public bool ShowAllByArtist => MoreByTotal > MoreByArtist.Shown;

    /// <summary>"Show all 24 songs" (on the artist's page).</summary>
    public string ShowAllText => $"Show all {MoreByTotal + 1:N0} songs";

    /// <summary>The year, when known (the length is under the waveform); null without one.</summary>
    public string? Details => Song is { Year: > 0 } song ? song.Year.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;

    /// <summary>This song is the one playing now (Play shows Pause).</summary>
    public bool IsThisPlaying => IsCurrent && Player.IsPlaying;

    public string PlayText => IsThisPlaying ? "Pause" : "Play";

    private bool IsCurrent => Song is { } song && Player.CurrentTrack is { } current
        && string.Equals(current.FilePath, song.FilePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>Shows <paramref name="song"/>'s page.</summary>
    public void Show(Track song)
    {
        Song = song;
        Refresh();
    }

    /// <summary>
    /// "More songs by": every song by the artist (also the ones past the list's end), the page's song first, played from
    /// the one double-clicked.
    /// </summary>
    public override IReadOnlyList<Track> GetPlayContext() => Song is { } song ? [song, .. _allByArtist] : _allByArtist;

    /// <summary>Play: the song (then the artist's other songs); the song playing now pauses or goes on instead.</summary>
    [RelayCommand]
    private async Task PlayAsync()
    {
        if (Song is not { } song)
        {
            return;
        }

        if (IsCurrent && Player.HasTrack)
        {
            await Player.TogglePlayPauseAsync();
            return;
        }

        await Player.PlayAsync([song, .. _allByArtist]);
    }

    /// <summary>
    /// A click on the waveform: the song jumps there (0 = the start, 1 = the end); a song that isn't the player's starts
    /// playing from there (then the artist's other songs, as Play).
    /// </summary>
    [RelayCommand]
    private async Task SeekAsync(double fraction)
    {
        if (Song is not { } song)
        {
            return;
        }

        fraction = Math.Clamp(fraction, 0, 1);
        if (IsCurrent && Player.HasTrack)
        {
            var length = Player.Duration > TimeSpan.Zero ? Player.Duration : song.Duration;
            Player.Seek(TimeSpan.FromSeconds(length.TotalSeconds * fraction));
            return;
        }

        await Player.PlayAsync([song, .. _allByArtist], 0, TimeSpan.FromSeconds(song.Duration.TotalSeconds * fraction));
    }

    [RelayCommand]
    private void Back() => BackRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand(CanExecute = nameof(CanOpenArtist))]
    private void OpenArtist() => Navigation.ShowArtist(ArtistName);

    private bool CanOpenArtist() => Song is not null && Browser.Index.FindArtist(ArtistName) is not null;

    /// <summary>The album's name (and its tile): the album opens at this song.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenAlbum))]
    private void OpenAlbum()
    {
        if (Album is { } album)
        {
            Navigation.ShowAlbum(album.Key, Song);
        }
    }

    private bool CanOpenAlbum() => Album is not null;

    // The song's album opens at the song; another album at its top.
    void IAlbumActions.OpenAlbum(AlbumGroup album) =>
        Navigation.ShowAlbum(album.Key, Song is { } song && album.Tracks.Contains(song) ? song : null);

    public void PlayAlbum(AlbumGroup album) => AlbumPlayback.Play(Player, album);

    public SongActions SongActions => Actions;

    // The song's album, plays and the artist's other songs, again (also after song info, plays or the library changed).
    private void Refresh()
    {
        if (Song is not { } shown)
        {
            return;
        }

        if (_library.FindTrack(shown.FilePath) is not { } song)
        {
            SongGone?.Invoke(this, EventArgs.Empty); // removed, hidden or gone from the folder
            return;
        }

        if (!ReferenceEquals(song, shown))
        {
            Song = song;
        }

        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(ArtistName));
        OnPropertyChanged(nameof(MoreByTitle));
        OnPropertyChanged(nameof(MoreSongsTitle));
        OpenArtistCommand.NotifyCanExecuteChanged();

        var index = Browser.Index;
        Album = index.WholeAlbumOf(song); // every song on it, not just this artist's
        AlbumTiles.Clear();
        if (Album is not null)
        {
            AlbumTiles.Add(Album);
        }

        FileDetails.Clear();
        foreach (var fact in SongFacts.Details(song, Album, _history.Plays, _history.ListenedTo(song), new RelayCommand(() => Actions.GoToAlbum(song)),
                     new RelayCommand(() => Actions.ShowInExplorer(song))))
        {
            FileDetails.Add(fact);
        }

        var plays = MoreByArtist.CountPlays(_history.Plays);
        var count = plays.GetValueOrDefault(song.FilePath);
        PlaysText = count switch { 0 => "Not played yet", 1 => "Played once", _ => $"Played {count:N0} times" };
        TimePlayedText = TimePlayed(_history.ListenedTo(song));

        // An "Unknown Artist" isn't one artist: no "More by" then.
        var artist = index.FindArtist(ArtistName);
        var others = artist is { IsUnknown: false } ? MoreByArtist.Order(artist.Tracks, song, plays) : [];
        _allByArtist = others;
        MoreBy.ReplaceAll(others.Take(MoreByArtist.Shown));
        MoreByTotal = others.Count;

        // "More like it": every album the artist is on (theirs, featured on, credited to them), whole, the most played
        // first. None for an Unknown Artist. Fewer than three: one or two albums of the song's genre, the most played, after them.
        var albums = MoreByArtist.WithSameGenre(
            artist is { IsUnknown: false } ? MoreByArtist.AlbumsLikeIt(index, artist, song, plays) : [], index, song, plays);
        OtherAlbums.Clear();
        foreach (var other in albums)
        {
            OtherAlbums.Add(other);
        }

        OtherAlbumsTotal = albums.Count;
        LoadWaveform(song);
    }

    // Reads the song's waveform on a background thread, once per song shown (not again for each refresh of its page).
    private async void LoadWaveform(Track song)
    {
        if (string.Equals(_waveformPath, song.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _waveformLoad?.Cancel();
        var load = _waveformLoad = new CancellationTokenSource();
        _waveformPath = song.FilePath;
        Waveform = null;
        try
        {
            var levels = await Task.Run(() => Core.Playback.Waveform.Read(song.FilePath, load.Token), load.Token);
            if (!load.IsCancellationRequested)
            {
                Waveform = levels;
            }
        }
        catch (OperationCanceledException)
        {
            // another song's page meanwhile
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlayerService.CurrentTrack) or nameof(PlayerService.State))
        {
            OnPropertyChanged(nameof(IsThisPlaying));
            OnPropertyChanged(nameof(PlayText));
        }
    }
}
