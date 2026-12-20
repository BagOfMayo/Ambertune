using System.Globalization;
using NAudio.Wave;

namespace Ambertune.Core.Playback;

/// <summary>
/// How quiet counts as silence for "Skip silence between songs", in dB below the loudest a file can be (dBFS):
/// -60 at first; the user can set -90 (only true silence) to -20 (quiet parts count too).
/// </summary>
public static class SilenceLevel
{
    public const int Default = -60;

    public const int Lowest = -90;

    public const int Highest = -20;

    /// <summary>A typed level: "-60", "-60 dB", or "60" (meant as -60). Null when it isn't a number from -90 to -20.</summary>
    public static int? Parse(string? text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.EndsWith("dB", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^2].TrimEnd();
        }

        trimmed = trimmed.Replace('−', '-'); // a typographic minus
        if (!int.TryParse(trimmed, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var level))
        {
            return null;
        }

        level = -Math.Abs(level); // levels are always below full scale
        return level is >= Lowest and <= Highest ? level : null;
    }

    /// <summary>The sample value (0..1) of that level: -60 dB is 0.001.</summary>
    public static float Amplitude(int decibels) => (float)Math.Pow(10, decibels / 20.0);

    /// <summary>
    /// However low the volume, sound in a file louder than this (dBFS) is always played: it's
    /// music, not a fade.
    /// </summary>
    public const int VolumeCeiling = -15;

    /// <summary>
    /// The level in the file that comes out of the speakers at <paramref name="level"/> once the song is turned down
    /// by Ambertune's volume (0..1, as samples are scaled), the song's own gain (evened-out loudness, its sound
    /// settings) and Windows (<paramref name="windowsDb"/>, 0 or less). At full volume it's the level itself; at
    /// half volume (-6 dB) a -60 level is -54 in the file. Never above <see cref="VolumeCeiling"/>. With the volume at 0
    /// (or muted) there's nothing to go by, and the level is kept.
    /// </summary>
    public static int Heard(int level, float volume, float gain, double windowsDb)
    {
        if (volume <= 0 || gain <= 0)
        {
            return level;
        }

        var inFile = Math.Round(level - TurnedDown(volume, gain, windowsDb));
        return (int)Math.Clamp(inFile, -150, Math.Max(level, VolumeCeiling));
    }

    /// <summary>How far the sound is turned down on its way to the speakers, in dB (0 or less; volume and gain above 0).</summary>
    public static double TurnedDown(float volume, float gain, double windowsDb) =>
        20 * Math.Log10(volume) + 20 * Math.Log10(gain) + Math.Min(0, double.IsFinite(windowsDb) ? windowsDb : 0);

    /// <summary>
    /// The highest level that still means something at this volume (0..1, above 0) and Windows' volume: every level
    /// above it reaches <see cref="VolumeCeiling"/> in the file and skips the same. -52 when turned down by 37 dB.
    /// </summary>
    public static int SameAbove(float volume, double windowsDb) =>
        (int)Math.Round(VolumeCeiling + TurnedDown(volume, 1f, windowsDb));

    /// <summary>
    /// The loudest sample (0..1) of the preview volume button's sound. Not counting the volume, it sounds exactly as
    /// loud as <paramref name="level"/> is at full volume whatever Ambertune's volume is (it doesn't go through it) and
    /// louder by as much as Windows turns it down (up to full scale: <see cref="PreviewReaches"/>). Counting the volume,
    /// it's the loudest sound that's skipped, played as it will play: through Ambertune's volume (0..1) and Windows.
    /// </summary>
    public static float PreviewPeak(int level, bool followsVolume, float volume, double windowsDb)
    {
        if (followsVolume)
        {
            var played = Math.Clamp(volume, 0f, 1f);
            return Amplitude(Heard(level, played, 1f, windowsDb)) * played;
        }

        var makeUp = Math.Pow(10, -Math.Min(0, double.IsFinite(windowsDb) ? windowsDb : 0) / 20);
        return (float)Math.Min(1, Amplitude(level) * makeUp);
    }

    /// <summary>
    /// How loud the preview volume button's sound reaches the speakers, not counting the volume: the level, unless
    /// Windows is turned down further than that (it can't be made up past full scale).
    /// </summary>
    public static int PreviewReaches(int level, double windowsDb) =>
        (int)Math.Round(Math.Min(level, Math.Min(0, double.IsFinite(windowsDb) ? windowsDb : 0)));
}

