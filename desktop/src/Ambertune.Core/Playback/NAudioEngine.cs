using NAudio.MediaFoundation;
using NAudio.Wave;

namespace Ambertune.Core.Playback;

/// <summary>
/// NAudio 3 engine: decodes with AudioFileReader / Media Foundation and plays through WaveOut on the
/// default device (device -1 follows the Windows default device when it changes).
/// </summary>
public sealed class NAudioEngine : IAudioEngine
{
    private readonly SynchronizationContext? _context;
    private readonly Equalizer? _equalizer;
    private WaveOut? _output;
    private ChainedSource? _chain;
    private int _loadVersion;
    private float _volume = 1f;
    private float _gain = 1f;
    private bool _disposed;

    // "Skip silence": the next song, opened ahead (and waiting in the chain when it can follow without a gap).
    private TrackSampleSource? _prepared;
    private string? _preparingPath;
    private float _preparingGain = 1f;
    private int _prepareVersion;

    // How far Windows turns the sound down (dB), and a check every 2 seconds that measures the
    // songs again when the volume has changed.
    private readonly Func<double> _windowsVolume;
    private readonly Timer _follow;
    private bool _measuring;

    /// <param name="windowsVolume">How far Windows turns Ambertune down, in dB (<see cref="WindowsVolume.TurnedDownDb"/>; tests give their own).</param>
    public NAudioEngine(Equalizer? equalizer = null, Func<double>? windowsVolume = null)
    {
        _context = SynchronizationContext.Current;
        _equalizer = equalizer;
        _windowsVolume = windowsVolume ?? WindowsVolume.TurnedDownDb;
        _follow = new Timer(_ => FollowVolume(), null, FollowEvery, FollowEvery);
        try
        {
            MediaFoundationApi.Startup();
        }
        catch (Exception ex)
        {
            Log.Warn("Media Foundation could not start; only WAV/AIFF files will play.", ex);
        }
    }

    public event EventHandler? TrackEnded;

    public event EventHandler<Exception>? PlaybackFailed;

    public event EventHandler<string>? ContinuedToNext;

    private TrackSampleSource? Source => _chain?.Current;

    public bool IsLoaded => _chain is not null;

    public TimeSpan Position => Source?.Position ?? TimeSpan.Zero;

    public TimeSpan Duration => Source?.Duration ?? TimeSpan.Zero;

    public bool SkipSilence { get; set; }

    private TimeSpan _nextCrossfade;

    public TimeSpan NextCrossfade
    {
        get => _nextCrossfade;
        set
        {
            _nextCrossfade = value;
            if (_chain is { } chain)
            {
                chain.Crossfade = value;
            }
        }
    }

    public bool SkipSpikes { get; set; }

    public int SilenceLevelDb { get; set; } = SilenceLevel.Default;

    public bool SilenceFollowsVolume { get; set; }

    private static readonly TimeSpan FollowEvery = TimeSpan.FromSeconds(2);

    /// <summary>How often the volume is checked for "Skip silence" (every 2 seconds; tests check more often).</summary>
    internal TimeSpan FollowInterval
    {
        set => _follow.Change(value, value);
    }

    // The level a song's silence is measured at: the set level in the file, or (counting the volume) the level in the
    // file that comes out of the speakers at it once Ambertune, the song's gain and Windows have turned it down.
    private int LevelFor(float gain, double windowsDb) =>
        SilenceFollowsVolume ? SilenceLevel.Heard(SilenceLevelDb, _volume, gain, windowsDb) : SilenceLevelDb;

    // Windows' volume, read only when it counts (a COM call; off the UI thread).
    private double WindowsDb() => SilenceFollowsVolume ? _windowsVolume() : 0;

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            if (Source is { } source)
            {
                source.Volume = _volume;
            }

