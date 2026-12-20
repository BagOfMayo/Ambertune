using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

public sealed class CoverCleanupTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Month = TimeSpan.FromDays(30);
    private static readonly HashSet<string> NoGroups = [];

    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;
    private readonly CoverStore _store;
    private readonly CoverCleanupService _cleanup;

    public CoverCleanupTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
        _store = new CoverStore(_temp.Combine("covers"));
        _cleanup = new CoverCleanupService(_store, _database);
    }

    public void Dispose() => _temp.Dispose();

    // A picture already in the store (written directly: CoverStore.Save would mark it as just saved).
    private string Picture(byte seed)
    {
        var data = TestAudio.FakeJpeg(seed);
        var id = CoverStore.IdFor(data);
        File.WriteAllBytes(_store.GetPath(id), data);
        return id;
    }

    private static Track SongUsing(string? embedded, string name = "song") =>
        new() { FilePath = $@"C:\Music\{name}.mp3", Title = name, EmbeddedCoverId = embedded, DateAddedUtcTicks = 1 };

    private CoverStorageReport Run(TimeSpan keepFor, DateTime now, IReadOnlySet<string>? albums = null, bool dryRun = false) =>
        _cleanup.Run(keepFor, albums ?? NoGroups, NoGroups, now, dryRun);

    [Fact]
    public void ASongsCoverCopy_IsDeletedAsSoonAsTheSongIsGone_EvenWhenPicturesAreKeptForAMonth()
    {
        var used = Picture(1);
        var leftOver = Picture(2); // the copy of the cover of a song that left the library
        _tracks.Upsert([SongUsing(used)]);

        var measured = Run(Month, Today, dryRun: true);
        Assert.Equal((2, 1, 0), (measured.Files, measured.UnusedFiles, measured.DeletedFiles));
        Assert.True(_store.Exists(leftOver)); // measuring changes nothing

        var run = Run(Month, Today);
        Assert.Equal(1, run.DeletedFiles); // song covers live in their files, so there's nothing to wait for
        Assert.False(_store.Exists(leftOver));
        Assert.True(_store.Exists(used));
    }

    [Fact]
    public void ACoverReadByAScan_IsDeletedAsSoonAsItsSongIsGone()
    {
        var music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
        var path = Path.Combine(music, "a.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        TestAudio.Tag(path, title: "A", cover: TestAudio.TinyPng);
        var scanner = new LibraryScanner(_tracks, _store);
        scanner.Scan(music, []);
        Assert.Equal(0, Run(Month, Today).UnusedFiles);

        File.Delete(path);
        scanner.Scan(music, _tracks.GetAll().Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks)).ToList());

        Assert.Equal(1, Run(Month, Today).DeletedFiles);
        Assert.Empty(_store.Files());
    }

    [Fact]
    public void ACoverWaitingToBeWritten_IsKept()
    {
        var waiting = Picture(1);
        new PendingCoverWriteRepository(_database).Add([@"C:\Music\playing.mp3"], waiting);

        Assert.Equal(0, Run(TimeSpan.Zero, Today).DeletedFiles);
        Assert.True(_store.Exists(waiting));
    }

    [Fact]
    public void AnAlbumsPicture_IsKeptWhileTheAlbumIsAway_ThenForgotten()
    {
        var picture = Picture(1);
        new ArtworkRepository(_database).Set(ArtworkKind.Album, "band\u001Falbum", picture);

        var present = Run(Month, Today, albums: new HashSet<string> { "band\u001Falbum" });
        Assert.Equal(0, present.UnusedFiles); // its album is in the library

        var away = Run(Month, Today.AddDays(1));
        Assert.Equal((1, 0, false), (away.UnusedFiles, away.DeletedFiles, away.ArtworkRemoved)); // left: kept for now

        Run(Month, Today.AddDays(10), albums: new HashSet<string> { "band\u001Falbum" }); // back: waiting starts over
        Assert.False(Run(Month, Today.AddDays(35)).ArtworkRemoved);

        var later = Run(Month, Today.AddDays(70));
        Assert.True(later.ArtworkRemoved);
        Assert.Equal(1, later.DeletedFiles);
        Assert.Empty(new ArtworkRepository(_database).GetAll());
    }

    [Fact]
    public void DeleteRightAway_ForgetsAnArtistsPictureOnTheFirstRun()
    {
        var picture = Picture(1);
        new ArtworkRepository(_database).Set(ArtworkKind.Artist, "gone band", picture);

        var run = Run(TimeSpan.Zero, Today);

        Assert.True(run.ArtworkRemoved);
        Assert.False(_store.Exists(picture));
    }

    [Fact]
    public void APictureJustSetForAnAlbumThatThenLeft_IsUnused_AndDeleteNowRemovesIt()
    {
        var picture = _store.Save(TestAudio.FakeJpeg(3)); // set a minute ago
        new ArtworkRepository(_database).Set(ArtworkKind.Album, "bandalbum", picture);

        Assert.Equal(1, Run(Month, Today, dryRun: true).UnusedFiles); // its album is gone, so Settings counts it

        Assert.Equal(0, Run(Month, Today).DeletedFiles); // kept for a month in case the album comes back
        Assert.True(_store.Exists(picture));

        var now = Run(TimeSpan.Zero, Today); // "Delete unused now", or "delete right away"
        Assert.Equal((1, true), (now.DeletedFiles, now.ArtworkRemoved));
        Assert.False(_store.Exists(picture));
    }

    [Fact]
    public void APictureJustSaved_IsNeverDeleted()
    {
        _store.Save(TestAudio.FakeJpeg(9)); // its owner (a song or album) is about to be saved

        Assert.Equal(0, Run(TimeSpan.Zero, Today).DeletedFiles);
        Assert.Single(_store.Files());
    }
}
