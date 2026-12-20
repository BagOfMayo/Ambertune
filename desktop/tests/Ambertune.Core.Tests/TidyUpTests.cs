using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

/// <summary>Tidy-up tools: the capitalisation fixer and organising files into Artist\Album folders.</summary>
public sealed class TidyUpTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;
    private readonly CoverStore _store;
    private readonly string _music;

    public TidyUpTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
        _store = new CoverStore(_temp.Combine("covers"));
        _music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData("THE SOUND OF SILENCE", "The Sound of Silence")]
    [InlineData("don't stop me now", "Don't Stop Me Now")]
    [InlineData("hip-hop hooray (live at the BBC)", "Hip-Hop Hooray (Live at the BBC)")]
    [InlineData("ROCKY II - EYE OF THE TIGER", "Rocky II - Eye of the Tiger")]
    [InlineData("SONG FOR DJ SHADOW FEAT. MC REN", "Song for DJ Shadow feat. MC Ren")]
    [InlineData("WHAT IS IT FOR", "What Is It For")]
    [InlineData("the  end", "The End")]
    [InlineData("2PAC CALIFORNIA LOVE", "2PAC California Love")]
    public void TitleCase(string text, string expected) => Assert.Equal(expected, Capitalization.ToTitleCase(text));

    [Fact]
    public void Suggest_CapitalsAndSmallLetters_LeavesMixedCaseAndShortCapitalNames()
    {
        Assert.Equal(("Ocean Drive", CaseReason.AllCaps), Capitalization.Suggest("OCEAN DRIVE", isName: false));
        Assert.Equal(("Daft Punk", CaseReason.AllLower), Capitalization.Suggest("daft punk", isName: true));
        Assert.Equal(("Ocean Drive", CaseReason.Spaces), Capitalization.Suggest("Ocean  Drive ", isName: false));
        Assert.Null(Capitalization.Suggest("iPhone Song", isName: false)); // mixed case: as written
        Assert.Null(Capitalization.Suggest("ABBA", isName: true)); // a short one-word name in capitals may be meant
        Assert.Null(Capitalization.Suggest("AC/DC", isName: true));
        Assert.NotNull(Capitalization.Suggest("METALLICA", isName: true));
        Assert.Null(Capitalization.Suggest("OK", isName: false));
        Assert.Null(Capitalization.Suggest("deadmau5", isName: true)); // digits: left alone, so nothing changes
        Assert.Null(Capitalization.Suggest("", isName: true));
    }

    private static Track T(string title, string artist = "Artist", string album = "Album", string? albumArtist = null) => new()
    {
        FilePath = $@"C:\Music\{Guid.NewGuid():N}.mp3",
        Title = title,
        Artist = artist,
        Album = album,
        AlbumArtist = albumArtist,
    };

    [Fact]
    public void Find_GroupsSongsByText_AndANameSpelledTwoWaysTakesTheWellWrittenSpelling()
    {
        var songs = new[]
        {
            T("ONE MORE TIME", "Daft Punk", "Discovery"),
            T("Aerodynamic", "Daft Punk", "Discovery"),
            T("Digital Love", "daft punk", "DISCOVERY"),
            T("INTRO", "Nova", "First"),
            T("INTRO", "Nova", "First"),
            T("Fine Title", Track.UnknownArtist, Track.UnknownAlbum),
        };

        var fixes = Capitalization.Find(songs);

        var artist = Assert.Single(fixes, f => f.Field == CaseField.Artist);
        Assert.Equal(("daft punk", "Daft Punk", CaseReason.SpelledTwoWays, 1), (artist.From, artist.To, artist.Reason, artist.Tracks.Count));
        var album = Assert.Single(fixes, f => f.Field == CaseField.Album);
        Assert.Equal(("DISCOVERY", "Discovery"), (album.From, album.To));
        var intro = Assert.Single(fixes, f => f.From == "INTRO");
        Assert.Equal(("Intro", 2, CaseReason.AllCaps), (intro.To, intro.Tracks.Count, intro.Reason));
        Assert.Contains(fixes, f => f is { Field: CaseField.Title, From: "ONE MORE TIME", To: "One More Time" });
        Assert.DoesNotContain(fixes, f => f.From == Track.UnknownArtist || f.From == Track.UnknownAlbum || f.From == "Fine Title");

        // Two badly written spellings: the most used one, fixed.
        var both = Capitalization.Find([T("a", "NOVA BAND"), T("b", "NOVA BAND"), T("c", "nova band")]).Where(f => f.Field == CaseField.Artist).ToList();
        Assert.Equal(["NOVA BAND → Nova Band", "nova band → Nova Band"], both.Select(f => $"{f.From} → {f.To}").OrderBy(s => s, StringComparer.Ordinal));
    }

    private string Song(string relative, string title, string artist, string? album, string? albumArtist = null)
    {
        var path = Path.Combine(_music, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        TestAudio.Tag(path, title: title, artist: artist, album: album, albumArtist: albumArtist);
        return path;
    }

    private async Task<(LibraryService Library, FileMoveService Mover, PlaylistService Playlists)> OpenAsync()
    {
        var scanner = new LibraryScanner(_tracks, _store);
        scanner.Scan(_music, []);
        var library = new LibraryService(_tracks, scanner);
        await library.LoadCacheAsync();
        await library.SetRootFolderAsync(_music);
        var playlists = new PlaylistService(new PlaylistRepository(_database), library);
        await playlists.LoadAsync();
        return (library, new FileMoveService(library, scanner, _tracks, new PlaylistRepository(_database)), playlists);
    }

    private List<(Track, string, string?)> ByIndex(LibraryService library)
    {
        var index = LibraryIndex.Build(library.Tracks.ToList());
        return library.Tracks.Select(t => index.FindAlbumOf(t) is { IsUnknown: false } album
            ? (t, album.Artist, (string?)album.Title)
            : (t, LibraryIndex.MainArtist(t), (string?)null)).ToList();
    }

    [Fact]
    public async Task Organise_MovesIntoArtistAlbumFolders_SongsKeepEverything_AndUndoPutsThemBack()
    {
        var loose = Song(@"Downloads\new\ocean.mp3", "Ocean Drive", "Kai Rivers", "Waves");
        var lyrics = Path.ChangeExtension(loose, ".lrc");
        File.WriteAllText(lyrics, "[00:01.00]la");
        File.WriteAllText(Path.Combine(_music, @"Downloads\new\cover.jpg"), "picture");
        var single = Song(@"misc\lonely.mp3", "Lonely", "Nova", null);
        var compilation1 = Song(@"Hits\01.mp3", "First Hit", "Band A", "Summer Hits", albumArtist: "Various Artists");
        var compilation2 = Song(@"Hits\02.mp3", "Second Hit", "Band B", "Summer Hits", albumArtist: "Various Artists");
        var inPlace = Song(@"Nova\Night\star.mp3", "Star", "Nova", "Night");
        var (library, mover, playlists) = await OpenAsync();
        var ocean = library.FindTrack(loose)!;
        var mix = playlists.Create("Mix");
        playlists.Add(mix, [ocean]);

        var plan = FileOrganizer.Plan(_music, ByIndex(library));

        string In(params string[] parts) => Path.Combine([_music, .. parts]);
        Assert.Equal(4, plan.Count); // the song already in place stays
        Assert.DoesNotContain(plan, m => m.From == inPlace);
        Assert.Contains(plan, m => m.From == loose && m.To == In("Kai Rivers", "Waves", "ocean.mp3"));
        Assert.Contains(plan, m => m.From == single && m.To == In("Nova", "lonely.mp3")); // no album: in the artist's folder
        Assert.Contains(plan, m => m.From == compilation1 && m.To == In("Various Artists", "Summer Hits", "01.mp3"));

        var result = await mover.MoveAsync(plan.Select(m => (m.From, m.To)).ToList(), bringPictures: true);

        Assert.Equal(4, result.Moved.Count);
        Assert.Empty(result.Failed);
        var newPath = In("Kai Rivers", "Waves", "ocean.mp3");
        Assert.True(File.Exists(newPath));
        Assert.True(File.Exists(Path.ChangeExtension(newPath, ".lrc"))); // the lyrics went along
        Assert.True(File.Exists(In("Kai Rivers", "Waves", "cover.jpg"))); // and the folder's picture
        Assert.False(Directory.Exists(In("Downloads"))); // emptied folders are gone
        Assert.False(Directory.Exists(In("misc")));
        Assert.True(Directory.Exists(_music));
        Assert.Same(ocean, library.FindTrack(newPath)); // the same song (queue, likes...)
        Assert.Equal(newPath, mix.Entries.Single().FilePath);
        Assert.Equal([newPath], new PlaylistRepository(_database).GetAll().Single().Paths);
        Assert.Equal(5, library.Tracks.Count);
        Assert.Empty(new LibraryScanner(_tracks, _store).Scan(_music, _tracks.GetAll().Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks)).ToList()).RemovedPaths);
        Assert.Empty(FileOrganizer.Plan(_music, ByIndex(library))); // tidy now

        // Undo: everything back where it was, the pictures too; the new folders go.
        var back = await mover.MoveAsync(result.Moved.Select(m => (m.To, m.From)).ToList(), others: result.Others.Select(m => (m.To, m.From)).ToList());
        Assert.Equal(4, back.Moved.Count);
        Assert.True(File.Exists(loose));
        Assert.True(File.Exists(lyrics));
        Assert.True(File.Exists(Path.Combine(_music, @"Downloads\new\cover.jpg")));
        Assert.False(Directory.Exists(In("Kai Rivers")));
        Assert.False(Directory.Exists(In("Various Artists")));
        Assert.True(File.Exists(inPlace));
        Assert.Same(ocean, library.FindTrack(loose));
        Assert.Equal(loose, mix.Entries.Single().FilePath);
    }

    [Fact]
    public async Task Flatten_PutsEverySongRightInTheMusicFolder_AndUndoBringsTheFoldersBack()
    {
        var waves = Song(@"Kai Rivers\Waves\ocean.mp3", "Ocean", "Kai Rivers", "Waves");
        File.WriteAllText(Path.ChangeExtension(waves, ".lrc"), "[00:01.00]la");
        File.WriteAllText(Path.Combine(_music, @"Kai Rivers\Waves\cover.jpg"), "picture");
        var lonely = Song(@"Nova\lonely.mp3", "Lonely", "Nova", null);
        var twin = Song(@"Other\ocean.mp3", "Ocean Two", "Other", null); // the same file name: gets " (2)"
        var top = Song("top.mp3", "Top", "Nova", null); // already right in the music folder
        var (library, mover, _) = await OpenAsync();
        var ocean = library.FindTrack(waves)!;

        var plan = FileOrganizer.PlanFlat(_music, library.Tracks);

        Assert.Equal(3, plan.Count);
        Assert.DoesNotContain(plan, m => m.From == top);
        Assert.Contains(plan, m => m.From == waves && m.To == Path.Combine(_music, "ocean.mp3"));
        Assert.Contains(plan, m => m.From == twin && m.To == Path.Combine(_music, "ocean (2).mp3"));
        Assert.Contains(plan, m => m.From == lonely && m.To == Path.Combine(_music, "lonely.mp3"));

        var result = await mover.MoveAsync(plan.Select(m => (m.From, m.To)).ToList());

        Assert.Equal(3, result.Moved.Count);
        Assert.True(File.Exists(Path.Combine(_music, "ocean.lrc"))); // the lyrics went along
        Assert.Same(ocean, library.FindTrack(Path.Combine(_music, "ocean.mp3")));
        Assert.False(Directory.Exists(Path.Combine(_music, "Nova"))); // emptied folders are gone
        Assert.True(File.Exists(Path.Combine(_music, @"Kai Rivers\Waves\cover.jpg"))); // pictures stay where they were
        Assert.Empty(FileOrganizer.PlanFlat(_music, library.Tracks));

        var back = await mover.MoveAsync(result.Moved.Select(m => (m.To, m.From)).ToList());
        Assert.Equal(3, back.Moved.Count);
        Assert.True(File.Exists(waves));
        Assert.True(File.Exists(lonely));
        Assert.True(File.Exists(twin));
    }

    [Fact]
    public async Task Organise_NeverOverwrites_AndUsesAFolderAlreadyThereWithOtherCapitals()
    {
        Song(@"daft punk\Discovery\track.mp3", "Other", "Someone", null); // a file of the same name already in the target folder
        var path = Song(@"x\track.mp3", "One More Time", "Daft Punk", "Discovery");
        var (library, mover, _) = await OpenAsync();
        var song = library.FindTrack(path)!;

        var plan = FileOrganizer.Plan(_music, [(song, "Daft Punk", "Discovery")]);

        var move = Assert.Single(plan);
        Assert.Equal(Path.Combine(_music, "daft punk", "Discovery", "track (2).mp3"), move.To);
        var result = await mover.MoveAsync([(move.From, move.To)]);
        Assert.Equal(move.To, Assert.Single(result.Moved).To);
        Assert.True(File.Exists(Path.Combine(_music, "daft punk", "Discovery", "track.mp3")));
    }

    [Fact]
    public async Task Organise_AFileInUseStays_AndIsReported()
    {
        var path = Song(@"x\busy.mp3", "Busy", "Nova", "Night");
        var (library, mover, _) = await OpenAsync();
        var plan = FileOrganizer.Plan(_music, ByIndex(library));

        FileMoveResult result;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = await mover.MoveAsync(plan.Select(m => (m.From, m.To)).ToList());
        }

        Assert.Empty(result.Moved);
        Assert.Equal((path, "it's in use (probably playing)"), Assert.Single(result.Failed));
        Assert.True(File.Exists(path));
        Assert.NotNull(library.FindTrack(path));
    }
}
