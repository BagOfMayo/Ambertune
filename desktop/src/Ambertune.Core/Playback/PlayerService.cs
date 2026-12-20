using CommunityToolkit.Mvvm.ComponentModel;
using Ambertune.Core.Models;

namespace Ambertune.Core.Playback;

public enum PlayerState
{
    Stopped,
    Playing,
    Paused,
}

/// <summary>A song's length as the player found it, when it differs from the library's.</summary>
public sealed record PlayedLength(Track Track, TimeSpan Length);

public sealed class PlaybackErrorEventArgs(Track track, Exception error) : EventArgs
{
    public Track Track { get; } = track;

    public Exception Error { get; } = error;
}

/// <summary>
/// Playback controller: owns the queue and the audio engine, skips unplayable files and advances
/// when a track ends. Bindable (INotifyPropertyChanged); use it from the UI thread.
/// </summary>
public sealed partial class PlayerService : ObservableObject, IDisposable
{
    private static readonly TimeSpan RestartThreshold = TimeSpan.FromSeconds(3);
    private readonly IAudioEngine _engine;
    private int _playRequest;
    private QueueItem? _resumeItem; // the song to start partway through when it's played (after a restart, or a seek while stopped)
    private TimeSpan _resumePosition;
    private double _sleepFade = 1; // the sleep timer's fade-out (1 = the usual volume)

    public PlayerService(IAudioEngine engine, PlaybackQueue? queue = null)
    {
        _engine = engine;
        Queue = queue ?? new PlaybackQueue();
        _engine.TrackEnded += OnTrackEnded;
        _engine.PlaybackFailed += OnPlaybackFailed;
        _engine.ContinuedToNext += OnContinuedToNext;
        Queue.Changed += (_, _) => PrepareNext(); // the song after this one may be another now
        ApplyVolume();
    }

    /// <summary>Raised when a file can't be played (it is skipped) or output fails.</summary>
    public event EventHandler<PlaybackErrorEventArgs>? PlaybackError;

    /// <summary>Raised when playback stopped because <see cref="PauseAtEndOfTrack"/> was set and the song ended.</summary>
    public event EventHandler? PausedAtEndOfTrack;

    /// <summary>A song started playing from the start (or from where it was left last time), or was restarted with Previous.</summary>
    public event EventHandler<Track>? TrackStarted;

    /// <summary>
    /// The song that just started (<see cref="TrackStarted"/>) picked up partway through, where it was left (after a
    /// restart, or a seek while stopped), instead of from its start.
    /// </summary>
    public bool StartedPartway { get; private set; }

    /// <summary>The player found a song more than two seconds longer or shorter than the library says.</summary>
    public event EventHandler<PlayedLength>? LengthDiffers;

    /// <summary>When the current song ends, stop there (with the next song ready to play) instead of going on. Cleared when it happens.</summary>
    [ObservableProperty]
    private bool _pauseAtEndOfTrack;

    private bool _normalizeLoudness;

