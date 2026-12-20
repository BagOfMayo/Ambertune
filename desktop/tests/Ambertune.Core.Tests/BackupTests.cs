using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Ambertune.Core.Backup;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Playback;
using Ambertune.Core.Library;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Tests;

/// <summary>
/// Backup and restore with real files: a backup made by one Ambertune is restored by another (another PC, its own music
/// folder and data folder).
/// </summary>
public sealed class BackupTests : IDisposable
{
    private static readonly DateTime Day = new(2026, 3, 14, 18, 30, 0, DateTimeKind.Utc);

    private readonly TempDirectory _temp = new();
    private readonly TestAmbertune _first;
    private readonly TestAmbertune _second;

    public BackupTests()
    {
        _first = new TestAmbertune(_temp.Combine("pc1"), _temp.Combine("pc1", "Music"));
        _second = new TestAmbertune(_temp.Combine("pc2"), _temp.Combine("pc2", "My Music"));
    }

    public void Dispose()
    {
        _first.Dispose();
        _second.Dispose();
        _temp.Dispose();
    }

    private string BackupFile => _temp.Combine("Ambertune backup.ambertune");

    private static string Signature(params string[] paths) =>
        string.Join("\n", paths.Select(p => p.ToLowerInvariant()).Order(StringComparer.Ordinal));

    // The same files at the same places in the second PC's music folder.
    private void CopyMusic(params string[] relativePaths)
    {
        foreach (var relative in relativePaths)
        {
            var target = Path.Combine(_second.Music, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(_first.Music, relative), target);
        }
    }

