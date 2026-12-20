using Ambertune.Core.Data;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Library;

/// <summary>
/// Songs with sound settings of their own (equalizer and mono), used instead of the settings for every song while
/// they play. Each library song's <see cref="Track.HasOwnSound"/> is kept in sync (it marks the song in lists): songs
/// that come into the library get theirs back, and a file renamed in Ambertune keeps them. Every change is saved
/// immediately. Use from the UI thread.
/// </summary>
public sealed class SongSoundService
{
    private readonly SongSoundRepository _repository;
    private readonly LibraryService _library;
    private readonly Dictionary<string, SoundSettings> _own = new(StringComparer.OrdinalIgnoreCase);

    public SongSoundService(SongSoundRepository repository, LibraryService library)
    {
        _repository = repository;
        _library = library;
        library.Changed += (_, e) =>
        {
            foreach (var track in e.IsReset ? library.Tracks : e.Added)
            {
                track.HasOwnSound = _own.ContainsKey(track.FilePath);
            }
        };
        library.TrackRenamed += (_, e) => Repoint(e.OldPath, e.Track);
    }

    /// <summary>Raised after a song got, changed or lost its own settings.</summary>
    public event EventHandler<Track>? Changed;

    /// <summary>How many songs (in the library or not) have their own settings.</summary>
    public int Count => _own.Count;

    public async Task LoadAsync()
    {
        var rows = await Task.Run(_repository.GetAll);
        _own.Clear();
        foreach (var (path, settings) in rows)
        {
            _own[path] = settings;
        }

        foreach (var track in _library.Tracks)
        {
            track.HasOwnSound = _own.ContainsKey(track.FilePath);
        }
    }

    /// <summary>The song's own settings, or null when it plays with the settings for every song.</summary>
    public SoundSettings? For(Track? track) => track is not null && _own.TryGetValue(track.FilePath, out var settings) ? settings : null;

    public void Set(Track track, SoundSettings settings)
    {
        settings = settings with { Gains = Enumerable.Range(0, 10).Select(settings.Gain).ToArray() };
        _repository.Set(track.FilePath, settings);
        _own[track.FilePath] = settings;
        track.HasOwnSound = true;
        Changed?.Invoke(this, track);
    }

    public void Remove(Track track)
    {
        if (!_own.Remove(track.FilePath))
        {
            return;
        }

        _repository.Remove(track.FilePath);
        track.HasOwnSound = false;
        Changed?.Invoke(this, track);
    }

    /// <summary>
    /// A duplicate goes and <paramref name="keep"/> stays: the copy's settings move to it, unless it has its own.
    /// </summary>
    public void Move(Track copy, Track keep)
    {
        if (For(copy) is { } settings && For(keep) is null)
        {
            Set(keep, settings);
        }

        Remove(copy);
    }

    private void Repoint(string oldPath, Track track)
    {
        if (string.Equals(oldPath, track.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            return; // only the letter case changed: same key
        }

        if (_own.Remove(track.FilePath))
        {
            _repository.Remove(track.FilePath); // left by an older file of that name: it doesn't carry over
        }

        if (_own.Remove(oldPath, out var settings))
        {
            _own[track.FilePath] = settings;
            _repository.Repoint(oldPath, track.FilePath);
        }

        track.HasOwnSound = _own.ContainsKey(track.FilePath);
    }
}
