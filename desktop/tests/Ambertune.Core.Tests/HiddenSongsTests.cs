using System.IO.Compression;
using Ambertune.Core.Backup;
using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>
/// Hidden songs: their files stay where they are, but they leave the library as if they'd been deleted, while what's
/// kept about them (likes, plays, playlist places...) waits for them to come back. Backups have nothing about them.
/// </summary>
public sealed class HiddenSongsTests : IDisposable
{
    private const string WhispersKey = "quiet ones\u001fwhispers";

    private readonly TempDirectory _temp = new();
    private readonly TestAmbertune _pc;

    public HiddenSongsTests() => _pc = new TestAmbertune(_temp.Combine("pc"), _temp.Combine("pc", "Music"));

    public void Dispose()
    {
        _pc.Dispose();
        _temp.Dispose();
    }

    private string BackupFile => _temp.Combine("Ambertune backup.ambertune");

    private static string Signature(params string[] paths) =>
        string.Join("\n", paths.Select(p => p.ToLowerInvariant()).Order(StringComparer.Ordinal));

    [Fact]
    public async Task AHiddenSong_LeavesTheLibrary_StaysHiddenThroughScansAndRestarts_AndComesBack()
    {
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive", 440);
        var paper = _pc.Song("Paper Planets.mp3", "Paper Planets", 550);
        await _pc.OpenAsync();
        var events = new List<string>();
        _pc.Library.HiddenChanged += (_, _) => events.Add("hidden");
        _pc.Library.Changed += (_, e) => events.Add($"-{e.Removed.Count} +{e.Added.Count}");

        var hidden = _pc.Library.Hide([_pc.Library.FindTrack(ocean)!]);

        Assert.Equal([ocean], hidden.Select(t => t.FilePath));
        Assert.Equal(["hidden", "-1 +0"], events); // "hidden" first: it left, it isn't missing
        Assert.Equal([paper], _pc.Library.Tracks.Select(t => t.FilePath));
        Assert.Null(_pc.Library.FindTrack(ocean));
        Assert.True(_pc.Library.IsHidden(ocean));
        Assert.Same(hidden[0], Assert.Single(_pc.Library.HiddenTracks));
        Assert.InRange(_pc.Library.HiddenSinceUtc(ocean)!.Value, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow);
        Assert.Null(_pc.Library.HiddenSinceUtc(paper));
        Assert.True(File.Exists(ocean)); // the file stays
        Assert.Equal([ocean], _pc.Hidden.GetAll().Keys);
        Assert.Empty(_pc.Library.Hide(hidden)); // hidden already

        events.Clear();
        var back = _pc.Library.Unhide([ocean]);

        Assert.Same(hidden[0], Assert.Single(back));
        Assert.Equal(["hidden", "-0 +1"], events);
        Assert.Equal([ocean, paper], _pc.Library.Tracks.Select(t => t.FilePath).Order());
        Assert.False(_pc.Library.IsHidden(ocean));
        Assert.Empty(_pc.Library.HiddenTracks);
        Assert.Empty(_pc.Hidden.GetAll());
        Assert.Empty(_pc.Library.Unhide([ocean])); // not hidden

        // Hidden again: a restart doesn't bring it back...
        _pc.Library.Hide([_pc.Library.FindTrack(ocean)!]);
        using (var restarted = new LibraryService(_pc.Tracks, _pc.Scanner, new HiddenSongRepository(_pc.Database)))
        {
            await restarted.LoadCacheAsync();
            Assert.Equal([paper], restarted.Tracks.Select(t => t.FilePath));
            Assert.Equal([ocean], restarted.HiddenTracks.Select(t => t.FilePath));
        }

        // ...nor a scan, also after its file changed (the song is kept up to date for when it comes back)...
        TestAudio.Tag(ocean, title: "Ocean Drive (Edit)", artist: "Kai Rivers");
        File.SetLastWriteTimeUtc(ocean, DateTime.UtcNow.AddMinutes(1));
        await _pc.Library.ScanAsync();
        Assert.Equal([paper], _pc.Library.Tracks.Select(t => t.FilePath));
        Assert.Equal("Ocean Drive (Edit)", Assert.Single(_pc.Library.HiddenTracks).Title);

        // ...nor a scan before what was known is loaded.
        using (var scanFirst = new LibraryService(_pc.Tracks, _pc.Scanner, new HiddenSongRepository(_pc.Database)))
        {
            await scanFirst.SetRootFolderAsync(_pc.Music);
            Assert.Equal([paper], scanFirst.Tracks.Select(t => t.FilePath));
            Assert.Equal([ocean], scanFirst.HiddenTracks.Select(t => t.FilePath));
        }
    }