    [Fact]
    public async Task ABackup_RestoredOnAnotherPc_BringsBackPlaylistsLikesPicturesAndPlays_ButNotTheSettings()
    {
        var ocean = _first.Song(@"Kai Rivers\Ocean Drive.mp3", "Ocean Drive", 440);
        var paper = _first.Song(@"Kai Rivers\Paper Planets.mp3", "Paper Planets", 550);
        var night = _first.Song(@"Loose\Night Bus.mp3", "Night Bus", 660);
        await _first.OpenAsync();
        _first.Library.FindTrack(ocean)!.DateAddedUtcTicks = Day.AddYears(-6).Ticks;

        var roadTrip = _first.Playlists.Create("Road trip");
        _first.Playlists.SaveEntries(roadTrip, [ocean, night]);
        _first.Playlists.SetLiked(roadTrip, Day.Ticks);
        var playlistCover = _first.Covers.Save(TestAudio.FakeJpeg(1));
        _first.Playlists.SetCover(roadTrip, playlistCover);
        _first.Playlists.Create("Empty");
        _first.Likes.Add([new KeyValuePair<string, long>(paper, Day.AddDays(1).Ticks)]);
        _first.Likes.AddAlbum("kai rivers\u001fpaper planets", Day.AddDays(2).Ticks);
        var artistPicture = _first.Covers.Save(TestAudio.FakeJpeg(2));
        _first.Artwork.Set(ArtworkKind.Artist, "kai rivers", artistPicture);
        _first.Plays.Add(ocean, Day.AddHours(1).Ticks, 90_000);
        _first.Plays.Add(ocean, Day.AddHours(2).Ticks, 100_000);
        _first.Kept.Add(Signature(ocean, paper));
        _first.Settings.Theme = AppTheme.Light;
        _first.Settings.RenamePattern = "{title} - {artist}";
        _first.Settings.MiniPlayerTransparency = 0.5;
        _first.Settings.Volume = 0.3;

        var backup = await _first.Backup.CreateAsync(BackupFile, includeSongs: false);

        Assert.Equal(new PackageCounts { Songs = 3, Playlists = 2, LikedSongs = 1, LikedAlbums = 1, Pictures = 1, Plays = 2, KeptDuplicates = 1 },
            backup.Counts);
        var manifest = (await LibraryBackup.ReadInfoAsync(BackupFile)).Manifest;
        Assert.Equal(backup.Counts, manifest.Counts);
        using (var zip = ZipFile.OpenRead(BackupFile))
        using (var library = JsonDocument.Parse(zip.GetEntry(LibraryPackage.LibraryEntry)!.Open()))
        {
            Assert.False(library.RootElement.TryGetProperty("settings", out var settings) && settings.ValueKind != JsonValueKind.Null);
        }

        CopyMusic(@"Kai Rivers\Ocean Drive.mp3", @"Kai Rivers\Paper Planets.mp3", @"Loose\Night Bus.mp3");
        await _second.OpenAsync();
        _second.Settings.Volume = 0.9;
        var result = await _second.Backup.RestoreAsync(BackupFile, _second.Options());

        Assert.Equal((2, 0, 1, 1, 1, 2, 0, 0, (string?)null),
            (result.Playlists, result.PlaylistsMerged, result.LikedSongs, result.LikedAlbums, result.Pictures, result.Plays, result.SongsCopied,
                result.SongsMissing, result.SafetyBackup));
        string Here(string path) => Path.Combine(_second.Music, Path.GetRelativePath(_first.Music, path));
        var playlists = _second.Playlists.GetAll();
        var restored = Assert.Single(playlists, p => p.Name == "Road trip");
        Assert.Equal([Here(ocean), Here(night)], restored.Paths);
        Assert.Equal(_first.Playlists.Get(roadTrip)!.Uid, restored.Uid); // the same playlist everywhere
        Assert.Equal(Day.Ticks, restored.LikedUtcTicks);
        Assert.Equal(playlistCover, restored.CoverId);
        Assert.True(_second.Covers.Exists(playlistCover));
        Assert.Empty(Assert.Single(playlists, p => p.Name == "Empty").Paths);
        Assert.Equal(Day.AddDays(1).Ticks, Assert.Single(_second.Likes.GetAll(), l => l.Key == Here(paper)).Value);
        Assert.Equal(Day.AddDays(2).Ticks, _second.Likes.GetAlbums()["kai rivers\u001fpaper planets"]);
        Assert.Equal(new ArtworkRecord(ArtworkKind.Artist, "kai rivers", artistPicture), Assert.Single(_second.Artwork.GetAll()));
        Assert.True(_second.Covers.Exists(artistPicture));
        Assert.Equal([(Here(ocean), Day.AddHours(1).Ticks, 90_000L), (Here(ocean), Day.AddHours(2).Ticks, 100_000L)],
            _second.Plays.GetAll().Select(p => (p.Path, p.PlayedUtcTicks, p.ListenedMs)));
        Assert.Contains(Signature(Here(ocean), Here(paper)), _second.Kept.GetAll());
        Assert.Equal(Day.AddYears(-6).Ticks, _second.Library.FindTrack(Here(ocean))!.DateAddedUtcTicks); // the earlier one
        Assert.Equal(Day.AddYears(-6).Ticks, _second.Tracks.GetAll().Single(t => t.FilePath == Here(ocean)).DateAddedUtcTicks);

        // The settings didn't come along: they belong to the profile.
        Assert.Equal((AppTheme.Dark, (string?)null, 0.0, 0.9, _second.Music),
            (_second.Settings.Theme, _second.Settings.RenamePattern, _second.Settings.MiniPlayerTransparency, _second.Settings.Volume,
                _second.Settings.MusicFolder));
        Assert.False(File.Exists(_second.Paths.SettingsFile));
    }