    public PlaybackQueue Queue { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTrack))]
    private Track? _currentTrack;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaying))]
    private PlayerState _state;

    [ObservableProperty]
    private TimeSpan _duration;

    /// <summary>Volume slider position, 0..1 (mapped to a perceptual curve).</summary>
    [ObservableProperty]
    private double _volume = 0.8;

    [ObservableProperty]
    private bool _isMuted;

    public bool HasTrack => CurrentTrack is not null;

    /// <summary>Even out the volume between songs (using each song's measured loudness).</summary>
    public bool NormalizeLoudness
    {
        get => _normalizeLoudness;
        set
        {
            if (SetProperty(ref _normalizeLoudness, value))
            {
                UpdateGain();
            }
        }
    }

    /// <summary>
    /// Skip the silence at the end and start of songs, and go on to the next song with no gap (it's opened while the
    /// current one plays).
    /// </summary>
    public bool SkipSilence
    {
        get => _engine.SkipSilence;
        set
        {
            if (_engine.SkipSilence != value)
            {
                _engine.SkipSilence = value;
                OnPropertyChanged();
                PrepareNext();
            }
        }
    }

    /// <summary>Leave out a short loud burst (a click, a pop) at the start or end of songs, from the next song on.</summary>
    public bool SkipSpikes
    {
        get => _engine.SkipSpikes;
        set
        {
            if (_engine.SkipSpikes != value)
            {
                _engine.SkipSpikes = value;
                OnPropertyChanged();
                PrepareNext();
            }
        }
    }

    /// <summary>How quiet counts as silence for <see cref="SkipSilence"/>, in dBFS (-60 at first).</summary>
    public int SilenceLevelDb
    {
        get => _engine.SilenceLevelDb;
        set
        {
            if (_engine.SilenceLevelDb != value)
            {
                _engine.SilenceLevelDb = value;
                OnPropertyChanged();
                _engine.PrepareNext(null, 1f); // the next song is opened again, measured at the new level
                PrepareNext();
            }
        }
    }

    /// <summary>
    /// "Count Ambertune's and Windows' volume" for <see cref="SkipSilence"/>: what's too quiet to hear at the volume
    /// counts as silence. The songs are measured again when the volume changes.
    /// </summary>
    public bool SilenceFollowsVolume
    {
        get => _engine.SilenceFollowsVolume;
        set
        {
            if (_engine.SilenceFollowsVolume != value)
            {
                _engine.SilenceFollowsVolume = value;
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Applies the current song's loudness again (it may just have been measured); the change fades in.</summary>
    public void UpdateGain()
    {
        _engine.Gain = GainFor(CurrentTrack);
        PrepareNext(); // the next song's too
    }

    private float GainFor(Track? track) => NormalizeLoudness && track is not null ? Loudness.GainFor(track.Loudness) : 1f;

    public bool IsPlaying => State == PlayerState.Playing;

    /// <summary>
    /// Current playback position (poll it; it changes continuously). Before a restored song is played again, it's where
    /// that song will start.
    /// </summary>
    public TimeSpan Position => _engine.IsLoaded
        ? _engine.Position
        : _resumeItem is not null && ReferenceEquals(_resumeItem, Queue.Current) ? _resumePosition : TimeSpan.Zero;

    public bool Shuffle
    {
        get => Queue.Shuffle;
        set
        {
            if (Queue.Shuffle != value)
            {
                Queue.SetShuffle(value);
                OnPropertyChanged();
            }
        }
    }

    public RepeatMode Repeat
    {
        get => Queue.Repeat;
        set
        {
            if (Queue.Repeat != value)
            {
                Queue.Repeat = value;
                OnPropertyChanged();
                PrepareNext();
            }
        }
    }

    /// <summary>Replaces the queue with <paramref name="tracks"/> and plays from <paramref name="startIndex"/>.</summary>
    public Task PlayAsync(IReadOnlyList<Track> tracks, int startIndex = 0)
    {
        if (tracks.Count == 0)
        {
            return Task.CompletedTask;
        }

        Queue.SetContext(tracks, startIndex);
        return PlayCurrentAsync();
    }

    /// <summary>Like <see cref="PlayAsync(IReadOnlyList{Track}, int)"/>, with the first song starting at <paramref name="startAt"/>.</summary>
    public Task PlayAsync(IReadOnlyList<Track> tracks, int startIndex, TimeSpan startAt)
    {
        if (tracks.Count == 0)
        {
            return Task.CompletedTask;
        }

        Queue.SetContext(tracks, startIndex);
        if (startAt > TimeSpan.Zero && Queue.Current is { } item)
        {
            _resumeItem = item;
            _resumePosition = startAt;
        }

        return PlayCurrentAsync();
    }

    public async Task TogglePlayPauseAsync()
    {
        switch (State)
        {
            case PlayerState.Playing:
                _engine.Pause();
                State = PlayerState.Paused;
                break;

            case PlayerState.Paused when _engine.IsLoaded:
                _engine.Play();
                State = PlayerState.Playing;
                break;

            default:
                if (Queue.Current is null && Queue.MoveNext(userInitiated: true) is null)
                {
                    return;
                }

                await PlayCurrentAsync();
                break;
        }
    }

    public Task NextAsync()
    {
        if (Queue.MoveNext(userInitiated: true) is null)
        {
            StopAtEnd();
            return Task.CompletedTask;
        }

        return PlayCurrentAsync();
    }

    /// <summary>Restarts the current track if it has played for a few seconds, otherwise goes to the previous one.</summary>
    public Task PreviousAsync()
    {
        if (_engine.IsLoaded && Position > RestartThreshold)
        {
            Seek(TimeSpan.Zero);
            if (CurrentTrack is { } track)
            {
                StartedPartway = false;
                TrackStarted?.Invoke(this, track);
            }

            return Task.CompletedTask;
        }

        return Queue.MovePrevious() is null ? Task.CompletedTask : PlayCurrentAsync();
    }

    /// <summary>Jumps within the song; while nothing is loaded (stopped), it's where the current song will start.</summary>
    public void Seek(TimeSpan position)
    {
        if (_engine.IsLoaded)
        {
            _engine.Seek(position);
        }
        else if (Queue.Current is { } item && ReferenceEquals(item.Track, CurrentTrack))
        {
            _resumeItem = item;
            _resumePosition = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        }
    }

    /// <summary>The queue, current song and position, for picking up there next time Ambertune starts.</summary>
    public PlaybackSession CaptureSession()
    {
        var (order, current, original) = Queue.Snapshot();
        return new PlaybackSession
        {
            Songs = [.. order.Select(t => t.FilePath)],
            Current = current,
            Shuffle = Queue.Shuffle,
            OriginalOrder = original is null ? null : [.. original],
            PositionSeconds = Math.Max(0, Math.Round(Position.TotalSeconds, 1)),
        };
    }

    /// <summary>
    /// Puts back a saved session without playing: the queue, the current song and where in it to start when Play is
    /// pressed. <paramref name="find"/> looks songs up by path; ones it doesn't find (gone since) are left out.
    /// </summary>
    public void RestoreSession(PlaybackSession session, Func<string, Track?> find)
    {
        Stop();
        var order = session.Songs.Select(path => string.IsNullOrEmpty(path) ? null : find(path)).ToList();
        var currentPath = session.Current >= 0 && session.Current < session.Songs.Count ? session.Songs[session.Current] : null;
        Queue.Restore(order, session.Current, session.Shuffle, session.OriginalOrder);
        OnPropertyChanged(nameof(Shuffle));
        CurrentTrack = Queue.Current?.Track;
        Duration = CurrentTrack?.Duration ?? TimeSpan.Zero;
        _resumeItem = null;
        var position = TimeSpan.FromSeconds(Math.Max(0, session.PositionSeconds));
        if (Queue.Current is { } item && currentPath is not null
            && string.Equals(item.Track.FilePath, currentPath, StringComparison.OrdinalIgnoreCase)
            && position > TimeSpan.Zero && (item.Track.Duration <= TimeSpan.Zero || position < item.Track.Duration))
        {
            _resumeItem = item; // only the very song that was playing starts partway through
            _resumePosition = position;
        }
    }

    /// <summary>
    /// The sleep timer's fade-out: 1 is the usual volume, 0 silent. It scales the volume setting (which itself never
    /// changes), also for the next songs, until it's set back to 1.
    /// </summary>
    public double SleepFade
    {
        get => _sleepFade;
        set
        {
            value = Math.Clamp(value, 0, 1);
            if (value != _sleepFade)
            {
                _sleepFade = value;
                ApplyVolume();
            }
        }
    }

    /// <summary>The sleep timer's time is up: pauses (if playing) and puts the volume back for when Play is pressed.</summary>
    public void PauseForSleep()
    {
        if (State == PlayerState.Playing)
        {
            _engine.Pause();
            State = PlayerState.Paused;
        }

        SleepFade = 1;
    }

    /// <summary>"Play next": the songs play right after the current one, in the given order.</summary>
    public void PlayNext(IReadOnlyList<Track> tracks) => Queue.PlayNext(tracks);

    /// <summary>Songs dropped on the queue: into Next up at <paramref name="upNextIndex"/> (past the end: at the end).</summary>
    public void InsertInQueue(IReadOnlyList<Track> tracks, int upNextIndex) => Queue.InsertUpNext(tracks, upNextIndex);

    /// <summary>"Add to queue" at the beginning (plays next), at the end, or mixed in at random spots.</summary>
    public void AddToQueue(IReadOnlyList<Track> tracks, QueuePosition position = QueuePosition.End)
    {
        switch (position)
        {
            case QueuePosition.Next:
                Queue.PlayNext(tracks);
                break;
            case QueuePosition.Random:
                Queue.InsertRandomly(tracks);
                break;
            default:
                Queue.Enqueue(tracks);
                break;
        }
    }

    /// <summary>Plays a song from the queue right away (e.g. double-clicked in "Up Next").</summary>
    public Task PlayQueueItemAsync(QueueItem item) =>
        Queue.JumpTo(item) is null ? Task.CompletedTask : PlayCurrentAsync();

    public bool RemoveFromQueue(QueueItem item) => Queue.Remove(item);

    /// <summary>Removes queued songs (not the one playing); returns them, for <see cref="PutBackInQueue"/>.</summary>
    public IReadOnlyList<RemovedQueueItem> RemoveFromQueue(IReadOnlyList<QueueItem> items) => Queue.RemoveItems(items);

    /// <summary>Puts removed songs back in the queue (undo); returns how many came back.</summary>
    public int PutBackInQueue(IReadOnlyList<RemovedQueueItem> removed) => Queue.PutBack(removed);

    /// <summary>Moves an upcoming song to <paramref name="upNextIndex"/> (0 = plays next).</summary>
    public bool MoveInQueue(QueueItem item, int upNextIndex) => Queue.Move(item, Queue.CurrentIndex + 1 + upNextIndex);

    /// <summary>Moves several songs of Up next together to <paramref name="upNextInsertAt"/> (an index in Up next as it is).</summary>
    public bool MoveManyInQueue(IReadOnlyList<QueueItem> items, int upNextInsertAt) =>
        Queue.MoveMany(items, Queue.CurrentIndex + 1 + upNextInsertAt);

    public void ClearUpNext() => Queue.ClearUpNext();

    /// <summary>"Clear queue": everything but the song playing now goes (also the songs played before it).</summary>
    public IReadOnlyList<RemovedQueueItem> ClearQueue() => Queue.ClearAllButCurrent();

    public void Stop()
    {
        _playRequest++;
        _engine.Unload();
        State = PlayerState.Stopped;
    }

    partial void OnVolumeChanged(double value) => ApplyVolume();

    partial void OnIsMutedChanged(bool value) => ApplyVolume();

    private void ApplyVolume()
    {
        // Squaring the slider position gives a more even perceived loudness than a linear scale. The sleep timer's fade
        // (SleepFade) then scales it evenly, so the music stays audible to the end.
        var level = Math.Clamp(Volume, 0, 1);
        _engine.Volume = IsMuted ? 0f : (float)(level * level * _sleepFade);
    }

    /// <summary>Loads and plays the queue's current item, skipping files that can't be played.</summary>
    private async Task PlayCurrentAsync()
    {
        var request = ++_playRequest;
        var failures = 0;
        var resumeItem = _resumeItem;
        var resumeAt = _resumePosition;
        _resumeItem = null;
        while (Queue.Current is { } item)
        {
            CurrentTrack = item.Track;
            Duration = item.Track.Duration;
            try
            {
                _engine.Gain = GainFor(item.Track);
                if (!await _engine.LoadAsync(item.Track.FilePath) || request != _playRequest)
                {
                    return; // a newer request took over
                }

                if (_engine.Duration > TimeSpan.Zero)
                {
                    Duration = _engine.Duration;
                    if ((_engine.Duration - item.Track.Duration).Duration() > TimeSpan.FromSeconds(2))
                    {
                        LengthDiffers?.Invoke(this, new PlayedLength(item.Track, _engine.Duration));
                    }
                }

                var partway = ReferenceEquals(item, resumeItem) && resumeAt > TimeSpan.Zero && resumeAt < Duration;
                if (partway)
                {
                    _engine.Seek(resumeAt); // pick up where it was
                }

                _engine.Play();
                State = PlayerState.Playing;
                StartedPartway = partway;
                TrackStarted?.Invoke(this, item.Track);
                PrepareNext();
                return;
            }
            catch (Exception ex)
            {
                if (request != _playRequest)
                {
                    return;
                }

                Log.Warn($"Could not play '{item.Track.FilePath}'.", ex);
                PlaybackError?.Invoke(this, new PlaybackErrorEventArgs(item.Track, ex));
                failures++;
                if (failures >= Queue.Count || Queue.MoveNext(userInitiated: true) is null)
                {
                    break;
                }
            }
        }

        Stop();
    }

    /// <summary>The queue ran out: stop and get ready to play it again from the top.</summary>
    private void StopAtEnd()
    {
        Stop();
        Queue.ResetToStart();
        CurrentTrack = Queue.Current?.Track;
        Duration = CurrentTrack?.Duration ?? TimeSpan.Zero;
    }

    private async void OnTrackEnded(object? sender, EventArgs e)
    {
        try
        {
            if (PauseAtEndOfTrack)
            {
                // The sleep timer's "at the end of this song": stop here, with the next song ready.
                PauseAtEndOfTrack = false;
                if (Queue.MoveNext(userInitiated: false) is { } next)
                {
                    Stop();
                    CurrentTrack = next.Track;
                    Duration = next.Track.Duration;
                }
                else
                {
                    StopAtEnd();
                }

                PausedAtEndOfTrack?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (Queue.MoveNext(userInitiated: false) is null)
            {
                StopAtEnd();
                return;
            }

            await PlayCurrentAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Advancing to the next track failed.", ex);
        }
    }

    partial void OnPauseAtEndOfTrackChanged(bool value) => PrepareNext(); // stopping at the end: nothing follows

    // "Skip silence": the engine opens the song that comes next, to follow this one without a gap.
    private void PrepareNext()
    {
        var next = (SkipSilence || Crossfade > TimeSpan.Zero) && _engine.IsLoaded && !PauseAtEndOfTrack ? Queue.PeekNext() : null;
        _engine.NextCrossfade = next is not null && !(KeepAlbumsWhole && SameAlbum(CurrentTrack, next.Track)) ? Crossfade : TimeSpan.Zero;
        _engine.PrepareNext(next?.Track.FilePath, GainFor(next?.Track));
    }

    private TimeSpan _crossfade;
    private bool _keepAlbumsWhole = true;

    /// <summary>
    /// Fade each song into the next over this long (0 to 12 seconds; zero: no crossfade). Only when a song ends by itself;
    /// works with "Skip silence" (the fade is at the end of the sound) and evened-out loudness.
    /// </summary>
    public TimeSpan Crossfade
    {
        get => _crossfade;
        set
        {
            value = TimeSpan.FromTicks(Math.Clamp(value.Ticks, 0, MaxCrossfade.Ticks));
            if (_crossfade != value)
            {
                _crossfade = value;
                OnPropertyChanged();
                PrepareNext();
            }
        }
    }

    /// <summary>The longest crossfade.</summary>
    public static readonly TimeSpan MaxCrossfade = TimeSpan.FromSeconds(12);

    /// <summary>No crossfade between two songs of the same album, one after the other (live and continuous albums flow on).</summary>
    public bool KeepAlbumsWhole
    {
        get => _keepAlbumsWhole;
        set
        {
            if (_keepAlbumsWhole != value)
            {
                _keepAlbumsWhole = value;
                OnPropertyChanged();
                PrepareNext();
            }
        }
    }

    /// <summary>Two songs from the same album (a real album name, and the same album artist).</summary>
    public static bool SameAlbum(Track? a, Track? b) =>
        a is not null && b is not null
        && !string.IsNullOrWhiteSpace(a.Album) && !string.Equals(a.Album, Track.UnknownAlbum, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Album.Trim(), b.Album?.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals((a.AlbumArtist ?? "").Trim(), (b.AlbumArtist ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    // The next song followed without a gap: the queue moves on to it (as when a song ends and the next is played).
    private async void OnContinuedToNext(object? sender, string filePath)
    {
        try
        {
            if (PauseAtEndOfTrack)
            {
                OnTrackEnded(sender, EventArgs.Empty); // the sleep timer's "at the end of this song" still stops there
                return;
            }

            if (Queue.MoveNext(userInitiated: false) is not { } item)
            {
                StopAtEnd();
                return;
            }

            if (!string.Equals(item.Track.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                await PlayCurrentAsync(); // the queue changed just then: play what it says now
                return;
            }

            _playRequest++; // a load still under way (none should be) is out of date now
            CurrentTrack = item.Track;
            Duration = _engine.Duration > TimeSpan.Zero ? _engine.Duration : item.Track.Duration;
            if (_engine.Duration > TimeSpan.Zero && (_engine.Duration - item.Track.Duration).Duration() > TimeSpan.FromSeconds(2))
            {
                LengthDiffers?.Invoke(this, new PlayedLength(item.Track, _engine.Duration));
            }

            _engine.Gain = GainFor(item.Track);
            State = PlayerState.Playing;
            StartedPartway = false;
            TrackStarted?.Invoke(this, item.Track);
            PrepareNext();
        }
        catch (Exception ex)
        {
            Log.Error("Going on to the next track failed.", ex);
        }
    }

    private void OnPlaybackFailed(object? sender, Exception error)
    {
        Log.Error("Audio output failed.", error);
        var track = CurrentTrack;
        Stop();
        if (track is not null)
        {
            PlaybackError?.Invoke(this, new PlaybackErrorEventArgs(track, error));
        }
    }

    public void Dispose()
    {
        _engine.TrackEnded -= OnTrackEnded;
        _engine.PlaybackFailed -= OnPlaybackFailed;
        _engine.ContinuedToNext -= OnContinuedToNext;
        _engine.Dispose();
    }
}
