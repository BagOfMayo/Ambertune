using System.Collections.Concurrent;

namespace Ambertune.Core.Playback;

/// <summary>
/// "Skip loud clicks at the start and end": finds a short, loud burst (a click, a pop, a split second of noise left over
/// from a recording or a rip) right at a song's start or end, much louder than the music next to it. The song then plays
/// from just after the burst, or ends just before it. Only the first and last 3 seconds are decoded; answers are kept.
/// </summary>
/// <remarks>
/// A burst counts when: it begins within the first (last) 1.5 seconds of sound; it lasts at most 150 ms; it peaks near
/// full scale (above -6 dBFS); it's at least 15 dB louder (RMS, in 10 ms steps) than the median of the next (previous)
/// 1.5 seconds; nothing in those 1.5 seconds comes within 6 dB of it; and the 200 ms right after (before) it stay no more
/// than 6 dB above that median. So a song that starts with a loud chord or drum hit (about 10 dB above what follows) and one that ends on a hit fading out are left alone.
/// </remarks>
public static class SpikeFinder
{
    private const double Step = 0.01; // 10 ms windows
    private const int Look = 300; // 3 seconds of windows
    private const int MaxStartWindow = 150; // the burst begins in the first 1.5 s of sound
    private const int MaxBurst = 15; // 150 ms
    private const int Context = 150; // 1.5 s of music to compare with
    private const int Settle = 20; // 200 ms right next to the burst
    private const double Louder = 15; // dB above the music's median
    private const double Headroom = 6; // dB above anything else near it
    private const double MinPeakDb = -6; // dBFS
    private const double SilenceDb = -60; // windows quieter than this are silence
    private const int LeadIn = 5; // 50 ms kept before the music after a burst (and after the music before one)

    private const int CacheLimit = 500;
    private static readonly ConcurrentDictionary<string, (long Size, DateTime Modified, SilenceTrim Trim)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where the song should start and end to leave out a loud burst at either end (<see cref="SilenceTrim.None"/> when there's none).</summary>
    public static SilenceTrim Find(string path)
    {
        var file = new FileInfo(path);
        if (Cache.TryGetValue(path, out var known) && file.Exists && known.Size == file.Length && known.Modified == file.LastWriteTimeUtc)
        {
            return known.Trim;
        }

        SilenceTrim trim;
        using (var source = TrackSampleSource.Open(path))
        {
            trim = Find(source);
        }

        if (Cache.Count >= CacheLimit)
        {
            Cache.Clear();
        }

        Cache[path] = (file.Length, file.LastWriteTimeUtc, trim);
        return trim;
    }

    internal static SilenceTrim Find(TrackSampleSource source)
    {
        var start = TimeSpan.Zero;
        TimeSpan? end = null;

        source.Seek(TimeSpan.Zero);
        var (headRms, headPeak) = Windows(source, Look);
        if (StartBurstEnd(headRms, headPeak) is { } after)
        {
            start = TimeSpan.FromSeconds(after * Step);
        }

        var duration = source.Duration;
        if (duration > TimeSpan.FromSeconds(Look * Step * 2))
        {
            var from = duration - TimeSpan.FromSeconds(Look * Step);
            source.Seek(from);
            var (tailRms, tailPeak) = Windows(source, Look);
            Array.Reverse(tailRms);
            Array.Reverse(tailPeak);
            if (StartBurstEnd(tailRms, tailPeak) is { } before)
            {
                end = from + TimeSpan.FromSeconds((tailRms.Length - before) * Step);
            }
        }

        source.Seek(TimeSpan.Zero);
        return start == TimeSpan.Zero && end is null ? SilenceTrim.None : new SilenceTrim(start, end);
    }

    /// <summary>
    /// Reading forward through <paramref name="rms"/> (a song's start, or its end reversed): the window to begin playing
    /// at, past a loud burst at the start, or null when there's none.
    /// </summary>
    internal static int? StartBurstEnd(double[] rms, double[] peak)
    {
        var first = Array.FindIndex(rms, db => db > SilenceDb);
        if (first < 0 || first > MaxStartWindow)
        {
            return null;
        }

        for (var after = first + 1; after <= first + MaxBurst && after < rms.Length; after++)
        {
            // The music right after the burst (the next 1.5 s, silence left out).
            var music = rms.Skip(after).Take(Context).Where(db => db > SilenceDb).ToArray();
            if (music.Length < Context / 3)
            {
                continue; // not enough music after it to compare with
            }

            var burstRms = rms.Skip(first).Take(after - first).Max();
            var burstPeak = peak.Skip(first).Take(after - first).Max();
            var median = Median(music);
            var loudestAfter = music.Max();
            var settled = rms.Skip(after).Take(Settle).All(db => db <= median + Headroom);
            if (burstPeak >= MinPeakDb && burstRms >= median + Louder && burstRms >= loudestAfter + Headroom && settled)
            {
                // Play from the music after the burst (past any silence between them, keeping a little lead-in).
                var next = Array.FindIndex(rms, after, db => db > SilenceDb);
                return next < 0 ? after : Math.Max(after, next - LeadIn);
            }
        }

        return null;
    }

    // RMS and peak (dBFS) of each 10 ms window, up to `count` windows.
    private static (double[] Rms, double[] Peak) Windows(TrackSampleSource source, int count)
    {
        var format = source.WaveFormat;
        var channels = Math.Max(1, format.Channels);
        var size = Math.Max(1, (int)(format.SampleRate * Step)) * channels;
        var buffer = new float[size];
        var rms = new List<double>(count);
        var peaks = new List<double>(count);
        while (rms.Count < count)
        {
            var read = 0;
            while (read < size)
            {
                var n = source.Read(buffer.AsSpan(read, size - read));
                if (n <= 0)
                {
                    break;
                }

                read += n;
            }

            if (read == 0)
            {
                break;
            }

            double sum = 0, peak = 0;
            for (var i = 0; i < read; i++)
            {
                var a = Math.Abs(buffer[i]);
                peak = Math.Max(peak, a);
                sum += buffer[i] * buffer[i];
            }

            rms.Add(Db(Math.Sqrt(sum / read)));
            peaks.Add(Db(peak));
            if (read < size)
            {
                break;
            }
        }

        return (rms.ToArray(), peaks.ToArray());
    }

    private static double Db(double amplitude) => 20 * Math.Log10(amplitude + 1e-9);

    private static double Median(double[] values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted[sorted.Length / 2];
    }
}
