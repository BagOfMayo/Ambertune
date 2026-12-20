using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Import;
using Ambertune.Core.Library;
using Ambertune.Core.Settings;

namespace Ambertune.Core.Tests;

/// <summary>Music files and folders dropped on Ambertune, with real files and a real library.</summary>
public sealed class FileImporterTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly TrackRepository _tracks;
    private readonly LibraryScanner _scanner;
    private readonly LibraryService _library;
    private readonly AppSettings _settings;
    private readonly string _music;
    private readonly string _downloads;

    public FileImporterTests()
    {
        var paths = new AppPaths(_temp.Combine("data"));
        _tracks = new TrackRepository(new LibraryDatabase(paths.DatabaseFile));
        _scanner = new LibraryScanner(_tracks, new CoverStore(paths.CoversDirectory));
        _library = new LibraryService(_tracks, _scanner);
        _music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
        _downloads = Directory.CreateDirectory(_temp.Combine("downloads")).FullName;
        _settings = new AppSettings { MusicFolder = _music };
    }

    public void Dispose()
    {
        _library.Dispose();
        _temp.Dispose();
    }

    private string Song(string path, string title, double seconds = 1)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(seconds));
        TestAudio.Tag(path, title: title, artist: "Kai Rivers");
        return path;
    }

    private async Task<FileImporter> ImporterAsync()
    {
        await _library.SetRootFolderAsync(_music);
        return new FileImporter(_library, _scanner, _tracks, new NewSongSaver(_library, _scanner, _tracks, _settings));
    }

    private Task<FileImportResult> DropAsync(FileImporter importer, params string[] paths) =>
        importer.ImportAsync(FileImporter.MakePlan(paths));

    [Fact]
    public async Task DroppedSongs_AreCopiedIntoTheFolderForNewSongs_AndJoinTheLibrary()
    {
        var importer = await ImporterAsync();
        _settings.NewSongsFolder = "Added";
        var one = Song(Path.Combine(_downloads, "Ocean Drive.mp3"), "Ocean Drive");
        var two = Song(Path.Combine(_downloads, "Paper Planets.mp3"), "Paper Planets");

        var result = await DropAsync(importer, one, two);

        var copied = Path.Combine(_music, "Added", "Ocean Drive.mp3");
        Assert.Equal((2, 0), (result.Added, result.AlreadyThere));
        Assert.Equal(["Ocean Drive", "Paper Planets"], result.Songs.Select(s => s.Title));
        Assert.True(File.Exists(copied));
        Assert.True(File.Exists(one)); // the original stays where it was
        Assert.Same(_library.FindTrack(copied), result.Songs[0]);
        Assert.Equal(2, _tracks.GetAll().Count);
        Assert.Empty(result.Failed);
    }

    [Fact]
    public async Task DroppingTheSameSongsAgain_DoesntCopyThemTwice_ButADifferentFileOfTheSameNameIsKept()
    {
        var importer = await ImporterAsync();
        var song = Song(Path.Combine(_downloads, "Ocean Drive.mp3"), "Ocean Drive");
        await DropAsync(importer, song);

        var again = await DropAsync(importer, song);
        Assert.Equal((0, 1), (again.Added, again.AlreadyThere));
        Assert.Same(_library.FindTrack(Path.Combine(_music, "Ocean Drive.mp3")), Assert.Single(again.Songs));

        var other = Song(Path.Combine(_downloads, "other", "Ocean Drive.mp3"), "Ocean Drive (Live)", seconds: 3);
        var different = await DropAsync(importer, other);
        Assert.Equal(1, different.Added);
        Assert.Equal(Path.Combine(_music, "Ocean Drive (2).mp3"), Assert.Single(different.Songs).FilePath);
        Assert.Equal(2, Directory.GetFiles(_music).Length);
    }

    [Fact]
    public async Task ADroppedFolder_KeepsItsNameAndSubfolders_AndOnlyItsSongsAreTaken()
    {
        var importer = await ImporterAsync();
        var album = Path.Combine(_downloads, "Sunset Tapes");
        Song(Path.Combine(album, "01 Intro.mp3"), "Intro");
        Song(Path.Combine(album, "Disc 2", "01 Outro.mp3"), "Outro");
        File.WriteAllText(Path.Combine(album, "cover.jpg"), "not a song");
        File.WriteAllText(Path.Combine(album, "Video.mp4"), "a music video in the folder");

        var plan = FileImporter.MakePlan([album + "\\"]);
        Assert.Equal(2, plan.Songs.Count);
        Assert.Empty(plan.Videos); // a video inside a dropped folder isn't converted
        var result = await importer.ImportAsync(plan);

        Assert.Equal(2, result.Added);
        Assert.True(File.Exists(Path.Combine(_music, "Sunset Tapes", "01 Intro.mp3")));
        Assert.True(File.Exists(Path.Combine(_music, "Sunset Tapes", "Disc 2", "01 Outro.mp3")));
        Assert.False(File.Exists(Path.Combine(_music, "Sunset Tapes", "cover.jpg")));
    }

    [Fact]
    public async Task SongsAlreadyInTheMusicFolder_AreJustPickedUp()
    {
        var known = Song(Path.Combine(_music, "Known.mp3"), "Known");
        var importer = await ImporterAsync(); // scans the music folder
        var fresh = Song(Path.Combine(_music, "Sub", "Fresh.mp3"), "Fresh"); // not scanned yet

        var result = await DropAsync(importer, known, fresh);

        Assert.Equal((1, 1), (result.Added, result.AlreadyThere));
        Assert.Equal([known, fresh], result.Songs.Select(s => s.FilePath));
        Assert.Equal(2, Directory.GetFiles(_music, "*.mp3", SearchOption.AllDirectories).Length); // nothing copied
    }

    [Fact]
    public void ThePlan_SortsSongsVideosAndOtherFiles()
    {
        var song = Song(Path.Combine(_downloads, "Song.mp3"), "Song");
        var video = Path.Combine(_downloads, "Clip.mp4");
        File.WriteAllText(video, "video");
        var text = Path.Combine(_downloads, "notes.txt");
        File.WriteAllText(text, "notes");

        var plan = FileImporter.MakePlan([song, video, text, song, Path.Combine(_downloads, "gone.mp3")]);

        Assert.Equal([song], plan.Songs.Select(s => s.Path)); // once, and a missing file is skipped
        Assert.Equal([video], plan.Videos);
        Assert.Equal(1, plan.Other);
        Assert.True(FileImporter.CanTake([text, video]));
        Assert.False(FileImporter.CanTake([text]));
        Assert.True(FileImporter.MakePlan([text]).IsEmpty);
    }

    [Fact]
    public async Task WithoutAMusicFolder_NothingIsAdded()
    {
        var importer = new FileImporter(_library, _scanner, _tracks, new NewSongSaver(_library, _scanner, _tracks, new AppSettings()));
        var song = Song(Path.Combine(_downloads, "Song.mp3"), "Song");

        await Assert.ThrowsAsync<ImportException>(() => importer.ImportAsync(FileImporter.MakePlan([song])));
        Assert.Empty(_tracks.GetAll());
    }
}
