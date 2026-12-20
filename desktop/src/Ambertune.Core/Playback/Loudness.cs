using NAudio.Wave;

namespace Ambertune.Core.Playback;

/// <summary>How loud a song is: integrated loudness (LUFS, ITU-R BS.1770 / EBU R128) and its highest sample (0..1+).</summary>
public sealed record LoudnessInfo(double Lufs, double Peak);

/// <summary>
/// Volume normalization: songs are played louder or quieter so they all sound about as loud as each other (like
/// "Normalize volume" in streaming apps). The target is -14 LUFS, the level most streaming services use.
/// </summary>
public static class Loudness
{
    /// <summary>The loudness every song is brought to.</summary>
    public const double TargetLufs = -14;

    /// <summary>ReplayGain 2.0's reference loudness: a track gain of 0 dB means -18 LUFS.</summary>
    public const double ReplayGainReference = -18;

    private const double MaxBoostDb = 12;
    private const double MaxCutDb = -15;

    /// <summary>The gain (a factor, 1 = unchanged) that brings a song of <paramref name="lufs"/> to the target.</summary>
    public static float GainFor(double? lufs)
    {
        // Unknown, or not measurable (silence, a damaged file): play it as recorded.
        if (lufs is not { } value || double.IsNaN(value) || double.IsInfinity(value) || value <= -70)
        {
            return 1f;
        }

        var db = Math.Clamp(TargetLufs - value, MaxCutDb, MaxBoostDb);
        return (float)Math.Pow(10, db / 20);
    }

    /// <summary>Loudness from a ReplayGain track gain (dB): the gain brings the song to -18 LUFS.</summary>
    public static double FromReplayGain(double trackGainDb) => ReplayGainReference - trackGainDb;

    /// <summary>The ReplayGain track gain (dB) for a song of <paramref name="lufs"/>.</summary>
    public static double ToReplayGain(double lufs) => ReplayGainReference - lufs;
}

/// <summary>
/// Measures integrated loudness as ITU-R BS.1770-4 defines it: K-weighting, 400 ms blocks overlapping by 75%, an
/// absolute gate at -70 LUFS and a relative gate 10 LU below the ungated level. Feed it samples, then read
/// <see cref="Result"/>. Not thread-safe.
/// </summary>
public sealed class LoudnessMeter
{
    private readonly int _channels;
    private readonly double[] _weights;
    private readonly Biquad[] _shelf;
    private readonly Biquad[] _highPass;
    private readonly int _framesPerStep;
    private readonly List<double> _steps = []; // weighted mean square of each 100 ms step
    private double _stepEnergy;
    private int _stepFrames;
    private double _peak;

    public LoudnessMeter(int sampleRate, int channels)
    {
        _channels = channels;
        _framesPerStep = Math.Max(1, sampleRate / 10);
        _weights = ChannelWeights(channels);
        _shelf = new Biquad[channels];
        _highPass = new Biquad[channels];
        for (var c = 0; c < channels; c++)
        {
            _shelf[c] = Biquad.KWeightingShelf(sampleRate);
            _highPass[c] = Biquad.KWeightingHighPass(sampleRate);
        }
    }

    /// <summary>Adds interleaved samples (full scale = 1.0).</summary>
    public void Add(ReadOnlySpan<float> samples)
    {
        for (var i = 0; i + _channels <= samples.Length; i += _channels)
        {
            double energy = 0;
            for (var c = 0; c < _channels; c++)
            {
                double sample = samples[i + c];
                var magnitude = Math.Abs(sample);
                if (magnitude > _peak)
                {
                    _peak = magnitude;
                }

                if (_weights[c] == 0)
                {
                    continue;
                }

                var filtered = _highPass[c].Process(_shelf[c].Process(sample));
                energy += _weights[c] * filtered * filtered;
            }

            _stepEnergy += energy;
            if (++_stepFrames == _framesPerStep)
            {
                _steps.Add(_stepEnergy / _framesPerStep);
                _stepEnergy = 0;
                _stepFrames = 0;
            }
        }
    }