    [Fact]
    public async Task APlaylist_KeepsAHiddenSongsPlace_ThroughChangesAndARestart_AndItComesBackThere()
    {
        string[] songs = [_pc.Song("A.mp3", "A", 440), _pc.Song("B.mp3", "B", 550), _pc.Song("C.mp3", "C", 660), _pc.Song("D.mp3", "D", 770)];
        await _pc.OpenAsync();
        var playlists = new PlaylistService(_pc.Playlists, _pc.Library);
        await playlists.LoadAsync();
        var trip = playlists.Create("Road trip");
        playlists.Add(trip, [.. songs.Select(s => _pc.Library.FindTrack(s)!)]);
        static string Name(string path) => Path.GetFileNameWithoutExtension(path);
        static string[] Shown(Playlist playlist) => [.. playlist.Entries.Select(e => Name(e.FilePath))];
        string[] Stored(Playlist playlist) => [.. _pc.Playlists.Get(playlist.Id)!.Paths.Select(Name)];
        var b = _pc.Library.FindTrack(songs[1])!;
        var c = _pc.Library.FindTrack(songs[2])!;

        _pc.Library.Hide([b]);

        Assert.Equal(["A", "C", "D"], Shown(trip));
        Assert.All(trip.Entries, e => Assert.False(e.IsMissing)); // it left; it isn't "missing"
        Assert.Equal(["A", "B", "C", "D"], Stored(trip));

        playlists.Move(trip, trip.Entries[0], 2);
        Assert.Equal(["C", "D", "A"], Shown(trip));
        Assert.Equal(["C", "D", "A", "B"], Stored(trip)); // after the song it came after
        playlists.Remove(trip, trip.Entries[2]);
        Assert.Equal(["C", "D", "B"], Stored(trip));      // after the nearest one before it that's still there
        Assert.Empty(playlists.Add(trip, [b]));           // in it already (out of sight)
        Assert.Equal(["C", "D", "B"], Stored(trip));

        // A hidden song can be put in a playlist (from a .m3u file): it's out of sight there too.
        var other = playlists.Create("Other");
        Assert.Equal([c], playlists.Add(other, [b, c]));
        Assert.Equal(["C"], Shown(other));
        Assert.Equal(["B", "C"], Stored(other));

        var restarted = new PlaylistService(_pc.Playlists, _pc.Library);
        await restarted.LoadAsync();
        var tripAgain = restarted.Playlists.Single(p => p.Id == trip.Id);
        Assert.Equal(["C", "D"], Shown(tripAgain));

        _pc.Library.Unhide([b.FilePath]);

        Assert.Equal(["C", "D", "B"], Shown(trip));
        Assert.Equal(["B", "C"], Shown(other));
        Assert.Equal(["C", "D", "B"], Shown(tripAgain));
        Assert.All(trip.Entries, e => Assert.Same(_pc.Library.FindTrack(e.FilePath), e.Track));

        // Taking a hidden song out of a playlist (undoing an "Add to playlist" of it).
        _pc.Library.Hide([b]);
        playlists.RemoveSongs(other, [b.FilePath]);
        Assert.Equal(["C"], Stored(other));
        _pc.Library.Unhide([b.FilePath]);
        Assert.Equal(["C"], Shown(other));
    }

