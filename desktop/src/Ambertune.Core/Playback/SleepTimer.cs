using CommunityToolkit.Mvvm.ComponentModel;

namespace Ambertune.Core.Playback;

public enum SleepTimerMode
{
    Off,

    /// <summary>Pauses when the time is up (the last seconds fade out).</summary>
    Timed,

    /// <summary>Pauses when the song playing now ends.</summary>
    EndOfTrack,
}

/// <summary>
/// "Stop playing in 30 minutes", "at 23:30" or "at the end of this song". Call <see cref="Tick"/> a few times a second
/// (from the UI thread). Everything follows the clock: over the last <see cref="FadeLength"/> the volume goes down with
/// the time left, and the music pauses the moment the time left reaches zero (also when a tick came late). Bindable.
/// </summary>
public sealed partial class SleepTimer : ObservableObject
{
    private readonly PlayerService _player;
    private readonly Func<DateTime> _now;
    private DateTime _deadline;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private SleepTimerMode _mode;

    /// <summary>Time left for <see cref="SleepTimerMode.Timed"/> (zero otherwise).</summary>
    [ObservableProperty]
    private TimeSpan _remaining;

    public SleepTimer(PlayerService player, Func<DateTime>? now = null, TimeSpan? fadeLength = null)
    {
        _player = player;
        _now = now ?? (() => DateTime.UtcNow);
        FadeLength = fadeLength ?? TimeSpan.FromSeconds(10);
        _player.PausedAtEndOfTrack += (_, _) =>
        {
            if (Mode == SleepTimerMode.EndOfTrack)
            {
                Mode = SleepTimerMode.Off;
                Finished?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    /// <summary>Raised when the timer paused the music (or ran out while nothing was playing).</summary>
    public event EventHandler? Finished;

    public TimeSpan FadeLength { get; }

    public bool IsActive => Mode != SleepTimerMode.Off;

    /// <summary>Pauses after <paramref name="length"/>.</summary>
    public void Start(TimeSpan length)
    {
        Cancel();
        _deadline = _now() + length;
        Remaining = length > TimeSpan.Zero ? length : TimeSpan.Zero;
        Mode = SleepTimerMode.Timed;
    }

    /// <summary>Pauses when the song playing now ends.</summary>
    public void StartEndOfTrack()
    {
        Cancel();
        _player.PauseAtEndOfTrack = true;
        Mode = SleepTimerMode.EndOfTrack;
    }

    /// <summary>Turns the timer off; a fade under way is undone at once.</summary>
    public void Cancel()
    {
        if (Mode == SleepTimerMode.EndOfTrack)
        {
            _player.PauseAtEndOfTrack = false;
        }

        _player.SleepFade = 1;
        Mode = SleepTimerMode.Off;
        Remaining = TimeSpan.Zero;
    }

    /// <summary>Counts down: fades the music out over the last seconds, and pauses it when the time is up.</summary>
    public void Tick()
    {
        if (Mode != SleepTimerMode.Timed)
        {
            return;
        }

        var left = _deadline - _now();
        if (left <= TimeSpan.Zero)
        {
            _player.PauseForSleep(); // also puts the volume back for when Play is pressed
            Remaining = TimeSpan.Zero;
            Mode = SleepTimerMode.Off;
            Finished?.Invoke(this, EventArgs.Empty);
            return;
        }

        Remaining = left;
        _player.SleepFade = left >= FadeLength ? 1 : left / FadeLength;
    }
}
