using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>Undo: the history, and putting back what each kind of change took away.</summary>
public sealed class UndoTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;
    private readonly CoverStore _store;

    public UndoTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
        _store = new CoverStore(_temp.Combine("covers"));
    }

    public void Dispose() => _temp.Dispose();

    // ----- The history -----

    [Fact]
    public async Task History_UndoesTheNewestFirst_OrAGivenStep_EachOnce()
    {
        var history = new UndoHistory(limit: 3);
        var done = new List<string>();
        UndoStep Step(string name) => history.Add(name, () => { done.Add(name); return Task.FromResult($"undid {name}"); });
        var a = Step("A");
        Step("B");
        var c = Step("C");
        Step("D"); // the oldest (A) is forgotten: only 3 are kept

        Assert.Equal(["B", "C", "D"], history.Steps.Select(s => s.Description));
        Assert.Null(await history.UndoAsync(a));
        Assert.Equal("undid D", await history.UndoAsync());
        Assert.Equal("undid B", await history.UndoAsync(history.Steps[0])); // a toast's own Undo button
        Assert.Equal("undid C", await history.UndoAsync(c));
        Assert.Equal(["D", "B", "C"], done);
        Assert.False(history.CanUndo);
        Assert.Null(await history.UndoAsync());
    }

    [Fact]
    public async Task History_AFailingStep_IsForgotten_AndTheErrorPassedOn()
    {
        var history = new UndoHistory();
        history.Add("works", () => Task.FromResult("ok"));
        history.Add("fails", () => throw new IOException("disk gone"));

        await Assert.ThrowsAsync<IOException>(() => history.UndoAsync());
        Assert.Equal("ok", await history.UndoAsync());
        Assert.Empty(history.Steps);
    }

    // ----- The queue -----

    private static string[] Titles(IEnumerable<QueueItem> items) => items.Select(i => i.Track.Title).ToArray();

    [Fact]
    public void QueueRemovals_GoBackWhereTheyWere_EvenAfterTheQueueMovedOn()
    {
        var queue = new PlaybackQueue(new Random(1));
        queue.SetContext(TestAudio.Tracks(6), 1); // T2 plays; T3..T6 next

        var removed = queue.RemoveItems([queue.Items[3], queue.Items[4], queue.Items[1]]); // T4, T5 and T2 (playing: stays)
        Assert.Equal(["T4", "T5"], removed.Select(r => r.Item.Track.Title));
        Assert.Equal(["T1", "T2", "T3", "T6"], Titles(queue.Items));

        queue.MoveNext(userInitiated: true); // T3 plays now
        Assert.Equal(2, queue.PutBack(removed));
        Assert.Equal(["T1", "T2", "T3", "T4", "T5", "T6"], Titles(queue.Items));
        Assert.Equal("T3", queue.Current!.Track.Title);
        Assert.Equal(0, queue.PutBack(removed)); // back already
    }

    [Fact]
    public void QueueRemovals_WhoseNeighbourIsGone_ComeUpNext()
    {
        var queue = new PlaybackQueue(new Random(1));
        queue.SetContext(TestAudio.Tracks(5), 0);
        var t4 = queue.RemoveItems([queue.Items[3]]); // after T3
        queue.RemoveItems([queue.Items[2]]); // T3 goes too, for good

        queue.PutBack(t4);
        Assert.Equal(["T1", "T2", "T4", "T5"], Titles(queue.Items));
        Assert.Equal("T1", queue.Current!.Track.Title);
    }

    [Fact]
    public void ClearQueue_IsUndone_WithTheSongsPlayedBefore_AndTheShuffleOrder()
    {
        var queue = new PlaybackQueue(new Random(7));
        queue.SetContext(TestAudio.Tracks(6), 0);
        queue.SetShuffle(true);
        queue.MoveNext(userInitiated: true);
        queue.MoveNext(userInitiated: true);
        var before = Titles(queue.Items);
        var current = queue.Current;

        var removed = queue.ClearAllButCurrent();
        Assert.Equal(5, removed.Count);
        Assert.Equal(6, queue.PutBack(removed) + 1);
        Assert.Equal(before, Titles(queue.Items));
        Assert.Same(current, queue.Current);

        queue.SetShuffle(false); // shuffle off: the original order is back too
        Assert.Equal(["T1", "T2", "T3", "T4", "T5", "T6"], Titles(queue.Items));
    }

    [Fact]
    public void ClearQueue_AfterTheLastSong_IsUndone()
    {
        var queue = new PlaybackQueue(new Random(1));
        queue.SetContext(TestAudio.Tracks(3), 0);
        queue.MoveNext(userInitiated: false);
        queue.MoveNext(userInitiated: false);
        queue.MoveNext(userInitiated: false); // past the end: stopped, T3 stays current

        var removed = queue.ClearAllButCurrent();
        Assert.Equal(["T3"], Titles(queue.Items));
        queue.PutBack(removed);
        Assert.Equal(["T1", "T2", "T3"], Titles(queue.Items));
        Assert.Equal("T3", queue.Current!.Track.Title);
    }

    // ----- Playlists -----

    private static Track Song(string title) => new()
    {
        FilePath = $@"C:\Music\{title}.mp3",
        Title = title,
        Artist = "Artist",
        Duration = TimeSpan.FromMinutes(3),
        DateAddedUtcTicks = 1,
    };

    private async Task<(LibraryService Library, PlaylistService Playlists, LikeService Likes)> OpenAsync()
    {
        var library = new LibraryService(_tracks, new LibraryScanner(_tracks, _store));
        var likes = new LikeService(new LikeRepository(_database), library);
        await likes.LoadAsync();
        await library.LoadCacheAsync();
        var playlists = new PlaylistService(new PlaylistRepository(_database), library, _store);
        await playlists.LoadAsync();
        return (library, playlists, likes);
    }

    [Fact]
    public async Task PlaylistRemovals_AreUndone_InTheirPlaces_AndSaved()
    {
        _tracks.Upsert([Song("A"), Song("B"), Song("C"), Song("D")]);
        var (library, playlists, _) = await OpenAsync();
        var mix = playlists.Create("Mix");
        playlists.Add(mix, library.Tracks.OrderBy(t => t.Title).ToList());

        var removed = playlists.Remove(mix, [mix.Entries[3], mix.Entries[0]]);
        Assert.Equal([(0, "A"), (3, "D")], removed.Select(r => (r.Index, Path.GetFileNameWithoutExtension(r.FilePath))));
        Assert.Equal(["B", "C"], mix.Entries.Select(e => e.Track.Title));

        playlists.Add(mix, [library.Tracks.Single(t => t.Title == "D")]); // D is added back by hand meanwhile
        Assert.Equal(1, playlists.PutBack(mix, removed)); // so only A comes back (each song once)
        Assert.Equal(["A", "B", "C", "D"], mix.Entries.Select(e => e.Track.Title));

        var (_, reopened, _) = await OpenAsync();
        Assert.Equal(["A", "B", "C", "D"], reopened.Playlists.Single().Entries.Select(e => e.Track.Title));

        playlists.RemoveSongs(mix, [@"C:\Music\b.MP3", @"C:\Music\C.mp3"]); // undoing "Add to playlist"
        Assert.Equal(["A", "D"], mix.Entries.Select(e => e.Track.Title));
    }

    [Fact]
    public async Task ADeletedPlaylist_ComesBack_WithItsIdUidSongsLikeAndCover()
    {
        _tracks.Upsert([Song("A"), Song("B")]);
        var (library, playlists, _) = await OpenAsync();
        var trip = playlists.Create("Trip");
        playlists.Add(trip, library.Tracks.OrderBy(t => t.Title).ToList());
        playlists.SetLiked(trip, true);
        var cover = _store.Save(TestAudio.TinyPng);
        playlists.SetCover(trip, cover);
        var stored = new PlaylistRepository(_database).Get(trip.Id)!;

        var record = playlists.Delete(trip)!;
        Assert.Empty(playlists.Playlists);
        Assert.Null(new PlaylistRepository(_database).Get(trip.Id));

        var back = playlists.Restore(record);
        Assert.NotSame(trip, back);
        Assert.Equal((trip.Id, "Trip", trip.LikedUtcTicks, cover), (back.Id, back.Name, back.LikedUtcTicks, back.OwnCoverId));
        Assert.Equal(["A", "B"], back.Entries.Select(e => e.Track.Title));
        Assert.Same(back, playlists.Find(trip.Id));
        Assert.Same(back, playlists.Restore(record)); // twice: still one

        var again = new PlaylistRepository(_database).Get(trip.Id)!;
        Assert.Equal((stored.Uid, stored.CreatedUtcTicks, stored.Paths.Count), (again.Uid, again.CreatedUtcTicks, again.Paths.Count));
    }

    [Fact]
    public async Task ARestoredPlaylist_LeavesOutACoverThatWasCleanedUp()
    {
        var (_, playlists, _) = await OpenAsync();
        var record = playlists.Delete(playlists.Create("Gone cover")) ! with { CoverId = "missing.jpg" };
        Assert.Null(playlists.Restore(record).OwnCoverId);
    }

    // ----- Likes -----

    [Fact]
    public async Task Likes_AreSetBack_WithTheirOldTimes()
    {
        _tracks.Upsert([Song("A"), Song("B")]);
        var (library, playlists, likes) = await OpenAsync();
        var a = library.Tracks.Single(t => t.Title == "A");
        var b = library.Tracks.Single(t => t.Title == "B");
        likes.SetLiked([a], true);
        var aTicks = a.LikedUtcTicks;

        var before = new List<(Track, long?)> { (a, a.LikedUtcTicks), (b, b.LikedUtcTicks) };
        likes.SetLiked([a], false);
        likes.SetLiked([b], true);
        likes.SetLikedTimes(before);
        Assert.Equal((aTicks, (long?)null), (a.LikedUtcTicks, b.LikedUtcTicks));

        var (reopened, _, _) = await OpenAsync();
        Assert.Equal(aTicks, reopened.Tracks.Single(t => t.Title == "A").LikedUtcTicks);
        Assert.False(reopened.Tracks.Single(t => t.Title == "B").IsLiked);

        likes.SetAlbumLikedTime("album/x", 42);
        Assert.Equal(42, likes.AlbumLikes["album/x"]);
        likes.SetAlbumLikedTime("album/x", null);
        Assert.False(likes.AlbumLikes.ContainsKey("album/x"));

        var list = playlists.Create("L");
        playlists.SetLikedTime(list, 99);
        Assert.Equal(99, list.LikedUtcTicks);
    }

    // ----- Song info -----

    [Fact]
    public void UndoingChanges_PutsBackTheOldValues_OfTheChangedFieldsOnly()
    {
        var before = new SongTags("Old title", null, "Album", null, 3, 0, 1999, "Rock") { Lyrics = "Old words" };
        var changes = new TagChanges { Title = "New", Artist = "Someone", TrackNumber = 0, Year = 2024, Lyrics = "" };

        var undo = changes.Undoing(before);
        Assert.Equal(("Old title", "", (int?)3, (int?)1999, "Old words"), (undo.Title, undo.Artist, undo.TrackNumber, undo.Year, undo.Lyrics));
        Assert.Null(undo.Album);
        Assert.Null(undo.Genre);
        Assert.Null(undo.DiscNumber);
        Assert.Equal(before with { }, undo.ApplyTo(changes.ApplyTo(before)));
    }

    [Fact]
    public void ARenameToAGivenName_ReplacesAWaitingRenameByThePattern()
    {
        var waiting = new TagChanges { Title = "X", RenameFile = true };
        var merged = waiting.MergedWith(new TagChanges { FileName = "Old name" });
        Assert.Equal((false, "Old name", "X"), (merged.RenameFile, merged.FileName, merged.Title));
        Assert.False(merged.IsEmpty);
        Assert.False(new TagChanges { FileName = "n" }.IsEmpty);

        var later = merged.MergedWith(new TagChanges { RenameFile = true });
        Assert.Equal((true, (string?)null), (later.RenameFile, later.FileName));
    }

    [Fact]
    public async Task ASaveAndRename_IsUndone_TheFileGetsItsOldNameAndInfoBack()
    {
        var music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
        var path = Path.Combine(music, "track01.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        TestAudio.Tag(path, title: "Ocean Drive", artist: "Kai Rivers");
        var scanner = new LibraryScanner(_tracks, _store);
        scanner.Scan(music, []);
        var library = new LibraryService(_tracks, scanner);
        await library.LoadCacheAsync();
        var playlists = new PlaylistRepository(_database);
        var edits = new TagEditService(library, scanner, _tracks, new PendingTagWriteRepository(_database), playlists);
        var song = library.FindTrack(path)!;
        var before = (await edits.ReadTagsAsync([song]))[0];

        var changes = new TagChanges { Title = "Ocean Drive (Live)" };
        await edits.SaveAsync([(song, changes)], renameFiles: true);
        Assert.Equal("Kai Rivers - Ocean Drive (Live).mp3", Path.GetFileName(song.FilePath));

        var result = await edits.SaveAsync([(song, changes.Undoing(before) with { FileName = "track01" })]);
        Assert.Equal(1, result.Renamed);
        Assert.Equal(path, song.FilePath); // the same song object, under its old name
        Assert.Equal("Ocean Drive", TagReader.ReadTags(path).Title);
        Assert.False(File.Exists(Path.Combine(music, "Kai Rivers - Ocean Drive (Live).mp3")));
    }
}
