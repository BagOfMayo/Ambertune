using System.ComponentModel;
using Microsoft.Data.Sqlite;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Playback;

/// <summary>
/// Counts plays. A song counts as played once it has really been listened to (playing, not paused; jumping ahead
/// doesn't count) for half its length or 4 minutes, whichever comes first. Each play is stored with the time it started
/// and how long it was listened to. A song played again (repeat, Previous to restart it) is a new play.
/// Listening that doesn't become a play (a skip after 10 seconds) is kept too, per song and day, as short listening: it
/// counts in the song's time played, not in its plays. It's saved when the listen ends, and every 30 seconds while it goes on.
/// A listen going on when Ambertune closes (or switches profile) is kept with the place in the song (<see cref="CaptureListen"/>):
/// when that song picks up there again, it's the same listen, so it isn't counted a second time (<see cref="ResumeListen"/>).
/// Call <see cref="Tick"/> about every second, from the UI thread.
/// </summary>
public sealed class PlayHistoryService
{
    /// <summary>The longest a song has to be listened to before it counts.</summary>
    public static readonly TimeSpan MaxNeeded = TimeSpan.FromMinutes(4);

    // A longer gap between two checks (the PC was asleep) doesn't count as listening.
    private static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(10);

    // Short listening is saved this often while it goes on (a crash loses at most this much), and only from 10 seconds up.
    private static readonly TimeSpan ShortSaveEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ShortMin = TimeSpan.FromSeconds(10);

    private readonly PlayRepository _repository;
    private readonly PlayerService _player;
    private readonly Func<DateTime> _utcNow;
    private readonly List<PlayRecord> _plays = [];
    private readonly List<ShortListen> _short = [];

    // Each song's saved time played (its plays and short listening), by path.
    private readonly Dictionary<string, long> _savedMs = new(StringComparer.OrdinalIgnoreCase);

    // Whether the stored plays were read: from then on the list has every play there is.
    private bool _loaded;

    // The play going on now.
    private Track? _track;
    private DateTime _startedUtc;
    private TimeSpan _listened;
    private DateTime? _playingSince; // last time listening was added up, while the music plays
    private PlayRecord? _counted; // stored already
    private TimeSpan _shortSaved; // of this listen, saved as short listening (taken back if it becomes a play)
    private ListenState? _toResume; // the listen from the last session, for when its song picks up where it was left

    public PlayHistoryService(PlayRepository repository, PlayerService player, LibraryService? library = null, Func<DateTime>? utcNow = null)
    {
        _repository = repository;
        _player = player;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        player.TrackStarted += (_, track) => Begin(track);
        player.PropertyChanged += OnPlayerChanged;
        if (library is not null)
        {
            library.TrackRenamed += (_, e) => MovePlays(e.OldPath, e.Track.FilePath);
        }
    }

    /// <summary>Every counted play, oldest first.</summary>
    public IReadOnlyList<PlayRecord> Plays => _plays;

    /// <summary>Every song's short listening (listening that didn't become a play), per day.</summary>
    public IReadOnlyList<ShortListen> ShortListens => _short;

    /// <summary>A play was counted, or plays were loaded or cleared.</summary>
    public event EventHandler? Changed;

    /// <summary>About every second while a song plays: its time played went up (<see cref="ListenedTo"/>).</summary>
    public event EventHandler? Listening;

