using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

public sealed class PlaybackQueueTests
{
    private static PlaybackQueue NewQueue() => new(new Random(1234));

    private static string[] Titles(IEnumerable<QueueItem> items) => items.Select(i => i.Track.Title).ToArray();

    [Fact]
    public void SetContext_StartsAtChosenTrack_WithRestAsUpNext()
    {
        var tracks = TestAudio.Tracks(5);
        var queue = NewQueue();

        queue.SetContext(tracks, 2);

        Assert.Same(tracks[2], queue.Current!.Track);
        Assert.Equal(new[] { "T4", "T5" }, Titles(queue.UpNext));
    }

    [Fact]
    public void MoveNext_AtEnd_StopsWhenRepeatOff_AndWrapsWhenRepeatAll()
    {
        var tracks = TestAudio.Tracks(2);
        var queue = NewQueue();
        queue.SetContext(tracks, 1);

        Assert.Null(queue.MoveNext(userInitiated: false));

        queue.Repeat = RepeatMode.All;
        Assert.Same(tracks[0], queue.MoveNext(userInitiated: false)!.Track);
    }

    [Fact]
    public void RepeatOne_ReplaysOnNaturalEnd_ButNextButtonStillAdvances()
    {
        var tracks = TestAudio.Tracks(3);
        var queue = NewQueue();
        queue.SetContext(tracks, 0);
        queue.Repeat = RepeatMode.One;

        Assert.Same(tracks[0], queue.MoveNext(userInitiated: false)!.Track);
        Assert.Same(tracks[1], queue.MoveNext(userInitiated: true)!.Track);
    }

    [Fact]
    public void MovePrevious_FromTheFirst_GoesToTheLast_WhateverTheRepeatMode()
    {
        var tracks = TestAudio.Tracks(3);
        var queue = NewQueue();
        queue.SetContext(tracks, 0);

        Assert.Same(tracks[2], queue.MovePrevious()!.Track);
        Assert.Same(tracks[1], queue.MovePrevious()!.Track);

        queue.SetContext(tracks, 0);
        queue.Repeat = RepeatMode.All;
        Assert.Same(tracks[2], queue.MovePrevious()!.Track);

        queue.SetContext(tracks, 0);
        queue.Repeat = RepeatMode.One;
        Assert.Same(tracks[2], queue.MovePrevious()!.Track);

        queue.SetContext(tracks.Take(1).ToList(), 0); // one song: it stays
        Assert.Same(tracks[0], queue.MovePrevious()!.Track);
    }

    [Fact]
    public void ShuffleOn_KeepsCurrentTrackFirst_AndKeepsEveryTrackOnce()
    {
        var tracks = TestAudio.Tracks(20);
        var queue = NewQueue();
        queue.SetContext(tracks, 5);

        queue.SetShuffle(true);

        Assert.Equal(0, queue.CurrentIndex);
        Assert.Same(tracks[5], queue.Current!.Track);
        Assert.Equal(tracks.Select(t => t.Title).Order(), queue.Items.Select(i => i.Track.Title).Order());
        Assert.NotEqual(tracks.Where((_, i) => i != 5).Select(t => t.Title), Titles(queue.UpNext));
    }

    [Fact]
    public void ShuffleOff_RestoresOriginalOrder_AndContinuesFromCurrentTrack()
    {
        var tracks = TestAudio.Tracks(10);
        var queue = NewQueue();
        queue.SetContext(tracks, 0);
        queue.SetShuffle(true);
        queue.MoveNext(userInitiated: true);
        queue.MoveNext(userInitiated: true);
        var current = queue.Current!.Track;

        queue.SetShuffle(false);

        Assert.Same(current, queue.Current!.Track);
        Assert.Equal(tracks, queue.Items.Select(i => i.Track));
        Assert.Equal(tracks.IndexOf(current), queue.CurrentIndex);
    }

    [Fact]
    public void PlayingWithShuffleOn_StartsWithTheChosenTrack()
    {
        var tracks = TestAudio.Tracks(10);
        var queue = NewQueue();
        queue.SetShuffle(true);

        queue.SetContext(tracks, 7);

        Assert.Equal(0, queue.CurrentIndex);
        Assert.Same(tracks[7], queue.Current!.Track);
        Assert.Equal(10, queue.Count);
    }

    [Fact]
    public void PlayNext_InsertsAfterCurrent_AndEnqueueAppends()
    {
        var queue = NewQueue();
        queue.SetContext(TestAudio.Tracks(3), 0);

        queue.PlayNext([new Track { Title = "X" }]);
        queue.Enqueue([new Track { Title = "Y" }]);

        Assert.Equal(new[] { "T1", "X", "T2", "T3", "Y" }, Titles(queue.Items));
    }