    [Fact]
    public async Task SongsMovedOrRenamedOnTheOtherPc_AreFoundByTheirSound()
    {
        var ocean = _first.Song(@"Kai Rivers\Ocean Drive.mp3", "Ocean Drive", 440);
        var paper = _first.Song(@"Kai Rivers\Paper Planets.mp3", "Paper Planets", 550);
        await _first.OpenAsync();
        _first.HashAll();
        _first.Playlists.SaveEntries(_first.Playlists.Create("Mix"), [ocean, paper]);
        _first.Likes.Add([new KeyValuePair<string, long>(paper, Day.Ticks)]);
        await _first.Backup.CreateAsync(BackupFile, includeSongs: false);

        var movedOcean = Path.Combine(_second.Music, "Live", "Ocean Drive (live version).mp3");
        var movedPaper = Path.Combine(_second.Music, "P.mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(movedOcean)!);
        File.Copy(ocean, movedOcean);
        File.Copy(paper, movedPaper);
        TestAudio.Tag(movedPaper, title: "Other tags", artist: "Someone else"); // the sound is what counts
        await _second.OpenAsync();
        _second.HashAll();

        var result = await _second.Backup.RestoreAsync(BackupFile, _second.Options());

        Assert.Equal([movedOcean, movedPaper], Assert.Single(_second.Playlists.GetAll()).Paths);
        Assert.Equal(movedPaper, Assert.Single(_second.Likes.GetAll()).Key);
        Assert.Equal((0, 0), (result.SongsMissing, result.SongsCopied));
    }

    [Fact]
    public async Task ABackupWithTheSongs_FillsAnEmptyMusicFolder_AndRestoringItAgainChangesNothing()
    {
        var ocean = _first.Song(@"Kai Rivers\Ocean Drive.mp3", "Ocean Drive", 440);
        var paper = _first.Song(@"Paper Planets.mp3", "Paper Planets", 550);
        await _first.OpenAsync();
        _first.Playlists.SaveEntries(_first.Playlists.Create("Mix"), [ocean, paper]);
        _first.Plays.Add(paper, Day.Ticks, 60_000);

        var backup = await _first.Backup.CreateAsync(BackupFile, includeSongs: true);
        Assert.Equal((2, new FileInfo(ocean).Length + new FileInfo(paper).Length), (backup.Counts.SongFiles, backup.Counts.SongBytes));

        await _second.OpenAsync();
        var progress = new List<BackupProgress>();
        var result = await _second.Backup.RestoreAsync(BackupFile, _second.Options(), new SyncProgress<BackupProgress>(progress.Add));

        var copiedOcean = Path.Combine(_second.Music, "Kai Rivers", "Ocean Drive.mp3");
        var copiedPaper = Path.Combine(_second.Music, "Paper Planets.mp3");
        Assert.Equal((2, 0), (result.SongsCopied, result.SongsMissing));
        Assert.Equal(File.ReadAllBytes(ocean), File.ReadAllBytes(copiedOcean));
        Assert.Equal(File.ReadAllBytes(paper), File.ReadAllBytes(copiedPaper));
        Assert.Equal("Ocean Drive", _second.Library.FindTrack(copiedOcean)?.Title);
        Assert.NotNull(_second.Tracks.GetAll().SingleOrDefault(t => t.FilePath == copiedPaper));
        Assert.Equal([copiedOcean, copiedPaper], Assert.Single(_second.Playlists.GetAll()).Paths);
        Assert.Equal(progress[^1].Total, progress[^1].Done);

        var again = await _second.Backup.RestoreAsync(BackupFile, _second.Options());

        Assert.Equal((0, 0, 1, 0), (again.SongsCopied, again.Playlists, again.PlaylistsMerged, again.Plays));
        Assert.Equal(2, Directory.GetFiles(_second.Music, "*.mp3", SearchOption.AllDirectories).Length); // no "(2)" copies
        Assert.Equal([copiedOcean, copiedPaper], Assert.Single(_second.Playlists.GetAll()).Paths);
        Assert.Single(_second.Plays.GetAll());
    }

    [Fact]
    public async Task Add_MergesWithWhatsThere_Replace_MakesItAsInTheBackup_AfterBackingUpWhatWasThere()
    {
        var ocean = _first.Song("Ocean Drive.mp3", "Ocean Drive", 440);
        var paper = _first.Song("Paper Planets.mp3", "Paper Planets", 550);
        var night = _first.Song("Night Bus.mp3", "Night Bus", 660);
        await _first.OpenAsync();
        _first.Playlists.SaveEntries(_first.Playlists.Create("Road trip"), [ocean, paper]);
        _first.Likes.Add([new KeyValuePair<string, long>(ocean, Day.Ticks)]);
        _first.Plays.Add(ocean, Day.Ticks, 60_000);
        await _first.Backup.CreateAsync(BackupFile, includeSongs: false);

        CopyMusic("Ocean Drive.mp3", "Paper Planets.mp3", "Night Bus.mp3");
        await _second.OpenAsync();
        string Here(string path) => Path.Combine(_second.Music, Path.GetFileName(path));
        _second.Playlists.SaveEntries(_second.Playlists.Create("Road trip"), [Here(night)]);
        _second.Playlists.SaveEntries(_second.Playlists.Create("Mine"), [Here(paper)]);
        _second.Likes.Add([new KeyValuePair<string, long>(Here(night), Day.Ticks)]);
        _second.Plays.Add(Here(night), Day.Ticks, 60_000);
        string[] Songs(string name) => [.. _second.Playlists.GetAll().Single(p => p.Name == name).Paths];

        var added = await _second.Backup.RestoreAsync(BackupFile, _second.Options());

        Assert.Equal((0, 1, 1, 1), (added.Playlists, added.PlaylistsMerged, added.LikedSongs, added.Plays));
        Assert.Equal([Here(night), Here(ocean), Here(paper)], Songs("Road trip")); // its own songs first
        Assert.Equal([Here(paper)], Songs("Mine"));
        Assert.Equal(2, _second.Likes.GetAll().Count);

        var again = await _second.Backup.RestoreAsync(BackupFile, _second.Options());

        Assert.Equal((0, 0), (again.LikedSongs, again.Plays));
        Assert.Equal([Here(night), Here(ocean), Here(paper)], Songs("Road trip"));
        Assert.Equal(2, _second.Plays.GetAll().Count);

        var replaced = await _second.Backup.RestoreAsync(BackupFile, _second.Options(replace: true));

        Assert.Equal(["Road trip"], _second.Playlists.GetAll().Select(p => p.Name));
        Assert.Equal([Here(ocean), Here(paper)], Songs("Road trip"));
        Assert.Equal([Here(ocean)], _second.Likes.GetAll().Keys);
        Assert.Equal([Here(ocean)], _second.Plays.GetAll().Select(p => p.Path));
        Assert.NotNull(replaced.SafetyBackup);
        Assert.Equal(_second.Paths.BackupsDirectory, Path.GetDirectoryName(replaced.SafetyBackup));
        Assert.StartsWith("Before restore ", Path.GetFileName(replaced.SafetyBackup));
        var ids = _second.Playlists.GetAll().ToDictionary(p => p.Uid!, p => p.Id);
        await _second.Backup.RestoreAsync(BackupFile, _second.Options(replace: true));
        Assert.Equal(ids, _second.Playlists.GetAll().ToDictionary(p => p.Uid!, p => p.Id)); // the same playlist keeps its id here

        // The backup made first takes it back to how it was.
        await _second.Backup.RestoreAsync(replaced.SafetyBackup!, _second.Options(replace: true));

        Assert.Equal(["Mine", "Road trip"], _second.Playlists.GetAll().Select(p => p.Name).Order());
        Assert.Equal([Here(night), Here(ocean), Here(paper)], Songs("Road trip"));
        Assert.Equal(2, _second.Likes.GetAll().Count);
        Assert.Equal(2, _second.Plays.GetAll().Count);
    }

    [Fact]
    public async Task OnlyTheNewestFiveBackupsMadeBeforeRestoring_AreKept()
    {
        _first.Song("Ocean Drive.mp3", "Ocean Drive");
        await _first.OpenAsync();
        await _first.Backup.CreateAsync(BackupFile, includeSongs: false);
        await _second.OpenAsync();
        var folder = Directory.CreateDirectory(_second.Paths.BackupsDirectory).FullName;
        for (var day = 1; day <= 6; day++)
        {
            var old = Path.Combine(folder, $"Before restore 2020-01-0{day} 10-00-00.ambertune");
            File.WriteAllText(old, "old");
            File.SetLastWriteTimeUtc(old, new DateTime(2020, 1, day, 10, 0, 0, DateTimeKind.Utc));
        }

        File.WriteAllText(Path.Combine(folder, "Something else.ambertune"), "mine");

        var result = await _second.Backup.RestoreAsync(BackupFile, _second.Options(replace: true));

        var left = Directory.GetFiles(folder).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(6, left.Count); // the new one, the four newest old ones, and a file of the user's
        Assert.Contains(Path.GetFileName(result.SafetyBackup), left);
        Assert.Contains("Something else.ambertune", left);
        Assert.DoesNotContain("Before restore 2020-01-01 10-00-00.ambertune", left);
        Assert.DoesNotContain("Before restore 2020-01-02 10-00-00.ambertune", left);
    }

    [Fact]
    public async Task SongsThatArentInTheMusicFolder_WaitForTheirFile()
    {
        var ocean = _first.Song("Ocean Drive.mp3", "Ocean Drive", 440);
        var paper = _first.Song(@"New\Paper Planets.mp3", "Paper Planets", 550);
        await _first.OpenAsync();
        _first.Playlists.SaveEntries(_first.Playlists.Create("Mix"), [ocean, paper]);
        _first.Likes.Add([new KeyValuePair<string, long>(paper, Day.Ticks)]);
        await _first.Backup.CreateAsync(BackupFile, includeSongs: false);

        CopyMusic("Ocean Drive.mp3");
        await _second.OpenAsync();
        var result = await _second.Backup.RestoreAsync(BackupFile, _second.Options());

        var expected = Path.Combine(_second.Music, "New", "Paper Planets.mp3");
        Assert.Equal(1, result.SongsMissing);
        Assert.Equal([Path.Combine(_second.Music, "Ocean Drive.mp3"), expected], Assert.Single(_second.Playlists.GetAll()).Paths);
        Assert.Equal(expected, Assert.Single(_second.Likes.GetAll()).Key);

        // The file arrives: the playlist and the like are there for it.
        CopyMusic(@"New\Paper Planets.mp3");
        await _second.Library.ScanAsync();
        var playlists = new PlaylistService(_second.Playlists, _second.Library);
        await playlists.LoadAsync();
        var likes = new LikeService(_second.Likes, _second.Library);
        await likes.LoadAsync();
        Assert.All(Assert.Single(playlists.Playlists).Entries, e => Assert.False(e.IsMissing));
        Assert.True(_second.Library.FindTrack(expected)!.IsLiked);
    }

    [Fact]
    public async Task ABackupThatPointsOutsideTheMusicFolder_CantPutFilesThere()
    {
        await _second.OpenAsync();
        var root = _second.Music;
        Assert.Null(LibraryPackage.ToLocalPath("../evil.mp3", root));
        Assert.Null(LibraryPackage.ToLocalPath("a/../../evil.mp3", root));
        Assert.Null(LibraryPackage.ToLocalPath("a/./b.mp3", root));
        Assert.Null(LibraryPackage.ToLocalPath("a//b.mp3", root));
        Assert.Null(LibraryPackage.ToLocalPath("c:evil.mp3", root));
        Assert.Null(LibraryPackage.ToLocalPath("dots./b.mp3", root));
        Assert.Null(LibraryPackage.ToLocalPath("b.mp3 ", root));
        Assert.Null(LibraryPackage.ToLocalPath("", root));
        Assert.Equal(Path.Combine(root, "Kai Rivers", "Ocean Drive.mp3"), LibraryPackage.ToLocalPath("Kai Rivers/Ocean Drive.mp3", root));
        Assert.Equal("Kai Rivers/Ocean Drive.mp3", LibraryPackage.ToPackagePath(Path.Combine(root, "Kai Rivers", "Ocean Drive.mp3"), root));
        var elsewhere = _temp.Combine("Elsewhere", "Song.mp3");
        Assert.Equal(elsewhere, LibraryPackage.ToPackagePath(elsewhere, root)); // not in the music folder: kept whole

        var outside = _temp.Combine("outside.mp3");
        WritePackage(BackupFile, new PackageManifest { AudioHashVersion = AudioHash.Version }, new PackageLibrary
        {
            Songs =
            [
                new PackageSong { Id = 0, Path = "../evil.mp3", File = "music/../evil.mp3" },
                new PackageSong { Id = 1, Path = outside, File = "music/outside.mp3" },
                new PackageSong { Id = 2, Path = "notes/readme.txt", File = "music/notes/readme.txt" },
                new PackageSong { Id = 3, Path = "Fine.mp3", File = "../Fine.mp3" },
            ],
            Playlists = [new PackagePlaylist { Name = "Sneaky", Songs = [0, 1, 2, 3] }],
        }, new Dictionary<string, byte[]>
        {
            ["music/../evil.mp3"] = [1, 2, 3],
            ["music/outside.mp3"] = [1, 2, 3],
            ["music/notes/readme.txt"] = [1, 2, 3],
            ["../Fine.mp3"] = [1, 2, 3],
        });

        var result = await _second.Backup.RestoreAsync(BackupFile, _second.Options());

        Assert.Equal(0, result.SongsCopied);
        Assert.False(File.Exists(_temp.Combine("pc2", "evil.mp3")));
        Assert.False(File.Exists(outside));
        Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
        Assert.Equal([outside, Path.Combine(root, "Fine.mp3")], Assert.Single(_second.Playlists.GetAll()).Paths); // only songs, never copied
    }

    [Fact]
    public async Task AFileThatIsntABackup_OrIsFromANewerAmbertune_IsRefused_AndNothingChanges()
    {
        await _second.OpenAsync();
        var text = _temp.Combine("notes.ambertune");
        File.WriteAllText(text, "just some text");
        var newer = _temp.Combine("newer.ambertune");
        WritePackage(newer, new PackageManifest { Version = LibraryPackage.FormatVersion + 1 }, new PackageLibrary
        {
            Playlists = [new PackagePlaylist { Name = "From the future" }],
        });
        var other = _temp.Combine("other.ambertune");
        WritePackage(other, new PackageManifest { Format = "Something else" }, new PackageLibrary());

        Assert.Contains("isn't an Ambertune backup", (await Assert.ThrowsAsync<BackupException>(() => LibraryBackup.ReadInfoAsync(text))).Message);
        Assert.Contains("isn't an Ambertune backup", (await Assert.ThrowsAsync<BackupException>(() => LibraryBackup.ReadInfoAsync(other))).Message);
        Assert.Contains("newer version", (await Assert.ThrowsAsync<BackupException>(() => LibraryBackup.ReadInfoAsync(newer))).Message);
        await Assert.ThrowsAsync<BackupException>(() => _second.Backup.RestoreAsync(newer, _second.Options(replace: true)));
        Assert.Empty(_second.Playlists.GetAll());
        Assert.False(Directory.Exists(_second.Paths.BackupsDirectory)); // refused before anything was done
    }

    [Fact]
    public async Task StoppingABackup_LeavesNoFileBehind_AndAFileItWouldReplaceStaysAsItWas()
    {
        _first.Song("Ocean Drive.mp3", "Ocean Drive", 440);
        _first.Song("Paper Planets.mp3", "Paper Planets", 550);
        await _first.OpenAsync();
        File.WriteAllText(BackupFile, "an older backup");
        using var stop = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _first.Backup.CreateAsync(BackupFile, includeSongs: true, new SyncProgress<BackupProgress>(_ => stop.Cancel()), stop.Token));

        Assert.Equal("an older backup", File.ReadAllText(BackupFile));
        Assert.False(File.Exists(BackupFile + ".partial"));
    }

