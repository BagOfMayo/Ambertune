using Microsoft.Data.Sqlite;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Tests;

public sealed class TagEditServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;
    private readonly CoverStore _store;
    private readonly string _music;

    public TagEditServiceTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
        _store = new CoverStore(_temp.Combine("covers"));
        _music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private string Song(string title)
    {
        var path = Path.Combine(_music, title + ".mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        TestAudio.Tag(path, title: title, artist: "Artist", album: "Old Album");
        return path;
    }

    private List<KnownFile> Known() =>
        _tracks.GetAll().Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks)).ToList();

    private async Task<(LibraryService Library, TagEditService Edits)> OpenAsync()
    {
        var scanner = new LibraryScanner(_tracks, _store);
        scanner.Scan(_music, Known());
        var library = new LibraryService(_tracks, scanner);
        await library.LoadCacheAsync();
        return (library, new TagEditService(library, scanner, _tracks, new PendingTagWriteRepository(_database), new PlaylistRepository(_database)));
    }

    [Fact]
    public async Task SaveAndRename_NamesTheFileArtistTitle_AndTheSongAndItsPlaylistsFollow()
    {
        var path = Song("Old Name");
        var (library, edits) = await OpenAsync();
        var song = library.Tracks.Single();
        var playlists = new PlaylistService(new PlaylistRepository(_database), library);
        await playlists.LoadAsync();
        var mix = playlists.Create("Mix");
        playlists.Add(mix, [song]);

        var result = await edits.SaveAsync([(song, new TagChanges { Title = "New Song" })], renameFiles: true);

        var renamed = Path.Combine(_music, "Artist - New Song.mp3");
        Assert.Equal(new TagEditResult(1, 0, 0, 1), result);
        Assert.True(File.Exists(renamed));
        Assert.False(File.Exists(path));
        Assert.Same(song, library.FindTrack(renamed)); // the same song object (the queue keeps it)
        Assert.Null(library.FindTrack(path));
        Assert.Equal(("New Song", renamed), (song.Title, song.FilePath));
        Assert.Equal(renamed, mix.Entries.Single().FilePath);
        Assert.False(mix.Entries.Single().IsMissing);
        Assert.Equal([renamed], new PlaylistRepository(_database).GetAll().Single().Paths);
        Assert.Equal([renamed], _tracks.GetAll().Select(t => t.FilePath));
        Assert.Empty(new LibraryScanner(_tracks, _store).Scan(_music, Known()).RemovedPaths);
    }

    [Fact]
    public async Task Renaming_UsesJustTheTitleWithoutAnArtist_AndNeverOverwrites()
    {
        Song("Taken");
        var path = Song("Other");
        File.Move(Path.Combine(_music, "Taken.mp3"), Path.Combine(_music, "Lone Song.mp3"));
        var (library, edits) = await OpenAsync();
        var song = library.FindTrack(path)!;

        await edits.SaveAsync([(song, new TagChanges { Title = "Lone Song", Artist = "" })], renameFiles: true);

        Assert.Equal(Path.Combine(_music, "Lone Song (2).mp3"), song.FilePath);
        Assert.Equal(Ambertune.Core.Models.Track.UnknownArtist, song.Artist); // the cleared artist stays cleared
        Assert.True(File.Exists(Path.Combine(_music, "Lone Song.mp3")));
    }

    [Fact]
    public async Task Renaming_FollowsThePatternFromSettings_AndABrokenOneFallsBackToArtistTitle()
    {
        var path = Song("Old Name");
        var (library, _) = await OpenAsync();
        var settings = new AppSettings { RenamePattern = "{track}. {title} ({year})" };
        var edits = new TagEditService(library, new LibraryScanner(_tracks, _store), _tracks, new PendingTagWriteRepository(_database),
            new PlaylistRepository(_database), settings);
        var song = library.FindTrack(path)!;

        await edits.SaveAsync([(song, new TagChanges { Title = "Ocean Drive", TrackNumber = 3 })], renameFiles: true);
        Assert.Equal(Path.Combine(_music, "03. Ocean Drive.mp3"), song.FilePath); // no year: "(year)" is left out

        settings.RenamePattern = "{artist} - {album}"; // no {title}: not usable
        Assert.Equal(FileNamePattern.Default, edits.RenamePattern);
        await edits.SaveAsync([(song, new TagChanges { Title = "Ocean Drive 2" })], renameFiles: true);
        Assert.Equal(Path.Combine(_music, "Artist - Ocean Drive 2.mp3"), song.FilePath);
    }

    [Fact]
    public async Task RenamingAFileInUse_WaitsUntilItsFree()
    {
        var path = Song("Playing");
        var (library, edits) = await OpenAsync();
        var song = library.Tracks.Single();

        TagEditResult result;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = await edits.SaveAsync([(song, new TagChanges { Title = "Free Again" })], renameFiles: true);
        }

        Assert.Equal(new TagEditResult(0, 1, 0), result);
        Assert.Equal(path, song.FilePath);
        await edits.RetryWaitingAsync();

        Assert.Equal(Path.Combine(_music, "Artist - Free Again.mp3"), song.FilePath);
        Assert.Same(song, library.FindTrack(song.FilePath));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task TheEditor_ShowsEditsStillWaitingForTheFile()
    {
        var path = Song("A");
        var (library, edits) = await OpenAsync();
        var song = library.Tracks.Single();

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // playing
        {
            await edits.SaveAsync([(song, new TagChanges { Album = "New Album", Year = 2024 })]);
            var shown = (await edits.ReadTagsAsync([song])).Single();

            Assert.Equal(("A", "Artist", "New Album", 2024), (shown.Title, shown.Artist, shown.Album, shown.Year));
            Assert.Equal("Old Album", TagReader.ReadTags(path).Album); // the file itself hasn't changed yet
        }
    }

    [Fact]
    public async Task AFileThatCantBeRead_ShowsWhatTheLibraryKnows()
    {
        var path = Song("A");
        var (library, edits) = await OpenAsync();
        var song = library.Tracks.Single();
        File.WriteAllText(path, "no longer an mp3");

        var shown = (await edits.ReadTagsAsync([song])).Single();

        Assert.Equal(("A", "Artist", "Old Album"), (shown.Title, shown.Artist, shown.Album));
    }

    [Fact]
    public async Task ClearingTheArtist_LeavesUnknownArtist_NotTheAlbumArtist()
    {
        var path = Song("A");
        var (library, edits) = await OpenAsync();
        var song = library.Tracks.Single();

        await edits.SaveAsync([(song, new TagChanges { AlbumArtist = "X" })]);
        Assert.Equal("Artist", song.Artist);
        await edits.SaveAsync([(song, new TagChanges { Artist = "" })]);

        Assert.Equal(Track.UnknownArtist, song.Artist);
        Assert.Equal("X", song.AlbumArtist);
        Assert.Null(TagReader.ReadTags(path).Artist); // what the editor shows: an empty artist field
        Assert.Null(TagReader.Read(path).Artist);     // and a fresh read of the file agrees
        Assert.Equal("X", TagReader.Read(path).AlbumArtist);
        var (reopened, _) = await OpenAsync();
        Assert.Equal(Track.UnknownArtist, reopened.Tracks.Single().Artist);
    }

    [Fact]
    public async Task ClearingTheArtist_OfAFileRenamedToArtistTitle_LeavesUnknownArtist()
    {
        Song("Old Name");
        var (library, edits) = await OpenAsync();
        var song = library.Tracks.Single();

        await edits.SaveAsync([(song, new TagChanges { Title = "Tune" })], renameFiles: true);
        Assert.Equal("Artist - Tune.mp3", Path.GetFileName(song.FilePath));
        await edits.SaveAsync([(song, new TagChanges { Artist = "" })]);

        Assert.Equal(Track.UnknownArtist, song.Artist); // not "Artist" guessed back from the file name
        var reread = LibraryScanner.BuildTrack(new FileInfo(song.FilePath), TagReader.Read(song.FilePath), null);
        Assert.Equal(Track.UnknownArtist, reread.Artist);
        Assert.Equal("Tune", reread.Title);
    }

    [Fact]
    public async Task ALibraryFromTheLastVersion_ReadsAgainSongsWhoseArtistWasFilledIn()
    {
        var fromAlbumArtist = Path.Combine(_music, "Tune.mp3");
        TestAudio.WriteMp3(fromAlbumArtist, TimeSpan.FromSeconds(1));
        TestAudio.Tag(fromAlbumArtist, title: "Tune", albumArtist: "Band");
        var fromFileName = Path.Combine(_music, "Kai Rivers - Ocean Drive.mp3");
        TestAudio.WriteMp3(fromFileName, TimeSpan.FromSeconds(1));
        TestAudio.Tag(fromFileName, title: "Ocean Drive");
        Song("Kept"); // a real artist tag: stays as it is, and isn't read again
        await OpenAsync();
        var addedBefore = _tracks.GetAll().ToDictionary(t => t.Title, t => t.DateAddedUtcTicks);

        // What the previous version (schema 9) stored for them: the album artist, and the artist from the file name.
        using (var connection = _database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                UPDATE tracks SET artist = 'Band' WHERE title = 'Tune';
                UPDATE tracks SET artist = 'Kai Rivers' WHERE title = 'Ocean Drive';
                UPDATE tracks SET loudness = -9.5, peak = 0.8;
                PRAGMA user_version = 9;
                """;
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var tracks = new TrackRepository(new LibraryDatabase(_temp.Combine("library.db")));
        var known = tracks.GetAll().Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks)).ToList();
        var result = new LibraryScanner(tracks, _store).Scan(_music, known);

        Assert.Equal(2, result.FilesRead);
        var after = tracks.GetAll().ToDictionary(t => t.Title);
        Assert.Equal(Track.UnknownArtist, after["Tune"].Artist);
        Assert.Equal("Band", after["Tune"].AlbumArtist);
        Assert.Equal(Track.UnknownArtist, after["Ocean Drive"].Artist);
        Assert.Equal("Artist", after["Kept"].Artist);
        Assert.All(after.Values, t => Assert.Equal(addedBefore[t.Title], t.DateAddedUtcTicks));
        Assert.All(after.Values, t => Assert.Equal(-9.5, t.Loudness)); // measured loudness is kept
    }

    [Fact]
    public async Task Save_WritesTheFiles_AndTheLibraryShowsWhatTheyNowContain()
    {
        Song("A");
        Song("B");
        var (library, edits) = await OpenAsync();
        var songs = library.Tracks.OrderBy(t => t.Title).ToList();
        var updated = new List<string>();
        library.Changed += (_, e) => updated.AddRange(e.Updated.Select(t => t.Title));
        var changes = new TagChanges { Album = "Road Mix", AlbumArtist = "Various Artists", Year = 2020 };

        var result = await edits.SaveAsync(songs.Select(s => (s, changes)).ToList());

        Assert.Equal(new TagEditResult(2, 0, 0), result);
        Assert.Equal(["A", "B"], updated);
        foreach (var song in songs)
        {
            Assert.Equal("Road Mix", song.Album); // the library's own objects, updated in place
            Assert.Equal(2020, song.Year);
            var tags = TagReader.ReadTags(song.FilePath);
            Assert.Equal("Road Mix", tags.Album);
            Assert.Equal("Various Artists", tags.AlbumArtist);
            Assert.Equal(song.Title, tags.Title);
        }

        Assert.All(_tracks.GetAll(), t => Assert.Equal("Road Mix", t.Album));
        Assert.Equal(0, new LibraryScanner(_tracks, _store).Scan(_music, Known()).FilesRead); // nothing to read again
    }

    [Fact]
    public async Task InUseFile_ShowsTheNewInfoNow_AndGetsItLater_EvenAfterARestart()
    {
        var path = Song("A");
        var (library, edits) = await OpenAsync();
        var song = library.Tracks.Single();

        TagEditResult result;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) // like the player holding its song
        {
            result = await edits.SaveAsync([(song, new TagChanges { Title = "Renamed" })]);
            await edits.SaveAsync([(song, new TagChanges { Album = "Later Album" })]); // a second edit joins the first
        }

        Assert.Equal(new TagEditResult(0, 1, 0), result);
        Assert.Equal("Renamed", song.Title);
        Assert.Equal("Later Album", song.Album);
        Assert.Equal("A", TagReader.ReadTags(path).Title); // the file waits
        Assert.True(edits.HasWaitingWrites);

        var (library2, edits2) = await OpenAsync(); // closed and reopened before the file was free
        Assert.Equal("Renamed", library2.Tracks.Single().Title);
        await edits2.RetryWaitingAsync();

        var tags = TagReader.ReadTags(path);
        Assert.Equal("Renamed", tags.Title);
        Assert.Equal("Later Album", tags.Album);
        Assert.False(edits2.HasWaitingWrites);
    }

    [Fact]
    public async Task ReadOnlyFile_KeepsItsInfo()
    {
        var path = Song("A");
        var (library, edits) = await OpenAsync();
        var song = library.Tracks.Single();
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var result = await edits.SaveAsync([(song, new TagChanges { Title = "Renamed" })]);

            Assert.Equal(new TagEditResult(0, 0, 1), result);
            Assert.Equal("A", song.Title);
            Assert.Equal("A", TagReader.ReadTags(path).Title);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }
}