    [Fact]
    public async Task AHiddenSongRenamedByAmbertune_StaysHidden_UnderItsNewName()
    {
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive", 440);
        await _pc.OpenAsync();
        var track = _pc.Library.FindTrack(ocean)!;
        _pc.Library.Hide([track]);
        var renamed = Path.Combine(_pc.Music, "Kai Rivers - Ocean Drive.mp3");
        File.Move(ocean, renamed);
        _pc.Tracks.RenamePath(ocean, renamed); // as an edit that waited for the file does
        string? seen = null;
        _pc.Library.TrackRenamed += (_, e) => seen = e.OldPath;

        _pc.Library.ApplyRename(ocean, new Track { FilePath = renamed, Title = "Ocean Drive", Artist = "Kai Rivers", DateAddedUtcTicks = 1, Id = track.Id });

        Assert.Equal(ocean, seen);
        Assert.False(_pc.Library.IsHidden(ocean));
        Assert.True(_pc.Library.IsHidden(renamed));
        Assert.Same(track, Assert.Single(_pc.Library.HiddenTracks)); // the same song, moved
        Assert.Equal(renamed, track.FilePath);
        Assert.Empty(_pc.Library.Tracks);
        Assert.Equal([renamed], _pc.Hidden.GetAll().Keys);
        await _pc.Library.ScanAsync();
        Assert.Empty(_pc.Library.Tracks);
    }

    [Fact]
    public async Task TheHiddenMark_OfASongGoneALongTime_IsForgottenWithEverythingElse_ButNotWhileItsFileIsThere()
    {
        _pc.Tracks.Upsert([new Track { FilePath = @"C:\Music\Here.mp3", Title = "Here", DateAddedUtcTicks = 1 }]);
        _pc.Hidden.Hide([@"C:\Music\Here.mp3", @"C:\Music\Gone.mp3"], 1);
        await _pc.Library.LoadCacheAsync();
        var cleanup = new GoneSongCleanup(_pc.Database);
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var albums = new HashSet<string>();

        Assert.False(cleanup.Run(TimeSpan.FromDays(30), albums, start).Any); // gone: the clock starts
        var report = cleanup.Run(TimeSpan.FromDays(30), albums, start.AddDays(31));

        Assert.Equal([@"C:\Music\Gone.mp3"], report.Songs);
        Assert.Equal([@"C:\Music\Here.mp3"], _pc.Hidden.GetAll().Keys);
        _pc.Library.ForgetHidden(report.Songs);
        Assert.Equal([@"C:\Music\Here.mp3"], _pc.Library.HiddenPaths);
        _pc.Library.ForgetHidden([@"C:\Music\Here.mp3"]); // its file is there: it stays hidden
        Assert.True(_pc.Library.IsHidden(@"C:\Music\Here.mp3"));
    }

    // Ocean Drive (shown) and Hush (hidden; its artist and album are only its own), with things kept about both.
    private async Task<(string Ocean, string Hush)> TwoSongsWithEverythingAsync()
    {
        var ocean = _pc.Song(@"Kai Rivers\Ocean Drive.mp3", "Ocean Drive", 440);
        var hush = _pc.Song(@"Secret\Hush.mp3", "Hush", 550);
        TestAudio.Tag(hush, title: "Hush", artist: "Quiet Ones", album: "Whispers");
        await _pc.OpenAsync();
        _pc.Playlists.SaveEntries(_pc.Playlists.Create("Road trip"), [hush, ocean]);
        _pc.Likes.Add([new KeyValuePair<string, long>(ocean, 1), new KeyValuePair<string, long>(hush, 2)]);
        _pc.Likes.AddAlbum(WhispersKey, 3);
        _pc.Artwork.Set(ArtworkKind.Artist, "kai rivers", _pc.Covers.Save(TestAudio.FakeJpeg(1)));
        _pc.Artwork.Set(ArtworkKind.Artist, "quiet ones", _pc.Covers.Save(TestAudio.FakeJpeg(2)));
        _pc.Artwork.Set(ArtworkKind.Album, WhispersKey, _pc.Covers.Save(TestAudio.FakeJpeg(3)));
        _pc.Plays.Add(ocean, 4, 60_000);
        _pc.Plays.Add(hush, 5, 60_000);
        _pc.Kept.Add(Signature(ocean, hush));
        new SongSoundRepository(_pc.Database).Set(hush, new SoundSettings(true, [3, 2, 1, 0, 0, 0, 0, 0, 0, 0], true));
        Assert.Single(_pc.Library.Hide([_pc.Library.FindTrack(hush)!]));
        return (ocean, hush);
    }