/// <summary>
/// Plays a short sound at a silence level, so the user can hear what that level sounds like at their volume: what they
/// can't hear is silence to them.
/// </summary>
public static class LevelPreview
{
    private static WaveOut? _output;

    /// <summary>
    /// Plays 2 seconds of <see cref="PreviewSound"/> (a soft chord) whose loudest sample is <paramref name="peak"/>
    /// (0..1; <see cref="SilenceLevel.PreviewPeak"/>). Stops one still playing.
    /// </summary>
    public static void Play(float peak)
    {
        Stop();
        var output = new WaveOut { DeviceNumber = -1 };
        try
        {
            output.Init(new PreviewSound(Math.Clamp(peak, 0f, 1f)));
            output.PlaybackStopped += (_, _) =>
            {
                output.Dispose();
                Interlocked.CompareExchange(ref _output, null, output);
            };
            _output = output;
            output.Play();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            output.Dispose();
            Log.Warn("Couldn't play the silence level's sound.", ex);
        }
    }

    public static void Stop()
    {
        var output = Interlocked.Exchange(ref _output, null);
        output?.Stop();
    }
}

/// <summary>
/// Two seconds of a soft A major chord (A4, C#5, E5 with a little of their octaves) whose loudest sample is
/// <paramref name="peak"/>, faded in and out (no clicks). Silence is found by the loudest sample. A steady 1 kHz tone
/// at that peak sounded far louder than the music it skipped (its average is only 3 dB under its peak, and 1 kHz is
/// where hearing is sharpest); pink noise, 12 dB under, could hardly be heard. A chord is about 8 dB under its peak,
/// in between, like much music.
/// </summary>
internal sealed class PreviewSound : ISampleProvider
{
    private const int Rate = 44100;
    private const int Length = Rate * 2;
    private const int Fade = Rate / 10; // 100 ms: soft, like a held chord
    private static readonly double[] Notes = [440.0, 554.37, 659.26];
    private static readonly double[] Phases = [0, 2.1, 4.2]; // spread, so the notes don't all peak together
    private readonly float[] _sound;
    private int _frame;

    public PreviewSound(float peak) => _sound = Chord(peak);

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

    public int Read(Span<float> buffer)
    {
        var written = 0;
        while (written + 1 < buffer.Length && _frame < Length)
        {
            var sample = _sound[_frame++];
            buffer[written++] = sample;
            buffer[written++] = sample;
        }

        return written;
    }

    // The chord, faded, then scaled so its loudest sample is the peak.
    private static float[] Chord(float peak)
    {
        var sound = new float[Length];
        var loudest = 0.0;
        var raw = new double[Length];
        for (var i = 0; i < Length; i++)
        {
            var t = (double)i / Rate;
            var value = 0.0;
            for (var n = 0; n < Notes.Length; n++)
            {
                value += Math.Sin(2 * Math.PI * Notes[n] * t + Phases[n]) + 0.3 * Math.Sin(4 * Math.PI * Notes[n] * t + Phases[n]);
            }

            raw[i] = value * Math.Min(1.0, Math.Min(i, Length - 1 - i) / (double)Fade);
            loudest = Math.Max(loudest, Math.Abs(raw[i]));
        }

        var scale = loudest > 0 ? peak / loudest : 0;
        for (var i = 0; i < Length; i++)
        {
            sound[i] = (float)(raw[i] * scale);
        }

        return sound;
    }
}
