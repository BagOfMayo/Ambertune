using CommunityToolkit.Mvvm.ComponentModel;
using Ambertune.Core.Models;

namespace Ambertune.App.Services;

/// <summary>Lets any page ask to show an artist, album or the queue; the shell switches pages and opens it.</summary>
public sealed partial class NavigationService : ObservableObject
{
    /// <summary>True while the Queue page is showing (the player bar's queue button lights up).</summary>
    [ObservableProperty]
    private bool _isQueueOpen;

    /// <summary>True while the queue panel is open (it slides in from the right over the page; the queue button lights up).</summary>
    [ObservableProperty]
    private bool _isQueuePanelOpen;

    /// <summary>True while the Lyrics page is showing (the player bar's lyrics button lights up).</summary>
    [ObservableProperty]
    private bool _isLyricsOpen;

    public event EventHandler<string>? ArtistRequested;

    public event EventHandler<AlbumRequest>? AlbumRequested;

    /// <summary>A song's own page was asked for (the playing song's name in the player bar).</summary>
    public event EventHandler<Track>? SongRequested;

    public event EventHandler? QueueToggleRequested;

    /// <summary>The player bar's mini player button (or Ctrl+M) was pressed.</summary>
    public event EventHandler? MiniPlayerRequested;

    public event EventHandler<Playlist>? PlaylistRequested;

    public void ShowArtist(string artistName)
    {
        Infrastructure.ClickGuard.Hold(); // a double-click's 2nd click doesn't land on the new page
        ArtistRequested?.Invoke(this, artistName);
    }

    /// <summary>Opens a playlist's page (and selects it in the sidebar).</summary>
    public void ShowPlaylist(Playlist playlist) => PlaylistRequested?.Invoke(this, playlist);

    /// <summary>
    /// Shows an album by its <see cref="Ambertune.Core.Library.AlbumGroup.Key"/>; with <paramref name="song"/>, its list
    /// is scrolled to that song, which is selected.
    /// </summary>
    public void ShowAlbum(string albumKey, Track? song = null)
    {
        Infrastructure.ClickGuard.Hold();
        AlbumRequested?.Invoke(this, new AlbumRequest(albumKey, song));
    }

    /// <summary>Opens the song's own page: its cover and buttons, its album, and more by its artist.</summary>
    public void ShowSong(Track song)
    {
        Infrastructure.ClickGuard.Hold();
        SongRequested?.Invoke(this, song);
    }

    /// <summary>Opens the Queue page, or returns to the previous page if it is already open.</summary>
    public void ToggleQueue() => QueueToggleRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// The player bar's queue button: opens the queue panel (sliding in from the right), or closes it. While the Queue
    /// page itself shows, it goes back from the page instead.
    /// </summary>
    public void ToggleQueuePanel()
    {
        if (IsQueueOpen)
        {
            ToggleQueue();
            return;
        }

        IsQueuePanelOpen = !IsQueuePanelOpen;
    }

    public void ShowMiniPlayer() => MiniPlayerRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The player bar's lyrics button (or Ctrl+L) was pressed.</summary>
    public event EventHandler? LyricsToggleRequested;

    /// <summary>Opens the Lyrics page, or returns to the previous page if it is already open.</summary>
    public void ToggleLyrics() => LyricsToggleRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Video files dropped on the window: Video to MP3 opens with them.</summary>
    public event EventHandler<IReadOnlyList<string>>? VideosToConvert;

    public void ConvertVideos(IReadOnlyList<string> videos) => VideosToConvert?.Invoke(this, videos);
}

/// <summary>An album to show, and the song on it to scroll to (none: the top of the list).</summary>
public sealed record AlbumRequest(string AlbumKey, Track? Song);
