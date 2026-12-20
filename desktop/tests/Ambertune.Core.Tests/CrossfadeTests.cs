using NAudio.Wave;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>Crossfade: the end of a song fades out while the next fades in (measured on real decoded sound).</summary>
public sealed class CrossfadeTests : IDisposable
{
    private const int Rate = 44100;
    private readonly TempDirectory _temp = new();
    private readonly FakeAudioEngine _engine = new();
    private readonly PlayerService _player;

    public CrossfadeTests() => _player = new PlayerService(_engine, new PlaybackQueue(new Random(1)));

    public void Dispose()
    {
        _player.Dispose();
        _temp.Dispose();
    }

    // A stereo WAV holding one constant level (so what comes out shows the fade's gain directly).
    private string Level(string name, double seconds, float level)
    {
        var path = _temp.Combine(name);
        using var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2));
        var samples = Enumerable.Repeat(level, (int)(seconds * Rate) * 2).ToArray();
        writer.WriteSamples(samples, 0, samples.Length);
        return path;
    }

    // Reads the whole chain in 100 ms blocks; returns every frame's left-channel value.
    private static List<float> ReadAll(ChainedSource chain, Action<int>? afterBlock = null)
    {
        var all = new List<float>();
        var block = new float[Rate / 10 * 2];
        for (var n = 0; ; n++)
        {
            var read = chain.Read(block);
            if (read == 0)
            {
                break;
            }

            for (var i = 0; i < read; i += 2)
            {
                all.Add(block[i]);
            }

            afterBlock?.Invoke(n);
        }

        return all;
    }

    // ---------- The mix ----------

    [Fact]
    public void TheOldSongFadesOut_AlongACosineCurve_AndTheNewOneTakesOver()
    {
        using var first = TrackSampleSource.Open(Level("a.wav", 6, 0.5f));
        var second = TrackSampleSource.Open(Level("b.wav", 10, 0f)); // silent: only the old song's fade is heard
        var chain = new ChainedSource(first) { Crossfade = TimeSpan.FromSeconds(2) };
        var continued = 0;
        TrackSampleSource? faded = null;
        chain.Continued += (_, _) => continued++;
        chain.FadedOut += s => faded = s;
        chain.SetNext(second);

        var frames = ReadAll(chain);

        // The new song took over 2 s before the old one's end: 4 s of the old song alone, then the fade, then the rest.
        Assert.Equal(1, continued);
        Assert.Same(first, faded);
        Assert.Same(second, chain.Current);
        Assert.InRange(frames.Count, (int)(13.9 * Rate), (int)(14.1 * Rate)); // 6 + 10 - 2 seconds
        Assert.Equal(0.5f, frames[(int)(3.5 * Rate)], 3); // before the fade: as it was
        Assert.True(frames[4 * Rate - 1] > 0.4999f && frames[4 * Rate + Rate / 10] < 0.499f); // it starts at 4 s
        var start = 4 * Rate;
        foreach (var t in new[] { 0.25, 0.5, 0.75 })
        {
            var expected = 0.5 * Math.Cos(t * Math.PI / 2);
            Assert.Equal(expected, frames[start + (int)(t * 2 * Rate)], 2);
        }

        Assert.Equal(0f, frames[start + (int)(2.2 * Rate)], 3); // after it: only the new (silent) song
        second.Dispose();
    }

    [Fact]
    public void TheNewSongFadesIn_AlongASineCurve_AndTheLoudnessStaysEven()
    {
        // Two uncorrelated-free check: equal levels give sin + cos, at most √2 (clamped below 1 here).
        using var first = TrackSampleSource.Open(Level("a.wav", 4, 0f));
        using var second = TrackSampleSource.Open(Level("b.wav", 8, 0.5f));
        var chain = new ChainedSource(first) { Crossfade = TimeSpan.FromSeconds(3) };
        chain.SetNext(second);

        var frames = ReadAll(chain);

        var start = frames.FindIndex(v => v > 0.001f);
        Assert.InRange(start, (int)(0.9 * Rate), (int)(1.1 * Rate)); // 4 s song, a 3 s fade starts at 1 s
        Assert.Equal(0.5 * Math.Sin(Math.PI / 4), frames[start + (int)(1.5 * Rate)], 2); // halfway: -3 dB
        Assert.Equal(0.5f, frames[start + (int)(3.2 * Rate)], 3); // in full after the fade
    }

    [Fact]
    public void ASongShorterThanTwiceTheFade_FadesForHalfItsLength()
    {
        using var first = TrackSampleSource.Open(Level("a.wav", 6, 0.5f));
        using var second = TrackSampleSource.Open(Level("b.wav", 2, 0f));
        var chain = new ChainedSource(first) { Crossfade = TimeSpan.FromSeconds(4) };
        chain.SetNext(second);

        var frames = ReadAll(chain);

        // The fade is 1 s (half the 2 s song), starting 1 s before the old song's end.
        var start = frames.FindIndex(v => v < 0.499f);
        Assert.InRange(start, (int)(4.9 * Rate), (int)(5.1 * Rate));
        Assert.InRange(frames.Count, (int)(6.9 * Rate), (int)(7.1 * Rate));
    }

    [Fact]
    public void NoCrossfade_TheNextSongFollowsRightAfter()
    {
        using var first = TrackSampleSource.Open(Level("a.wav", 2, 0.5f));
        using var second = TrackSampleSource.Open(Level("b.wav", 2, 0.25f));
        var chain = new ChainedSource(first);
        chain.SetNext(second);

        var frames = ReadAll(chain);

        Assert.InRange(frames.Count, 4 * Rate - 10, 4 * Rate + 10);
        Assert.Equal(0.5f, frames[2 * Rate - 5], 3);
        Assert.Equal(0.25f, frames[2 * Rate + 5], 3);
    }

    [Fact]
    public void WithSkipSilence_TheFadeEndsWhereTheSoundEnds()
    {
        using var first = TrackSampleSource.Open(Level("a.wav", 8, 0.5f));
        using var second = TrackSampleSource.Open(Level("b.wav", 8, 0f));
        first.Trim(new SilenceTrim(TimeSpan.Zero, TimeSpan.FromSeconds(5))); // the sound ends at 5 s
        var chain = new ChainedSource(first) { Crossfade = TimeSpan.FromSeconds(2) };
        chain.SetNext(second);

        var frames = ReadAll(chain);

        var start = frames.FindIndex(v => v < 0.499f);
        Assert.InRange(start, (int)(2.9 * Rate), (int)(3.1 * Rate));
        Assert.Equal(0f, frames[(int)(5.1 * Rate)], 3);
    }

    [Fact]
    public void ASongEndingInSilence_WithSkipSilence_FadesOutItsSound_NotTheSilence()
    {
        // 5 s of sound, then 3 s of silence; found by the real silence finder, as the engine does.
        var path = _temp.Combine("tail.wav");
        using (var writer = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2)))
        {
            var samples = new float[8 * Rate * 2];
            Array.Fill(samples, 0.5f, 0, 5 * Rate * 2);
            writer.WriteSamples(samples, 0, samples.Length);
        }

        using var first = TrackSampleSource.Open(path);
        using var second = TrackSampleSource.Open(Level("b.wav", 6, 0.25f));
        var trim = SilenceFinder.Find(path);
        first.Trim(trim);
        var chain = new ChainedSource(first) { Crossfade = TimeSpan.FromSeconds(2) };
        chain.SetNext(second);

        var frames = ReadAll(chain);

        // Skip silence ends the song 0.3 s after its last sound (so a soft last note isn't clipped): at 5.3 s. The fade
        // runs 3.3 s → 5.3 s, over the last of the sound; the 2.7 s of silence after it is never played.
        Assert.InRange(trim.End!.Value.TotalSeconds, 5.25, 5.35);
        Assert.Equal(0.5f, frames[(int)(3.2 * Rate)], 3); // before the fade: the first song alone
        Assert.Equal(0.5 * Math.Cos(Math.PI / 4) + 0.25 * Math.Sin(Math.PI / 4), frames[(int)(4.3 * Rate)], 2); // halfway: both
        Assert.Equal(0.25f, frames[(int)(5.5 * Rate)], 3); // after it: the second song in full, no silent gap
        Assert.DoesNotContain(frames.Take(frames.Count - Rate / 10), v => v < 0.2f); // no dip to silence anywhere
        Assert.InRange(frames.Count / (double)Rate, 9.2, 9.4); // 5.3 s + 6 s − 2 s overlap (not 8 + 6 − 2 = 12 s)
    }

    [Fact]
    public void EndingTheFade_CutsTheOldSongOff()
    {
        using var first = TrackSampleSource.Open(Level("a.wav", 4, 0.5f));
        using var second = TrackSampleSource.Open(Level("b.wav", 6, 0f));
        var chain = new ChainedSource(first) { Crossfade = TimeSpan.FromSeconds(2) };
        chain.SetNext(second);
        TrackSampleSource? ended = null;

        var frames = ReadAll(chain, n =>
        {
            if (n == 25) // half a second into the fade
            {
                ended = chain.EndFade();
            }
        });

        Assert.Same(first, ended);
        Assert.Null(chain.Fading);
        Assert.Equal(0f, frames[(int)(2.7 * Rate)], 3);
    }

    // ---------- The player ----------

    private static List<Track> Album(int count, string album, string artist = "A")
    {
        var tracks = TestAudio.Tracks(count);
        tracks.ForEach(t =>
        {
            t.Album = album;
            t.AlbumArtist = artist;
        });
        return tracks;
    }

    [Fact]
    public async Task ACrossfade_OpensTheNextSongAhead_WithTheFadeLength()
    {
        _player.Crossfade = TimeSpan.FromSeconds(5);
        var tracks = TestAudio.Tracks(3);
        tracks[1].Album = "Other";
        await _player.PlayAsync(tracks, 0);

        Assert.Equal(tracks[1].FilePath, _engine.PreparedNext);
        Assert.Equal(TimeSpan.FromSeconds(5), _engine.NextCrossfade);
    }

    [Fact]
    public async Task SongsOfTheSameAlbum_AreNotCrossfaded_UnlessAllowed()
    {
        _player.Crossfade = TimeSpan.FromSeconds(4);
        var tracks = Album(3, "Live at Home");
        await _player.PlayAsync(tracks, 0);
        Assert.Equal(tracks[1].FilePath, _engine.PreparedNext); // still gapless
        Assert.Equal(TimeSpan.Zero, _engine.NextCrossfade);

        _player.KeepAlbumsWhole = false;
        Assert.Equal(TimeSpan.FromSeconds(4), _engine.NextCrossfade);
    }

    [Fact]
    public void SameAlbum_NeedsARealAlbumAndTheSameAlbumArtist()
    {
        var a = new Track { Album = "X", AlbumArtist = "A" };
        Assert.True(PlayerService.SameAlbum(a, new Track { Album = " x ", AlbumArtist = "a" }));
        Assert.False(PlayerService.SameAlbum(a, new Track { Album = "X", AlbumArtist = "B" }));
        Assert.False(PlayerService.SameAlbum(a, new Track { Album = "Y", AlbumArtist = "A" }));
        Assert.False(PlayerService.SameAlbum(new Track(), new Track())); // both Unknown Album
    }

    [Fact]
    public async Task TheLength_IsKeptWithin0To12Seconds_AndOffOpensNothing()
    {
        _player.Crossfade = TimeSpan.FromSeconds(30);
        Assert.Equal(TimeSpan.FromSeconds(12), _player.Crossfade);
        _player.Crossfade = TimeSpan.Zero;

        await _player.PlayAsync(TestAudio.Tracks(2), 0);

        Assert.Null(_engine.PreparedNext);
    }
}
