using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Tests;

/// <summary>Integration tests against real MP3 files, a real SQLite database and the real cover store.</summary>
public sealed class LibraryScannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _music;
    private readonly TrackRepository _repository;
    private readonly CoverStore _covers;
    private readonly LibraryScanner _scanner;

    public LibraryScannerTests()
    {
        _music = Directory.CreateDirectory(_temp.Combine("Music")).FullName;
        _repository = new TrackRepository(new LibraryDatabase(_temp.Combine("library.db")));
        _covers = new CoverStore(_temp.Combine("covers"));
        _scanner = new LibraryScanner(_repository, _covers);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void FirstScan_ReadsTagsAndCovers_AndFallsBackToFileNames()
    {
        var tagged = Path.Combine(_music, "Album", "01 tagged.mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(tagged)!);
        TestAudio.WriteMp3(tagged, TimeSpan.FromSeconds(2));
        TestAudio.Tag(tagged, "Real Title", "Real Artist", "Real Album", 1, TestAudio.TinyPng);

        var untagged = Path.Combine(_music, "Some Artist - Some Song.mp3");
        TestAudio.WriteMp3(untagged, TimeSpan.FromSeconds(1));

        var broken = Path.Combine(_music, "Broken File.mp3");
        File.WriteAllBytes(broken, [1, 2, 3, 4, 5]);
        File.WriteAllText(Path.Combine(_music, "notes.txt"), "not audio");

        var scanned = new List<Track>();
        var result = _scanner.Scan(_music, [], new SyncProgress<IReadOnlyList<Track>>(scanned.AddRange));

        Assert.False(result.FolderMissing);
        Assert.Equal(3, result.FilesFound);
        Assert.Equal(3, scanned.Count);

        var withTags = scanned.Single(t => t.FilePath == tagged);
        Assert.Equal("Real Title", withTags.Title);
        Assert.Equal("Real Artist", withTags.Artist);
        Assert.Equal("Real Album", withTags.Album);
        Assert.Equal(1, withTags.TrackNumber);
        Assert.InRange(withTags.Duration.TotalSeconds, 1.5, 2.6);
        Assert.NotNull(withTags.EmbeddedCoverId);
        Assert.EndsWith(".png", withTags.EmbeddedCoverId);
        Assert.True(_covers.Exists(withTags.EmbeddedCoverId));

        var fromName = scanned.Single(t => t.FilePath == untagged);
        Assert.Equal("Some Song", fromName.Title);
        Assert.Equal("Some Artist", fromName.Artist);
        Assert.Equal(Track.UnknownAlbum, fromName.Album);
        Assert.Null(fromName.CoverId);

        var corrupt = scanned.Single(t => t.FilePath == broken);
        Assert.Equal("Broken File", corrupt.Title);
        Assert.Equal(Track.UnknownArtist, corrupt.Artist);

        Assert.All(scanned, t => Assert.True(t.Id > 0));
        Assert.Equal(3, _repository.GetAll().Count);
    }

    [Fact]
    public void Rescan_SkipsUnchangedFiles_AndDetectsAddedChangedAndRemovedFiles()
    {
        var a = Path.Combine(_music, "Artist A - Song A.mp3");
        var b = Path.Combine(_music, "Artist B - Song B.mp3");
        TestAudio.WriteMp3(a, TimeSpan.FromSeconds(1));
        TestAudio.WriteMp3(b, TimeSpan.FromSeconds(1));
        _scanner.Scan(_music, []);

        var unchanged = _scanner.Scan(_music, KnownFiles());
        Assert.Equal(2, unchanged.FilesFound);
        Assert.Equal(0, unchanged.FilesRead);
        Assert.Empty(unchanged.RemovedPaths);

        var c = Path.Combine(_music, "Sub", "Artist C - Song C.mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(c)!);
        TestAudio.WriteMp3(c, TimeSpan.FromSeconds(1));
        TestAudio.Tag(a, title: "Retagged");
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(1));
        var known = KnownFiles();
        File.Delete(b);

        var scanned = new List<Track>();
        var result = _scanner.Scan(_music, known, new SyncProgress<IReadOnlyList<Track>>(scanned.AddRange));

        Assert.Equal(2, result.FilesFound);
        Assert.Equal(2, result.FilesRead);
        Assert.Equal(b, Assert.Single(result.RemovedPaths), ignoreCase: true);
        Assert.Contains(scanned, t => t.FilePath == c && t.Title == "Song C" && t.Artist == "Artist C");
        Assert.Contains(scanned, t => t.FilePath == a && t.Title == "Retagged");
        var all = _repository.GetAll();
        Assert.Equal(2, all.Count);
        Assert.DoesNotContain(all, t => string.Equals(t.FilePath, b, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MissingMusicFolder_RemovesNothing()
    {
        TestAudio.WriteMp3(Path.Combine(_music, "song.mp3"), TimeSpan.FromSeconds(1));
        _scanner.Scan(_music, []);

        var result = _scanner.Scan(_temp.Combine("UnpluggedDrive"), KnownFiles());

        Assert.True(result.FolderMissing);
        Assert.Empty(result.RemovedPaths);
        Assert.Single(_repository.GetAll());
    }

    [Fact]
    public void Rescan_KeepsAppOnlyCover_AndOriginalDateAdded()
    {
        var path = Path.Combine(_music, "Artist - Song.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        _scanner.Scan(_music, []);
        var original = _repository.GetAll().Single();
        _repository.SetCustomCover([original.Id], "custom.png");

        TestAudio.Tag(path, title: "New Title");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var scanned = new List<Track>();
        _scanner.Scan(_music, [new KnownFile(original.FilePath, original.FileSize, original.ModifiedUtcTicks)],
            new SyncProgress<IReadOnlyList<Track>>(scanned.AddRange));

        var updated = Assert.Single(scanned);
        Assert.Equal(original.Id, updated.Id);
        Assert.Equal("New Title", updated.Title);
        Assert.Equal("custom.png", updated.CustomCoverId);
        Assert.Equal(original.DateAddedUtcTicks, updated.DateAddedUtcTicks);
    }

    [Fact]
    public void CoverStore_DeduplicatesIdenticalImages()
    {
        var first = _covers.Save(TestAudio.TinyPng);
        var second = _covers.Save(TestAudio.TinyPng.ToArray());

        Assert.Equal(first, second);
        Assert.Single(Directory.GetFiles(_covers.RootDirectory));
        Assert.Equal(".jpg", CoverStore.DetectExtension([0xFF, 0xD8, 0xFF, 0xE0]));
    }

    [Fact]
    public void SettingsStore_RoundTrips_AndSurvivesACorruptFile()
    {
        var path = _temp.Combine("settings.json");
        var store = new SettingsStore(path);
        store.Save(new AppSettings { MusicFolder = @"D:\Music", Volume = 0.3, Repeat = RepeatMode.One, Shuffle = true });

        var loaded = store.Load();
        Assert.Equal(@"D:\Music", loaded.MusicFolder);
        Assert.Equal(0.3, loaded.Volume);
        Assert.Equal(RepeatMode.One, loaded.Repeat);
        Assert.True(loaded.Shuffle);

        File.WriteAllText(path, "{ this is not json");
        Assert.Null(store.Load().MusicFolder);
    }

    [Fact]
    public void MiniPlayerOptions_ShowEverythingSolidByDefault_AndAreRemembered()
    {
        var path = _temp.Combine("settings.json");
        File.WriteAllText(path, """{ "MusicFolder": "D:\\Music" }"""); // saved by an older Ambertune
        var store = new SettingsStore(path);
        var old = store.Load();
        Assert.True(old.MiniPlayerShowCover && old.MiniPlayerShowArtist && old.MiniPlayerShowLike && old.MiniPlayerShowVolume && old.MiniPlayerShowPosition);
        Assert.Equal(0, old.MiniPlayerTransparency);

        old.MiniPlayerShowCover = false;
        old.MiniPlayerShowPosition = false;
        old.MiniPlayerTransparency = 0.5;
        store.Save(old);
        var loaded = store.Load();
        Assert.False(loaded.MiniPlayerShowCover);
        Assert.False(loaded.MiniPlayerShowPosition);
        Assert.True(loaded.MiniPlayerShowArtist);
        Assert.Equal(0.5, loaded.MiniPlayerTransparency);
    }

    private List<KnownFile> KnownFiles() =>
        _repository.GetAll().Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks)).ToList();
}
