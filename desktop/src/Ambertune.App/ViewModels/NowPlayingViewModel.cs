using System.ComponentModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ambertune.App.Converters;
using Ambertune.App.Services;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.App.ViewModels;

/// <summary>The player bar (and the mini player): transport buttons, seek bar, shuffle/repeat, volume and the sleep timer.</summary>
public sealed partial class NowPlayingViewModel : ObservableObject
{
    private readonly DispatcherTimer _positionTimer;
    private readonly NavigationService _navigation;

    /// <summary>The equalizer button.</summary>
    public EqualizerActions Equalizer { get; }

    [ObservableProperty]
    private double _positionSeconds;

    [ObservableProperty]
    private double _durationSeconds = 1;

    /// <summary>True while the user drags the seek bar (position updates pause meanwhile).</summary>
    [ObservableProperty]
    private bool _isSeeking;

    public NowPlayingViewModel(
        PlayerService player, NavigationService navigation, SongActions actions, SleepTimer sleepTimer, PlayHistoryService history,
        MiniPlayerOptions miniOptions, EqualizerActions equalizer)
    {
        Player = player;
        Equalizer = equalizer;
        MiniOptions = miniOptions;
        Actions = actions;
        SleepTimer = sleepTimer;
        _navigation = navigation;
        Player.PropertyChanged += OnPlayerPropertyChanged;
        SleepTimer.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(SleepText));
            OnPropertyChanged(nameof(SleepToolTip));
        };
        _positionTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        _positionTimer.Tick += (_, _) =>
        {
            RefreshPosition();
            SleepTimer.Tick();
            history.Tick(); // adds up listening time, for play counts
        };
        _positionTimer.Start();
    }

    /// <summary>Pauses the music after a while, or at the end of the song.</summary>
    public SleepTimer SleepTimer { get; }

    /// <summary>What the mini player shows, and how see-through it is.</summary>
    public MiniPlayerOptions MiniOptions { get; }

    /// <summary>Time left on the sleep timer, shown next to its button ("" when it's off or set to the end of the song).</summary>
    public string SleepText => SleepTimer.Mode == SleepTimerMode.Timed ? TimeFormat.Format(RoundUp(SleepTimer.Remaining)) : "";

    public string SleepToolTip => SleepTimer.Mode switch
    {
        SleepTimerMode.Timed => $"Sleep timer: the music pauses in {DescribeLength(RoundUp(SleepTimer.Remaining))} "
            + $"(at {(DateTime.Now + SleepTimer.Remaining).ToString("t", System.Globalization.CultureInfo.CurrentCulture)})",
        SleepTimerMode.EndOfTrack => "Sleep timer: the music pauses at the end of this song",
        _ => "Sleep timer",
    };

    /// <summary>The mini player's name in the taskbar.</summary>
    public string MiniPlayerTitle => Player.CurrentTrack is { } track ? $"{track.Title} – {track.Artist} · Ambertune" : "Ambertune";

    public void StartSleepTimer(TimeSpan length) => SleepTimer.Start(length);

    public void SleepAtEndOfSong() => SleepTimer.StartEndOfTrack();

    public void CancelSleepTimer() => SleepTimer.Cancel();

    /// <summary>"1 hour 5 minutes", "12 minutes", "40 seconds".</summary>
    public static string DescribeLength(TimeSpan length)
    {
        if (length < TimeSpan.FromMinutes(1))
        {
            var seconds = Math.Max(1, (int)Math.Ceiling(length.TotalSeconds));
            return seconds == 1 ? "1 second" : $"{seconds} seconds";
        }

        var minutes = (int)Math.Ceiling(length.TotalMinutes);
        var hours = minutes / 60;
        minutes %= 60;
        var hourText = hours == 1 ? "1 hour" : $"{hours} hours";
        var minuteText = minutes == 1 ? "1 minute" : $"{minutes} minutes";
        return hours == 0 ? minuteText : minutes == 0 ? hourText : $"{hourText} {minuteText}";
    }

    private static TimeSpan RoundUp(TimeSpan time) => TimeSpan.FromSeconds(Math.Ceiling(time.TotalSeconds));

    /// <summary>Raised when Play is pressed but nothing is queued yet (the shell then starts the song list).</summary>
    public event EventHandler? PlayRequestedWithEmptyQueue;

    public PlayerService Player { get; }

    /// <summary>What the playing song's menu (right-click its title or artist) does.</summary>
    public SongActions Actions { get; }

    /// <summary>Exposes <see cref="NavigationService.IsQueueOpen"/> for the queue button.</summary>
    public NavigationService Navigation => _navigation;

    public string DurationText => TimeFormat.Format(Player.Duration);

    private void RefreshPosition()
    {
        if (!IsSeeking)
        {
            PositionSeconds = Player.Position.TotalSeconds;
        }
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerService.Duration):
                DurationSeconds = Math.Max(1, Player.Duration.TotalSeconds);
                OnPropertyChanged(nameof(DurationText));
                break;
            case nameof(PlayerService.CurrentTrack):
                RefreshPosition();
                OnPropertyChanged(nameof(MiniPlayerTitle));
                break;
            case nameof(PlayerService.State):
                RefreshPosition();
                break;
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PlayPauseAsync()
    {
        if (Player.Queue.Count == 0)
        {
            PlayRequestedWithEmptyQueue?.Invoke(this, EventArgs.Empty);
            return Task.CompletedTask;
        }

        return Player.TogglePlayPauseAsync();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task NextAsync() => Player.NextAsync();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task PreviousAsync() => Player.PreviousAsync();

    [RelayCommand]
    private void CycleRepeat() => Player.Repeat = Player.Repeat switch
    {
        RepeatMode.Off => RepeatMode.All,
        RepeatMode.All => RepeatMode.One,
        _ => RepeatMode.Off,
    };

    [RelayCommand]
    private void ToggleMute() => Player.IsMuted = !Player.IsMuted;

    [RelayCommand]
    private void ToggleQueue() => _navigation.ToggleQueuePanel();

    [RelayCommand]
    private void ToggleLyrics() => _navigation.ToggleLyrics();

    [RelayCommand]
    private void ShowMiniPlayer() => _navigation.ShowMiniPlayer();

    [RelayCommand]
    private void GoToArtist()
    {
        if (Player.CurrentTrack is { } track)
        {
            _navigation.ShowArtist(LibraryIndex.MainArtist(track));
        }
    }

    /// <summary>The album in the player bar: the album's page, scrolled to the song.</summary>
    [RelayCommand]
    private void GoToAlbum()
    {
        if (Player.CurrentTrack is { } track)
        {
            Actions.GoToAlbum(track);
        }
    }

    /// <summary>The song's name in the player bar: the song's own page.</summary>
    [RelayCommand]
    private void GoToSong()
    {
        if (Player.CurrentTrack is { } track)
        {
            _navigation.ShowSong(track);
        }
    }

    /// <summary>Called by the seek bar when the user releases it.</summary>
    [RelayCommand]
    private void Seek(double seconds)
    {
        Player.Seek(TimeSpan.FromSeconds(seconds));
        PositionSeconds = seconds;
    }
}
