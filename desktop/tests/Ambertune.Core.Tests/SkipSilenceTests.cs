using NAudio.MediaFoundation;
using NAudio.Wave;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>"Skip silence between songs": the silence at a song's two ends is skipped, and the next song follows with no gap.</summary>
public sealed class SkipSilenceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeAudioEngine _engine = new();
    private readonly PlayerService _player;

    public SkipSilenceTests() => _player = new PlayerService(_engine, new PlaybackQueue(new Random(1)));

    public void Dispose()
    {
        _player.Dispose();
        _temp.Dispose();
    }

    // ---------- The player ----------

    [Fact]
    public async Task Off_NothingIsOpenedAhead()
    {
        await _player.PlayAsync(TestAudio.Tracks(3), 0);

        Assert.Null(_engine.PreparedNext);
    }

    [Fact]
    public async Task On_TheNextSongIsOpenedAhead_AndFollowsWithoutBeingLoadedAgain()
    {
        var tracks = TestAudio.Tracks(3);
        var started = new List<Track>();
        _player.TrackStarted += (_, track) => started.Add(track);
        _player.SkipSilence = true;
        await _player.PlayAsync(tracks, 0);
        Assert.Equal(tracks[1].FilePath, _engine.PreparedNext);

        _engine.ContinueToNext();

        Assert.Same(tracks[1], _player.CurrentTrack);
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Equal(new[] { tracks[0].FilePath }, _engine.Loaded); // no second load: it was already playing
        Assert.Equal(new[] { tracks[0], tracks[1] }, started); // counted as played like any song
        Assert.Equal(tracks[2].FilePath, _engine.PreparedNext); // and the one after it is opened
    }

    [Fact]
    public async Task TurningItOn_WhilePlaying_OpensTheNextSong_AndOff_LetsItGo()
    {
        var tracks = TestAudio.Tracks(2);
        await _player.PlayAsync(tracks, 0);

        _player.SkipSilence = true;
        Assert.True(_engine.SkipSilence);
        Assert.Equal(tracks[1].FilePath, _engine.PreparedNext);

        _player.SkipSilence = false;
        Assert.Null(_engine.PreparedNext);
    }

    [Fact]
    public async Task ChangingTheQueue_OpensTheSongThatComesNextNow()
    {
        var tracks = TestAudio.Tracks(3);
        var extra = new Track { FilePath = @"C:\Music\extra.mp3", Title = "Extra", Duration = TimeSpan.FromMinutes(3) };
        _player.SkipSilence = true;
        await _player.PlayAsync(tracks, 0);

        _player.PlayNext([extra]);

        Assert.Equal(extra.FilePath, _engine.PreparedNext);
    }

    [Fact]
    public async Task AfterTheLastSong_NothingFollows_UnlessRepeatIsOn()
    {
        var tracks = TestAudio.Tracks(2);
        _player.SkipSilence = true;
        await _player.PlayAsync(tracks, 1);
        Assert.Null(_engine.PreparedNext);

        _player.Repeat = RepeatMode.All;
        Assert.Equal(tracks[0].FilePath, _engine.PreparedNext);

        _player.Repeat = RepeatMode.One;
        Assert.Equal(tracks[1].FilePath, _engine.PreparedNext);
    }

    [Fact]
    public async Task SleepTimerAtTheEndOfTheSong_NothingFollows_AndItStillStopsThere()
    {
        var tracks = TestAudio.Tracks(3);
        _player.SkipSilence = true;
        await _player.PlayAsync(tracks, 0);

        _player.PauseAtEndOfTrack = true;
        Assert.Null(_engine.PreparedNext);

        // Had the next song just started anyway, it stops there with that song ready.
        var paused = false;
        _player.PausedAtEndOfTrack += (_, _) => paused = true;
        _engine.PrepareNext(tracks[1].FilePath, 1f);
        _engine.ContinueToNext();
        Assert.True(paused);
        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Same(tracks[1], _player.CurrentTrack);
    }

    [Fact]
    public async Task WhenTheQueueChangedRightAsTheSongsMet_WhatTheQueueSaysIsPlayed()
    {
        var tracks = TestAudio.Tracks(3);
        _player.SkipSilence = true;
        await _player.PlayAsync(tracks, 0);

        _engine.PrepareNext(tracks[2].FilePath, 1f); // not the queue's next song
        _engine.ContinueToNext();

        Assert.Same(tracks[1], _player.CurrentTrack);
        Assert.Equal(tracks[1].FilePath, _engine.Loaded[^1]);
    }

    [Fact]
    public void PeekNext_IsWhatMoveNextGoesTo_WhenTheSongEndsByItself()
    {
        var queue = new PlaybackQueue(new Random(1));
        var tracks = TestAudio.Tracks(3);
        Assert.Null(queue.PeekNext()); // nothing playing

        queue.SetContext(tracks, 1);
        Assert.Same(queue.Items[2], queue.PeekNext());

        queue.SetShuffle(true);
        var peeked = queue.PeekNext();
        Assert.Same(peeked, queue.MoveNext(userInitiated: false));

        queue.Repeat = RepeatMode.All;
        while (queue.CurrentIndex < queue.Count - 1)
        {
            queue.MoveNext(userInitiated: true);
        }

        Assert.Null(queue.PeekNext()); // a shuffled queue's next round isn't chosen yet
    }

    // ---------- Finding the silence ----------

    [Fact]
    public void SilenceAtBothEnds_IsFound()
    {
        var path = _temp.Combine("quiet ends.wav");
        WriteWav(path, 44100, (2.0, false), (5.0, true), (3.0, false));

        var trim = SilenceFinder.Find(path);

        Assert.InRange(trim.Start.TotalSeconds, 1.94, 1.96); // 50 ms before the sound
        Assert.NotNull(trim.End);
        Assert.InRange(trim.End!.Value.TotalSeconds, 7.29, 7.31); // 300 ms after it
    }

    [Fact]
    public void ShortSilences_AndSongsThatEndInSound_AreLeftAlone()
    {
        var path = _temp.Combine("tight.wav");
        WriteWav(path, 48000, (0.3, false), (6.0, true), (0.2, false));

        Assert.Equal(SilenceTrim.None, SilenceFinder.Find(path));
    }

    [Fact]
    public void LongSilenceAtTheEnd_IsFoundFurtherBack()
    {
        var path = _temp.Combine("long tail.wav");
        WriteWav(path, 22050, (4.0, true), (50.0, false));

        var trim = SilenceFinder.Find(path);

        Assert.Equal(TimeSpan.Zero, trim.Start);
        Assert.InRange(trim.End!.Value.TotalSeconds, 4.29, 4.31);
    }

    [Fact]
    public void AHiddenSongAfterTheSilence_KeepsTheSongPlayingToTheEnd()
    {
        var path = _temp.Combine("hidden track.wav");
        WriteWav(path, 22050, (4.0, true), (30.0, false), (3.0, true));

        Assert.Null(SilenceFinder.Find(path).End);
    }

    [Fact]
    public void AnMp3_IsMeasuredInTheRightPlaces()
    {
        var path = _temp.Combine("quiet ends.mp3");
        WriteMp3(path, (2.0, false), (5.0, true), (25.0, false));

        var trim = SilenceFinder.Find(path);

        Assert.InRange(trim.Start.TotalSeconds, 1.9, 2.05);
        Assert.InRange(trim.End!.Value.TotalSeconds, 7.2, 7.4);
    }

    // ---------- How quiet counts as silence ----------

    [Theory]
    [InlineData("-60", -60)]
    [InlineData("60", -60)]
    [InlineData(" -45 dB ", -45)]
    [InlineData("−70", -70)]
    [InlineData("-90", -90)]
    [InlineData("-20", -20)]
    [InlineData("-91", null)]
    [InlineData("-10", null)]
    [InlineData("", null)]
    [InlineData("loud", null)]
    public void ATypedLevel_IsRead(string text, int? expected) => Assert.Equal(expected, SilenceLevel.Parse(text));

    [Fact]
    public void TheLevelsSound_PeaksAtThatLevel_ForTwoSeconds_AndIsBetweenAToneAndNoiseOnAverage()
    {
        var sound = new PreviewSound(SilenceLevel.Amplitude(-40));
        var samples = ReadAll(sound);

        Assert.Equal(2.0, Seconds(samples, sound.WaveFormat), 3);
        Assert.InRange(samples.Max(Math.Abs), 0.0099, 0.0101); // its loudest sample: -40 dB = 0.01
        Assert.True(Math.Abs(samples[0]) < 0.0001 && Math.Abs(samples[^1]) < 0.0002, "it fades in and out (no clicks)");

        // On average about 8 dB below its peak, like much music: a tone (3 dB) sounded too loud, pink noise (12) too quiet.
        var rms = Math.Sqrt(samples.Average(x => (double)x * x));
        var belowPeak = 20 * Math.Log10(0.01 / rms);
        Assert.InRange(belowPeak, 6.5, 10);

        Assert.Equal(samples, ReadAll(new PreviewSound(SilenceLevel.Amplitude(-40)))); // the same every time
    }

    [Fact]
    public void AQuietTail_IsSoundAtMinus60_AndSilenceAtMinus40()
    {
        var path = _temp.Combine("quiet tail.wav");
        WriteWav(path, 44100, [(4.0, 0.3), (5.0, SilenceLevel.Amplitude(-50))]);

        Assert.Null(SilenceFinder.Find(path, -60).End); // -50 dB is louder than -60: the tail is heard
        Assert.InRange(SilenceFinder.Find(path, -40).End!.Value.TotalSeconds, 4.29, 4.31); // quieter than -40: skipped
    }

    [Fact]
    public async Task ChangingTheLevel_ReachesTheEngine_AndTheNextSongIsOpenedAgain()
    {
        var tracks = TestAudio.Tracks(2);
        _player.SkipSilence = true;
        await _player.PlayAsync(tracks, 0);

        _player.SilenceLevelDb = -45;

        Assert.Equal(-45, _engine.SilenceLevelDb);
        Assert.Equal(tracks[1].FilePath, _engine.PreparedNext);
    }

    // ---------- The level counts Ambertune's and Windows' volume ----------

    [Theory]
    [InlineData(-60, 1.0, 1.0, 0.0, -60)] // full volume: the level itself
    [InlineData(-60, 0.5, 1.0, 0.0, -54)] // Ambertune at half (-6 dB)
    [InlineData(-60, 1.0, 1.0, -20.0, -40)] // Windows 20 dB down
    [InlineData(-60, 0.5, 1.0, -20.0, -34)] // both
    [InlineData(-60, 1.0, 2.0, 0.0, -66)] // a song made louder (evened-out loudness): quieter parts of it are heard
    [InlineData(-60, 1.0, 0.5, 0.0, -54)] // a song made quieter
    [InlineData(-60, 0.01, 1.0, -30.0, -15)] // very low: never above -15 dB (that's music, not a fade)
    [InlineData(-20, 0.01, 1.0, -30.0, -15)]
    [InlineData(-60, 0.0, 1.0, -30.0, -60)] // muted or at 0: nothing to go by, the level is kept
    [InlineData(-60, 1.0, 1.0, 6.0, -60)] // Windows never counts as louder than full
    [InlineData(-60, 1.0, 1.0, double.NaN, -60)]
    public void TheVolume_TheLevelIsWhatReachesTheSpeakers(int level, float volume, float gain, double windowsDb, int expected) =>
        Assert.Equal(expected, SilenceLevel.Heard(level, volume, gain, windowsDb));

    [Theory]
    [InlineData(1.0, 0.0, -15)] // full volume: every level counts (they're all -20 or lower)
    [InlineData(0.0289, -6.0, -52)] // the slider at 17% (-31 dB) and Windows 6 dB down: above -52 all skip the same
    [InlineData(0.0289, -26.0, -72)] // Ambertune's slider in the volume mixer down too: -70 and -20 are the same
    public void TurnedFarDown_LevelsAboveAPointAllReachTheCeiling(float volume, double windowsDb, int expected)
    {
        var sameAbove = SilenceLevel.SameAbove(volume, windowsDb);
        Assert.Equal(expected, sameAbove);
        if (sameAbove >= SilenceLevel.Highest)
        {
            return; // no level you can set reaches the ceiling
        }

        Assert.Equal(SilenceLevel.VolumeCeiling, SilenceLevel.Heard(sameAbove + 1, volume, 1f, windowsDb));
        Assert.True(SilenceLevel.Heard(sameAbove - 1, volume, 1f, windowsDb) < SilenceLevel.VolumeCeiling);
    }

    [Fact]
    public async Task CountingTheVolume_ReachesTheEngine()
    {
        await _player.PlayAsync(TestAudio.Tracks(2), 0);

        Assert.False(_engine.SilenceFollowsVolume); // off unless turned on
        _player.SilenceFollowsVolume = true;
        Assert.True(_engine.SilenceFollowsVolume);
        _player.SilenceFollowsVolume = false;
        Assert.False(_engine.SilenceFollowsVolume);
    }

    [Theory]
    [InlineData(-20, 0.0289, 0.0, -20)] // Ambertune at 17% doesn't matter: exactly -20 at the speakers
    [InlineData(-70, 0.0289, 0.0, -70)]
    [InlineData(-20, 0.0289, -6.0, -20)] // Windows 6 dB down: played 6 dB louder, so -20 still reaches the speakers
    [InlineData(-60, 1.0, -30.0, -60)]
    [InlineData(-20, 1.0, -30.0, -30)] // Windows 30 dB down: full scale is the most it can play, -30 at the speakers
    public void ThePreview_NotCountingTheVolume_SoundsExactlyAtTheLevel(int level, float volume, double windowsDb, int atSpeakers)
    {
        var peak = SilenceLevel.PreviewPeak(level, followsVolume: false, volume, windowsDb);
        Assert.InRange(20 * Math.Log10(peak) + windowsDb, atSpeakers - 0.01, atSpeakers + 0.01);
        Assert.Equal(atSpeakers, SilenceLevel.PreviewReaches(level, windowsDb));
    }

    [Fact]
    public void ThePreview_CountingTheVolume_PlaysAsItWillPlay()
    {
        // 17% (-31 dB on the curve), Windows 6 dB down: -60 at full volume is -23 dB in the file, played at -31 dB.
        var peak = SilenceLevel.PreviewPeak(-60, followsVolume: true, 0.0289f, -6);
        Assert.InRange(20 * Math.Log10(peak), -23 - 30.78 - 0.01, -23 - 30.78 + 0.01);
    }

    /// <summary>
    /// The user's three cases: a song whose last part is at -50 dB, the level at -60. Not counting the volume, the
    /// level is the level in the file, so the part always plays. Counting it: at full volume it plays; turned 25 dB
    /// down (it comes out at -75) it's skipped; made 25 dB louder (only a song's own gain can do that: -25 at the
    /// speakers) it plays.
    /// </summary>
    [Theory]
    [InlineData(false, 1.0, 0.0, false)]
    [InlineData(true, 1.0, 0.0, false)]
    [InlineData(false, 0.0562, 0.0, false)] // Ambertune 25 dB down
    [InlineData(true, 0.0562, 0.0, true)]
    [InlineData(true, 1.0, -25.0, true)] // or Windows 25 dB down
    [InlineData(false, 1.0, -25.0, false)]
    [InlineData(false, 1.0, 0.0, false, 17.78f)] // 25 dB louder
    [InlineData(true, 1.0, 0.0, false, 17.78f)]
    public void ThePartAtMinus50_WithTheLevelAtMinus60(bool countVolume, float volume, double windowsDb, bool skipped, float gain = 1f)
    {
        var path = _temp.Combine("ends at -50.wav");
        WriteWav(path, 44100, [(4.0, 0.3), (5.0, SilenceLevel.Amplitude(-50))]);
        var level = countVolume ? SilenceLevel.Heard(-60, volume, gain, windowsDb) : -60;

        var end = SilenceFinder.Find(path, level).End;
        Assert.Equal(skipped, end is not null);
        if (skipped)
        {
            Assert.InRange(end!.Value.TotalSeconds, 4.29, 4.31); // ends where the loud part ends
        }
    }

    [Fact]
    public void TheVolume_AQuietTailIsSkipped_WhenTurnedDown()
    {
        var path = _temp.Combine("tail at -30.wav");
        WriteWav(path, 44100, [(4.0, 0.3), (5.0, SilenceLevel.Amplitude(-30))]);

        Assert.Null(SilenceFinder.Find(path, SilenceLevel.Heard(-60, 1f, 1f, 0)).End); // at full volume the tail is heard
        var turnedDown = SilenceLevel.Heard(-60, 0.1f, 1f, -20); // -20 dB in Ambertune, -20 in Windows: -30 can't be heard
        Assert.Equal(-20, turnedDown);
        Assert.InRange(SilenceFinder.Find(path, turnedDown).End!.Value.TotalSeconds, 4.29, 4.31);
    }

    [Fact]
    public void MeasuredAgain_AfterAJumpPastTheEnd_ItStillPlaysToTheEndOfTheFile()
    {
        var path = _temp.Combine("measured again.wav");
        WriteWav(path, 44100, (2.0, false), (5.0, true), (3.0, false));
        using var source = TrackSampleSource.Open(path);
        var trim = SilenceFinder.Find(path);
        source.Trim(trim);

        source.Seek(TimeSpan.FromSeconds(8)); // past where the sound ends
        source.Trim(trim); // the volume changed: measured again
        Assert.InRange(Seconds(ReadAll(source), source.WaveFormat), 1.99, 2.01); // still on to the file's end
    }

    [Fact]
    public void MeasuredAgain_WhilePlaying_TheNewEndCounts()
    {
        var path = _temp.Combine("new end.wav");
        WriteWav(path, 44100, [(4.0, 0.3), (5.0, SilenceLevel.Amplitude(-30))]);
        using var source = TrackSampleSource.Open(path);
        source.Trim(SilenceFinder.Find(path, -60));
        source.Seek(TimeSpan.FromSeconds(2));

        source.Trim(SilenceFinder.Find(path, -20)); // turned down: the tail is silence now
        Assert.InRange(Seconds(ReadAll(source), source.WaveFormat), 2.29, 2.31); // 2 s to 4.3 s
    }

    // ---------- Playing a trimmed song, and one song into the next ----------

    [Fact]
    public void ATrimmedSong_PlaysFromItsSoundToItsEnd_UnlessYouJumpPastIt()
    {
        var path = _temp.Combine("trimmed.wav");
        WriteWav(path, 44100, (2.0, false), (5.0, true), (3.0, false));
        using var source = TrackSampleSource.Open(path);

        source.Trim(SilenceFinder.Find(path));
        Assert.InRange(source.Position.TotalSeconds, 1.94, 1.96); // starts where the sound starts
        Assert.InRange(Seconds(ReadAll(source), source.WaveFormat), 5.34, 5.36); // 1.95 s to 7.3 s

        source.Seek(TimeSpan.FromSeconds(8));
        Assert.InRange(Seconds(ReadAll(source), source.WaveFormat), 1.99, 2.01); // past the end: on to the file's end
    }

    [Fact]
    public void TheChain_GoesOnIntoTheNextSong_WithNoGap()
    {
        var first = _temp.Combine("one.wav");
        var second = _temp.Combine("two.wav");
        WriteWav(first, 44100, (1.0, true));
        WriteWav(second, 44100, (2.0, true));
        using var one = TrackSampleSource.Open(first);
        using var two = TrackSampleSource.Open(second);
        var chain = new ChainedSource(one);
        var continued = 0;
        chain.Continued += (ended, now) =>
        {
            Assert.Same(one, ended);
            Assert.Same(two, now);
            continued++;
        };

        Assert.True(chain.CanContinueWith(two));
        chain.SetNext(two);
        var samples = ReadAll(chain);

        Assert.Equal(1, continued);
        Assert.Same(two, chain.Current);
        Assert.Equal(3.0, Seconds(samples, chain.WaveFormat), 3); // both songs, back to back
        Assert.True(MaxGap(samples, chain.WaveFormat.Channels) < 30, "a silent gap between the songs"); // a sine passes zero every ~50 samples
    }

    [Fact]
    public void TheChain_DoesNotGoOnIntoASongWithAnotherSampleRate()
    {
        var first = _temp.Combine("cd.wav");
        var second = _temp.Combine("video.wav");
        WriteWav(first, 44100, (1.0, true));
        WriteWav(second, 48000, (1.0, true));
        using var one = TrackSampleSource.Open(first);
        using var two = TrackSampleSource.Open(second);

        Assert.False(new ChainedSource(one).CanContinueWith(two));
    }

    // ---------- Helpers ----------

    private static float[] ReadAll(ISampleProvider provider)
    {
        var result = new List<float>();
        var buffer = new float[provider.WaveFormat.SampleRate * provider.WaveFormat.Channels / 10];
        int read;
        while ((read = provider.Read(buffer)) > 0)
        {
            result.AddRange(buffer.AsSpan(0, read).ToArray());
        }

        return [.. result];
    }

    private static double Seconds(float[] samples, WaveFormat format) => (double)samples.Length / format.Channels / format.SampleRate;

    // The longest run of near-silent frames.
    private static int MaxGap(float[] samples, int channels)
    {
        int longest = 0, run = 0;
        for (var i = 0; i + channels <= samples.Length; i += channels)
        {
            run = Math.Abs(samples[i]) < 0.001f ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    // A stereo 16-bit WAV of parts: a 440 Hz tone at -10 dBFS, or digital silence.
    private static void WriteWav(string path, int rate, params (double Seconds, bool Tone)[] parts)
    {
        using var writer = new WaveFileWriter(path, new WaveFormat(rate, 16, 2));
        var pcm = Pcm(rate, parts);
        writer.Write(pcm, 0, pcm.Length);
    }

    // Parts at given peak levels (0..1) of a 440 Hz tone.
    private static void WriteWav(string path, int rate, (double Seconds, double Amplitude)[] parts)
    {
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(rate, 2));
        long n = 0;
        foreach (var (seconds, amplitude) in parts)
        {
            for (long i = 0; i < (long)Math.Round(seconds * rate); i++, n++)
            {
                var value = (float)(Math.Sin(2 * Math.PI * 440 * n / rate) * amplitude);
                writer.WriteSample(value);
                writer.WriteSample(value);
            }
        }
    }

    private static void WriteMp3(string path, params (double Seconds, bool Tone)[] parts)
    {
        var pcm = Pcm(44100, parts);
        using var stream = new RawSourceWaveStream(new MemoryStream(pcm), new WaveFormat(44100, 16, 2));
        MediaFoundationApi.Startup();
        MediaFoundationEncoder.EncodeToMp3(stream, path, 192000);
    }

    private static byte[] Pcm(int rate, (double Seconds, bool Tone)[] parts)
    {
        var bytes = new List<byte>();
        long n = 0;
        foreach (var (seconds, tone) in parts)
        {
            var frames = (long)Math.Round(seconds * rate);
            for (long i = 0; i < frames; i++, n++)
            {
                var value = tone ? (short)(Math.Sin(2 * Math.PI * 440 * n / rate) * 0.316 * short.MaxValue) : (short)0;
                var low = (byte)(value & 0xFF);
                var high = (byte)((value >> 8) & 0xFF);
                bytes.Add(low);
                bytes.Add(high);
                bytes.Add(low);
                bytes.Add(high);
            }
        }

        return [.. bytes];
    }
}
