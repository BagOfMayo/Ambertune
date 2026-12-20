using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Ambertune.Core.Data;
using Ambertune.Core.Import;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>Evening out the volume: measuring loudness (BS.1770), ReplayGain tags, storing it, and the gain at playback.</summary>
public sealed class LoudnessTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static float[] Sine(int rate, int channels, double seconds, double amplitude, double frequency = 997)
    {
        var frames = (int)(rate * seconds);
        var samples = new float[frames * channels];
        for (var f = 0; f < frames; f++)
        {
            var value = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * f / rate));
            for (var c = 0; c < channels; c++)
            {
                samples[f * channels + c] = value;
            }
        }

        return samples;
    }

    private static LoudnessInfo? Measure(int rate, int channels, params float[][] parts)
    {
        var meter = new LoudnessMeter(rate, channels);
        foreach (var part in parts)
        {
            meter.Add(part);
        }

        return meter.Result;
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void AStereoSine_MeasuresAtItsLevel(int rate)
    {
        // EBU Tech 3341: a stereo 1 kHz sine at -20 dBFS measures -20 LUFS.
        var result = Measure(rate, 2, Sine(rate, 2, 10, 0.1));
        Assert.InRange(result!.Lufs, -20.3, -19.7);
        Assert.InRange(result.Peak, 0.099, 0.101);
    }

    [Fact]
    public void Mono_IsThreeDecibelsBelowTheSameSineInStereo() =>
        Assert.InRange(Measure(48000, 1, Sine(48000, 1, 10, 0.1))!.Lufs, -23.3, -22.7);

    [Fact]
    public void SilentPassages_DontLowerTheResult()
    {
        var result = Measure(48000, 2, Sine(48000, 2, 5, 0.1), new float[48000 * 2 * 5]);
        Assert.InRange(result!.Lufs, -20.3, -19.7); // the silent blocks fall under the -70 LUFS gate
    }

    [Fact]
    public void SilenceAndVeryShortSounds_HaveNoLoudness()
    {
        Assert.Null(Measure(48000, 2, new float[48000 * 2 * 3]));
        Assert.Null(Measure(48000, 2, Sine(48000, 2, 0.3, 0.5)));
    }

    [Fact]
    public void Gains_BringSongsToMinus14Lufs_WithinLimits()
    {
        Assert.Equal(1.995f, Loudness.GainFor(-20), 0.01f); // +6 dB
        Assert.Equal(0.501f, Loudness.GainFor(-8), 0.01f); // -6 dB
        Assert.Equal(3.981f, Loudness.GainFor(-40), 0.01f); // at most +12 dB
        Assert.Equal(1f, Loudness.GainFor(null));
        Assert.Equal(-14, Loudness.FromReplayGain(-4), 3);
        Assert.Equal(-4, Loudness.ToReplayGain(-14), 3);
    }

    [Fact]
    public void ASongThatCantBeMeasured_PlaysAsRecorded() => Assert.Equal(1f, Loudness.GainFor(LoudnessService.NotMeasurable), 0.01f);

    [Fact]
    public void RealFiles_AreMeasuredThroughTheirDecoder()
    {
        var path = _temp.Combine("tone.wav");
        WaveFileWriter.CreateWaveFile16(path, new SignalGenerator(44100, 2) { Gain = 0.1, Frequency = 997, Type = SignalGeneratorType.Sin }
            .Take(TimeSpan.FromSeconds(5)));

        var result = LoudnessService.Measure(path);

        Assert.InRange(result!.Lufs, -20.4, -19.6);
    }

    [Fact]
    public void NewSongs_CarryReplayGainTags_ThatTheLibraryReadsAsLoudness()
    {
        var path = _temp.Combine("song.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));

        NewSongSaver.WriteTags(path, new NewSongTags("Title", "Artist") { Loudness = new LoudnessInfo(-21.5, 0.8) });
        var tags = TagReader.Read(path);
        var track = LibraryScanner.BuildTrack(new FileInfo(path), tags, null);

        Assert.Equal(3.5, tags.ReplayGainTrackGain!.Value, 2); // -18 - (-21.5)
        Assert.Equal(-21.5, track.Loudness!.Value, 2);
        Assert.Equal(0.8, track.Peak!.Value, 3);
    }

    [Fact]
    public void AMeasuredLoudness_SurvivesTagEdits_ButNotADifferentRecording()
    {
        var tracks = new TrackRepository(new LibraryDatabase(_temp.Combine("library.db")));
        var song = new Track { FilePath = @"C:\Music\a.mp3", Title = "A", Duration = TimeSpan.FromMinutes(3), DateAddedUtcTicks = 1 };
        tracks.Upsert([song]);
        tracks.SaveLoudness(song.FilePath, -11.2, 0.95);

        var edited = new Track { FilePath = song.FilePath, Title = "A (edited)", Duration = TimeSpan.FromMinutes(3), DateAddedUtcTicks = 1 };
        tracks.Upsert([edited]); // e.g. read back after its tags were written: no loudness of its own
        Assert.Equal((-11.2, 0.95), (edited.Loudness, edited.Peak));
        Assert.Equal(-11.2, tracks.GetAll().Single().Loudness);

        var replaced = new Track { FilePath = song.FilePath, Title = "Other", Duration = TimeSpan.FromMinutes(5), DateAddedUtcTicks = 1 };
        tracks.Upsert([replaced]);
        Assert.Null(replaced.Loudness);
        Assert.Null(tracks.GetAll().Single().Loudness);
    }

    [Theory]
    [InlineData("wav")]
    [InlineData("m4a")] // a video's sound is often AAC like this
    public async Task ConvertingToMp3_KeepsTheLoudness(string format)
    {
        var source = _temp.Combine("music." + format);
        var tone = new SignalGenerator(44100, 2) { Gain = 0.3, Frequency = 997, Type = SignalGeneratorType.Sin }.Take(TimeSpan.FromSeconds(8));
        if (format == "wav")
        {
            WaveFileWriter.CreateWaveFile16(source, tone);
        }
        else
        {
            NAudio.MediaFoundation.MediaFoundationApi.Startup();
            NAudio.Wave.MediaFoundationEncoder.EncodeToAac(tone.ToWaveProvider16(), source, 192000);
        }

        var before = LoudnessService.Measure(source)!;
        var mp3 = _temp.Combine("music.mp3");
        var measuredWhileConverting = await new Ambertune.Core.Import.Conversion.MediaFoundationMp3Encoder()
            .EncodeAsync(source, mp3, 256, null, CancellationToken.None);
        var after = LoudnessService.Measure(mp3)!;

        Assert.InRange(after.Lufs - before.Lufs, -0.5, 0.5); // the MP3 is as loud as what it was made from
        Assert.InRange(measuredWhileConverting!.Lufs - before.Lufs, -0.3, 0.3);
    }

    [Fact]
    public void PlaybackGain_FadesIn_AndTheLimiterKeepsPeaksBelowFullScale()
    {
        var path = _temp.Combine("loud.wav");
        WaveFileWriter.CreateWaveFile16(path, new SignalGenerator(44100, 2) { Gain = 0.5, Frequency = 440, Type = SignalGeneratorType.Sin }
            .Take(TimeSpan.FromSeconds(4)));
        using var source = TrackSampleSource.Open(path);
        var buffer = new float[44100 * 2];

        source.SetGainNow(4f); // +12 dB on a song peaking at half scale: would clip without the limiter
        source.Read(buffer);
        var peak = buffer.Skip(4410 * 2).Max(Math.Abs);
        Assert.InRange(peak, 0.9f, 0.971f);

        source.SetGainNow(1f);
        source.Gain = 1.6f; // a measurement arrived mid-song: the change fades in over ~1.5 s
        source.Read(buffer);
        var start = buffer.Take(2000).Max(Math.Abs);
        source.Read(buffer);
        var later = buffer.Skip(44100).Max(Math.Abs);
        Assert.InRange(start, 0.45f, 0.56f);
        Assert.InRange(later, 0.78f, 0.81f);
    }
}