    [Fact]
    public async Task ABackup_HasNothingAboutHiddenSongs_NotEvenThatThereAreAny()
    {
        var (ocean, _) = await TwoSongsWithEverythingAsync();

        var summary = await _pc.Backup.SummarizeAsync();
        var backup = await _pc.Backup.CreateAsync(BackupFile, includeSongs: true);

        Assert.Equal((1, 1, 1, 0, 1, 1), (summary.Songs, summary.Playlists, summary.LikedSongs, summary.LikedAlbums, summary.Pictures, summary.Plays));
        var counts = backup.Counts;
        Assert.Equal((1, 1, 1, 1, 0, 1, 1, 0, 0),
            (counts.Songs, counts.SongFiles, counts.Playlists, counts.LikedSongs, counts.LikedAlbums, counts.Pictures, counts.Plays,
                counts.KeptDuplicates, counts.SongSounds));
        using (var zip = ZipFile.OpenRead(BackupFile))
        {
            Assert.Single(zip.Entries, e => e.FullName.StartsWith(LibraryPackage.MusicFolder, StringComparison.Ordinal));
            Assert.Single(zip.Entries, e => e.FullName.StartsWith(LibraryPackage.PicturesFolder, StringComparison.Ordinal));
            foreach (var name in new[] { LibraryPackage.LibraryEntry, LibraryPackage.ManifestEntry })
            {
                using var reader = new StreamReader(zip.GetEntry(name)!.Open());
                var text = reader.ReadToEnd();
                Assert.All(new[] { "Hush", "Secret", "Quiet Ones", "Whispers", "hidden" },
                    word => Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase));
            }
        }

        using var other = new TestAmbertune(_temp.Combine("pc2"), _temp.Combine("pc2", "Music"));
        await other.OpenAsync();
        var restored = await other.Backup.RestoreAsync(BackupFile, other.Options());

        Assert.Equal((1, 0), (restored.SongsCopied, restored.SongsMissing));
        var here = Path.Combine(other.Music, Path.GetRelativePath(_pc.Music, ocean));
        Assert.Equal([here], Directory.GetFiles(other.Music, "*", SearchOption.AllDirectories));
        Assert.Equal([here], Assert.Single(other.Playlists.GetAll()).Paths);
        Assert.Empty(other.Hidden.GetAll());
    }

    [Fact]
    public async Task ReplacingTheLibraryWithABackup_KeepsWhatsKeptAboutHiddenSongs()
    {
        var (ocean, hush) = await TwoSongsWithEverythingAsync();
        await _pc.Backup.CreateAsync(BackupFile, includeSongs: false);

        var result = await _pc.Backup.RestoreAsync(BackupFile, _pc.Options(replace: true));

        Assert.Equal(0, result.SongsMissing);
        Assert.Equal([ocean, hush], Assert.Single(_pc.Playlists.GetAll()).Paths); // the hidden one at the end
        Assert.Equal([ocean, hush], _pc.Likes.GetAll().Keys.Order());
        Assert.Equal([WhispersKey], _pc.Likes.GetAlbums().Keys);
        Assert.Equal(["kai rivers", "quiet ones", WhispersKey], _pc.Artwork.GetAll().Select(a => a.Key).Order(StringComparer.Ordinal));
        Assert.Equal([ocean, hush], _pc.Plays.GetAll().Select(p => p.Path).Order());
        Assert.Equal([hush], new SongSoundRepository(_pc.Database).GetAll().Keys);
        Assert.Contains(Signature(ocean, hush), _pc.Kept.GetAll());
        Assert.Equal([hush], _pc.Hidden.GetAll().Keys);
        Assert.True(_pc.Library.IsHidden(hush));
    }
}