    /// <summary>The song's time played in all: its plays, its short listening and the listening going on now.</summary>
    public TimeSpan ListenedTo(Track song)
    {
        var ms = _savedMs.GetValueOrDefault(song.FilePath);
        if (_track is { } track && string.Equals(track.FilePath, song.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            ms += UnsavedMs;
        }

        return TimeSpan.FromMilliseconds(ms);
    }

    /// <summary>
    /// The listening going on now that isn't saved yet (null: none), as short listening on the day the listen started:
    /// add it to <see cref="Plays"/> and <see cref="ShortListens"/> for the time played as it stands this second.
    /// </summary>
    public ShortListen? Unsaved
    {
        get
        {
            var ms = UnsavedMs;
            return _track is { } track && ms > 0 ? new ShortListen(track.FilePath, ListenDay(), ms) : null;
        }
    }

    // What's listened of the listen going on now and not saved yet (as a counted play's time or short listening).
    private long UnsavedMs
    {
        get
        {
            var saved = _counted is { } play ? TimeSpan.FromMilliseconds(play.ListenedMs) : _shortSaved;
            return Math.Max(0, (long)(_listened - saved).TotalMilliseconds);
        }
    }

    // The day (local midnight, in UTC ticks) the listen going on now started: where its short listening is kept.
    private long ListenDay() => new DateTime(_startedUtc.Ticks, DateTimeKind.Utc).ToLocalTime().Date.ToUniversalTime().Ticks;

    /// <summary>How long a song of this length has to be listened to before it counts.</summary>
    public static TimeSpan NeededFor(TimeSpan duration) =>
        duration <= TimeSpan.Zero ? TimeSpan.FromSeconds(30) : duration / 2 < MaxNeeded ? duration / 2 : MaxNeeded;

    /// <summary>Reads the stored plays (at startup).</summary>
    public async Task LoadAsync()
    {
        List<PlayRecord> stored;
        try
        {
            stored = await Task.Run(_repository.GetAll);
        }
        catch (SqliteException ex)
        {
            Log.Warn("Reading the play history failed.", ex);
            return;
        }

        var counted = _plays.Select(p => p.Id).ToHashSet(); // a play counted while loading
        _plays.InsertRange(0, stored.Where(p => !counted.Contains(p.Id)));
        await LoadShortAsync();
        _loaded = true;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Reads the stored plays again (a restore changed them). If the song playing now was counted and its play is gone
    /// (the history was replaced), it counts again once it has been listened to enough from here, as after <see cref="Clear"/>.
    /// </summary>
    public async Task ReloadAsync()
    {
        var counting = _counted;
        List<PlayRecord> stored;
        try
        {
            stored = await Task.Run(_repository.GetAll);
        }
        catch (SqliteException ex)
        {
            Log.Warn("Reading the play history failed.", ex);
            return;
        }

        if (_counted is { Id: > 0 } play)
        {
            // The same play (an emptied table gives its ids out again, so the id alone doesn't tell).
            if (stored.FirstOrDefault(p => p.Id == play.Id && p.PlayedUtcTicks == play.PlayedUtcTicks
                                           && string.Equals(p.Path, play.Path, StringComparison.OrdinalIgnoreCase)) is { } same)
            {
                same.ListenedMs = Math.Max(same.ListenedMs, play.ListenedMs);
                _counted = same; // its listening time keeps going into the one in the list
            }
            else if (!ReferenceEquals(play, counting))
            {
                stored.Add(play); // counted while reading (the newest play)
            }
            else
            {
                _counted = null;
                _listened = TimeSpan.Zero;
                _startedUtc = _utcNow();
                if (_playingSince is not null)
                {
                    _playingSince = _startedUtc;
                }
            }
        }

        _plays.Clear();
        _plays.AddRange(stored);
        await LoadShortAsync();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Reads the short listening (and works out each song's saved time played again).
    private async Task LoadShortAsync()
    {
        try
        {
            var stored = await Task.Run(_repository.GetShortListens);
            _short.Clear();
            _short.AddRange(stored);
        }
        catch (SqliteException ex)
        {
            Log.Warn("Reading the short listening failed.", ex);
        }

        RecountSaved();
    }

    private void RecountSaved()
    {
        _savedMs.Clear();
        foreach (var play in _plays)
        {
            AddSaved(play.Path, play.ListenedMs);
        }

        foreach (var listen in _short)
        {
            AddSaved(listen.Path, listen.ListenedMs);
        }
    }

    private void AddSaved(string path, long ms) => _savedMs[path] = Math.Max(0, _savedMs.GetValueOrDefault(path) + ms);

    /// <summary>Adds up the listening time and counts the song once it has been listened to long enough.</summary>
    public void Tick()
    {
        AddListening();
        CountIfListenedEnough();
        if (_counted is null && _listened - _shortSaved >= ShortSaveEvery)
        {
            SaveShort();
        }

        if (_playingSince is not null)
        {
            Listening?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Ambertune is closing: the play going on now is saved with the time listened so far.</summary>
    public void Flush() => Finish();

    /// <summary>
    /// The listen going on now (null: none), with everything listened so far saved (a counted play's time, or short
    /// listening), to keep with the place in the song for the next start.
    /// </summary>
    public ListenState? CaptureListen()
    {
        if (_track is not { } track)
        {
            return null;
        }

        Save();
        return new ListenState
        {
            Path = track.FilePath,
            StartedUtcTicks = _startedUtc.Ticks,
            ListenedMs = (long)_listened.TotalMilliseconds,
            PlayId = _counted?.Id ?? 0,
            ShortSavedMs = (long)_shortSaved.TotalMilliseconds,
        };
    }

    /// <summary>
    /// The listen from the last session (<see cref="CaptureListen"/>): if the next song to start is that one, picking up
    /// where it was left, the listen goes on (a play that counted already isn't counted again). Anything else forgets it.
    /// </summary>
    public void ResumeListen(ListenState? listen) => _toResume = listen;

    /// <summary>Forgets every play. The song playing now counts again only once it has been listened to enough from here.</summary>
    public void Clear()
    {
        try
        {
            _repository.Clear();
        }
        catch (SqliteException ex)
        {
            Log.Warn("Clearing the play history failed.", ex);
            return;
        }

        _plays.Clear();
        _short.Clear();
        _savedMs.Clear();
        _counted = null;
        _listened = TimeSpan.Zero;
        _shortSaved = TimeSpan.Zero;
        _startedUtc = _utcNow();
        if (_playingSince is not null)
        {
            _playingSince = _startedUtc;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnPlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerService.State))
        {
            AddListening();
            CountIfListenedEnough();
            _playingSince = _player.IsPlaying && _track is not null ? _utcNow() : null;
            if (_player.State == PlayerState.Stopped)
            {
                Finish();
            }
        }
        else if (e.PropertyName == nameof(PlayerService.CurrentTrack) && _track is not null
                 && !ReferenceEquals(_player.CurrentTrack, _track))
        {
            Finish(); // another song (it starts its own play when it begins playing)
        }
    }

    private void Begin(Track track)
    {
        Finish();
        _track = track;
        _startedUtc = _utcNow();
        _listened = TimeSpan.Zero;
        _shortSaved = TimeSpan.Zero;
        _counted = null;
        _playingSince = _player.IsPlaying ? _startedUtc : null;

        // The listen left off last time, picked up where it was: it goes on.
        var resume = _toResume;
        _toResume = null;
        if (resume is not null && _player.StartedPartway && string.Equals(resume.Path, track.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            _startedUtc = new DateTime(resume.StartedUtcTicks, DateTimeKind.Utc);
            _listened = TimeSpan.FromMilliseconds(Math.Max(0, resume.ListenedMs));
            if (resume.PlayId > 0)
            {
                _counted = _plays.FirstOrDefault(p => p.Id == resume.PlayId);
                if (_counted is null && !_loaded)
                {
                    // The stored plays aren't read yet: treat it as counted (it was), so it isn't stored twice.
                    _counted = new PlayRecord(resume.PlayId, track.FilePath, resume.StartedUtcTicks, resume.ListenedMs);
                }
            }

            _shortSaved = _counted is null ? TimeSpan.FromMilliseconds(Math.Max(0, resume.ShortSavedMs)) : TimeSpan.Zero;
        }
    }

    private void AddListening()
    {
        if (_track is null || _playingSince is not { } since)
        {
            return;
        }

        var now = _utcNow();
        var step = now - since;
        if (step > TimeSpan.Zero)
        {
            _listened += step < MaxStep ? step : MaxStep;
        }

        _playingSince = now;
    }

    private void CountIfListenedEnough()
    {
        if (_track is not { } track || _counted is not null || _listened < NeededFor(DurationOf(track)))
        {
            return;
        }

        var listenedMs = (long)_listened.TotalMilliseconds;
        try
        {
            var id = _repository.Add(track.FilePath, _startedUtc.Ticks, listenedMs);
            _counted = new PlayRecord(id, track.FilePath, _startedUtc.Ticks, listenedMs);
        }
        catch (SqliteException ex)
        {
            Log.Warn($"Saving a play of '{track.FilePath}' failed.", ex);
            _counted = new PlayRecord(0, track.FilePath, _startedUtc.Ticks, listenedMs); // not stored; don't try again
            return;
        }

        _plays.Add(_counted);
        AddSaved(track.FilePath, listenedMs);

        // What was saved of this listen as short listening is part of the play now.
        if (_shortSaved > TimeSpan.Zero)
        {
            AddShort(track.FilePath, -(long)_shortSaved.TotalMilliseconds);
            _shortSaved = TimeSpan.Zero;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Saves what's not saved yet of a listen that isn't a play (from 10 seconds up).
    private void SaveShort()
    {
        if (_track is not { } track || _counted is not null || _listened < ShortMin || _listened <= _shortSaved)
        {
            return;
        }

        var delta = (long)(_listened - _shortSaved).TotalMilliseconds;
        if (AddShort(track.FilePath, delta))
        {
            _shortSaved = _listened;
        }
    }

    // Adds to (or takes off) the song's short listening on the day this listen started.
    private bool AddShort(string path, long deltaMs)
    {
        var day = ListenDay();
        try
        {
            _repository.AddShortListen(path, day, deltaMs);
        }
        catch (SqliteException ex)
        {
            Log.Warn($"Saving the short listening of '{path}' failed.", ex);
            return false;
        }

        var listen = _short.FirstOrDefault(s => s.DayUtcTicks == day && string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase));
        if (listen is null)
        {
            if (deltaMs > 0)
            {
                _short.Add(new ShortListen(path, day, deltaMs));
            }
        }
        else
        {
            listen.ListenedMs = Math.Max(0, listen.ListenedMs + deltaMs);
            if (listen.ListenedMs == 0)
            {
                _short.Remove(listen);
            }
        }

        AddSaved(path, deltaMs);
        return true;
    }

    // The play is over: a counted play gets its full listening time; a listen too short for a play is kept as short listening.
    private void Finish()
    {
        Save();
        _track = null;
        _counted = null;
        _listened = TimeSpan.Zero;
        _shortSaved = TimeSpan.Zero;
        _playingSince = null;
    }

    // Saves the listen as it stands, without ending it: a counted play gets its listening time so far; a listen too short
    // for a play is kept as short listening.
    private void Save()
    {
        AddListening();
        CountIfListenedEnough();
        var shortBefore = _shortSaved;
        SaveShort();
        if (_shortSaved > shortBefore)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        if (_counted is { Id: > 0 } play && (long)_listened.TotalMilliseconds > play.ListenedMs)
        {
            AddSaved(play.Path, (long)_listened.TotalMilliseconds - play.ListenedMs);
            play.ListenedMs = (long)_listened.TotalMilliseconds;
            try
            {
                _repository.UpdateListened(play.Id, play.ListenedMs);
            }
            catch (SqliteException ex)
            {
                Log.Warn("Saving the time a song was listened to failed.", ex);
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private TimeSpan DurationOf(Track track) =>
        ReferenceEquals(track, _player.CurrentTrack) && _player.Duration > TimeSpan.Zero ? _player.Duration : track.Duration;

    /// <summary>
    /// A song's plays now belong to another file: it was renamed in Ambertune, or it was a duplicate that went away and
    /// these are the copy that stays.
    /// </summary>
    public void MovePlays(string oldPath, string newPath)
    {
        // Nothing played under the old name: nothing to move (so a folder of songs renamed outside Ambertune doesn't
        // write to the database once for each song).
        if (_loaded && !_plays.Any(p => string.Equals(p.Path, oldPath, StringComparison.OrdinalIgnoreCase))
                    && !_short.Any(s => string.Equals(s.Path, oldPath, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        try
        {
            _repository.RenamePath(oldPath, newPath); // (a rename in Ambertune moved them already; this catches a play stored meanwhile)
        }
        catch (SqliteException ex)
        {
            Log.Warn("Moving plays to another file failed.", ex);
        }

        var moved = false;
        foreach (var play in _plays.Where(p => string.Equals(p.Path, oldPath, StringComparison.OrdinalIgnoreCase)))
        {
            play.Path = newPath;
            moved = true;
        }

        // Short listening: the same day's is added up under the new name.
        foreach (var listen in _short.Where(s => string.Equals(s.Path, oldPath, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            moved = true;
            var there = _short.FirstOrDefault(s => !ReferenceEquals(s, listen) && s.DayUtcTicks == listen.DayUtcTicks
                                                   && string.Equals(s.Path, newPath, StringComparison.OrdinalIgnoreCase));
            if (there is null)
            {
                listen.Path = newPath;
            }
            else
            {
                there.ListenedMs += listen.ListenedMs;
                _short.Remove(listen);
            }
        }

        if (moved)
        {
            RecountSaved();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
