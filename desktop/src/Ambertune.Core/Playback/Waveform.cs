using System.Collections.Concurrent;
using NAudio.Wave;

namespace Ambertune.Core.Playback;

/// <summary>
/// The shape of a song's sound for the waveform on its page: how loud each slice of it is (<see cref="Bars"/> slices,
/// 0-1, the loudest slice 1). The whole song is decoded once (a fraction of a second on a background thread); the shape
/// is kept for songs opened again while the file stays the same.
/// </summary>
public static class Waveform
{
    /// <summary>How many slices a song's shape has (finer than the bars drawn: the waveform picks from them for its width).</summary>
    public const int Bars = 400;

    private const int CacheLimit = 300;
    private static readonly ConcurrentDictionary<string, (long Size, DateTime Modified, float[] Levels)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The song's shape (a copy of a known one when the file hasn't changed), or null when it can't be decoded.</summary>
    public static float[]? Read(string path, CancellationToken cancellationToken = default)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            return null;
        }

        if (Cache.TryGetValue(path, out var known) && known.Size == file.Length && known.Modified == file.LastWriteTimeUtc)
        {
            return known.Levels;
        }

        float[]? levels;
        try
        {
            levels = Decode(path, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the waveform of '{path}': {ex.Message}");
            return null;
        }

        if (levels is null)
        {
            return null;
        }

        if (Cache.Count >= CacheLimit)
        {
            Cache.Clear();
        }

        Cache[path] = (file.Length, file.LastWriteTimeUtc, levels);
        return levels;
    }

    private static float[]? Decode(string path, CancellationToken cancellationToken)
    {
        // Shared for writing and deleting, so saving the song's tags meanwhile isn't blocked (as for loudness).
        WaveStream reader;
        Stream? stream = null;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            reader = Path.GetExtension(path).ToLowerInvariant() is ".aif" or ".aiff"
                ? new AiffFileReader(stream)
                : new StreamMediaFoundationReader(stream);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            stream?.Dispose();
            stream = null;
            reader = new AudioFileReader(path); // what playback uses when Windows' decoder can't
        }

        using (stream)
        using (reader)
        {
            var samples = reader.ToSampleProvider();
            return Shape(samples, cancellationToken);
        }
    }

    /// <summary>The shape of what <paramref name="samples"/> plays (read to the end), or null when it has no sound at all.</summary>
    internal static float[]? Shape(ISampleProvider samples, CancellationToken cancellationToken = default)
    {
        var format = samples.WaveFormat;
        var channels = Math.Max(1, format.Channels);
        var rate = Math.Max(1, format.SampleRate);

        // The loudness (RMS) of every 20 ms block; slices are made from these once the real length is known (a
        // variable-bitrate MP3's length is only an estimate until it's all read).
        var blockFrames = Math.Max(1, rate / 50);
        var blocks = new List<float>(15_000);
        var buffer = new float[blockFrames * channels * 25]; // half a second at a time
        double sum = 0;
        var frames = 0;
        int read;
        while ((read = samples.Read(buffer)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i + channels <= read; i += channels)
            {
                double frame = 0;
                for (var c = 0; c < channels; c++)
                {
                    var s = buffer[i + c];
                    frame += s * s;
                }

                sum += frame / channels;
                if (++frames == blockFrames)
                {
                    blocks.Add((float)Math.Sqrt(sum / frames));
                    sum = 0;
                    frames = 0;
                }
            }
        }

        if (frames > 0)
        {
            blocks.Add((float)Math.Sqrt(sum / frames));
        }

        return Slice(blocks, Bars);
    }

    /// <summary>
    /// <paramref name="count"/> slices from the blocks' loudness: each slice's loudness (RMS of its blocks), the loudest 1.
    /// Null when there's nothing (or only silence).
    /// </summary>
    internal static float[]? Slice(IReadOnlyList<float> blocks, int count)
    {
        if (blocks.Count == 0 || count <= 0)
        {
            return null;
        }

        var levels = new float[count];
        for (var bar = 0; bar < count; bar++)
        {
            var from = (int)((long)bar * blocks.Count / count);
            var to = Math.Max(from + 1, (int)((long)(bar + 1) * blocks.Count / count));
            double squares = 0;
            for (var b = from; b < to && b < blocks.Count; b++)
            {
                squares += blocks[b] * (double)blocks[b];
            }

            levels[bar] = (float)Math.Sqrt(squares / (to - from));
        }

        var loudest = levels.Max();
        if (loudest <= 1e-5f)
        {
            return null; // silent
        }

        for (var i = 0; i < count; i++)
        {
            levels[i] /= loudest;
        }

        return levels;
    }
}
