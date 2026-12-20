using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>Picking up where you left off, and the sleep timer.</summary>
public sealed class PlaybackSessionTests
{
    private readonly FakeAudioEngine _engine = new();
    private readonly PlayerService _player;

    public PlaybackSessionTests() => _player = new PlayerService(_engine, new PlaybackQueue(new Random(1)));

    private static Func<string, Track?> Finder(IEnumerable<Track> tracks)
    {
        var byPath = tracks.ToDictionary(t => t.FilePath, StringComparer.OrdinalIgnoreCase);
        return path => byPath.GetValueOrDefault(path);
    }

    [Fact]
    public async Task ASavedSession_ComesBackPaused_AndPlayStartsWhereItWas()
    {
        var tracks = TestAudio.Tracks(4);
        await _player.PlayAsync(tracks, 1);
        _player.PlayNext([tracks[3]]); // the queue isn't just the list any more: 1, 2, 4, 3, 4
        _engine.Position = TimeSpan.FromSeconds(83.4);
        var session = _player.CaptureSession();

        var engine = new FakeAudioEngine();
        var player = new PlayerService(engine);
        player.RestoreSession(session, Finder(tracks));

        Assert.Equal(_player.Queue.Items.Select(i => i.Track), player.Queue.Items.Select(i => i.Track));
        Assert.Same(tracks[1], player.CurrentTrack);
        Assert.Equal(PlayerState.Stopped, player.State);
        Assert.Empty(engine.Loaded); // nothing is opened until Play (the file stays free for cover and tag writes)
        Assert.Equal(TimeSpan.FromSeconds(83.4), player.Position);

        await player.TogglePlayPauseAsync();
        Assert.Equal(PlayerState.Playing, player.State);
        Assert.Equal(TimeSpan.FromSeconds(83.4), engine.Position);

        await player.NextAsync(); // the next song starts at the beginning
        Assert.Equal(TimeSpan.Zero, engine.Position);
    }

    [Fact]
    public async Task SongsThatAreGone_AreLeftOut_AndTheNextOneBecomesCurrent()
    {
        var tracks = TestAudio.Tracks(4);
        await _player.PlayAsync(tracks, 1);
        _engine.Position = TimeSpan.FromSeconds(50);
        var session = _player.CaptureSession();

        var player = new PlayerService(new FakeAudioEngine());
        player.RestoreSession(session, Finder([tracks[0], tracks[2], tracks[3]])); // the current song was deleted

        Assert.Equal(new[] { tracks[0], tracks[2], tracks[3] }, player.Queue.Items.Select(i => i.Track));
        Assert.Same(tracks[2], player.CurrentTrack);
        Assert.Equal(TimeSpan.Zero, player.Position); // the position belonged to the song that's gone
    }

    [Fact]
    public async Task Shuffle_ComesBackWithItsOrder_AndTurningItOffRestoresTheOriginalOrder()
    {
        var tracks = TestAudio.Tracks(6);
        _player.Shuffle = true;
        await _player.PlayAsync(tracks, 2);
        var shuffled = _player.Queue.Items.Select(i => i.Track).ToList();
        var session = _player.CaptureSession();
        Assert.True(session.Shuffle);

        var player = new PlayerService(new FakeAudioEngine());
        player.RestoreSession(session, Finder(tracks));
        Assert.True(player.Shuffle);
        Assert.Equal(shuffled, player.Queue.Items.Select(i => i.Track));

        player.Shuffle = false;
        Assert.Equal(tracks, player.Queue.Items.Select(i => i.Track));
        Assert.Same(tracks[2], player.CurrentTrack);
    }