            if (_prepared is not null)
            {
                _prepared.Volume = _volume;
            }
        }
    }

    public float Gain
    {
        get => _gain;
        set
        {
            _gain = Math.Clamp(value, 0.05f, 8f);
            if (Source is { } source)
            {
                source.Gain = _gain;
            }
        }
    }

    public async Task<bool> LoadAsync(string filePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var version = ++_loadVersion;
        var reused = TakePrepared(filePath); // the next song, opened ahead: no wait for its decoder
        Release();

        TrackSampleSource source;
        if (reused is not null)
        {
            source = reused;
            source.Seek(source.SoundStart);
        }
        else
        {
            try
            {
                // Opening a decoder touches the disk; keep it off the UI thread. A loud click at the start is found
                // before the song starts (it would be heard otherwise): only its first and last 3 seconds are read.
                var skipSpikes = SkipSpikes;
                source = await Task.Run(() =>
                {
                    var opened = TrackSampleSource.Open(filePath);
                    if (skipSpikes)
                    {
                        TrimSpikes(opened);
                    }

                    return opened;
                });
            }
            catch when (version != _loadVersion)
            {
                return false; // superseded; this request's error no longer matters
            }

            if (version != _loadVersion || _disposed)
            {
                source.Dispose();
                return false;
            }
        }

        WaveOut? output = null;
        ChainedSource chain;
        try
        {
            source.Volume = _volume;
            source.SetGainNow(_gain);
            source.Equalizer = _equalizer;
            chain = new ChainedSource(source);
            output = new WaveOut { DeviceNumber = -1, BufferMilliseconds = 100, NumberOfBuffers = 3 };
            output.Init(chain);
        }
        catch
        {
            output?.Dispose();
            source.Dispose();
            throw;
        }

        output.PlaybackStopped += OnPlaybackStopped;
        chain.Continued += OnContinued;
        chain.FadedOut += OnFadedOut;
        chain.Crossfade = _nextCrossfade;
        _output = output;
        _chain = chain;
        if (SkipSilence && reused is null)
        {
            _ = TrimAsync(source);
        }

        return true;
    }

    public void PrepareNext(string? filePath, float gain)
    {
        if (filePath is not null && _chain is not null)
        {
            if (_prepared is { } prepared && SamePath(prepared.FilePath, filePath))
            {
                if (!ReferenceEquals(prepared, Source))
                {
                    prepared.SetGainNow(gain);
                }

                return;
            }

            if (_prepared is null && _preparingPath is not null && SamePath(_preparingPath, filePath))
            {
                _preparingGain = gain; // already being opened
                return;
            }
        }

        DropPrepared();
        if (filePath is null || _chain is null || _disposed)
        {
            return;
        }

        _preparingPath = filePath;
        _preparingGain = gain;
        _ = PrepareAsync(filePath, ++_prepareVersion, SkipSilence, SkipSpikes, gain);
    }

    public void Play()
    {
        // WaveOut.Play() starts playback or resumes it when paused.
        if (_output is not null && _output.PlaybackState != PlaybackState.Playing)
        {
            _output.Play();
        }
    }

    public void Pause()
    {
        if (_output?.PlaybackState == PlaybackState.Playing)
        {
            _output.Pause();
        }
    }

    public void Seek(TimeSpan position)
    {
        _chain?.EndFade()?.Dispose(); // a seek during a crossfade cuts the old song off
        Source?.Seek(position);
    }

    public void Unload()
    {
        _loadVersion++; // cancels loads still in flight
        Release();
    }

    // Opens the next song in the background, finds its silence, and puts it in the chain to follow the current one.
    private async Task PrepareAsync(string filePath, int version, bool skipSilence, bool skipSpikes, float gain)
    {
        TrackSampleSource source;
        try
        {
            source = await Task.Run(() =>
            {
                var opened = TrackSampleSource.Open(filePath);
                if (skipSpikes)
                {
                    TrimSpikes(opened);
                }

                if (skipSilence)
                {
                    try
                    {
                        var level = LevelFor(gain, WindowsDb());
                        opened.Trim(SilenceFinder.Find(filePath, level));
                        opened.MeasuredLevel = level;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Log.Warn($"Couldn't check the silence in '{filePath}': {ex.Message}");
                    }
                }

                return opened;
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // It is tried (and reported) again when its turn comes.
            if (version == _prepareVersion)
            {
                _preparingPath = null;
            }

            Log.Warn($"Couldn't open the next song '{filePath}' ahead: {ex.Message}");
            return;
        }

        if (version != _prepareVersion || _disposed || _chain is not { } chain)
        {
            source.Dispose();
            return;
        }

        source.Volume = _volume;
        source.SetGainNow(_preparingGain);
        source.Equalizer = _equalizer;
        _prepared = source;
        _preparingPath = null;
        if (chain.CanContinueWith(source))
        {
            chain.SetNext(source); // otherwise (another sample rate) it's used when its turn comes, but with a short pause
        }
    }

    // "Skip loud clicks": a burst at either end is left out (a song that can't be checked plays as it is).
    private static void TrimSpikes(TrackSampleSource source)
    {
        try
        {
            source.TrimSpikes(SpikeFinder.Find(source.FilePath));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn($"Couldn't check '{source.FilePath}' for loud clicks: {ex.Message}");
        }
    }

    // The song that's playing: where its sound starts and ends is found in the background, then applied.
    private async Task TrimAsync(TrackSampleSource source)
    {
        SilenceTrim trim;
        int level;
        var gain = _gain;
        try
        {
            (trim, level) = await Task.Run(() =>
            {
                var at = LevelFor(gain, WindowsDb());
                return (SilenceFinder.Find(source.FilePath, at), at);
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn($"Couldn't check the silence in '{source.FilePath}': {ex.Message}");
            return;
        }

        if (SkipSilence && ReferenceEquals(Source, source))
        {
            source.Trim(trim); // jumping over silence while it plays isn't heard
            source.MeasuredLevel = level;
        }
    }

    // Timer thread, every 2 seconds: when the level the songs should be measured at has moved (the volume or the level
    // changed), the playing song and the one opened ahead are measured again.
    private void FollowVolume()
    {
        if (_disposed || !SkipSilence || _chain is null || Volatile.Read(ref _measuring))
        {
            return;
        }

        double windowsDb;
        try
        {
            windowsDb = WindowsDb();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return;
        }

        Post(() => _ = MeasureAgainAsync(windowsDb));
    }

    private async Task MeasureAgainAsync(double windowsDb)
    {
        if (_measuring || !SkipSilence || Source is not { } current)
        {
            return;
        }

        var prepared = _prepared is { } next && !ReferenceEquals(next, current) ? next : null;
        var currentLevel = LevelFor(_gain, windowsDb);
        var nextLevel = prepared is null ? 0 : LevelFor(prepared.Gain, windowsDb);
        var measureCurrent = Moved(current.MeasuredLevel, currentLevel);
        var measureNext = prepared is not null && Moved(prepared.MeasuredLevel, nextLevel);
        if (!measureCurrent && !measureNext)
        {
            return;
        }

        _measuring = true;

        // Marked first: a song that can't be decoded isn't tried again every 2 seconds.
        if (measureCurrent)
        {
            current.MeasuredLevel = currentLevel;
        }

        try
        {
            if (measureCurrent)
            {
                var trim = await Task.Run(() => SilenceFinder.Find(current.FilePath, currentLevel));
                if (SkipSilence && ReferenceEquals(Source, current))
                {
                    current.Trim(trim);
                }
            }

            if (measureNext)
            {
                var old = prepared!.MeasuredLevel;
                prepared.MeasuredLevel = nextLevel;
                var trim = await Task.Run(() => SilenceFinder.Find(prepared!.FilePath, nextLevel));

                // Only while it's still waiting: not once the chain has gone on (or is fading) into it.
                if (SkipSilence && ReferenceEquals(_prepared, prepared) && Source is { } now && !ReferenceEquals(now, prepared)
                    && now.Remaining > _nextCrossfade + TimeSpan.FromSeconds(3))
                {
                    prepared!.Trim(trim);
                    prepared.Seek(prepared.SoundStart); // it starts where its sound starts, earlier or later than before
                }
                else
                {
                    prepared.MeasuredLevel = old; // too late now; measured again if it's still waiting next time
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn($"Couldn't measure the silence again: {ex.Message}");
        }
        finally
        {
            _measuring = false;
        }
    }

    // Counting the volume, a step of less than 2 dB isn't worth measuring again (a volume slider being dragged).
    private bool Moved(int? measuredAt, int level) =>
        measuredAt is not { } old || (SilenceFollowsVolume ? Math.Abs(old - level) >= 2 : old != level);

    // The prepared song when it's the one asked for (taken out of the chain), otherwise null.
    private TrackSampleSource? TakePrepared(string filePath)
    {
        if (_prepared is not { } prepared || !SamePath(prepared.FilePath, filePath) || ReferenceEquals(prepared, Source))
        {
            return null;
        }

        _chain?.TakeNext();
        _prepared = null;
        _preparingPath = null;
        _prepareVersion++;
        return prepared;
    }

    private void DropPrepared()
    {
        _prepareVersion++; // a song still being opened is closed when it's ready
        _preparingPath = null;
        var prepared = _prepared;
        _prepared = null;
        if (prepared is null)
        {
            return;
        }

        _chain?.TakeNext();
        if (!ReferenceEquals(prepared, Source)) // it may have just started playing (the chain went on into it)
        {
            prepared.Dispose();
        }
    }

    private void Release()
    {
        DropPrepared();
        var output = _output;
        var chain = _chain;
        _output = null;
        _chain = null;

        if (output is not null)
        {
            output.PlaybackStopped -= OnPlaybackStopped;
            try
            {
                output.Stop();
            }
            catch (Exception ex)
            {
                Log.Warn("Stopping the audio output failed.", ex);
            }

            output.Dispose();
        }

        if (chain is not null)
        {
            chain.Continued -= OnContinued;
            chain.FadedOut -= OnFadedOut;
            chain.EndFade()?.Dispose();

            // Takes the source's lock, so it waits for an in-progress audio-thread read to finish.
            chain.TakeNext()?.Dispose();
            chain.Current.Dispose();
        }
    }

    // Audio thread: the chain went on into the next song.
    private void OnContinued(TrackSampleSource ended, TrackSampleSource now) => Post(() =>
    {
        if (_chain is null || !ReferenceEquals(_chain.Current, now))
        {
            return; // released since (both songs were closed then)
        }

        if (ReferenceEquals(_prepared, now))
        {
            _prepared = null;
        }

        if (!ReferenceEquals(_chain.Fading, ended))
        {
            ended.Dispose(); // (a song fading out is closed when the crossfade is over)
        }

        ContinuedToNext?.Invoke(this, now.FilePath);
    });

    // Audio thread: a crossfade is over; the song that faded out is closed.
    private void OnFadedOut(TrackSampleSource ended) => Post(ended.Dispose);

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e) => Post(() => HandlePlaybackStopped(sender, e));

    // WaveOut and the chain may call from their own threads; hop back to the owner's thread.
    private void Post(Action action)
    {
        if (_context is not null && SynchronizationContext.Current != _context)
        {
            _context.Post(_ => action(), null);
        }
        else
        {
            action();
        }
    }

    private void HandlePlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_output is null || !ReferenceEquals(sender, _output))
        {
            return; // an output we already replaced
        }

        if (e.Exception is not null)
        {
            PlaybackFailed?.Invoke(this, e.Exception);
        }
        else
        {
            TrackEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _follow.Dispose();
        Unload();
    }
}
