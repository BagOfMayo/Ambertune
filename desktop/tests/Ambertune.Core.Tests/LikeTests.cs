using Microsoft.Data.Sqlite;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

/// <summary>Liked songs and playlists, and playlists' own covers.</summary>
public sealed class LikeTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;
    private readonly CoverStore _store;

    public LikeTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
        _store = new CoverStore(_temp.Combine("covers"));
    }

    public void Dispose() => _temp.Dispose();

    private static Track Song(string title, string? cover = null) => new()
    {
        FilePath = $@"C:\Music\{title}.mp3",
        Title = title,
        Artist = "Artist",
        Duration = TimeSpan.FromMinutes(3),
        DateAddedUtcTicks = 1,
        EmbeddedCoverId = cover,
    };

    private async Task<(LibraryService Library, LikeService Likes, PlaylistService Playlists)> OpenAsync()
    {
        var library = new LibraryService(_tracks, new LibraryScanner(_tracks, _store));
        var likes = new LikeService(new LikeRepository(_database), library);
        await likes.LoadAsync();
        await library.LoadCacheAsync();
        var playlists = new PlaylistService(new PlaylistRepository(_database), library);
        await playlists.LoadAsync();
        return (library, likes, playlists);
    }

    private static Track Find(LibraryService library, string title) => library.Tracks.Single(t => t.Title == title);

    [Fact]
    public async Task LikedSongs_AreSaved_AndComeBackAfterRestart_MostRecentFirst()
    {
        _tracks.Upsert([Song("A"), Song("B"), Song("C")]);
        var (library, likes, _) = await OpenAsync();

        likes.SetLiked([Find(library, "A")], true);
        likes.SetLiked([Find(library, "C"), Find(library, "B")], true); // together: C counts as the more recent
        likes.SetLiked([Find(library, "A")], false);
        Assert.Equal(0, likes.SetLiked([Find(library, "B")], true)); // liked already: nothing changes

        var (reopened, reloaded, _) = await OpenAsync();
        Assert.Equal(["C", "B"], reloaded.LikedTracks.Select(t => t.Title));
        Assert.False(Find(reopened, "A").IsLiked);
        Assert.True(Find(reopened, "B").IsLiked);
    }

    [Fact]
    public async Task ALikedSongThatLeavesTheLibrary_IsLikedAgainWhenItComesBack()
    {
        _tracks.Upsert([Song("Here"), Song("Away")]);
        var (library, likes, _) = await OpenAsync();
        likes.SetLiked(library.Tracks.ToList(), true);
        var changes = 0;
        likes.Changed += (_, _) => changes++;

        _tracks.DeleteByPaths([Song("Away").FilePath]); // e.g. the drive was unplugged during a scan
        await library.LoadCacheAsync();
        Assert.Equal(["Here"], likes.LikedTracks.Select(t => t.Title));

        _tracks.Upsert([Song("Away")]); // a new song object for the same file
        await library.LoadCacheAsync();
        Assert.True(Find(library, "Away").IsLiked);
        Assert.Equal(2, likes.LikedTracks.Count);
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task RenamingAFileInAmbertune_KeepsItsLike()
    {
        var music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
        var path = Path.Combine(music, "Old Name.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        TestAudio.Tag(path, title: "Old Name", artist: "Artist");
        var scanner = new LibraryScanner(_tracks, _store);
        scanner.Scan(music, []);
        var (library, likes, _) = await OpenAsync();
        var edits = new TagEditService(library, scanner, _tracks, new PendingTagWriteRepository(_database), new PlaylistRepository(_database));
        var song = library.Tracks.Single();
        likes.SetLiked([song], true);

        await edits.SaveAsync([(song, new TagChanges { Title = "New Name" })], renameFiles: true);

        var renamed = Path.Combine(music, "Artist - New Name.mp3");
        Assert.Equal(renamed, song.FilePath);
        Assert.True(song.IsLiked);
        Assert.Equal([renamed], new LikeRepository(_database).GetAll().Keys);
        var (reopened, reloaded, _) = await OpenAsync();
        Assert.Same(reopened.FindTrack(renamed), Assert.Single(reloaded.LikedTracks));
    }

    [Fact]
    public async Task LikedAlbums_AreSaved_ComeBackAfterRestart_AndFollowARename()
    {
        Track OnAlbum(string title, string album) => new()
        {
            FilePath = $@"C:\Music\{album}\{title}.mp3", Title = title, Artist = "Band", Album = album,
            Duration = TimeSpan.FromMinutes(3), DateAddedUtcTicks = 1,
        };
        _tracks.Upsert([OnAlbum("One", "Night"), OnAlbum("Two", "Night"), OnAlbum("Three", "Day")]);
        var (library, likes, _) = await OpenAsync();
        var index = LibraryIndex.Build(library.Tracks);
        var night = index.Albums.Single(a => a.Title == "Night");
        var changes = 0;
        likes.AlbumsChanged += (_, _) => changes++;

        likes.SetLiked(night, true);
        likes.SetLiked(night, true); // no change
        Assert.True(night.IsLiked);
        Assert.Equal(1, changes);

        var (reopened, reloaded, _) = await OpenAsync();
        var rebuilt = LibraryIndex.Build(reopened.Tracks);
        rebuilt.ApplyLikes(reloaded.AlbumLikes);
        Assert.Equal(["Night"], rebuilt.AllAlbums.Where(a => a.IsLiked).Select(a => a.Title));

        reloaded.RenameAlbum(night.Key, "band\u001Fmidnight"); // its songs were all renamed together
        var (_, afterRename, _) = await OpenAsync();
        Assert.Equal(["band\u001Fmidnight"], afterRename.AlbumLikes.Keys);

        var renamed = rebuilt.Albums.Single(a => a.Title == "Night");
        afterRename.SetLiked(renamed, false); // not liked under its old key any more: nothing to remove there
        var (_, final, _) = await OpenAsync();
        Assert.Single(final.AlbumLikes);
    }

    [Fact]
    public async Task PlaylistLikesAndCovers_AreSaved_AndAPlaylistWithoutItsOwnCoverShowsItsFirstSongsCover()
    {
        _tracks.Upsert([Song("Plain"), Song("Pictured", cover: "song.jpg")]);
        var (library, _, playlists) = await OpenAsync();
        var mix = playlists.Create("Mix");
        var other = playlists.Create("Other");
        playlists.Add(mix, [Find(library, "Plain"), Find(library, "Pictured")]);
        Assert.Equal("song.jpg", mix.CoverId); // the first song that has a cover

        var liked = new List<Playlist>();
        playlists.LikedChanged += (_, p) => liked.Add(p);
        playlists.SetLiked(mix, true);
        playlists.SetLiked(mix, true); // no change, no event
        playlists.SetCover(mix, "own.jpg");
        Assert.Equal("own.jpg", mix.CoverId);
        Assert.Equal([mix], liked);

        var (_, _, reopened) = await OpenAsync();
        var loaded = reopened.Playlists.Single(p => p.Name == "Mix");
        Assert.True(loaded.IsLiked);
        Assert.Equal(("own.jpg", "own.jpg"), (loaded.OwnCoverId, loaded.CoverId));
        Assert.False(reopened.Playlists.Single(p => p.Name == "Other").IsLiked);

        reopened.SetCover(loaded, null);
        reopened.SetLiked(loaded, false);
        var (_, _, again) = await OpenAsync();
        var back = again.Playlists.Single(p => p.Name == "Mix");
        Assert.Equal((false, (string?)null, "song.jpg"), (back.IsLiked, back.OwnCoverId, back.CoverId));
        Assert.NotNull(other);
    }

    [Fact]
    public async Task APlaylistsCover_FollowsItsSongs_WhenTheyGetNewCovers()
    {
        _tracks.Upsert([Song("First")]);
        var (library, _, playlists) = await OpenAsync();
        var mix = playlists.Create("Mix");
        playlists.Add(mix, [Find(library, "First")]);
        var raised = 0;
        mix.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(Playlist.CoverId) ? 1 : 0;

        mix.Entries[0].Track.EmbeddedCoverId = "new.jpg";
        mix.RefreshCover(); // what the playlist service does when the library reports new covers
        Assert.Equal("new.jpg", mix.CoverId);
        Assert.Equal(1, raised);
    }

    [Fact]
    public async Task APlaylistsOwnCover_IsKeptByTheCleanupWhileThePlaylistExists()
    {
        var data = TestAudio.FakeJpeg(7);
        var coverId = _store.Save(data, protectFromCleanup: false);
        var (_, _, playlists) = await OpenAsync();
        var mix = playlists.Create("Mix");
        playlists.SetCover(mix, coverId);
        var cleanup = new CoverCleanupService(_store, _database);
        var none = new HashSet<string>();

        cleanup.Run(TimeSpan.Zero, none, none, DateTime.UtcNow, dryRun: false);
        Assert.True(_store.Exists(coverId));

        playlists.Delete(mix);
        cleanup.Run(TimeSpan.Zero, none, none, DateTime.UtcNow, dryRun: false);
        Assert.False(_store.Exists(coverId));
    }

    [Fact]
    public void ALibraryFromTheLastVersion_IsUpgraded_KeepingItsPlaylists()
    {
        // Turn the new database back into the previous version (7): no likes, no playlist columns for them.
        var path = _temp.Combine("old.db");
        var database = new LibraryDatabase(path);
        using (var connection = database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                DROP TABLE liked_songs;
                DROP TABLE liked_albums;
                ALTER TABLE playlists DROP COLUMN liked_utc;
                ALTER TABLE playlists DROP COLUMN cover_id;
                INSERT INTO playlists (name, created_utc, modified_utc) VALUES ('Old mix', 1, 1);
                PRAGMA user_version = 7;
                """;
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var upgraded = new LibraryDatabase(path);

        var record = Assert.Single(new PlaylistRepository(upgraded).GetAll());
        Assert.Equal(("Old mix", (long?)null, (string?)null), (record.Name, record.LikedUtcTicks, record.CoverId));
        Assert.Empty(new LikeRepository(upgraded).GetAll());
        new LikeRepository(upgraded).Add([KeyValuePair.Create(@"C:\Music\a.mp3", 5L)]);
        Assert.Equal(5, new LikeRepository(upgraded).GetAll()[@"c:\music\A.MP3"]); // paths compare like Windows does
    }
}
