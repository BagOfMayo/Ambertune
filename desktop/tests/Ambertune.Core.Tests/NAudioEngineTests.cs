using NAudio.Wave;
using Ambertune.Core.Playback;
using Xunit.Abstractions;

namespace Ambertune.Core.Tests;

/// <summary>Exercises the real decoder and audio output (at volume 0, so nothing is audible).</summary>
public sealed class NAudioEngineTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ITestOutputHelper _output;

    public NAudioEngineTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _temp.Dispose();

    /// <summary>
    /// Regression check for "songs seem to get louder while playing": a constant-loudness tone must come out of
    /// the decode + volume path at a constant level from the first to the last second.
    /// </summary>
    [Fact]
    public void Loudness_StaysConstant_ThroughTheWholeTrack()
    {
        var path = _temp.Combine("constant.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(30));

        using var raw = new AudioFileReader(path);
        var rawProfile = RmsProfile(raw, raw.WaveFormat);

        using var source = TrackSampleSource.Open(path);
        source.Volume = 0.64f; // slider at 0.8 → 0.8² on the perceptual curve
        var profile = RmsProfile(source, source.WaveFormat);

        // Skip the first and last 200 ms (encoder priming/padding), then compare everything to the median.
        var steady = profile.Skip(2).SkipLast(2).ToArray();
        var median = steady.Order().ElementAt(steady.Length / 2);
        var rawMedian = rawProfile.Skip(2).SkipLast(2).Order().ElementAt(steady.Length / 2);
        _output.WriteLine($"chunks={profile.Length} median={median:F4} raw median={rawMedian:F4} gain={median / rawMedian:F4}");
        _output.WriteLine("first 2 s: " + string.Join(" ", profile.Take(20).Select(r => r.ToString("F3"))));
        _output.WriteLine("last 2 s:  " + string.Join(" ", profile.TakeLast(20).Select(r => r.ToString("F3"))));
        _output.WriteLine($"min={steady.Min():F4} max={steady.Max():F4}");

        Assert.All(steady, rms => Assert.InRange(rms, median * 0.99, median * 1.01));
        Assert.InRange(median / rawMedian, 0.639, 0.641); // exactly the requested gain, no drift
    }

    private static double[] RmsProfile(ISampleProvider provider, WaveFormat format)
    {
        var chunk = new float[format.SampleRate * format.Channels / 10]; // 100 ms
        var result = new List<double>();
        int read;
        while ((read = provider.Read(chunk)) > 0)
        {
            double sum = 0;
            for (var i = 0; i < read; i++)
            {
                sum += chunk[i] * chunk[i];
            }

            result.Add(Math.Sqrt(sum / read));
        }

        return [.. result];
    }

    [Fact]
    public void Mp3_Decodes_AndSeeks()
    {
        var path = _temp.Combine("tone.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(2));

        using var source = TrackSampleSource.Open(path);
        Assert.InRange(source.Duration.TotalSeconds, 1.8, 2.3);

        var buffer = new float[source.WaveFormat.SampleRate * source.WaveFormat.Channels / 10];
        Assert.True(source.Read(buffer) > 0);

        source.Seek(TimeSpan.FromSeconds(1));
        Assert.Equal(1.0, source.Position.TotalSeconds, 2); // reported immediately, applied on next read
        source.Read(buffer);
        Assert.InRange(source.Position.TotalSeconds, 1.0, 1.3);
    }

    [Fact]
    public async Task Engine_PlaysToTheEnd_AndRaisesTrackEnded()
    {
        var path = _temp.Combine("short.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        using var engine = new NAudioEngine { Volume = 0f };
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.TrackEnded += (_, _) => ended.TrySetResult();
        engine.PlaybackFailed += (_, error) => ended.TrySetException(error);

        Assert.True(await engine.LoadAsync(path));
        engine.Play();
        var finished = await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(15)));

        Assert.Same(ended.Task, finished);
        await ended.Task; // rethrows if playback failed
    }

    [Fact]
    public async Task Engine_Crossfades_IntoThePreparedSong_AndPlaysItToTheEnd()
    {
        var first = _temp.Combine("first.mp3");
        var second = _temp.Combine("second.mp3");
        TestAudio.WriteMp3(first, TimeSpan.FromSeconds(3));
        TestAudio.WriteMp3(second, TimeSpan.FromSeconds(3), 660);
        using var engine = new NAudioEngine { Volume = 0f, NextCrossfade = TimeSpan.FromSeconds(1.5) };
        var continued = new TaskCompletionSource<(string Path, TimeSpan At)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        engine.ContinuedToNext += (_, path) => continued.TrySetResult((path, clock.Elapsed));
        engine.TrackEnded += (_, _) => ended.TrySetResult();
        engine.PlaybackFailed += (_, error) => ended.TrySetException(error);

        Assert.True(await engine.LoadAsync(first));
        engine.PrepareNext(second, 1f);
        clock.Restart();
        engine.Play();
        var finished = await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(20)));

        Assert.Same(ended.Task, finished);
        await ended.Task;
        var (nextPath, at) = await continued.Task;
        Assert.Equal(second, nextPath);
        _output.WriteLine($"took over at {at.TotalSeconds:F2} s, ended at {clock.Elapsed.TotalSeconds:F2} s");
        Assert.InRange(at.TotalSeconds, 1.0, 2.2); // 1.5 s before the first song's end (plus the output's buffering)
        Assert.InRange(clock.Elapsed.TotalSeconds, 4.0, 6.5); // 3 + 3 - 1.5 s
    }

    /// <summary>
    /// Skip silence counts the volume: a song with a long quiet tail plays to the end of its file while its tail can be
    /// heard; when Windows is turned down, it's measured again within moments and ends where its loud part ends.
    /// Windows' volume comes from the test.
    /// </summary>
    [Fact]
    public async Task Engine_CountingTheVolume_MeasuresThePlayingSongAgain()
    {
        var path = _temp.Combine("quiet tail.wav");
        using (var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)))
        {
            for (var i = 0; i < 44100 * 8; i++)
            {
                var amplitude = i < 44100 * 2 ? 0.3 : 0.03; // 2 s of tone, then 6 s at -30 dB
                var value = (float)(Math.Sin(2 * Math.PI * 440 * i / 44100) * amplitude);
                writer.WriteSample(value);
                writer.WriteSample(value);
            }
        }

        var windowsDb = 0.0;
        // At -80 dB nothing is audible. A level of -120 (lower than Settings allows) makes the tail count as sound
        // there (-120 + 80 = -40 in the file); Windows 20 dB down makes it -20, and the -30 dB tail is silence.
        using var engine = new NAudioEngine(windowsVolume: () => Volatile.Read(ref windowsDb))
        {
            Volume = 0.0001f, SkipSilence = true, SilenceFollowsVolume = true, SilenceLevelDb = -120,
            FollowInterval = TimeSpan.FromMilliseconds(200),
        };
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.TrackEnded += (_, _) => ended.TrySetResult();
        engine.PlaybackFailed += (_, error) => ended.TrySetException(error);

        Assert.True(await engine.LoadAsync(path));
        engine.Play();
        await Task.Delay(700);
        Assert.False(ended.Task.IsCompleted);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        Volatile.Write(ref windowsDb, -20);
        var finished = await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(10)));

        Assert.Same(ended.Task, finished);
        await ended.Task;
        _output.WriteLine($"ended {clock.Elapsed.TotalSeconds:F2} s after Windows was turned down (at about 0.7 s in)");
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.8, 2.5); // at 2.3 s (2 s + the 0.3 s kept after the sound), not 8
    }

    [Fact]
    public async Task Engine_NotCountingTheVolume_CutsByTheLevelInTheFile_AndDoesNotAskWindows()
    {
        var path = _temp.Combine("tail at -30.wav");
        using (var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)))
        {
            for (var i = 0; i < 44100 * 5; i++)
            {
                var value = (float)(Math.Sin(2 * Math.PI * 440 * i / 44100) * (i < 44100 ? 0.3 : 0.03)); // 1 s, then 4 s at -30 dB
                writer.WriteSample(value);
                writer.WriteSample(value);
            }
        }

        var windowsAsked = 0;
        using var engine = new NAudioEngine(windowsVolume: () => { Interlocked.Increment(ref windowsAsked); return -40; })
        {
            Volume = 0.0001f, SkipSilence = true, SilenceLevelDb = -60, FollowInterval = TimeSpan.FromMilliseconds(200),
        };
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.TrackEnded += (_, _) => ended.TrySetResult();
        engine.PlaybackFailed += (_, error) => ended.TrySetException(error);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Assert.True(await engine.LoadAsync(path));
        engine.Play();
        Assert.Same(ended.Task, await Task.WhenAny(ended.Task, Task.Delay(TimeSpan.FromSeconds(15))));

        // -30 dB is louder than -60 in the file: the tail plays, however far down the volume is.
        Assert.InRange(clock.Elapsed.TotalSeconds, 4.5, 8);
        Assert.Equal(0, Volatile.Read(ref windowsAsked));
    }

    [Fact]
    public void WindowsVolume_IsRead_AsHowFarItTurnsTheSoundDown()
    {
        var decibels = WindowsVolume.TurnedDownDb(); // only read: nothing is changed
        _output.WriteLine($"Windows turns Ambertune down by {decibels:F1} dB");
        Assert.True(double.IsFinite(decibels) && decibels <= 0);
    }

    [Fact]
    public async Task Engine_RejectsFilesThatAreNotAudio()
    {
        var path = _temp.Combine("not-really.mp3");
        File.WriteAllBytes(path, new byte[4096]);
        using var engine = new NAudioEngine();

        await Assert.ThrowsAnyAsync<Exception>(() => engine.LoadAsync(path));
        Assert.False(engine.IsLoaded);
    }

    [Fact]
    public async Task Engine_ReportsMissingFiles()
    {
        using var engine = new NAudioEngine();

        await Assert.ThrowsAsync<FileNotFoundException>(() => engine.LoadAsync(_temp.Combine("gone.mp3")));
    }
}
