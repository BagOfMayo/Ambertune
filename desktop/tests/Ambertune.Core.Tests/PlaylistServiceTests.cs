using Microsoft.Data.Sqlite;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

public sealed class PlaylistServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;

    public PlaylistServiceTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
    }

    public void Dispose() => _temp.Dispose();

    private static Track Song(string title) => new()
    {
        FilePath = $@"C:\Music\{title}.mp3",
        Title = title,
        Artist = "Artist",
        Duration = TimeSpan.FromMinutes(3),
        DateAddedUtcTicks = 1,
    };

    private async Task<(LibraryService Library, PlaylistService Playlists)> OpenAsync()
    {
        var library = new LibraryService(_tracks, new LibraryScanner(_tracks, new CoverStore(_temp.Combine("covers"))));
        await library.LoadCacheAsync();
        var playlists = new PlaylistService(new PlaylistRepository(_database), library);
        await playlists.LoadAsync();
        return (library, playlists);
    }

    [Fact]
    public async Task CreateAddMoveRemove_AreSaved_AndComeBackAfterRestart()
    {
        _tracks.Upsert([Song("A"), Song("B"), Song("C")]);
        var (library, playlists) = await OpenAsync();
        var songs = library.Tracks.OrderBy(t => t.Title).ToList();

        var trip = playlists.Create("  Road Trip  ");
        playlists.Add(trip, songs);
        playlists.Move(trip, trip.Entries[2], 0);           // C, A, B
        playlists.Remove(trip, trip.Entries[1]);            // C, B
        Assert.Empty(playlists.Add(trip, [songs[2]]));      // already in it: still C, B

        var (_, reopened) = await OpenAsync();
        var loaded = Assert.Single(reopened.Playlists);
        Assert.Equal("Road Trip", loaded.Name);
        Assert.Equal(new[] { "C", "B" }, loaded.Entries.Select(e => e.Track.Title));
        Assert.All(loaded.Entries, e => Assert.False(e.IsMissing));
    }

    private static string[] Names(PlaylistService playlists) => playlists.Playlists.Select(p => p.Name).ToArray();

    [Fact]
    public async Task Playlists_AreInNameOrder_UntilTheUserMovesOne_ThenTheirOrderIsKept()
    {
        var (_, playlists) = await OpenAsync();
        playlists.Create("Zed");
        playlists.Create("Alpha");
        var mid = playlists.Create("Mid");
        Assert.Equal(["Alpha", "Mid", "Zed"], Names(playlists));
        Assert.True(playlists.IsInNameOrder);

        Assert.True(playlists.Move(playlists.Playlists[2], 0));
        Assert.False(playlists.Move(playlists.Playlists[0], 0)); // already there
        Assert.Equal(["Zed", "Alpha", "Mid"], Names(playlists));
        Assert.False(playlists.IsInNameOrder);

        playlists.Create("Beta");                                // the user's order: a new one goes to the end
        playlists.Rename(playlists.Playlists[1], "Zzz");         // and a renamed one stays where it is
        Assert.Equal(["Zed", "Zzz", "Mid", "Beta"], Names(playlists));

        var record = playlists.Delete(mid)!;
        Assert.Equal(["Zed", "Zzz", "Beta"], Names(playlists));
        playlists.Restore(record);                               // undo: back where it was
        Assert.Equal(["Zed", "Zzz", "Mid", "Beta"], Names(playlists));

        var (_, reopened) = await OpenAsync();
        Assert.Equal(["Zed", "Zzz", "Mid", "Beta"], Names(reopened));

        reopened.SortByName();
        Assert.Equal(["Beta", "Mid", "Zed", "Zzz"], Names(reopened));
        reopened.Create("Aaa");                                  // in name order again: new ones take their place by name
        Assert.Equal(["Aaa", "Beta", "Mid", "Zed", "Zzz"], Names(reopened));
        var (_, again) = await OpenAsync();
        Assert.Equal(["Aaa", "Beta", "Mid", "Zed", "Zzz"], Names(again));
    }

    [Fact]
    public async Task PlaylistsFromBeforePlaylistsHadAnOrder_AreInNameOrder()
    {
        var repository = new PlaylistRepository(_database);
        foreach (var name in new[] { "Ąžuolai", "Zebra", "apple", "Banana" })
        {
            repository.Create(name); // no place in the list yet, as in an older library
        }

        var (_, playlists) = await OpenAsync();
        Assert.Equal(["apple", "Ąžuolai", "Banana", "Zebra"], Names(playlists));
        Assert.Equal([0L, 1L, 2L, 3L], repository.GetAll().OrderBy(r => r.SortOrder).Select(r => r.SortOrder!.Value));
        Assert.Equal(["apple", "Ąžuolai", "Banana", "Zebra"], repository.GetAll().OrderBy(r => r.SortOrder).Select(r => r.Name));
    }

    [Fact]
    public async Task APlaylistHoldsEachSongOnce()
    {
        _tracks.Upsert([Song("A"), Song("B"), Song("C")]);
        var (library, playlists) = await OpenAsync();
        var a = library.FindTrack(@"C:\Music\A.mp3")!;
        var b = library.FindTrack(@"C:\Music\B.mp3")!;
        var c = library.FindTrack(@"C:\Music\C.mp3")!;
        var mix = playlists.Create("Mix");

        Assert.Equal(new[] { a, b }, playlists.Add(mix, [a, b, a])); // a repeat within the songs being added
        Assert.Equal(new[] { c }, playlists.Add(mix, [b, c]));       // B is already there
        Assert.Empty(playlists.Add(mix, [Song("a")]));               // the same file (paths ignore case, like Windows)
        Assert.Empty(playlists.Add(mix, [b]));

        var (_, reopened) = await OpenAsync();
        Assert.Equal(new[] { "A", "B", "C" }, reopened.Playlists.Single().Entries.Select(e => e.Track.Title));
    }

    [Fact]
    public async Task RepeatsSavedByAnEarlierVersion_AreRemovedWhenLoading()
    {
        _tracks.Upsert([Song("A"), Song("B"), Song("C")]);
        var repository = new PlaylistRepository(_database);
        var id = repository.Create("Old mix");
        repository.SaveEntries(id, [@"C:\Music\A.mp3", @"C:\Music\B.mp3", @"C:\Music\a.mp3", @"C:\Music\Gone.mp3", @"C:\Music\C.mp3", @"C:\Music\Gone.mp3", @"C:\Music\B.mp3"]);

        var (_, playlists) = await OpenAsync();

        var mix = playlists.Playlists.Single();
        Assert.Equal(new[] { "A", "B", "Gone", "C" }, mix.Entries.Select(e => e.Track.Title)); // the first copy keeps its place
        Assert.True(mix.Entries[2].IsMissing);
        Assert.Equal(4, repository.GetAll().Single().Paths.Count); // and the fix is saved
    }

    [Fact]
    public async Task ASongRenamedOntoAMissingEntry_IsInThePlaylistOnce()
    {
        _tracks.Upsert([Song("A"), Song("B")]);
        var (library, playlists) = await OpenAsync();
        var a = library.FindTrack(@"C:\Music\A.mp3")!;
        var mix = playlists.Create("Mix");
        playlists.Add(mix, [Song("New"), a, library.FindTrack(@"C:\Music\B.mp3")!]); // "New" is missing for now

        // A is renamed to New.mp3 (what TagEditService does for "Save and rename").
        _tracks.RenamePath(a.FilePath, @"C:\Music\New.mp3");
        library.ApplyRename(@"C:\Music\A.mp3", Song("New"));

        Assert.Equal(new[] { @"C:\Music\New.mp3", @"C:\Music\B.mp3" }, mix.Entries.Select(e => e.FilePath));
        Assert.False(mix.Entries[0].IsMissing);
        var (_, reopened) = await OpenAsync();
        var saved = reopened.Playlists.Single().Entries;
        Assert.Equal(new[] { @"C:\Music\New.mp3", @"C:\Music\B.mp3" }, saved.Select(e => e.FilePath));
        Assert.All(saved, e => Assert.False(e.IsMissing));
    }

    [Fact]
    public async Task MissingFiles_StayAsMissingEntries_AndRelinkWhenTheyReturn()
    {
        _tracks.Upsert([Song("Here")]);
        var (library, playlists) = await OpenAsync();
        var list = playlists.Create("Mix");
        playlists.Add(list, [library.Tracks.Single(), Song("Gone")]); // "Gone" was never in the library

        var gone = list.Entries[1];
        Assert.False(list.Entries[0].IsMissing);
        Assert.True(gone.IsMissing);
        Assert.Equal("Gone", gone.Track.Title);
        Assert.Equal(new[] { "Here" }, list.PlayableTracks.Select(t => t.Title));

        Assert.Equal(TimeSpan.FromMinutes(3), list.Duration); // missing songs don't count

        var relinked = 0;
        playlists.EntriesRelinked += (_, _) => relinked++;
        _tracks.Upsert([Song("Gone")]);                    // the file shows up in the library
        await library.LoadCacheAsync();
        Assert.False(gone.IsMissing);
        Assert.Same(library.FindTrack(@"C:\Music\Gone.mp3"), gone.Track);
        Assert.Equal(TimeSpan.FromMinutes(6), list.Duration);
        Assert.Equal(1, relinked);                         // so pages can refresh their counts
    }

    [Fact]
    public async Task Playlists_AreSortedByName_RenameResorts_AndDeleteRemoves()
    {
        var (_, playlists) = await OpenAsync();
        var zeta = playlists.Create("Zeta");
        playlists.Create("alpha");
        var mid = playlists.Create("Mid");
        Assert.Equal(new[] { "alpha", "Mid", "Zeta" }, playlists.Playlists.Select(p => p.Name));

        playlists.Rename(zeta, "Beta");
        Assert.Equal(new[] { "alpha", "Beta", "Mid" }, playlists.Playlists.Select(p => p.Name));

        playlists.Delete(mid);
        var (_, reopened) = await OpenAsync();
        Assert.Equal(new[] { "alpha", "Beta" }, reopened.Playlists.Select(p => p.Name));
    }

    [Fact]
    public async Task SuggestName_SkipsNamesInUse()
    {
        var (_, playlists) = await OpenAsync();
        Assert.Equal("New playlist", playlists.SuggestName());
        playlists.Create("New playlist");
        playlists.Create("New playlist 2");
        Assert.Equal("New playlist 3", playlists.SuggestName());
    }

    [Fact]
    public void UpgradingAStep1Database_AddsPlaylists_AndKeepsTheLibrary()
    {
        var path = _temp.Combine("old.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE tracks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    file_size INTEGER NOT NULL, modified_utc INTEGER NOT NULL, title TEXT NOT NULL, artist TEXT NOT NULL,
                    album TEXT NOT NULL, album_artist TEXT, track_number INTEGER NOT NULL DEFAULT 0,
                    disc_number INTEGER NOT NULL DEFAULT 0, year INTEGER NOT NULL DEFAULT 0, genre TEXT,
                    duration_ms INTEGER NOT NULL DEFAULT 0, embedded_cover TEXT, custom_cover TEXT, date_added INTEGER NOT NULL);
                INSERT INTO tracks (path, file_size, modified_utc, title, artist, album, date_added)
                VALUES ('C:\Music\old.mp3', 1, 1, 'Old Song', 'Old Artist', 'Old Album', 1);
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var upgraded = new LibraryDatabase(path);

        Assert.Equal("Old Song", Assert.Single(new TrackRepository(upgraded).GetAll()).Title);
        var playlists = new PlaylistRepository(upgraded);
        var id = playlists.Create("Works");
        playlists.SaveEntries(id, [@"C:\Music\old.mp3"]);
        Assert.Equal(@"C:\Music\old.mp3", Assert.Single(Assert.Single(playlists.GetAll()).Paths));
    }
}
