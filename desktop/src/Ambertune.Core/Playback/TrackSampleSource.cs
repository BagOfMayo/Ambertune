using System.Runtime.ExceptionServices;
using NAudio.Wave;
using Ambertune.Core.Library;

namespace Ambertune.Core.Playback;

/// <summary>
/// Wraps a decoder so that seeking, volume and disposal all happen under one lock that the audio thread
/// also takes while reading. This avoids races between the UI thread and NAudio's playback thread.
/// </summary>
internal sealed class TrackSampleSource : ISampleProvider, IDisposable
{
    private readonly object _gate = new();
    private readonly string _path;
    private WaveStream _stream;
    private ISampleProvider _samples;
    private Stream? _view; // the part of the file the current decoder reads, after an exact jump in an MP3
    private TimeSpan _start; // where in the song the current decoder's sound begins
    private MpegLength.Frames? _frames;
    private bool _indexed;
    private EqualizerFilter? _equalizer;
    private long _pendingSeekTicks = -1;
    private long _endTicks = -1; // "Skip silence": where the sound ends (reads stop there); -1 = at the end of the file
    private const float Ceiling = 0.97f; // the limiter keeps peaks just below full scale
    private float _volume = 1f;
    private float _targetGain = 1f;
    private float _gain = 1f; // audio thread: the gain right now (fades toward the target)
    private float _fadeTarget = 1f; // audio thread: the target the current fade heads for
    private float _fadeStep; // audio thread: gain change per frame of the current fade
    private float _limit = 1f; // audio thread: the limiter's reduction right now
    private bool _disposed;

    private TrackSampleSource(string path, WaveStream stream, TimeSpan? length)
    {
        _path = path;
        _stream = stream;
        _samples = stream as ISampleProvider ?? stream.ToSampleProvider();
        Duration = length ?? stream.TotalTime;
    }

    public WaveFormat WaveFormat => _samples.WaveFormat;

    /// <summary>The song's file.</summary>
    public string FilePath => _path;

    /// <summary>"Skip silence": where the song's sound starts (it's played from there); zero when not trimmed.</summary>
    public TimeSpan SoundStart { get; private set; }

    /// <summary>
    /// "Skip silence": the song plays from where its sound starts (if it hasn't got that far yet) to where it ends.
    /// Jumping past that end (with the position bar) plays on to the end of the file.
    /// </summary>
    public void Trim(SilenceTrim trim)
    {
        _silenceTrim = trim;
        ApplyTrims();
    }

    /// <summary>"Skip loud clicks": leaves out a loud burst at the start or end (<see cref="SpikeFinder"/>), along with any silence trim.</summary>
    public void TrimSpikes(SilenceTrim trim)
    {
        _spikeTrim = trim;
        ApplyTrims();
    }

    private SilenceTrim _silenceTrim = SilenceTrim.None;
    private SilenceTrim _spikeTrim = SilenceTrim.None;
    private volatile bool _playsToFileEnd; // jumped past where the sound ends

    /// <summary>"Skip silence": the level (dBFS) its silence was measured at; null before it's measured.</summary>
    internal int? MeasuredLevel { get; set; }

    // The later start and the earlier end of the two trims.
    private void ApplyTrims()
    {
        var start = _silenceTrim.Start > _spikeTrim.Start ? _silenceTrim.Start : _spikeTrim.Start;
        TimeSpan? end = (_silenceTrim.End, _spikeTrim.End) switch
        {
            ({ } a, { } b) => a < b ? a : b,
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => null,
        };
        SoundStart = start;
        // Measured again (the volume changed) after a jump past the end: it still plays on to the end of the file.
        Interlocked.Exchange(ref _endTicks, end is { } e && !_playsToFileEnd ? e.Ticks : -1);
        if (start > TimeSpan.Zero && Position < start)
        {
            Seek(start);
        }
    }

    public TimeSpan Duration { get; }

