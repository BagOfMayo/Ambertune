using NAudio.Dsp;

namespace Ambertune.Core.Playback;

/// <summary>
/// How a song is played: the equalizer (on or off, and the ten bands in dB) and mono (both ears hear everything, for
/// songs with instruments only on the left or the right). The settings for every song, or one song's own.
/// </summary>
public sealed record SoundSettings(bool EqualizerOn, IReadOnlyList<double> Gains, bool Mono)
{
    /// <summary>Off, flat, stereo.</summary>
    public static SoundSettings Default { get; } = new(false, new double[10], false);

    /// <summary>The same settings (gains compared by value).</summary>
    public bool Matches(SoundSettings other) =>
        EqualizerOn == other.EqualizerOn && Mono == other.Mono
        && Enumerable.Range(0, 10).All(i => Gain(i) == other.Gain(i));

    /// <summary>A band's gain (0 for a band the list doesn't have).</summary>
    public double Gain(int band) => band < Gains.Count ? Equalizer.Clamp(Gains[band]) : 0;

    /// <summary>"Rock", "Rock · mono", "Mono", "Off".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (EqualizerOn)
        {
            parts.Add(EqualizerPresets.NameOf(Enumerable.Range(0, 10).Select(Gain).ToList()));
        }

        if (Mono)
        {
            parts.Add(parts.Count == 0 ? "Mono" : "mono");
        }

        return parts.Count == 0 ? "Off" : string.Join(" · ", parts);
    }
}

