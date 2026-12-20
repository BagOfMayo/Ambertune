using NAudio.Wave;

namespace Ambertune.Core.Playback;

/// <summary>
/// What the audio output reads: the song that's playing and, when it's ready, the next one. When the song ends, the
/// next one (if it has the same sample rate and channels) goes on in the same read, so there's no gap between them.
/// With a crossfade, the next one takes over that long before the song ends: the two play together, the old one fading
/// out and the new one fading in (equal-power curves, so the loudness stays even).
/// </summary>
internal sealed class ChainedSource(TrackSampleSource first) : ISampleProvider
{
    private readonly object _gate = new(); // taking the next song and making it the current one happen together
    private TrackSampleSource _current = first;
    private TrackSampleSource? _next;
    private long _crossfadeTicks;
    private TrackSampleSource? _fading; // the song fading out under the current one (null: no crossfade going on)
    private long _fadeFrames; // audio thread: the crossfade's length
    private long _fadeDone; // audio thread: how far into it
    private float[] _mix = [];

    /// <summary>Raised on the audio thread when a crossfade is over (the song that faded out, now silent).</summary>
    public event Action<TrackSampleSource>? FadedOut;

    /// <summary>How long the crossfade into the next song is (zero: none).</summary>
    public TimeSpan Crossfade
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _crossfadeTicks));
        set => Interlocked.Exchange(ref _crossfadeTicks, Math.Max(0, value.Ticks));
    }

    /// <summary>The song fading out right now (null: none).</summary>
    public TrackSampleSource? Fading => Volatile.Read(ref _fading);

    /// <summary>Stops a crossfade going on (a seek, another song): the song fading out is returned, to be closed.</summary>
    public TrackSampleSource? EndFade() => Interlocked.Exchange(ref _fading, null);

    /// <summary>Raised on the audio thread when the next song took over (the song that ended, the one now playing).</summary>
    public event Action<TrackSampleSource, TrackSampleSource>? Continued;

    public WaveFormat WaveFormat { get; } = first.WaveFormat;

    /// <summary>The song being played.</summary>
    public TrackSampleSource Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>The next song can follow in the same output (same sample rate and channels).</summary>
    public bool CanContinueWith(TrackSampleSource source) =>
        source.WaveFormat.SampleRate == WaveFormat.SampleRate && source.WaveFormat.Channels == WaveFormat.Channels
        && source.WaveFormat.Encoding == WaveFormat.Encoding;

    /// <summary>The song to go on with when the current one ends (null: none, the output then stops).</summary>
    public void SetNext(TrackSampleSource? next)
    {
        lock (_gate)
        {
            _next = next;
        }
    }

    /// <summary>Takes the waiting next song back (null if there's none, or it's already playing).</summary>
    public TrackSampleSource? TakeNext()
    {
        lock (_gate)
        {
            var next = _next;
            _next = null;
            return next;
        }
    }

    // Audio thread: the next song becomes the current one (null if there's none).
    private TrackSampleSource? GoOn()
    {
        lock (_gate)
        {
            var next = _next;
            if (next is not null)
            {
                _next = null;
                _current = next;
            }

            return next;
        }
    }

    public int Read(Span<float> buffer)
    {
        StartFadeIfDue();
        if (Volatile.Read(ref _fading) is { } fading)
        {
            return ReadFading(fading, buffer);
        }

        return ReadOn(buffer);
    }

    // The current song is close enough to its end, and the next one is waiting: the next one takes over, the old one
    // fades out under it. The fade is as long as is left of the old song, at most the setting and half the new song.
    private void StartFadeIfDue()
    {
        var length = Crossfade;
        if (length <= TimeSpan.Zero || Volatile.Read(ref _fading) is not null)
        {
            return;
        }

        TrackSampleSource old;
        TrackSampleSource next;
        long frames;
        lock (_gate)
        {
            if (_next is null)
            {
                return;
            }

            old = _current;
            next = _next;
            if (next.Duration > TimeSpan.Zero && next.Duration.Ticks / 2 < length.Ticks)
            {
                length = TimeSpan.FromTicks(next.Duration.Ticks / 2); // a short next song fades in over half of it
            }

            var left = old.Remaining;
            if (left <= TimeSpan.Zero || left > length)
            {
                return;
            }

            var fade = left; // (reads come in short blocks, so this is the length, or just under it)

            frames = (long)(fade.TotalSeconds * WaveFormat.SampleRate);
            if (frames <= 0)
            {
                return;
            }

            _next = null;
            _current = next;
        }

        _fadeFrames = frames;
        _fadeDone = 0;
        Volatile.Write(ref _fading, old);
        Continued?.Invoke(old, next);
    }

    // During a crossfade: the new song and the old one, mixed.
    private int ReadFading(TrackSampleSource fading, Span<float> buffer)
    {
        var total = ReadOn(buffer);
        if (total < buffer.Length)
        {
            buffer[total..].Clear();
        }

        if (_mix.Length < buffer.Length)
        {
            _mix = new float[buffer.Length];
        }

        var old = _mix.AsSpan(0, buffer.Length);
        var oldRead = Fill(fading, old);
        var channels = Math.Max(1, WaveFormat.Channels);
        var frames = _fadeFrames;
        var done = _fadeDone;
        var mixed = Math.Max(total, oldRead);
        for (var i = 0; i < mixed; i++)
        {
            var t = Math.Min(1.0, (double)(done + i / channels) / frames);
            var angle = t * Math.PI / 2;
            var value = buffer[i] * (float)Math.Sin(angle) + (i < oldRead ? old[i] * (float)Math.Cos(angle) : 0f);
            buffer[i] = Math.Clamp(value, -1f, 1f);
        }

        _fadeDone = done + mixed / channels;
        if (oldRead < buffer.Length || _fadeDone >= frames)
        {
            // The old song ended (or the fade is over): it's let go.
            if (Interlocked.CompareExchange(ref _fading, null, fading) == fading)
            {
                FadedOut?.Invoke(fading);
            }
        }

        return Math.Max(total, oldRead) > 0 ? buffer.Length : 0;
    }

    // Reads the current song, going on into the next one without a gap if it ends within this read.
    private int ReadOn(Span<float> buffer)
    {
        var current = Current;
        var total = Fill(current, buffer);
        while (total < buffer.Length && GoOn() is { } next)
        {
            // The song ended within this read: the next one fills the rest.
            Continued?.Invoke(current, next);
            current = next;
            total += Fill(current, buffer[total..]);
        }

        return total;
    }

    // Reads until the buffer is full or the song ends (a read of nothing).
    private static int Fill(TrackSampleSource source, Span<float> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = source.Read(buffer[total..]);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }
}