    /// <summary>How much is left to play: to where the sound ends ("Skip silence"), otherwise to the end of the song.</summary>
    public TimeSpan Remaining
    {
        get
        {
            var end = Interlocked.Read(ref _endTicks);
            var left = (end >= 0 ? TimeSpan.FromTicks(end) : Duration) - Position;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>The equalizer to play the song through (none: as it is). Set before playback starts.</summary>
    public Equalizer? Equalizer
    {
        set
        {
            lock (_gate)
            {
                _equalizer = value is null ? null : new EqualizerFilter(value);
            }
        }
    }

    public float Volume
    {
        get => Volatile.Read(ref _volume);
        set => Volatile.Write(ref _volume, value);
    }

    /// <summary>Volume normalization; a change fades in over about a second and a half.</summary>
    public float Gain
    {
        get => Volatile.Read(ref _targetGain);
        set => Volatile.Write(ref _targetGain, value);
    }

    /// <summary>Sets the gain without a fade (before playback starts).</summary>
    public void SetGainNow(float gain)
    {
        lock (_gate)
        {
            _targetGain = gain;
            _gain = gain;
            _fadeTarget = gain;
            _fadeStep = 0;
            _limit = 1f;
        }
    }

    public TimeSpan Position
    {
        get
        {
            var pending = Interlocked.Read(ref _pendingSeekTicks);
            if (pending >= 0)
            {
                return TimeSpan.FromTicks(pending);
            }

            lock (_gate)
            {
                return _disposed ? TimeSpan.Zero : _start + _stream.CurrentTime;
            }
        }
    }

    /// <summary>
    /// Opens a decoder for the file. AudioFileReader handles WAV/AIFF itself and everything else
    /// (MP3, AAC/M4A, WMA, FLAC) through Media Foundation; MediaFoundationReader is a second chance.
    /// </summary>
    public static TrackSampleSource Open(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("The file no longer exists.", path);
        }

        WaveStream stream;
        try
        {
            stream = new AudioFileReader(path);
        }
        catch (Exception first) when (first is not (FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException))
        {
            try
            {
                stream = new MediaFoundationReader(path);
            }
            catch
            {
                ExceptionDispatchInfo.Throw(first);
                throw;
            }
        }

        try
        {
            // Windows' decoder only estimates a variable-bitrate MP3's length (seconds off, so the position bar never
            // reached the end): its own header or frames tell it.
            return new TrackSampleSource(path, stream, IsMpeg(path) ? Mp3Length(path) : null);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static bool IsMpeg(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".mp2";

    private static TimeSpan? Mp3Length(string path)
    {
        try
        {
            return Library.MpegLength.CheckFile(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Requests a seek; it is applied by the audio thread before its next read.</summary>
    public void Seek(TimeSpan position)
    {
        var ticks = Math.Max(0, position.Ticks);
        if (Duration > TimeSpan.Zero)
        {
            ticks = Math.Min(ticks, Duration.Ticks);
        }

        var end = Interlocked.Read(ref _endTicks);
        if (end >= 0 && ticks >= end)
        {
            Interlocked.Exchange(ref _endTicks, -1); // into the silence at the end: plays on to the end of the file
            _playsToFileEnd = true;
        }

        Interlocked.Exchange(ref _pendingSeekTicks, ticks);
    }

    public int Read(Span<float> buffer)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return 0;
            }

            // The seek stays pending (and is the position shown) until it's done.
            var seek = Interlocked.Read(ref _pendingSeekTicks);
            if (seek >= 0)
            {
                SeekNow(TimeSpan.FromTicks(seek));
                _equalizer?.Reset();
                Interlocked.CompareExchange(ref _pendingSeekTicks, -1, seek);
            }

            var end = Interlocked.Read(ref _endTicks);
            if (end >= 0)
            {
                // "Skip silence": the song ends where its sound ends.
                var channels = Math.Max(1, WaveFormat.Channels);
                var left = (TimeSpan.FromTicks(end) - (_start + _stream.CurrentTime)).TotalSeconds;
                var allowed = left <= 0 ? 0 : (long)(left * WaveFormat.SampleRate) * channels;
                if (allowed < buffer.Length)
                {
                    buffer = buffer[..(int)allowed];
                }

                if (buffer.IsEmpty)
                {
                    return 0;
                }
            }

            var read = _samples.Read(buffer);
            _equalizer?.Process(buffer[..read], WaveFormat.SampleRate, Math.Max(1, WaveFormat.Channels));
            var volume = Volume;
            var target = Gain;
            if (target == 1f && _gain == 1f && _limit == 1f && _equalizer?.IsActive != true) // an equalizer boost needs the limiter
            {
                if (volume < 0.9999f)
                {
                    var samples = buffer[..read];
                    for (var i = 0; i < samples.Length; i++)
                    {
                        samples[i] *= volume;
                    }
                }

                return read;
            }

            ApplyGain(buffer[..read], target, volume);
            return read;
        }
    }

    // Audio thread, under the lock. Windows' decoder jumps in an MP3 by an estimate from its bitrate, seconds off in
    // some files (the position then runs ahead of the sound), so an MP3 is decoded afresh from the frame that holds
    // the time instead.
    private void SeekNow(TimeSpan target)
    {
        if ((target > TimeSpan.Zero || _view is not null) && IsMpeg(_path) && SeekExactly(target))
        {
            return;
        }

        _stream.CurrentTime = target >= _start ? target - _start : TimeSpan.Zero;
    }

    private bool SeekExactly(TimeSpan target)
    {
        if (!_indexed)
        {
            _indexed = true;
            try
            {
                _frames = MpegLength.IndexFile(_path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"Couldn't read the frames of '{_path}': {ex.Message}");
            }
        }

        if (_frames is not { } frames || frames.SampleRate != WaveFormat.SampleRate)
        {
            return false;
        }

        var sample = (long)Math.Round(target.TotalSeconds * frames.SampleRate);
        var frame = (int)Math.Min(sample / frames.SamplesPerFrame, frames.Positions.Length - 1);

        // A couple of frames early: a frame can use bytes of the ones before it, so the first one decoded may be
        // garbled; that sound is skipped. Windows may not recognise a very short piece, so further back if need be.
        foreach (var back in (int[])[2, 50, 500])
        {
            var from = Math.Max(0, frame - back);
            if (OpenAt(frames, from))
            {
                Skip(sample - (long)from * frames.SamplesPerFrame);
                return true;
            }

            if (from == 0)
            {
                break;
            }
        }

        return false;
    }

    // Decodes the file from one of its frames on.
    private bool OpenAt(MpegLength.Frames frames, int index)
    {
        FileView? view = null;
        WaveStream? reader = null;
        try
        {
            view = new FileView(_path, frames.Positions[index], frames.End);
            reader = new StreamMediaFoundationReader(view);
            var samples = reader.ToSampleProvider();
            if (samples.WaveFormat.SampleRate != WaveFormat.SampleRate || samples.WaveFormat.Channels != WaveFormat.Channels)
            {
                throw new InvalidDataException($"The sound changed format ({samples.WaveFormat}).");
            }

            _stream.Dispose();
            _view?.Dispose();
            (_stream, _samples, _view) = (reader, samples, view);
            _start = TimeSpan.FromSeconds((double)index * frames.SamplesPerFrame / frames.SampleRate);
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn($"Couldn't decode '{_path}' from frame {index}: {ex.Message}");
            reader?.Dispose();
            view?.Dispose();
            return false;
        }
    }

    // Reads and drops this many samples (per channel); the position then counts from where that ends.
    private void Skip(long samples)
    {
        var channels = Math.Max(1, WaveFormat.Channels);
        var buffer = new float[4096 * channels];
        for (var left = samples * channels; left > 0;)
        {
            var read = _samples.Read(buffer.AsSpan(0, (int)Math.Min(buffer.Length, left)));
            if (read <= 0)
            {
                break;
            }

            left -= read;
        }

        _start += TimeSpan.FromSeconds((double)samples / WaveFormat.SampleRate) - _stream.CurrentTime;
    }

    // Gain (fading toward the target), then a limiter with instant attack and a ~150 ms release, then the volume.
    private void ApplyGain(Span<float> samples, float target, float volume)
    {
        var format = _samples.WaveFormat;
        var channels = Math.Max(1, format.Channels);
        var rate = Math.Max(8000, format.SampleRate);
        if (target != _fadeTarget)
        {
            // A new target: fade to it in a straight line over 1.5 seconds.
            _fadeTarget = target;
            _fadeStep = (target - _gain) / (rate * 1.5f);
        }

        var release = 1f - MathF.Exp(-1f / (0.15f * rate));
        for (var i = 0; i + channels <= samples.Length; i += channels)
        {
            if (_gain != target)
            {
                _gain += _fadeStep;
                if (_fadeStep == 0 || (_fadeStep > 0 && _gain > target) || (_fadeStep < 0 && _gain < target))
                {
                    _gain = target;
                }
            }

            var peak = 0f;
            for (var c = 0; c < channels; c++)
            {
                peak = Math.Max(peak, Math.Abs(samples[i + c]));
            }

            var level = peak * _gain;
            if (level * _limit > Ceiling)
            {
                _limit = Ceiling / level;
            }
            else if (_limit < 1f)
            {
                _limit = Math.Min(1f, _limit + (1f - _limit) * release);
            }

            var factor = _gain * _limit * volume;
            for (var c = 0; c < channels; c++)
            {
                samples[i + c] *= factor;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stream.Dispose();
            _view?.Dispose();
        }
    }
}

/// <summary>A part of a file, read on its own (shared, so the file can still be renamed, tagged or deleted).</summary>
internal sealed class FileView(string path, long start, long end) : Stream
{
    private readonly FileStream _file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
    private long _position;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => end - start;

    public override long Position
    {
        get => _position;
        set => _position = Math.Clamp(value, 0, Length);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var count = (int)Math.Min(buffer.Length, Length - _position);
        if (count <= 0)
        {
            return 0;
        }

        _file.Position = start + _position;
        var read = _file.Read(buffer[..count]);
        _position += read;
        return read;
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => Length + offset,
    };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _file.Dispose();
        }

        base.Dispose(disposing);
    }
}
