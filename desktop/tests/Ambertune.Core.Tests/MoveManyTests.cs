using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>Dragging several selected songs at once in the queue or a playlist.</summary>
public sealed class MoveManyTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private sealed class Item(string name)
    {
        public override string ToString() => name;
    }

    private static string Names<T>(IEnumerable<T> items) => string.Join("", items.Select(i => i!.ToString()));

    [Theory]
    [InlineData("BD", 0, "BDACEF")]     // to the top
    [InlineData("BD", 6, "ACEFBD")]     // to the end
    [InlineData("BD", 5, "ACEBDF")]     // before F
    [InlineData("AF", 3, "BCAFDE")]     // before D: one of them came before it
    [InlineData("DB", 4, "ACBDEF")]     // the list's order, whatever order they were picked in
    [InlineData("BC", 2, "ABCDEF")]     // in among themselves: nothing changes
    [InlineData("BC", 3, "ABCDEF")]
    public void WithMoved_PutsTheBlockWhereTheLineIs(string moved, int insertAt, string expected)
    {
        var items = "ABCDEF".Select(c => new Item(c.ToString())).ToList();
        var picked = moved.Select(c => items.Single(i => i.ToString() == c.ToString())).ToList();

        Assert.Equal(expected, Names(ListOrder.WithMoved(items, picked, insertAt)));
    }

    [Fact]
    public void Queue_MoveMany_KeepsThemAfterTheCurrentSong()
    {
        var tracks = TestAudio.Tracks(6); // T1..T6
        var queue = new PlaybackQueue(new Random(1234));
        queue.SetContext(tracks, 1); // T2 playing; up next T3 T4 T5 T6
        var upNext = queue.UpNext.ToList();
        var changes = 0;
        queue.Changed += (_, _) => changes++;

        Assert.True(queue.MoveMany([upNext[2], upNext[3]], queue.CurrentIndex + 1)); // T5 T6 to the top of up next

        Assert.Equal("T5T6T3T4", string.Concat(queue.UpNext.Select(i => i.Track.Title)));
        Assert.Same(tracks[1], queue.Current!.Track);
        Assert.Equal(1, changes); // one change for the whole move

        Assert.False(queue.MoveMany(queue.UpNext.Take(2).ToList(), 0)); // above the current song: they stay after it (already first)
        Assert.Equal("T5T6T3T4", string.Concat(queue.UpNext.Select(i => i.Track.Title)));
        Assert.Same(tracks[1], queue.Current!.Track);
    }

    [Fact]
    public void Queue_MoveMany_NothingToMove_IsNoChange()
    {
        var tracks = TestAudio.Tracks(4);
        var queue = new PlaybackQueue(new Random(1234));
        queue.SetContext(tracks, 1);

        Assert.False(queue.MoveMany([queue.Current!], queue.CurrentIndex + 3)); // the playing song isn't in up next
        Assert.False(queue.MoveMany(queue.UpNext.Take(2).ToList(), queue.CurrentIndex + 1)); // already there
    }

    [Fact]
    public async Task Playlist_MoveMany_IsSavedOnce_AndComesBack()
    {
        var database = new LibraryDatabase(_temp.Combine("library.db"));
        var tracks = new TrackRepository(database);
        tracks.Upsert(new[] { "A", "B", "C", "D", "E" }.Select(t => new Track { FilePath = $@"C:\Music\{t}.mp3", Title = t, Artist = "X", DateAddedUtcTicks = 1 }).ToList());
        async Task<(LibraryService, PlaylistService)> Open()
        {
            var library = new LibraryService(tracks, new LibraryScanner(tracks, new CoverStore(_temp.Combine("covers"))));
            await library.LoadCacheAsync();
            var service = new PlaylistService(new PlaylistRepository(database), library);
            await service.LoadAsync();
            return (library, service);
        }

        var (library, playlists) = await Open();
        var mix = playlists.Create("Mix");
        playlists.Add(mix, library.Tracks.OrderBy(t => t.Title).ToList());

        Assert.True(playlists.MoveMany(mix, [mix.Entries[0], mix.Entries[2]], 5)); // A and C to the end
        Assert.Equal("BDEAC", string.Concat(mix.Entries.Select(e => e.Track.Title)));
        Assert.False(playlists.MoveMany(mix, [mix.Entries[3], mix.Entries[4]], 5)); // already there

        var (_, reopened) = await Open();
        Assert.Equal("BDEAC", string.Concat(reopened.Playlists.Single().Entries.Select(e => e.Track.Title)));
    }
}