/// <summary>
/// The 10-band graphic equalizer, and mono: on or off, and each band's boost or cut in dB (−12 to +12). Changes apply
/// to the song that's playing at once. Shared by every song the player opens; thread-safe (the audio thread reads it).
/// </summary>
public sealed class Equalizer
{
    /// <summary>The bands' centre frequencies, in Hz (an octave apart).</summary>
    public static readonly IReadOnlyList<int> Frequencies = [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

    public const double MaxGain = 12;

    private readonly object _gate = new();
    private readonly double[] _gains = new double[10];
    private bool _enabled;
    private bool _mono;
    private int _version;

    /// <summary>Raised (on the thread that made the change) after the settings changed.</summary>
    public event EventHandler? Changed;

    public bool Enabled
    {
        get
        {
            lock (_gate)
            {
                return _enabled;
            }
        }
        set
        {
            lock (_gate)
            {
                if (_enabled == value)
                {
                    return;
                }

                _enabled = value;
                _version++;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Both ears hear everything: left and right are mixed (whether the equalizer is on or not).</summary>
    public bool Mono
    {
        get
        {
            lock (_gate)
            {
                return _mono;
            }
        }
        set
        {
            lock (_gate)
            {
                if (_mono == value)
                {
                    return;
                }

                _mono = value;
                _version++;
            }

            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Everything at once: on/off, the bands and mono.</summary>
    public SoundSettings Settings
    {
        get
        {
            lock (_gate)
            {
                return new SoundSettings(_enabled, (double[])_gains.Clone(), _mono);
            }
        }
    }

    /// <summary>Takes all of <paramref name="settings"/> at once (one change for the song that's playing).</summary>
    public void Apply(SoundSettings settings) => Change(() =>
    {
        _enabled = settings.EqualizerOn;
        _mono = settings.Mono;
        for (var i = 0; i < _gains.Length; i++)
        {
            _gains[i] = settings.Gain(i);
        }
    });

    /// <summary>Each band's gain in dB, lowest band first.</summary>
    public double[] Gains
    {
        get
        {
            lock (_gate)
            {
                return (double[])_gains.Clone();
            }
        }
    }

    /// <summary>Changes counted, so a playing song knows when to work out its filters again.</summary>
    internal int Version => Volatile.Read(ref _version);

    public void SetGain(int band, double gain) => Change(() => _gains[band] = Clamp(gain));

    /// <summary>Sets every band (missing values are 0 dB; extra ones are ignored).</summary>
    public void SetGains(IReadOnlyList<double>? gains) => Change(() =>
    {
        for (var i = 0; i < _gains.Length; i++)
        {
            _gains[i] = gains is not null && i < gains.Count ? Clamp(gains[i]) : 0;
        }
    });

    /// <summary>Active: on, with at least one band boosted or cut; and whether to play in mono.</summary>
    internal (bool Active, double[] Gains, bool Mono) Snapshot()
    {
        lock (_gate)
        {
            return (_enabled && _gains.Any(g => g != 0), (double[])_gains.Clone(), _mono);
        }
    }

    internal static double Clamp(double gain) => double.IsFinite(gain) ? Math.Round(Math.Clamp(gain, -MaxGain, MaxGain), 1) : 0;

    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            _version++;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Ready-made equalizer settings.</summary>
public static class EqualizerPresets
{
    public const string Custom = "Custom";

    /// <summary>Name and the ten gains (dB), "Flat" first.</summary>
    public static readonly IReadOnlyList<(string Name, double[] Gains)> All =
    [
        ("Flat", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
        ("Bass boost", [6, 5, 4, 2, 0, 0, 0, 0, 0, 0]),
        ("Bass reduce", [-6, -5, -4, -2, 0, 0, 0, 0, 0, 0]),
        ("Treble boost", [0, 0, 0, 0, 0, 1, 2, 4, 5, 6]),
        ("Treble reduce", [0, 0, 0, 0, 0, -1, -2, -4, -5, -6]),
        ("Rock", [5, 4, 2, 0, -1, -1, 1, 3, 4, 5]),
        ("Pop", [-1, 1, 3, 4, 3, 1, 0, -1, -1, -1]),
        ("Jazz", [3, 2, 1, 2, -1, -1, 0, 1, 2, 3]),
        ("Classical", [4, 3, 2, 1, 0, 0, 0, 1, 2, 3]),
        ("Electronic", [5, 4, 1, 0, -2, 1, 0, 1, 4, 5]),
        ("Hip-hop", [5, 4, 2, 3, -1, -1, 1, -1, 2, 3]),
        ("Vocal", [-2, -2, -1, 1, 3, 4, 3, 1, 0, -1]),
        ("Acoustic", [4, 3, 2, 1, 1, 1, 2, 2, 3, 2]),
        ("Loudness", [5, 4, 1, 0, -1, 0, -1, 1, 4, 5]),
        ("Small speakers", [5, 4, 3, 2, 1, 0, -1, -2, -2, -3]),
    ];

    /// <summary>The preset these gains are, or "Custom".</summary>
    public static string NameOf(IReadOnlyList<double> gains) =>
        All.FirstOrDefault(p => p.Gains.Length == gains.Count && p.Gains.Select((g, i) => Math.Abs(g - gains[i]) < 0.05).All(same => same)).Name
        ?? Custom;
}

/// <summary>
/// The equalizer at work on one song: a peaking filter per band and channel (an octave wide), worked out again when the
/// settings change. A boost first lowers the whole sound by half the largest boost, so the limiter has less to do.
/// Then mono, when on: every channel gets the average of all of them. Audio thread only.
/// </summary>
internal sealed class EqualizerFilter(Equalizer settings)
{
    private const float BandQ = 1.41f; // about an octave between the -3 dB points

    private BiQuadFilter[][]? _filters; // [channel][band]
    private int _version = -1;
    private int _rate;
    private int _channels;
    private float _preamp = 1f;
    private bool _mono;

    /// <summary>True when the equalizer's bands change the sound (it's on and not flat), so a boost may need the limiter.</summary>
    public bool IsActive => _filters is not null;

    public void Process(Span<float> samples, int sampleRate, int channels)
    {
        var version = settings.Version;
        if (version != _version || sampleRate != _rate || channels != _channels)
        {
            Build(sampleRate, channels);
            _version = version;
        }

        if (_filters is { } filters)
        {
            for (var i = 0; i + channels <= samples.Length; i += channels)
            {
                for (var c = 0; c < channels; c++)
                {
                    var value = samples[i + c] * _preamp;
                    foreach (var filter in filters[c])
                    {
                        value = filter.Transform(value);
                    }

                    samples[i + c] = value;
                }
            }
        }

        if (_mono && channels > 1)
        {
            for (var i = 0; i + channels <= samples.Length; i += channels)
            {
                var sum = 0f;
                for (var c = 0; c < channels; c++)
                {
                    sum += samples[i + c];
                }

                var average = sum / channels;
                for (var c = 0; c < channels; c++)
                {
                    samples[i + c] = average;
                }
            }
        }
    }

    /// <summary>Forgets the sound so far (after a jump, so the filters don't ring with the old place's sound).</summary>
    public void Reset()
    {
        _filters = null;
        _version = -1;
    }

    private void Build(int sampleRate, int channels)
    {
        var sameFormat = sampleRate == _rate && channels == _channels;
        _rate = sampleRate;
        _channels = channels;
        var (active, gains, mono) = settings.Snapshot();
        _mono = mono;
        if (!active || sampleRate <= 0 || channels <= 0)
        {
            _filters = null;
            return;
        }

        // Every band below the top of what the sample rate can hold (one at 0 dB lets the sound through as it is).
        var bands = Equalizer.Frequencies.Select((frequency, band) => (frequency, band)).Where(b => b.frequency < sampleRate * 0.45).ToList();
        _preamp = (float)Math.Pow(10, -Math.Max(0, gains.Max()) / 2 / 20);
        if (_filters is not null && sameFormat)
        {
            // A change while playing: new settings for the same filters, so the sound goes on without a click.
            foreach (var row in _filters)
            {
                for (var i = 0; i < bands.Count; i++)
                {
                    row[i].SetPeakingEq(sampleRate, bands[i].frequency, BandQ, (float)gains[bands[i].band]);
                }
            }

            return;
        }

        _filters = Enumerable.Range(0, channels)
            .Select(_ => bands.Select(b => BiQuadFilter.PeakingEQ(sampleRate, b.frequency, BandQ, (float)gains[b.band])).ToArray())
            .ToArray();
    }
}