    [Fact]
    public async Task Restoring_NeedsAMusicFolder()
    {
        _first.Song("Ocean Drive.mp3", "Ocean Drive");
        await _first.OpenAsync();
        await _first.Backup.CreateAsync(BackupFile, includeSongs: false);

        var error = await Assert.ThrowsAsync<BackupException>(() => _second.Backup.RestoreAsync(BackupFile, _second.Options()));

        Assert.Contains("music folder", error.Message);
    }

    [Fact]
    public async Task SongsOwnSoundSettings_ComeBack_AsAPartOfTheirOwn()
    {
        var ocean = _first.Song(@"Kai Rivers\Ocean Drive.mp3", "Ocean Drive", 440);
        await _first.OpenAsync();
        var mono = new SoundSettings(true, [3, 2, 1, 0, 0, 0, 0, 0, 0, 0], true);
        new SongSoundRepository(_first.Database).Set(ocean, mono);
        var backup = await _first.Backup.CreateAsync(BackupFile, includeSongs: false);
        Assert.Equal(1, backup.Counts.SongSounds);

        CopyMusic(@"Kai Rivers\Ocean Drive.mp3");
        await _second.OpenAsync();
        await _second.Backup.RestoreAsync(BackupFile, _second.Options() with { SongSounds = false });
        Assert.Empty(new SongSoundRepository(_second.Database).GetAll()); // not when they aren't chosen

        await _second.Backup.RestoreAsync(BackupFile, _second.Options());
        var restored = Assert.Single(new SongSoundRepository(_second.Database).GetAll());
        Assert.Equal(Path.Combine(_second.Music, @"Kai Rivers\Ocean Drive.mp3"), restored.Key);
        Assert.True(restored.Value.Matches(mono));
    }

