using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

public sealed class PlayerServiceTests
{
    private readonly FakeAudioEngine _engine = new();
    private readonly PlayerService _player;

    public PlayerServiceTests() => _player = new PlayerService(_engine, new PlaybackQueue(new Random(1)));

    [Fact]
    public async Task PlayAsync_LoadsAndPlaysTheChosenTrack()
    {
        var tracks = TestAudio.Tracks(3);

        await _player.PlayAsync(tracks, 1);

        Assert.Same(tracks[1], _player.CurrentTrack);
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.True(_engine.IsPlaying);
        Assert.Equal(new[] { tracks[1].FilePath }, _engine.Loaded);
    }

    [Fact]
    public async Task TrackEnd_AdvancesToNext_AndStopsAfterTheLastSong()
    {
        var tracks = TestAudio.Tracks(2);
        await _player.PlayAsync(tracks, 0);

        _engine.FinishTrack();
        Assert.Same(tracks[1], _player.CurrentTrack);
        Assert.Equal(PlayerState.Playing, _player.State);

        _engine.FinishTrack();
        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Same(tracks[0], _player.CurrentTrack); // ready to start over
    }

    [Fact]
    public async Task UnplayableFiles_AreSkipped_AndReported()
    {
        var tracks = TestAudio.Tracks(3);
        _engine.Broken.Add(tracks[0].FilePath);
        _engine.Broken.Add(tracks[1].FilePath);
        var errors = new List<Track>();
        _player.PlaybackError += (_, e) => errors.Add(e.Track);

        await _player.PlayAsync(tracks, 0);

        Assert.Same(tracks[2], _player.CurrentTrack);
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Equal(new[] { tracks[0], tracks[1] }, errors);
    }

    [Fact]
    public async Task WhenEveryFileIsBroken_PlaybackStops_InsteadOfLoopingForever()
    {
        var tracks = TestAudio.Tracks(2);
        _engine.Broken.UnionWith(tracks.Select(t => t.FilePath));
        _player.Repeat = RepeatMode.All;

        await _player.PlayAsync(tracks, 0);

        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Equal(2, _engine.Loaded.Count);
    }

    [Fact]
    public async Task Previous_RestartsAfterThreeSeconds_OtherwiseGoesBack()
    {
        var tracks = TestAudio.Tracks(3);
        await _player.PlayAsync(tracks, 1);
        _engine.Position = TimeSpan.FromSeconds(10);

        await _player.PreviousAsync();
        Assert.Same(tracks[1], _player.CurrentTrack);
        Assert.Equal(TimeSpan.Zero, _engine.Position);

        await _player.PreviousAsync();
        Assert.Same(tracks[0], _player.CurrentTrack);
    }

    [Fact]
    public async Task TogglePlayPause_PausesAndResumes()
    {
        await _player.PlayAsync(TestAudio.Tracks(1), 0);

        await _player.TogglePlayPauseAsync();
        Assert.Equal(PlayerState.Paused, _player.State);
        Assert.False(_engine.IsPlaying);

        await _player.TogglePlayPauseAsync();
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.True(_engine.IsPlaying);
    }

    [Fact]
    public async Task OutputFailure_StopsAndReports()
    {
        var errors = 0;
        _player.PlaybackError += (_, _) => errors++;
        await _player.PlayAsync(TestAudio.Tracks(2), 0);

        _engine.Fail(new InvalidOperationException("device removed"));

        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Equal(1, errors);
    }

    [Fact]
    public async Task PlayNext_And_AddToQueue_ShapeWhatPlaysAfterTheCurrentSong()
    {
        var album = TestAudio.Tracks(3);
        var extra = new Track { FilePath = @"C:\Music\extra.mp3", Title = "Extra" };
        var later = new Track { FilePath = @"C:\Music\later.mp3", Title = "Later" };
        await _player.PlayAsync(album, 0);

        _player.AddToQueue([later]);
        _player.PlayNext([extra]);

        Assert.Equal(new[] { "Extra", "T2", "T3", "Later" }, _player.Queue.UpNext.Select(i => i.Track.Title));
        _engine.FinishTrack();
        Assert.Same(extra, _player.CurrentTrack);
    }

    [Fact]
    public async Task QueueOnlySongs_StartWhenPlayIsPressed()
    {
        var song = TestAudio.Tracks(1)[0];

        _player.AddToQueue([song]);
        Assert.Null(_player.CurrentTrack);

        await _player.TogglePlayPauseAsync();
        Assert.Same(song, _player.CurrentTrack);
        Assert.Equal(PlayerState.Playing, _player.State);
    }

    [Fact]
    public async Task PlayQueueItem_JumpsThere_AndRemoveAndMove_EditUpNext()
    {
        var tracks = TestAudio.Tracks(5);
        await _player.PlayAsync(tracks, 0);
        var upNext = _player.Queue.UpNext.ToList(); // T2..T5

        Assert.True(_player.MoveInQueue(upNext[3], 0)); // T5 plays next
        Assert.True(_player.RemoveFromQueue(upNext[1])); // drop T3
        Assert.Equal(new[] { "T5", "T2", "T4" }, _player.Queue.UpNext.Select(i => i.Track.Title));

        await _player.PlayQueueItemAsync(upNext[2]); // T4
        Assert.Same(tracks[3], _player.CurrentTrack);
        Assert.Empty(_player.Queue.UpNext);

        _player.ClearUpNext();
        Assert.Same(tracks[3], _player.CurrentTrack); // clearing never stops the current song
    }

    [Fact]
    public async Task ClearQueue_AlsoRemovesTheSongsPlayedBefore_SoNextDoesNotBringThemBack()
    {
        var tracks = TestAudio.Tracks(5);
        await _player.PlayAsync(tracks, 0);
        await _player.NextAsync();
        await _player.NextAsync(); // T3 plays; T1 and T2 were played before it

        Assert.Equal(4, _player.ClearQueue().Count);
        Assert.Same(tracks[2], _player.CurrentTrack); // the song playing now stays, and keeps playing
        Assert.Equal(PlayerState.Playing, _player.State);
        Assert.Single(_player.Queue.Items);

        await _player.NextAsync(); // nothing left: stop, ready to play T3 again (not T1)
        Assert.Equal(PlayerState.Stopped, _player.State);
        Assert.Same(tracks[2], _player.CurrentTrack);
        await _player.PreviousAsync();
        Assert.Same(tracks[2], _player.CurrentTrack);
        Assert.Empty(_player.ClearQueue()); // nothing else to remove
    }

    [Fact]
    public async Task ClearQueue_WithShuffle_KeepsOnlyTheCurrentSong_AlsoAfterShuffleIsTurnedOff()
    {
        var tracks = TestAudio.Tracks(6);
        _player.Shuffle = true;
        await _player.PlayAsync(tracks, 0);
        await _player.NextAsync();
        var current = _player.CurrentTrack;

        _player.ClearQueue();
        _player.Shuffle = false;

        Assert.Equal(new[] { current }, _player.Queue.Items.Select(i => i.Track));
        Assert.Same(current, _player.CurrentTrack);
    }

    [Fact]
    public void Volume_UsesPerceptualCurve_AndMuteSilences()
    {
        _player.Volume = 0.5;
        Assert.Equal(0.25f, _engine.Volume, 3);

        _player.IsMuted = true;
        Assert.Equal(0f, _engine.Volume);
    }
}
