using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>A line on the lyrics page; the line being sung is <see cref="IsCurrent"/>.</summary>
public sealed partial class LyricLineItem(LyricLine line, int index) : ObservableObject
{
    [ObservableProperty]
    private bool _isCurrent;

    public int Index { get; } = index;

    public TimeSpan? Time { get; } = line.Time;

    /// <summary>The words; a time-stamped line without words (a break in the singing) shows a note.</summary>
    public string Text { get; } = line.Text.Length == 0 && line.Time is not null ? "♪" : line.Text;

    /// <summary>A time-stamped line: clicking it goes there in the song.</summary>
    public bool CanSeek => Time is not null;

    /// <summary>"Go to 1:23" for screen readers and the tooltip.</summary>
    public string SeekText => Time is { } time ? $"Go to {(int)time.TotalMinutes}:{time.Seconds:00}" : "";
}

/// <summary>
/// The lyrics page: the playing song's lyrics (from its file, or the .lrc file next to it). Time-stamped lyrics follow the
/// song, the line being sung lit up, and a click on a line goes there; plain lyrics are text to read. Opened by the
/// microphone button in the player bar or Ctrl+L.
/// </summary>
public sealed partial class LyricsViewModel : ObservableObject
{
    private readonly PlayerService _player;
    private readonly TagEditService _edits;
    private readonly LibraryService _library;
    private readonly SongInfoActions _info;
    private readonly DispatcherTimer _follow;
    private int _request;
    private bool _stale = true;
    private bool _isShown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSong), nameof(ShowNothingPlaying), nameof(ShowNoLyrics))]
    private Track? _song;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLyrics), nameof(IsSynced), nameof(IsPlain), nameof(ShowNoLyrics), nameof(SourceText), nameof(PlainText))]
    private SongLyrics? _lyrics;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoLyrics))]
    private bool _isLoading;

    [ObservableProperty]
    private IReadOnlyList<LyricLineItem> _lines = [];

    /// <summary>The index of the line being sung, -1 before the first one (or for plain lyrics).</summary>
    [ObservableProperty]
    private int _currentIndex = -1;

    public LyricsViewModel(PlayerService player, TagEditService edits, LibraryService library, SongInfoActions info)
    {
        _player = player;
        _edits = edits;
        _library = library;
        _info = info;
        _follow = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _follow.Tick += (_, _) => FollowSong();
        _player.PropertyChanged += OnPlayerChanged;
        _edits.Saved += (_, paths) =>
        {
            if (Song is { } song && paths.Contains(song.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                Refresh(); // new lyrics typed in Edit song info
            }
        };
        _library.Changed += (_, e) =>
        {
            if (Song is { } song && (e.IsReset || e.Updated.Contains(song) || e.Removed.Contains(song)))
            {
                Refresh(); // the file changed on disk (another program wrote lyrics, say)
            }
        };
        _library.TrackRenamed += (_, e) =>
        {
            if (ReferenceEquals(e.Track, Song))
            {
                Refresh(); // a .lrc file goes by the song's name
            }
        };
        Song = _player.CurrentTrack;
    }

    /// <summary>Raised when the line being sung changes (the page scrolls to it); <c>true</c> = jump there at once.</summary>
    public event EventHandler<bool>? CurrentLineChanged;

    public bool HasSong => Song is not null;

    public bool HasLyrics => Lyrics is not null;

    public bool IsSynced => Lyrics?.IsSynced == true;

    public bool IsPlain => Lyrics is { IsSynced: false };

    public bool ShowNothingPlaying => Song is null;

    public bool ShowNoLyrics => Song is not null && Lyrics is null && !IsLoading;

    /// <summary>Plain lyrics as one text (selectable, to copy).</summary>
    public string PlainText => IsPlain ? Lyrics!.Text : "";

    /// <summary>Where the lyrics come from, and what can be done with them.</summary>
    public string SourceText => Lyrics switch
    {
        null => "",
        { LrcFile: { } lrc, IsSynced: true } => $"From “{Path.GetFileName(lrc)}” next to the song · they follow the song; click a line to go there",
        { LrcFile: { } lrc } => $"From “{Path.GetFileName(lrc)}” next to the song",
        { IsSynced: true } => "They follow the song · click a line to go there",
        _ => "From the song file",
    };

    /// <summary>Whether the page is on screen: lyrics load and follow the song only then.</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown == value)
            {
                return;
            }

            _isShown = value;
            if (value && _stale)
            {
                _ = LoadAsync();
            }

            UpdateFollowing();
            if (value)
            {
                CurrentLineChanged?.Invoke(this, true); // back on the page: straight to the line being sung
            }
        }
    }

    /// <summary>Goes to a time-stamped line in the song.</summary>
    [RelayCommand]
    private void SeekTo(LyricLineItem? line)
    {
        if (line?.Time is not { } time || Song is null)
        {
            return;
        }

        _player.Seek(time);
        SetCurrent(line.Index, jump: false);
    }

    /// <summary>Opens Edit song info with the cursor in the lyrics.</summary>
    [RelayCommand]
    private async Task EditLyricsAsync()
    {
        if (Song is { } song)
        {
            await _info.EditAsync([song], focusLyrics: true);
        }
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerService.CurrentTrack))
        {
            Song = _player.CurrentTrack;
            Refresh();
        }
        else if (e.PropertyName == nameof(PlayerService.State))
        {
            UpdateFollowing();
            FollowSong();
        }
    }

    // Loads the lyrics now when the page is shown, or marks them to load when it's next shown.
    private void Refresh()
    {
        _stale = true;
        if (_isShown)
        {
            _ = LoadAsync();
        }
        else
        {
            _request++; // a load in progress is out of date
            Lyrics = null;
            Lines = [];
            CurrentIndex = -1;
        }
    }

    private async Task LoadAsync()
    {
        _stale = false;
        var request = ++_request;
        var song = Song;
        if (song is null)
        {
            Lyrics = null;
            Lines = [];
            CurrentIndex = -1;
            IsLoading = false;
            return;
        }

        IsLoading = true;
        var lyrics = await _edits.ReadLyricsAsync(song.FilePath);
        if (request != _request)
        {
            return; // another song (or newer lyrics) since
        }

        Lyrics = lyrics;
        Lines = lyrics?.Lines.Select((line, i) => new LyricLineItem(line, i)).ToList() ?? [];
        CurrentIndex = -1;
        IsLoading = false;
        UpdateFollowing();
        FollowSong(jump: true);
    }

    private void UpdateFollowing()
    {
        if (_isShown && IsSynced)
        {
            _follow.Start();
        }
        else
        {
            _follow.Stop();
        }
    }

    private void FollowSong(bool jump = false)
    {
        if (Lyrics is { IsSynced: true } lyrics)
        {
            SetCurrent(lyrics.LineAt(_player.Position), jump);
        }
    }

    private void SetCurrent(int index, bool jump)
    {
        if (index == CurrentIndex && !jump)
        {
            return;
        }

        foreach (var line in Lines)
        {
            line.IsCurrent = line.Index == index;
        }

        CurrentIndex = index;
        CurrentLineChanged?.Invoke(this, jump);
    }
}
