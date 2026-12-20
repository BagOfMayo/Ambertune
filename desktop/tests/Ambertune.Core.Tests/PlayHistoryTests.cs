using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>Counting plays (half the song or 4 minutes of real listening) and the Stats page's numbers.</summary>
public sealed class PlayHistoryTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly PlayRepository _repository;
    private readonly FakeAudioEngine _engine = new();
    private readonly PlayerService _player;
    private readonly PlayHistoryService _history;
    private DateTime _now = new(2026, 11, 23, 20, 0, 0, DateTimeKind.Utc);

    public PlayHistoryTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _repository = new PlayRepository(_database);
        _player = new PlayerService(_engine, new PlaybackQueue(new Random(1)));
        _history = new PlayHistoryService(_repository, _player, utcNow: () => _now);
    }

    public void Dispose() => _temp.Dispose();

    // Time passes in one-second steps, as the app's timer would tick.
    private void Listen(TimeSpan length)
    {
        for (var passed = TimeSpan.Zero; passed < length; passed += TimeSpan.FromSeconds(1))
        {
            _now += TimeSpan.FromSeconds(1);
            _history.Tick();
        }
    }

    [Fact]
    public void NeededFor_IsHalfTheSong_ButNeverMoreThanFourMinutes()
    {
        Assert.Equal(TimeSpan.FromSeconds(90), PlayHistoryService.NeededFor(TimeSpan.FromMinutes(3)));
        Assert.Equal(TimeSpan.FromMinutes(4), PlayHistoryService.NeededFor(TimeSpan.FromMinutes(20)));
        Assert.Equal(TimeSpan.FromSeconds(3), PlayHistoryService.NeededFor(TimeSpan.FromSeconds(6)));
        Assert.Equal(TimeSpan.FromSeconds(30), PlayHistoryService.NeededFor(TimeSpan.Zero)); // length unknown
    }

    [Fact]
    public async Task ASong_CountsOnceHalfOfItWasListenedTo_AndIsStoredWithItsStartTime()
    {
        var tracks = TestAudio.Tracks(2);
        var start = _now;
        await _player.PlayAsync(tracks, 0); // 3 minutes: counts after 90 s

        Listen(TimeSpan.FromSeconds(89));
        Assert.Empty(_history.Plays);

        Listen(TimeSpan.FromSeconds(1));
        var play = Assert.Single(_history.Plays);
        Assert.Equal(tracks[0].FilePath, play.Path);
        Assert.Equal(start.Ticks, play.PlayedUtcTicks);

        Listen(TimeSpan.FromSeconds(30));
        await _player.NextAsync(); // the play is over: it keeps the whole 2 minutes listened
        Assert.Single(_history.Plays);
        var stored = Assert.Single(_repository.GetAll());
        Assert.Equal(120_000, stored.ListenedMs);
        Assert.Equal(120_000, play.ListenedMs);
    }

    [Fact]
    public async Task PausedTime_AndJumpingAhead_DoNotCount()
    {
        var tracks = TestAudio.Tracks(1);
        await _player.PlayAsync(tracks, 0);
        Listen(TimeSpan.FromSeconds(60));

        await _player.TogglePlayPauseAsync(); // pause for 10 minutes
        Listen(TimeSpan.FromMinutes(10));
        _player.Seek(TimeSpan.FromSeconds(170)); // and jump to the end
        Assert.Empty(_history.Plays);

        await _player.TogglePlayPauseAsync();
        Listen(TimeSpan.FromSeconds(30));
        Assert.Single(_history.Plays);
    }

    [Fact]
    public async Task SkippingEarly_DoesNotCount_AndEachSongStartsFromZero()
    {
        var tracks = TestAudio.Tracks(3);
        await _player.PlayAsync(tracks, 0);
        Listen(TimeSpan.FromSeconds(80));
        await _player.NextAsync();
        Listen(TimeSpan.FromSeconds(80));
        await _player.NextAsync();
        Listen(TimeSpan.FromSeconds(95));

        var play = Assert.Single(_history.Plays);
        Assert.Equal(tracks[2].FilePath, play.Path);
    }

    [Fact]
    public async Task RepeatingASong_IsANewPlayEachTime()
    {
        var tracks = TestAudio.Tracks(1);
        _player.Repeat = RepeatMode.One;
        await _player.PlayAsync(tracks, 0);
        Listen(TimeSpan.FromMinutes(3));
        _engine.FinishTrack(); // starts again
        await Task.Yield();
        Listen(TimeSpan.FromMinutes(2));

        Assert.Equal(2, _history.Plays.Count);
        Assert.All(_history.Plays, p => Assert.Equal(tracks[0].FilePath, p.Path));
    }

    [Fact]
    public async Task ALongGap_ThePcWasAsleep_CountsOnlyAFewSeconds()
    {
        var tracks = TestAudio.Tracks(1);
        await _player.PlayAsync(tracks, 0);
        _now += TimeSpan.FromHours(2);
        _history.Tick();

        Assert.Empty(_history.Plays);
    }

    // Ambertune closes (or switches profile) while a song plays: what playback.json keeps, as MainViewModel saves it.
    private PlaybackSession Close(PlayerService player, PlayHistoryService history, TimeSpan position)
    {
        _engine.Position = position;
        var session = player.CaptureSession();
        session.Listen = history.CaptureListen();
        history.Flush();
        return session;
    }

    // Ambertune starts again with that session: the queue and song are back, paused where they were.
    private async Task<(PlayerService Player, PlayHistoryService History, FakeAudioEngine Engine)> ReopenAsync(PlaybackSession session, IReadOnlyList<Track> tracks)
    {
        var engine = new FakeAudioEngine();
        var player = new PlayerService(engine, new PlaybackQueue(new Random(1)));
        var history = new PlayHistoryService(_repository, player, utcNow: () => _now);
        await history.LoadAsync();
        player.RestoreSession(session, path => tracks.FirstOrDefault(t => t.FilePath == path));
        history.ResumeListen(session.Listen);
        return (player, history, engine);
    }

    private void Listen(PlayHistoryService history, TimeSpan length)
    {
        for (var passed = TimeSpan.Zero; passed < length; passed += TimeSpan.FromSeconds(1))
        {
            _now += TimeSpan.FromSeconds(1);
            history.Tick();
        }
    }

    [Fact]
    public async Task ACountedSong_PickedUpWhereItWasLeftAfterARestart_IsNotCountedAgain()
    {
        var tracks = TestAudio.Tracks(2);
        var start = _now;
        await _player.PlayAsync(tracks, 0); // 3 minutes: counts after 90 s
        Listen(TimeSpan.FromSeconds(100));
        Assert.Single(_history.Plays);
        var session = Close(_player, _history, TimeSpan.FromSeconds(30)); // (it was started at 0:30, say)
        Assert.Equal(100_000, session.Listen!.ListenedMs);
        Assert.True(session.Listen.PlayId > 0);

        var (player, history, _) = await ReopenAsync(session, tracks);
        await player.TogglePlayPauseAsync(); // Play: it picks up at 0:30
        Listen(history, TimeSpan.FromSeconds(100)); // more than the 90 s that count a play, again
        await player.NextAsync();

        var play = Assert.Single(_repository.GetAll()); // still one play
        Assert.Equal(200_000, play.ListenedMs); // with all its listening
        Assert.Equal(start.Ticks, play.PlayedUtcTicks);
        Assert.Single(history.Plays);
        Assert.Equal(200_000, Assert.Single(history.Plays).ListenedMs);
        Assert.Empty(_repository.GetShortListens());
    }

    [Fact]
    public async Task ASongNotCountedYet_PickedUpAfterARestart_CountsOnceWithTheListeningOfBothSessions()
    {
        var tracks = TestAudio.Tracks(2);
        await _player.PlayAsync(tracks, 0);
        Listen(TimeSpan.FromSeconds(60)); // not a play yet
        var session = Close(_player, _history, TimeSpan.FromSeconds(60));
        Assert.Equal(60_000, Assert.Single(_repository.GetShortListens()).ListenedMs); // kept as short listening meanwhile

        var (player, history, _) = await ReopenAsync(session, tracks);
        await player.TogglePlayPauseAsync();
        Listen(history, TimeSpan.FromSeconds(29));
        Assert.Empty(history.Plays); // 89 s in all
        Listen(history, TimeSpan.FromSeconds(1));
        var play = Assert.Single(history.Plays); // 90 s: it counts, once
        Assert.Equal(90_000, play.ListenedMs);
        Assert.Empty(_repository.GetShortListens()); // the short listening became part of the play
        Assert.Equal(TimeSpan.FromSeconds(90), history.ListenedTo(tracks[0]));
    }

    [Fact]
    public async Task TheListeningNotSavedYet_GivesTheTimePlayedAsItStands_BeforeAndAfterTheSongCounts()
    {
        var tracks = TestAudio.Tracks(2);
        await _player.PlayAsync(tracks, 0);
        Assert.Null(_history.Unsaved);
        Listen(TimeSpan.FromSeconds(20)); // not saved yet (short listening is saved every 30 s)
        var unsaved = Assert.IsType<ShortListen>(_history.Unsaved);
        Assert.Equal(tracks[0].FilePath, unsaved.Path);
        Assert.Equal(20_000, unsaved.ListenedMs);
        Assert.Equal(TimeSpan.FromSeconds(20), Stats().Listened);

        Listen(TimeSpan.FromSeconds(80)); // counted at 90 s, with 90 s; 10 s more not saved yet
        Assert.Equal(90_000, Assert.Single(_history.Plays).ListenedMs);
        Assert.Equal(10_000, _history.Unsaved!.ListenedMs);
        var stats = Stats();
        Assert.Equal(TimeSpan.FromSeconds(100), stats.Listened);
        Assert.Equal(TimeSpan.FromSeconds(100), Assert.Single(stats.Songs).Listened);
        Assert.Equal(_history.ListenedTo(tracks[0]), stats.Listened);

        await _player.NextAsync(); // the play gets all its listening: nothing left unsaved
        Assert.Equal(100_000, _history.Plays[0].ListenedMs);
        Assert.True(_history.Unsaved is null || _history.Unsaved.Path == tracks[1].FilePath);

        PlayStats Stats()
        {
            var shortListens = _history.Unsaved is { } now ? _history.ShortListens.Append(now) : _history.ShortListens;
            return PlayStats.Compute(_history.Plays, null, p => tracks.FirstOrDefault(t => t.FilePath == p), LibraryIndex.Build(tracks), shortListens);
        }
    }

    [Fact]
    public void AStatsRow_ShowsTheListeningSinceItWasWorkedOut()
    {
        var row = new SongPlays(TestAudio.Tracks(1)[0], 1, 2, 0, TimeSpan.FromSeconds(50));
        var changed = 0;
        row.PropertyChanged += (_, _) => changed++;
        row.ShowLive(TimeSpan.FromSeconds(7));
        row.ShowLive(TimeSpan.FromSeconds(7));
        Assert.Equal(TimeSpan.FromSeconds(57), row.Listened);
        Assert.Equal(TimeSpan.FromSeconds(50), row.WorkedOut);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task AfterARestart_PlayingTheSongFromItsStart_OrAnotherSong_IsANewListen()
    {
        var tracks = TestAudio.Tracks(2);
        await _player.PlayAsync(tracks, 0);
        Listen(TimeSpan.FromSeconds(100)); // counted
        var session = Close(_player, _history, TimeSpan.FromSeconds(100));

        // Played again from the start (a double-click in a list): a new play.
        var (player, history, _) = await ReopenAsync(session, tracks);
        await player.PlayAsync(tracks, 0);
        Listen(history, TimeSpan.FromSeconds(90));
        Assert.Equal(2, history.Plays.Count);

        // Another song first: the listen from last time is forgotten; coming back to the first song later is a new play too.
        var session2 = Close(player, history, TimeSpan.FromSeconds(90));
        var (player3, history3, _) = await ReopenAsync(session2, tracks);
        await player3.PlayAsync(tracks, 1);
        Listen(history3, TimeSpan.FromSeconds(5));
        await player3.PlayAsync(tracks, 0);
        Listen(history3, TimeSpan.FromSeconds(90));
        Assert.Equal(3, history3.Plays.Count(p => p.Path == tracks[0].FilePath));
    }

    [Fact]
    public async Task Plays_AreLoadedAgain_AndFollowARename_AndCanBeCleared()
    {
        var tracks = TestAudio.Tracks(2);
        await _player.PlayAsync(tracks, 0);
        Listen(TimeSpan.FromSeconds(100));
        _history.Flush(); // Ambertune closes

        var reopened = new PlayHistoryService(_repository, new PlayerService(new FakeAudioEngine()), utcNow: () => _now);
        await reopened.LoadAsync();
        var play = Assert.Single(reopened.Plays);
        Assert.Equal(100_000, play.ListenedMs);

        new TrackRepository(_database).RenamePath(tracks[0].FilePath, @"C:\Music\Renamed.mp3");
        Assert.Equal(@"C:\Music\Renamed.mp3", Assert.Single(_repository.GetAll()).Path);

        _history.Clear();
        Assert.Empty(_history.Plays);
        Assert.Empty(_repository.GetAll());
    }

    [Fact]
    public async Task Reload_AfterARestoreAddedPlays_KeepsThePlayGoingOn()
    {
        var tracks = TestAudio.Tracks(1);
        await _player.PlayAsync(tracks, 0);
        Listen(TimeSpan.FromSeconds(100));
        Assert.Single(_history.Plays);

        _repository.Add(@"C:\Music\Restored.mp3", _now.AddDays(-3).Ticks, 60_000); // what a restore added
        await _history.ReloadAsync();
        Assert.Equal([@"C:\Music\Restored.mp3", tracks[0].FilePath], _history.Plays.Select(p => p.Path)); // oldest first

        Listen(TimeSpan.FromSeconds(20));
        _history.Flush(); // the play going on still gets its whole listening time
        Assert.Equal(120_000, _history.Plays[1].ListenedMs);
        Assert.Equal(120_000, _repository.GetAll().Single(p => p.Path == tracks[0].FilePath).ListenedMs);
    }

    [Fact]
    public async Task Reload_AfterARestoreReplacedThePlays_CountsThePlayingSongAgainOnlyAfterEnoughNewListening()
    {
        var tracks = TestAudio.Tracks(1);
        await _player.PlayAsync(tracks, 0);
        Listen(TimeSpan.FromSeconds(100));
        Assert.Single(_history.Plays);

        _repository.Clear(); // a restore replaced the play history
        _repository.Add(@"C:\Music\Restored.mp3", _now.AddDays(-3).Ticks, 60_000);
        await _history.ReloadAsync();
        Assert.Equal(@"C:\Music\Restored.mp3", Assert.Single(_history.Plays).Path);

        Listen(TimeSpan.FromSeconds(60));
        Assert.Single(_history.Plays);
        Listen(TimeSpan.FromSeconds(30));
        Assert.Equal(2, _history.Plays.Count);
    }

    [Fact]
    public async Task Clear_WhileASongPlays_CountsItAgainOnlyAfterEnoughNewListening()
    {
        var tracks = TestAudio.Tracks(1);
        await _player.PlayAsync(tracks, 0);
        Listen(TimeSpan.FromSeconds(100));
        Assert.Single(_history.Plays);

        _history.Clear();
        Listen(TimeSpan.FromSeconds(60));
        Assert.Empty(_history.Plays);
        Listen(TimeSpan.FromSeconds(30));
        Assert.Single(_history.Plays);
    }

    [Fact]
    public void Stats_RankSongsArtistsAndAlbums_ForThePeriod_AndSkipSongsNotInTheLibrary()
    {
        static Track Song(string title, string artist, string album) => new()
        {
            FilePath = $@"C:\Music\{title}.mp3", Title = title, Artist = artist, Album = album, Duration = TimeSpan.FromMinutes(3),
        };

        var a1 = Song("A1", "Alpha", "First");
        var a2 = Song("A2", "Alpha feat. Gamma", "First");
        var b1 = Song("B1", "Beta", "Second");
        var library = new[] { a1, a2, b1 }.ToDictionary(t => t.FilePath, StringComparer.OrdinalIgnoreCase);
        var index = LibraryIndex.Build(library.Values);
        var day = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
        var id = 0;
        PlayRecord Play(Track t, int dayOffset) => new(++id, t.FilePath, day + TimeSpan.FromDays(dayOffset).Ticks, 60_000);
        var plays = new[]
        {
            Play(b1, 0), Play(b1, 1), Play(b1, 2), // Beta's song: 3 plays, long ago
            Play(a1, 10), Play(a2, 11), Play(a1, 12),
            new PlayRecord(++id, @"C:\Music\Gone.mp3", day + TimeSpan.FromDays(13).Ticks, 60_000), // not in the library
        };

        var all = PlayStats.Compute(plays, null, library.GetValueOrDefault, index);
        Assert.Equal(new[] { "B1", "A1", "A2" }, all.Songs.Select(s => s.Track.Title));
        Assert.Equal(new[] { 3, 2, 1 }, all.Songs.Select(s => s.Plays));
        Assert.Equal(new[] { 1, 2, 3 }, all.Songs.Select(s => s.Rank));
        Assert.Equal(6, all.TotalPlays);
        Assert.Equal(TimeSpan.FromMinutes(6), all.Listened);
        Assert.Equal(new[] { "A1", "A2", "A1" }, all.History.Take(3).Select(h => h.Track.Title)); // newest first

        // "Alpha feat. Gamma" counts for Alpha: 3 plays over 2 songs, tied with Beta (3 plays, 1 song).
        Assert.Equal(3, all.Artists.Single(a => a.Name == "Alpha").Plays);
        Assert.Equal(2, all.Artists.Single(a => a.Name == "Alpha").Songs);
        Assert.Equal(new[] { "First", "Second" }, all.Albums.Select(a => a.Album.Title).Order());

        var recent = PlayStats.Compute(plays, day + TimeSpan.FromDays(10).Ticks, library.GetValueOrDefault, index);
        Assert.Equal(new[] { "A1", "A2" }, recent.Songs.Select(s => s.Track.Title));
        Assert.Equal("Alpha", Assert.Single(recent.Artists).Name);
        Assert.Equal("First", Assert.Single(recent.Albums).Album.Title);
        Assert.Equal(2, recent.Albums[0].Songs);
    }

    [Fact]
    public void PeriodStart_IsTheLastSevenOrThirtyDays_OrThisYear()
    {
        var now = new DateTime(2026, 11, 23, 15, 30, 0);
        Assert.Equal(new DateTime(2026, 11, 17), PlayStats.PeriodStart(StatsPeriod.Week, now));
        Assert.Equal(new DateTime(2026, 10, 25), PlayStats.PeriodStart(StatsPeriod.Month, now));
        Assert.Equal(new DateTime(2026, 1, 1), PlayStats.PeriodStart(StatsPeriod.Year, now));
        Assert.Null(PlayStats.PeriodStart(StatsPeriod.AllTime, now));
    }
}