    [Fact]
    public async Task ThePlaylistsOrder_ComesBackWithABackup()
    {
        await _first.OpenAsync();
        var ids = new[] { "Workout", "Chill", "Road trip" }.Select(name => _first.Playlists.Create(name)).ToList();
        _first.Playlists.SaveOrder(ids);                        // as the user dragged them
        await _first.Backup.CreateAsync(BackupFile, includeSongs: false);

        await _second.OpenAsync();
        var mine = _second.Playlists.Create("Mine");
        _second.Playlists.SaveOrder([mine]);
        await _second.Backup.RestoreAsync(BackupFile, _second.Options());
        Assert.Equal(["Mine", "Workout", "Chill", "Road trip"], // added after the ones that were there
            _second.Playlists.GetAll().OrderBy(p => p.SortOrder).Select(p => p.Name));

        await _second.Backup.RestoreAsync(BackupFile, _second.Options(replace: true));
        Assert.Equal(["Workout", "Chill", "Road trip"], _second.Playlists.GetAll().OrderBy(p => p.SortOrder).Select(p => p.Name));
    }

    private static void WritePackage(string path, PackageManifest manifest, PackageLibrary library, Dictionary<string, byte[]>? files = null)
    {
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8);
        foreach (var (name, bytes) in files ?? [])
        {
            using var entry = zip.CreateEntry(name).Open();
            entry.Write(bytes);
        }