    [Fact]
    public void AnEmptyOrDamagedSessionFile_MeansNothingToResume()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "playback.json");
        var store = new PlaybackSessionStore(path);
        Assert.Null(store.Load());

        File.WriteAllText(path, "{ not json");
        Assert.Null(store.Load());

        store.Save(new PlaybackSession { Songs = [@"C:\Music\1.mp3"], Current = 0, PositionSeconds = 12.5 });
        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal(@"C:\Music\1.mp3", Assert.Single(loaded.Songs));
        Assert.Equal(12.5, loaded.PositionSeconds);
    }

    [Fact]
    public async Task SeekingWhileStopped_SetsWhereTheSongStarts()
    {
        var tracks = TestAudio.Tracks(2);
        await _player.PlayAsync(tracks, 0);
        _player.Stop();

        _player.Seek(TimeSpan.FromSeconds(40));
        Assert.Equal(TimeSpan.FromSeconds(40), _player.Position);

        await _player.TogglePlayPauseAsync();
        Assert.Equal(TimeSpan.FromSeconds(40), _engine.Position);
    }

    [Fact]
    public async Task PauseAtEndOfTrack_StopsWithTheNextSongReady()
    {
        var tracks = TestAudio.Tracks(3);
        await _player.PlayAsync(tracks, 0);
        var paused = 0;
        _player.PausedAtEndOfTrack += (_, _) => paused++;
        _player.PauseAtEndOfTrack = true;

        _engine.FinishTrack();

        Assert.Equal(1, paused);
        Assert.False(_player.PauseAtEndOfTrack);
        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Same(tracks[1], _player.CurrentTrack);
        Assert.False(_engine.IsPlaying);

        await _player.TogglePlayPauseAsync();
        Assert.Same(tracks[1], _player.CurrentTrack);
        Assert.Equal(PlayerState.Playing, _player.State);
    }

    [Fact]
    public async Task SleepTimer_FadesOutWithTheTimeLeft_AndPausesExactlyWhenItIsUp()
    {
        var now = new DateTime(2026, 11, 22, 23, 0, 0, DateTimeKind.Utc);
        var timer = new SleepTimer(_player, () => now); // the usual 10 s fade
        var finished = 0;
        timer.Finished += (_, _) => finished++;
        await _player.PlayAsync(TestAudio.Tracks(2), 0);
        var volume = _engine.Volume;

        timer.Start(TimeSpan.FromMinutes(30));
        now = now.AddMinutes(20);
        timer.Tick();
        Assert.Equal(TimeSpan.FromMinutes(10), timer.Remaining);
        Assert.Equal(volume, _engine.Volume);

        now = now.AddMinutes(10).AddSeconds(-10); // the fade starts: nothing pauses yet
        timer.Tick();
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Equal(volume, _engine.Volume, 3);

        now = now.AddSeconds(5); // halfway through the fade
        timer.Tick();
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.InRange(_engine.Volume, volume * 0.45f, volume * 0.55f); // half way down

        now = now.AddSeconds(4.75); // a quarter of a second left: still playing, very quietly
        timer.Tick();
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.True(timer.IsActive);
        Assert.InRange(_engine.Volume, volume * 0.01f, volume * 0.03f);

        now = now.AddSeconds(0.25); // zero: pauses right then
        timer.Tick();
        Assert.Equal(PlayerState.Paused, _player.State);
        Assert.False(_engine.IsPlaying);
        Assert.Equal(volume, _engine.Volume); // the volume is back for when you press Play
        Assert.Equal(SleepTimerMode.Off, timer.Mode);
        Assert.Equal(TimeSpan.Zero, timer.Remaining);
        Assert.Equal(1, finished);

        await _player.TogglePlayPauseAsync();
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Equal(volume, _engine.Volume);
    }

    [Fact]
    public async Task SleepTimer_PausesEvenWhenNoTickCameDuringTheFade()
    {
        var now = DateTime.UtcNow;
        var timer = new SleepTimer(_player, () => now);
        await _player.PlayAsync(TestAudio.Tracks(2), 0);
        var volume = _engine.Volume;
        timer.Start(TimeSpan.FromMinutes(1));

        now = now.AddSeconds(30);
        timer.Tick();
        now = now.AddSeconds(31); // the computer was busy (or asleep) through the whole fade
        timer.Tick();

        Assert.Equal(PlayerState.Paused, _player.State);
        Assert.Equal(volume, _engine.Volume);
        Assert.False(timer.IsActive);
    }

    [Fact]
    public async Task SleepTimer_ChangingTheVolumeDuringTheFade_KeepsFading()
    {
        var now = DateTime.UtcNow;
        var timer = new SleepTimer(_player, () => now);
        await _player.PlayAsync(TestAudio.Tracks(2), 0);
        timer.Start(TimeSpan.FromSeconds(5)); // already halfway through the fade
        timer.Tick();

        _player.Volume = 1;
        Assert.InRange(_engine.Volume, 0.45f, 0.55f);
        Assert.Equal(1.0, _player.Volume); // the setting itself is what was chosen
    }

    [Fact]
    public async Task SleepTimer_TurnedOffDuringTheFade_KeepsPlayingAtFullVolume()
    {
        var now = DateTime.UtcNow;
        var timer = new SleepTimer(_player, () => now, fadeLength: TimeSpan.FromSeconds(2));
        await _player.PlayAsync(TestAudio.Tracks(2), 0);
        var volume = _engine.Volume;
        timer.Start(TimeSpan.FromSeconds(1)); // already inside the fade

        timer.Tick();
        Assert.True(_engine.Volume < volume);
        timer.Cancel();

        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Equal(volume, _engine.Volume);
        Assert.False(timer.IsActive);
    }

    [Fact]
    public async Task SleepTimer_PausedByYouDuringTheFade_StaysPaused_AndPlaysAtFullVolumeAfterwards()
    {
        var now = DateTime.UtcNow;
        var timer = new SleepTimer(_player, () => now);
        var finished = 0;
        timer.Finished += (_, _) => finished++;
        await _player.PlayAsync(TestAudio.Tracks(2), 0);
        var volume = _engine.Volume;
        timer.Start(TimeSpan.FromSeconds(4));
        timer.Tick();

        await _player.TogglePlayPauseAsync(); // paused by hand
        now = now.AddSeconds(4);
        timer.Tick();

        Assert.Equal(PlayerState.Paused, _player.State);
        Assert.Equal(volume, _engine.Volume);
        Assert.Equal(1, finished);
    }

    [Fact]
    public async Task SleepTimer_AtTheEndOfTheSong_PausesThere_AndCanBeTurnedOff()
    {
        var timer = new SleepTimer(_player);
        var finished = 0;
        timer.Finished += (_, _) => finished++;
        var tracks = TestAudio.Tracks(3);
        await _player.PlayAsync(tracks, 0);

        timer.StartEndOfTrack();
        timer.Cancel();
        _engine.FinishTrack();
        Assert.Equal(PlayerState.Playing, _player.State); // turned off: it just went on
        Assert.Same(tracks[1], _player.CurrentTrack);

        timer.StartEndOfTrack();
        _engine.FinishTrack();
        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Same(tracks[2], _player.CurrentTrack);
        Assert.Equal(SleepTimerMode.Off, timer.Mode);
        Assert.Equal(1, finished);
    }
}
