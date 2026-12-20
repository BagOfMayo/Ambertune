using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;

namespace Ambertune.Core.Tests;

public sealed class CoverServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;
    private readonly CoverStore _store;
    private readonly string _music;

    public CoverServiceTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
        _store = new CoverStore(_temp.Combine("covers"));
        _music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private string Song(string title, byte[]? cover = null)
    {
        var path = Path.Combine(_music, title + ".mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        TestAudio.Tag(path, title: title, artist: "Artist", cover: cover);
        return path;
    }

    private static string CoverIdOf(byte[] image) => CoverStore.IdFor(image);

    // Like an app start: scan the music folder into the database, then load the library from it.
    private async Task<(LibraryService Library, CoverService Covers)> OpenAsync()
    {
        var scanner = new LibraryScanner(_tracks, _store);
        scanner.Scan(_music, Known());
        var library = new LibraryService(_tracks, scanner);
        await library.LoadCacheAsync();
        return (library, new CoverService(_store, _tracks, new PendingCoverWriteRepository(_database), library));
    }

    private List<KnownFile> Known() =>
        _tracks.GetAll().Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks)).ToList();

    [Fact]
    public async Task SetCover_PutsTheCoverIntoEveryFile_AndKeepsTheLibraryInSync()
    {
        Song("A");
        Song("B", cover: TestAudio.TinyPng);
        var (library, covers) = await OpenAsync();
        var songs = library.Tracks.OrderBy(t => t.Title).ToList();
        var image = TestAudio.FakeJpeg(1);
        var notified = 0;
        library.CoversChanged += (_, changed) => notified += changed.Count;

        var result = await covers.SetCoverAsync(songs, image);

        Assert.Equal(new CoverResult(2, 2, 0, 0), result);
        Assert.Equal(2, notified);
        foreach (var song in songs)
        {
            Assert.Equal(image, TagReader.Read(song.FilePath).CoverData);
            Assert.Equal(CoverIdOf(image), song.EmbeddedCoverId);
            Assert.Null(song.CustomCoverId); // nothing kept in Ambertune: the file has it
            var file = new FileInfo(song.FilePath);
            Assert.Equal(file.Length, song.FileSize);
            Assert.Equal(file.LastWriteTimeUtc.Ticks, song.ModifiedUtcTicks);
        }

        // The database knows the new file state, so the next scan has nothing to read again.
        Assert.All(_tracks.GetAll(), t => Assert.Equal((CoverIdOf(image), (string?)null), (t.EmbeddedCoverId!, t.CustomCoverId)));
        Assert.Equal(0, new LibraryScanner(_tracks, _store).Scan(_music, Known()).FilesRead);
        Assert.False(covers.HasWaitingWrites);
        Assert.Empty(new PendingCoverWriteRepository(_database).GetAll());
    }

    [Fact]
    public async Task FileInUse_GetsItsCoverOnceReleased_EvenAfterARestart()
    {
        Song("A");
        var busy = Song("B");
        var (library, covers) = await OpenAsync();
        var songs = library.Tracks.OrderBy(t => t.Title).ToList();
        var image = TestAudio.FakeJpeg(1);

        CoverResult result;
        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.Read)) // like the player holding its song
        {
            result = await covers.SetCoverAsync(songs, image);
            Assert.True(covers.HasWaitingWrites);
            await covers.RetryWaitingAsync(); // still in use: stays queued
            Assert.True(covers.HasWaitingWrites);
        }

        Assert.Equal(new CoverResult(2, 1, 1, 0), result);
        Assert.Equal(CoverIdOf(image), songs[1].CoverId); // shown meanwhile
        Assert.Null(TagReader.Read(busy).CoverData);

        // The app was closed before the file was free: the queued write survives the restart.
        var (library2, covers2) = await OpenAsync();
        await covers2.RetryWaitingAsync();
        Assert.Equal(image, TagReader.Read(busy).CoverData);
        var reloaded = library2.FindTrack(busy)!;
        Assert.Equal(CoverIdOf(image), reloaded.EmbeddedCoverId);
        Assert.Null(reloaded.CustomCoverId);
        Assert.False(covers2.HasWaitingWrites);
    }

    [Fact]
    public async Task FlushWaiting_WritesQueuedCoversSynchronously()
    {
        var path = Song("A");
        var (library, covers) = await OpenAsync();
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await covers.SetCoverAsync([library.Tracks.Single()], TestAudio.FakeJpeg(1));
        }

        covers.FlushWaiting(TimeSpan.FromSeconds(5)); // what the app does when it closes, after stopping playback

        Assert.Equal(TestAudio.FakeJpeg(1), TagReader.Read(path).CoverData);
        Assert.False(covers.HasWaitingWrites);
    }

    [Fact]
    public async Task ReadOnlyFile_KeepsItsOldCover_AndAmbertuneKeepsNothing()
    {
        var path = Song("A", cover: TestAudio.TinyPng);
        var (library, covers) = await OpenAsync();
        var song = library.Tracks.Single();
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var result = await covers.SetCoverAsync([song], TestAudio.FakeJpeg(1));

            Assert.Equal(new CoverResult(1, 0, 0, 1), result);
            Assert.Equal(CoverIdOf(TestAudio.TinyPng), song.CoverId);
            Assert.Null(song.CustomCoverId);
            Assert.Null(_tracks.GetAll().Single().CustomCoverId);
            Assert.Equal(TestAudio.TinyPng, TagReader.Read(path).CoverData);
            Assert.False(covers.HasWaitingWrites);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task ANewerChoice_ReplacesAQueuedWrite()
    {
        var path = Song("A");
        var (library, covers) = await OpenAsync();
        var song = library.Tracks.Single();
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await covers.SetCoverAsync([song], TestAudio.FakeJpeg(1));
            await covers.SetCoverAsync([song], TestAudio.FakeJpeg(2)); // changed their mind while it was still playing
        }

        await covers.RetryWaitingAsync();

        Assert.Equal(TestAudio.FakeJpeg(2), TagReader.Read(path).CoverData);
        Assert.Equal(CoverIdOf(TestAudio.FakeJpeg(2)), song.CoverId);
        Assert.Empty(new PendingCoverWriteRepository(_database).GetAll());
    }

    [Fact]
    public async Task ACoverTheFileAlreadyHas_IsNotWrittenAgain()
    {
        var path = Song("A", cover: TestAudio.TinyPng);
        var (library, covers) = await OpenAsync();
        var time = File.GetLastWriteTimeUtc(path);

        var result = await covers.SetCoverAsync([library.Tracks.Single()], TestAudio.TinyPng);

        Assert.Equal(new CoverResult(1, 1, 0, 0), result);
        Assert.Equal(time, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void Upgrading_DropsCoversKeptInAmbertuneOnly_ButKeepsOnesWaitingForTheirFile()
    {
        // A version-5 library: one song with an Ambertune-only cover, one whose cover waits to be written.
        var path = _temp.Combine("v5.db");
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE tracks (id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    file_size INTEGER NOT NULL, modified_utc INTEGER NOT NULL, title TEXT NOT NULL, artist TEXT NOT NULL,
                    album TEXT NOT NULL, album_artist TEXT, track_number INTEGER NOT NULL DEFAULT 0,
                    disc_number INTEGER NOT NULL DEFAULT 0, year INTEGER NOT NULL DEFAULT 0, genre TEXT,
                    duration_ms INTEGER NOT NULL DEFAULT 0, embedded_cover TEXT, custom_cover TEXT, date_added INTEGER NOT NULL);
                CREATE TABLE playlists (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, created_utc INTEGER NOT NULL, modified_utc INTEGER NOT NULL);
                CREATE TABLE playlist_entries (playlist_id INTEGER NOT NULL, position INTEGER NOT NULL, path TEXT NOT NULL, PRIMARY KEY (playlist_id, position));
                CREATE TABLE pending_cover_writes (path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE, cover_id TEXT NOT NULL);
                CREATE TABLE artwork (kind TEXT NOT NULL, group_key TEXT NOT NULL, cover_id TEXT NOT NULL, unused_since INTEGER, PRIMARY KEY (kind, group_key));
                CREATE TABLE pending_tag_writes (path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE, changes TEXT NOT NULL);
                CREATE TABLE unused_covers (cover_id TEXT NOT NULL PRIMARY KEY, since_utc INTEGER NOT NULL);
                CREATE TABLE removed_track_covers (path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE, cover_id TEXT NOT NULL, removed_utc INTEGER NOT NULL);
                INSERT INTO tracks (path, file_size, modified_utc, title, artist, album, custom_cover, date_added) VALUES
                    ('C:\Music\app-only.mp3', 1, 1, 'A', 'X', 'Y', 'only-in-ambertune.jpg', 1),
                    ('C:\Music\playing.mp3', 1, 1, 'B', 'X', 'Y', 'waiting.jpg', 1);
                INSERT INTO pending_cover_writes VALUES ('C:\Music\playing.mp3', 'waiting.jpg');
                PRAGMA user_version = 5;
                """;
            command.ExecuteNonQuery();
        }

        var tracks = new TrackRepository(new LibraryDatabase(path)).GetAll().OrderBy(t => t.Title).ToList();

        Assert.Null(tracks[0].CustomCoverId);
        Assert.Equal("waiting.jpg", tracks[1].CustomCoverId);
    }
}
