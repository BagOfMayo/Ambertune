using Microsoft.Data.Sqlite;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;

namespace Ambertune.Core.Tests;

/// <summary>
/// What sending the library to another device (the phone app) relies on: every song's audio fingerprint
/// in the library database, kept up to date; playlist ids that are the same everywhere; and the library's own id.
/// </summary>
public sealed class TransferReadinessTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;
    private readonly CoverStore _store;
    private readonly string _music;

    public TransferReadinessTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
        _store = new CoverStore(_temp.Combine("covers"));
        _music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private string Song(string title, double frequency = 440)
    {
        var path = Path.Combine(_music, title + ".mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1), frequency);
        TestAudio.Tag(path, title: title, artist: "Artist");
        return path;
    }

    private List<KnownFile> Known() =>
        _tracks.GetAll().Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks)).ToList();

    private async Task<(LibraryService Library, LibraryScanner Scanner)> OpenAsync()
    {
        var scanner = new LibraryScanner(_tracks, _store);
        scanner.Scan(_music, Known());
        var library = new LibraryService(_tracks, scanner);
        await library.LoadCacheAsync();
        return (library, scanner);
    }

    [Fact]
    public async Task EverySong_GetsItsFingerprintOnce_AndATagEditThatRenamesTheFileEndsWithTheSameOne()
    {
        var first = Song("First");
        var second = Song("Second", 660);
        var (library, scanner) = await OpenAsync();
        var fingerprints = new AudioHashService(library, _tracks);

        Assert.Equal(2, fingerprints.HashWaiting(CancellationToken.None));
        Assert.Equal(AudioHash.Compute(first), _tracks.GetAudioHash(first));
        Assert.NotEqual(_tracks.GetAudioHash(first), _tracks.GetAudioHash(second));
        Assert.Equal(0, fingerprints.HashWaiting(CancellationToken.None)); // each song once
        var before = _tracks.GetAudioHash(first);

        // Saving a new title rewrites the file (so its fingerprint is worked out again) and renames it.
        var edits = new TagEditService(library, scanner, _tracks, new PendingTagWriteRepository(_database), new PlaylistRepository(_database));
        await edits.SaveAsync([(library.FindTrack(first)!, new TagChanges { Title = "Renamed" })], renameFiles: true);
        var renamed = Path.Combine(_music, "Artist - Renamed.mp3");
        Assert.True(File.Exists(renamed));
        Assert.Null(_tracks.GetAudioHash(renamed));

        Assert.Equal(1, fingerprints.HashWaiting(CancellationToken.None));
        Assert.Equal(before, _tracks.GetAudioHash(renamed)); // only the tags changed
    }

    [Fact]
    public async Task ReadingAnUnchangedFileAgain_KeepsItsFingerprint_ANewSoundGetsANewOneAfterTheScan()
    {
        var path = Song("Song");
        var (library, scanner) = await OpenAsync();
        var fingerprints = new AudioHashService(library, _tracks);
        fingerprints.HashWaiting(CancellationToken.None);
        var before = _tracks.GetAudioHash(path);
        Assert.NotNull(before);

        _tracks.Upsert([_tracks.GetAll().Single()]); // the same file read again
        Assert.Equal(before, _tracks.GetAudioHash(path));

        // Another program replaces the sound. Until the scan reads the file again, it isn't fingerprinted.
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1), 880);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(0, fingerprints.HashWaiting(CancellationToken.None));

        scanner.Scan(_music, Known());
        Assert.Null(_tracks.GetAudioHash(path));
        Assert.Equal(1, fingerprints.HashWaiting(CancellationToken.None));
        Assert.Equal(AudioHash.Compute(path), _tracks.GetAudioHash(path));
        Assert.NotEqual(before, _tracks.GetAudioHash(path));
    }

    [Fact]
    public async Task AFileChangedSinceTheScan_WaitsForTheNextScan()
    {
        var path = Song("Song");
        var (library, scanner) = await OpenAsync();
        File.AppendAllText(path, "changed by another program");
        var fingerprints = new AudioHashService(library, _tracks);

        Assert.Equal(0, fingerprints.HashWaiting(CancellationToken.None));
        Assert.Equal(0, fingerprints.HashWaiting(CancellationToken.None)); // not tried again until the scan sees it
        Assert.Null(_tracks.GetAudioHash(path));

        scanner.Scan(_music, Known());
        Assert.Equal(1, fingerprints.HashWaiting(CancellationToken.None));
        Assert.Equal(AudioHash.Compute(path), _tracks.GetAudioHash(path));
    }

    [Fact]
    public void Playlists_HaveIdsOfTheirOwn_AndTheLibraryKeepsItsId()
    {
        var playlists = new PlaylistRepository(_database);
        playlists.Create("Road");
        playlists.Create("Road"); // the same name, still two playlists
        var records = playlists.GetAll();
        Assert.All(records, r => Assert.True(Guid.TryParse(r.Uid, out _)));
        Assert.Equal(2, records.Select(r => r.Uid).Distinct().Count());
        Assert.True(Guid.TryParse(_database.LibraryId, out _));

        SqliteConnection.ClearAllPools();
        var reopened = new LibraryDatabase(_temp.Combine("library.db"));
        Assert.Equal(_database.LibraryId, reopened.LibraryId);
        Assert.Equal(records.Select(r => r.Uid), new PlaylistRepository(reopened).GetAll().Select(r => r.Uid));
    }

    [Fact]
    public async Task ALibraryFromTheLastVersion_IsUpgraded_KeepingEverything_AndGetsTheNewIds()
    {
        var path = Song("Song");
        await OpenAsync();
        var playlists = new PlaylistRepository(_database);
        var road = playlists.Create("Road");
        playlists.SaveEntries(road, [path]);
        playlists.SetLiked(road, 42);
        playlists.Create("Work");

        // What the previous version (schema 10) had: no fingerprints, playlist ids or library id.
        using (var connection = _database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                DROP INDEX ix_tracks_audio_hash;
                DROP INDEX ix_playlists_uid;
                ALTER TABLE tracks DROP COLUMN audio_hash;
                ALTER TABLE playlists DROP COLUMN uid;
                DROP TABLE library_info;
                PRAGMA user_version = 10;
                """;
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var upgraded = new LibraryDatabase(_temp.Combine("library.db"));
        var records = new PlaylistRepository(upgraded).GetAll().OrderBy(r => r.Name).ToList();
        Assert.Equal(["Road", "Work"], records.Select(r => r.Name));
        Assert.Equal([path], records[0].Paths);
        Assert.Equal(42, records[0].LikedUtcTicks);
        Assert.All(records, r => Assert.True(Guid.TryParse(r.Uid, out _)));
        Assert.NotEqual(records[0].Uid, records[1].Uid);
        Assert.True(Guid.TryParse(upgraded.LibraryId, out _));
        Assert.Equal(AudioHash.Version.ToString(), upgraded.GetInfo("audio_hash_version"));

        var tracks = new TrackRepository(upgraded);
        Assert.Equal("Song", tracks.GetAll().Single().Title);
        Assert.Equal([path], tracks.GetWithoutAudioHash().Select(w => w.Path)); // fingerprinted in the background
    }

    [Fact]
    public async Task FingerprintsMadeByOtherRules_AreWorkedOutAgain()
    {
        var path = Song("Song");
        var (library, _) = await OpenAsync();
        new AudioHashService(library, _tracks).HashWaiting(CancellationToken.None);
        Assert.NotNull(_tracks.GetAudioHash(path));

        using (var connection = _database.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE library_info SET value = '0' WHERE key = 'audio_hash_version';";
            command.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        var reopened = new LibraryDatabase(_temp.Combine("library.db"));
        Assert.Null(new TrackRepository(reopened).GetAudioHash(path));
        Assert.Equal(AudioHash.Version.ToString(), reopened.GetInfo("audio_hash_version"));
    }
}