    [Fact]
    public void InsertRandomly_MixesEachSongIn_WithoutDisturbingTheRest()
    {
        var queue = NewQueue();
        queue.SetContext(TestAudio.Tracks(12), 0);
        var added = Enumerable.Range(1, 6).Select(i => new Track { Title = $"New{i}" }).ToList();

        queue.InsertRandomly(added);

        Assert.Equal(18, queue.Count);
        Assert.Equal("T1", queue.Current!.Track.Title); // the playing song stays put
        var titles = queue.UpNext.Select(i => i.Track.Title).ToList();
        Assert.Equal(Enumerable.Range(2, 11).Select(i => $"T{i}"), titles.Where(t => t.StartsWith('T'))); // old order kept
        Assert.All(added, t => Assert.Contains(t.Title, titles));
        var positions = titles.Select((t, i) => (t, i)).Where(x => x.t.StartsWith("New")).Select(x => x.i).ToList();
        Assert.True(positions.Min() < titles.Count - added.Count, "songs should be mixed in, not just appended");
    }

    [Fact]
    public void InsertRandomly_IntoAnEmptyQueue_QueuesEverySong()
    {
        var queue = NewQueue();

        queue.InsertRandomly(TestAudio.Tracks(3));

        Assert.Equal(3, queue.Count);
        Assert.Null(queue.Current);
    }

    [Fact]
    public void QueuedSongs_SurviveTurningShuffleOff()
    {
        var queue = NewQueue();
        queue.SetContext(TestAudio.Tracks(5), 0);
        queue.SetShuffle(true);

        queue.PlayNext([new Track { Title = "X" }]);
        Assert.Equal("X", queue.Items[1].Track.Title);

        queue.SetShuffle(false);
        Assert.Equal(new[] { "T1", "X", "T2", "T3", "T4", "T5" }, Titles(queue.Items));
    }

    [Fact]
    public void Remove_AndMove_AdjustPositions_AndNeverTouchTheCurrentSong()
    {
        var tracks = TestAudio.Tracks(5);
        var queue = NewQueue();
        queue.SetContext(tracks, 2);

        Assert.False(queue.Remove(queue.Current!));
        Assert.True(queue.Remove(queue.Items[0]));
        Assert.Equal(1, queue.CurrentIndex);
        Assert.Same(tracks[2], queue.Current!.Track);

        Assert.True(queue.Move(queue.Items[^1], queue.CurrentIndex + 1));
        Assert.Equal(new[] { "T2", "T3", "T5", "T4" }, Titles(queue.Items));
    }

    [Fact]
    public void RepeatAllWithShuffle_Reshuffles_WithoutRepeatingTheLastSong()
    {
        var queue = NewQueue();
        queue.SetShuffle(true);
        queue.SetContext(TestAudio.Tracks(6), 0);
        queue.Repeat = RepeatMode.All;
        for (var i = 0; i < 5; i++)
        {
            queue.MoveNext(userInitiated: false);
        }

        var last = queue.Current;
        var next = queue.MoveNext(userInitiated: false);

        Assert.Equal(0, queue.CurrentIndex);
        Assert.NotSame(last, next);
        Assert.Equal(6, queue.Count);
    }

    [Fact]
    public void InsertUpNext_PutsTheSongsWhereTheyWereDropped_InTheirOrder()
    {
        var tracks = TestAudio.Tracks(6);
        var queue = NewQueue();
        queue.SetContext(tracks.Take(4).ToList(), 1); // T2 plays; T3, T4 next

        queue.InsertUpNext([tracks[4], tracks[5]], 1); // between T3 and T4

        Assert.Equal([tracks[2], tracks[4], tracks[5], tracks[3]], queue.UpNext.Select(i => i.Track).ToList());
        Assert.Same(tracks[1], queue.Current!.Track);
    }

    [Fact]
    public void InsertUpNext_PastTheEnd_GoesToTheEnd_AndOnAnEmptyQueue_StartsIt()
    {
        var tracks = TestAudio.Tracks(4);
        var queue = NewQueue();
        queue.SetContext(tracks.Take(2).ToList(), 0);

        queue.InsertUpNext([tracks[2]], int.MaxValue);
        queue.InsertUpNext([tracks[3]], -5); // before the start: right after the current one

        Assert.Equal([tracks[3], tracks[1], tracks[2]], queue.UpNext.Select(i => i.Track).ToList());

        var empty = NewQueue();
        empty.InsertUpNext([tracks[0], tracks[1]], int.MaxValue);
        Assert.Equal(2, empty.Count);
        Assert.Same(tracks[0], empty.MoveNext(userInitiated: true)!.Track);
    }

    [Fact]
    public void InsertUpNext_WithShuffle_TurningShuffleOff_KeepsThemAfterTheSongTheyFollowed()
    {
        var tracks = TestAudio.Tracks(8);
        var queue = NewQueue();
        queue.SetShuffle(true);
        queue.SetContext(tracks.Take(6).ToList(), 0);
        var before = queue.UpNext.First().Track; // the song the new one will follow

        queue.InsertUpNext([tracks[7]], 1);
        Assert.Same(tracks[7], queue.UpNext.ElementAt(1).Track);

        queue.SetShuffle(false);
        var order = queue.Snapshot().Order.ToList();
        Assert.Equal(order.IndexOf(before) + 1, order.IndexOf(tracks[7]));
    }
}