    /// <summary>The loudness so far, or null for silence or less than 400 ms of sound.</summary>
    public LoudnessInfo? Result
    {
        get
        {
            if (_steps.Count < 4)
            {
                return null;
            }

            // Each 400 ms block is four consecutive 100 ms steps (so blocks overlap by 75%).
            var blocks = new double[_steps.Count - 3];
            for (var i = 0; i < blocks.Length; i++)
            {
                blocks[i] = (_steps[i] + _steps[i + 1] + _steps[i + 2] + _steps[i + 3]) / 4;
            }

            var absolute = blocks.Where(z => Lufs(z) > -70).ToList();
            if (absolute.Count == 0)
            {
                return null;
            }

            var relativeGate = Lufs(absolute.Average()) - 10;
            var gated = absolute.Where(z => Lufs(z) > relativeGate).ToList();
            return gated.Count == 0 ? null : new LoudnessInfo(Math.Round(Lufs(gated.Average()), 2), Math.Round(_peak, 4));
        }
    }

    private static double Lufs(double meanSquare) => meanSquare <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(meanSquare);

    // Front channels count once, surrounds 1.41 times (+1.5 dB); the low-frequency channel not at all.
    private static double[] ChannelWeights(int channels)
    {
        var weights = Enumerable.Repeat(1.0, channels).ToArray();
        if (channels is 6 or 8)
        {
            weights[3] = 0; // LFE (Windows' order: L R C LFE ...)
            for (var c = 4; c < channels; c++)
            {
                weights[c] = 1.41;
            }
        }
        else if (channels == 5)
        {
            weights[3] = weights[4] = 1.41;
        }

        return weights;
    }

    // One second-order filter section (direct form I).
    private struct Biquad
    {
        private double _b0, _b1, _b2, _a1, _a2;
        private double _x1, _x2, _y1, _y2;

        public double Process(double x)
        {
            var y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1;
            _x1 = x;
            _y2 = _y1;
            _y1 = y;
            return y;
        }

        // The K-weighting filters for any sample rate (BS.1770's 48 kHz coefficients, re-derived for the rate).
        public static Biquad KWeightingShelf(int rate)
        {
            const double f0 = 1681.974450955533, gain = 3.999843853973347, q = 0.7071752369554196;
            var k = Math.Tan(Math.PI * f0 / rate);
            var vh = Math.Pow(10, gain / 20);
            var vb = Math.Pow(vh, 0.4996667741545416);
            var a0 = 1 + k / q + k * k;
            return new Biquad
            {
                _b0 = (vh + vb * k / q + k * k) / a0,
                _b1 = 2 * (k * k - vh) / a0,
                _b2 = (vh - vb * k / q + k * k) / a0,
                _a1 = 2 * (k * k - 1) / a0,
                _a2 = (1 - k / q + k * k) / a0,
            };
        }

        public static Biquad KWeightingHighPass(int rate)
        {
            const double f0 = 38.13547087602444, q = 0.5003270373238773;
            var k = Math.Tan(Math.PI * f0 / rate);
            var a0 = 1 + k / q + k * k;
            return new Biquad
            {
                _b0 = 1,
                _b1 = -2,
                _b2 = 1,
                _a1 = 2 * (k * k - 1) / a0,
                _a2 = (1 - k / q + k * k) / a0,
            };
        }
    }
}

/// <summary>Passes samples through unchanged while measuring their loudness (used while converting).</summary>
public sealed class MeasuringSampleProvider(ISampleProvider source) : ISampleProvider
{
    private readonly LoudnessMeter _meter = new(source.WaveFormat.SampleRate, source.WaveFormat.Channels);

    public WaveFormat WaveFormat => source.WaveFormat;

    public LoudnessInfo? Result => _meter.Result;

    public int Read(Span<float> buffer)
    {
        var read = source.Read(buffer);
        _meter.Add(buffer[..read]);
        return read;
    }
}