        using (var entry = zip.CreateEntry(LibraryPackage.LibraryEntry).Open())
        {
            JsonSerializer.Serialize(entry, library, LibraryPackage.Json);
        }

        using (var entry = zip.CreateEntry(LibraryPackage.ManifestEntry).Open())
        {
            JsonSerializer.Serialize(entry, manifest, LibraryPackage.Json);
        }
    }
}

/// <summary>One Ambertune on one PC: its own data folder, music folder, library and settings.</summary>
internal sealed class TestAmbertune : IDisposable
{
    public TestAmbertune(string root, string music)
    {
        Paths = new AppPaths(Path.Combine(root, "data"));
        Music = Directory.CreateDirectory(music).FullName;
        Database = new LibraryDatabase(Paths.DatabaseFile);
        Tracks = new TrackRepository(Database);
        Playlists = new PlaylistRepository(Database);
        Likes = new LikeRepository(Database);
        Artwork = new ArtworkRepository(Database);
        Plays = new PlayRepository(Database);
        Kept = new KeptDuplicateRepository(Database);
        Covers = new CoverStore(Paths.CoversDirectory);
        Scanner = new LibraryScanner(Tracks, Covers);
        Hidden = new HiddenSongRepository(Database);
        Library = new LibraryService(Tracks, Scanner, Hidden);
        Settings = new AppSettings { MusicFolder = Music };
        Backup = new LibraryBackup(Database, Library, Scanner, Tracks, Playlists, Likes, Artwork, Plays, Kept, Covers);
    }

