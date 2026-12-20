using NAudio.Wave;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Playback;

/// <summary>
/// Measures how loud each song is, once, on a low-priority background thread, and saves it in the library database,
/// so the player can even out the volume between songs. Songs about to play are measured first. Files are only
/// read (a measurement never blocks Ambertune from writing a file's tags). Create and use on the UI thread.
/// </summary>
public sealed class LoudnessService : IDisposable
{
    /// <summary>Stored for a song that couldn't be measured (silent, too short or unreadable): no adjustment.</summary>
    public const double NotMeasurable = -999;

    private readonly LibraryService _library;
    private readonly TrackRepository _tracks;
    private readonly SynchronizationContext? _context;
    private readonly object _gate = new();
    private readonly LinkedList<Track> _waiting = new();
    private readonly HashSet<Track> _queued = new(ReferenceEqualityComparer.Instance);
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;
    private volatile bool _enabled = true;

    public LoudnessService(LibraryService library, TrackRepository tracks)
    {
        _library = library;
        _tracks = tracks;
        _context = SynchronizationContext.Current;
        _library.Changed += (_, e) => Enqueue(e.Added.Concat(e.Updated), first: false);
    }

    /// <summary>A song's loudness became known (raised on the UI thread).</summary>
    public event EventHandler<Track>? Measured;

    /// <summary>Measure songs (when volume normalization is on). Turning it off pauses the work.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            _wake.Set();
        }
    }

    /// <summary>Songs still waiting to be measured.</summary>
    public int Remaining
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Count;
            }
        }
    }

    /// <summary>Starts measuring the library's songs that aren't measured yet.</summary>
    public void Start()
    {
        if (_thread is not null)
        {
            return;
        }

        Enqueue(_library.Tracks, first: false);
        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Loudness" };
        _thread.Start();
    }

    /// <summary>Measures these songs next (the one playing, the next in the queue).</summary>
    public void Prioritize(IEnumerable<Track> tracks) => Enqueue(tracks.Reverse(), first: true);

    /// <summary>Measures a file: its integrated loudness and peak, or null when it's silent or too short.</summary>
    public static LoudnessInfo? Measure(string path, CancellationToken cancellationToken = default)
    {
        // Shared for writing and deleting, so saving the song's tags meanwhile isn't blocked.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using WaveStream reader = Path.GetExtension(path).ToLowerInvariant() is ".aif" or ".aiff"
            ? new AiffFileReader(stream)
            : new StreamMediaFoundationReader(stream);
        var samples = reader.ToSampleProvider();
        var meter = new LoudnessMeter(samples.WaveFormat.SampleRate, samples.WaveFormat.Channels);
        var buffer = new float[samples.WaveFormat.SampleRate * samples.WaveFormat.Channels / 2];
        int read;
        while ((read = samples.Read(buffer)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            meter.Add(buffer.AsSpan(0, read));
        }

        return meter.Result;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wake.Set();
    }

    private void Enqueue(IEnumerable<Track> tracks, bool first)
    {
        var added = false;
        lock (_gate)
        {
            foreach (var track in tracks)
            {
                if (track.Loudness is not null)
                {
                    continue;
                }

                if (_queued.Contains(track))
                {
                    if (!first)
                    {
                        continue;
                    }

                    _waiting.Remove(track); // move it to the front
                }

                if (first)
                {
                    _waiting.AddFirst(track);
                }
                else
                {
                    _waiting.AddLast(track);
                }

                _queued.Add(track);
                added = true;
            }
        }

        if (added)
        {
            _wake.Set();
        }
    }

    private Track? Next()
    {
        lock (_gate)
        {
            if (_waiting.First is not { } node)
            {
                return null;
            }

            _waiting.RemoveFirst();
            _queued.Remove(node.Value);
            return node.Value;
        }
    }

    private void Run()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            if (!_enabled || Next() is not { } track)
            {
                _wake.WaitOne(TimeSpan.FromSeconds(30));
                continue;
            }

            var path = track.FilePath;
            if (track.Loudness is not null || !File.Exists(path))
            {
                continue;
            }

            LoudnessInfo? result;
            try
            {
                result = Measure(path, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not measure the loudness of '{path}': {ex.Message}");
                result = null;
            }

            var lufs = result?.Lufs ?? NotMeasurable;
            var peak = result?.Peak ?? 0;
            try
            {
                _tracks.SaveLoudness(path, lufs, peak);
            }
            catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException)
            {
                Log.Warn("Saving a loudness measurement failed.", ex);
            }

            Post(() =>
            {
                if (ReferenceEquals(_library.FindTrack(track.FilePath), track))
                {
                    track.Loudness = lufs;
                    track.Peak = peak;
                    Measured?.Invoke(this, track);
                }
            });

            Thread.Sleep(100); // stay in the background, even on a slow PC
        }
    }

    private void Post(Action action)
    {
        if (_context is null)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }
}
