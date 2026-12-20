using System.Collections.Concurrent;

namespace Ambertune.Core.Playback;

/// <summary>
/// Where a song's sound starts and ends, for "Skip silence between songs": the song is played from
/// <see cref="Start"/> and ends at <see cref="End"/> (null: at the end of the file).
/// </summary>
public readonly record struct SilenceTrim(TimeSpan Start, TimeSpan? End)
{
    public static readonly SilenceTrim None = new(TimeSpan.Zero, null);
}

/// <summary>
/// Finds the silence at the start and end of a song. Only the song's two ends are decoded (the first seconds until the
/// sound starts, and the last 20 seconds, further back only while they are all silent), so a song takes a few
/// milliseconds; the answer is kept for songs played again.
/// </summary>
internal static class SilenceFinder
{
    // Shorter silences are left alone (they're part of the song).
    private static readonly TimeSpan MinimumSilence = TimeSpan.FromSeconds(0.5);

    // Kept before the first sound and after the last one, so nothing of the sound itself (an attack, a reverb's
    // tail fading below the threshold) is cut.
    private static readonly TimeSpan LeadIn = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan Tail = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan Window = TimeSpan.FromSeconds(20);

    // A song that is silent for longer than this at the start is left as it is.
    private static readonly TimeSpan MaximumLeading = TimeSpan.FromSeconds(60);

    private const int CacheLimit = 500;
    private static readonly ConcurrentDictionary<string, (long Size, DateTime Modified, int Level, SilenceTrim Trim)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The silence at the two ends of the file (opened on its own): quieter than <paramref name="level"/> dBFS (-60: below
    /// what's heard at a usual volume, above the noise of a digital recording's "silence"). Throws if it can't be decoded.
    /// </summary>
    public static SilenceTrim Find(string path, int level = SilenceLevel.Default)
    {
        var file = new FileInfo(path);
        if (Cache.TryGetValue(path, out var known) && file.Exists && known.Size == file.Length && known.Modified == file.LastWriteTimeUtc
            && known.Level == level)
        {
            return known.Trim;
        }

        SilenceTrim trim;
        using (var source = TrackSampleSource.Open(path))
        {
            trim = Find(source, level);
        }

        if (Cache.Count >= CacheLimit)
        {
            Cache.Clear();
        }

        Cache[path] = (file.Length, file.LastWriteTimeUtc, level, trim);
        return trim;
    }

    /// <summary>The silence at the two ends of what <paramref name="source"/> plays (it's read and moved around).</summary>
    internal static SilenceTrim Find(TrackSampleSource source, int level = SilenceLevel.Default)
    {
        var threshold = SilenceLevel.Amplitude(level);
        var format = source.WaveFormat;
        var channels = Math.Max(1, format.Channels);
        var rate = format.SampleRate;
        if (rate <= 0)
        {
            return SilenceTrim.None;
        }

        var buffer = new float[rate / 10 * channels]; // 100 ms

        // The start: read until the first sound.
        TimeSpan? first = null;
        long frames = 0;
        var maximumFrames = (long)(MaximumLeading.TotalSeconds * rate);
        while (frames < maximumFrames)
        {
            var read = source.Read(buffer);
            if (read <= 0)
            {
                break;
            }

            var loud = FirstLoud(buffer.AsSpan(0, read), threshold);
            if (loud >= 0)
            {
                first = Seconds(frames + loud / channels, rate);
                break;
            }

            frames += read / channels;
        }

        if (first is not { } soundStart)
        {
            return SilenceTrim.None; // silent for a minute (or all through): left as it is
        }

        var start = soundStart >= MinimumSilence ? soundStart - LeadIn : TimeSpan.Zero;

        // The end: the last 20 seconds, then the 20 before them while those were all silent.
        TimeSpan? fileEnd = null;
        TimeSpan? last = null;
        var windowEnd = source.Duration > TimeSpan.Zero ? source.Duration : TimeSpan.MaxValue;
        while (last is null)
        {
            var from = windowEnd == TimeSpan.MaxValue ? soundStart : Max(soundStart, windowEnd - Window);
            source.Seek(from);
            var limit = fileEnd is null ? long.MaxValue : (long)((windowEnd - from).TotalSeconds * rate);
            frames = 0;
            long lastLoud = -1;
            while (frames < limit)
            {
                var read = source.Read(buffer);
                if (read <= 0)
                {
                    break;
                }

                var count = (int)Math.Min(read / channels, limit - frames);
                var loud = LastLoud(buffer.AsSpan(0, count * channels), threshold);
                if (loud >= 0)
                {
                    lastLoud = frames + loud / channels;
                }

                frames += count;
            }

            // The first window (the file's last seconds) is read to the very end: that's where the file ends.
            fileEnd ??= from + Seconds(frames, rate);
            if (lastLoud >= 0)
            {
                last = from + Seconds(lastLoud + 1, rate);
            }
            else if (from <= soundStart)
            {
                break;
            }

            windowEnd = from;
        }

        var end = last is { } soundEnd && fileEnd - (soundEnd + Tail) >= MinimumSilence ? soundEnd + Tail : (TimeSpan?)null;
        return new SilenceTrim(start, end);
    }

    private static int FirstLoud(ReadOnlySpan<float> samples, float threshold)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            if (Math.Abs(samples[i]) > threshold)
            {
                return i;
            }
        }

        return -1;
    }

    private static int LastLoud(ReadOnlySpan<float> samples, float threshold)
    {
        for (var i = samples.Length - 1; i >= 0; i--)
        {
            if (Math.Abs(samples[i]) > threshold)
            {
                return i;
            }
        }

        return -1;
    }

    private static TimeSpan Seconds(long frames, int rate) => TimeSpan.FromSeconds((double)frames / rate);

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