    public AppPaths Paths { get; }

    public string Music { get; }

    public LibraryDatabase Database { get; }

    public TrackRepository Tracks { get; }

    public PlaylistRepository Playlists { get; }

    public LikeRepository Likes { get; }

    public ArtworkRepository Artwork { get; }

    public PlayRepository Plays { get; }

    public KeptDuplicateRepository Kept { get; }

    public HiddenSongRepository Hidden { get; }

    public CoverStore Covers { get; }

    public LibraryScanner Scanner { get; }

    public LibraryService Library { get; }

    /// <summary>This PC's settings (a backup never changes them).</summary>
    public AppSettings Settings { get; }

    public LibraryBackup Backup { get; }

    /// <summary>A song file in the music folder (a different <paramref name="frequency"/> is a different sound).</summary>
    public string Song(string relativePath, string title, double frequency = 440)
    {
        var path = Path.Combine(Music, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1), frequency);
        TestAudio.Tag(path, title: title, artist: "Kai Rivers");
        return path;
    }

    /// <summary>Opens the music folder (scanned once).</summary>
    public Task OpenAsync() => Library.SetRootFolderAsync(Music);

    /// <summary>Works out every song's audio fingerprint, as Ambertune does in the background.</summary>
    public void HashAll()
    {
        using var hashes = new AudioHashService(Library, Tracks);
        hashes.HashWaiting(CancellationToken.None);
    }

    public RestoreOptions Options(bool replace = false) => new() { Replace = replace, SafetyFolder = Paths.BackupsDirectory };

    public void Dispose() => Library.Dispose();
}
