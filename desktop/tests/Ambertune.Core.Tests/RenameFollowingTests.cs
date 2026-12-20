using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>
/// Files renamed or moved outside Ambertune (in File Explorer, or by another app that also changed their song info):
/// a scan finds them under their new names, and their songs keep everything Ambertune knows about them.
/// </summary>
public sealed class RenameFollowingTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly TestAmbertune _pc;

    public RenameFollowingTests() => _pc = new TestAmbertune(_temp.Combine("pc"), _temp.Combine("pc", "Music"));

    public void Dispose()
    {
        _pc.Dispose();
        _temp.Dispose();
    }

    // Ambertune's services that keep things about songs, loaded as at startup.
    private sealed record Services(LikeService Likes, PlaylistService Playlists, SongSoundService Sounds, PlayHistoryService History);

    private async Task<Services> ServicesAsync(LibraryService library)
    {
        var likes = new LikeService(_pc.Likes, library);
        await likes.LoadAsync();
        var playlists = new PlaylistService(_pc.Playlists, library);
        await playlists.LoadAsync();
        var sounds = new SongSoundService(new SongSoundRepository(_pc.Database), library);
        await sounds.LoadAsync();
        var history = new PlayHistoryService(_pc.Plays, new PlayerService(new FakeAudioEngine()), library);
        await history.LoadAsync();
        return new Services(likes, playlists, sounds, history);
    }

    [Fact]
    public async Task AFileRenamedAndMovedInFileExplorer_KeepsItsSong_WithItsLikePlaylistPlacesPlaysSoundAndDateAdded()
    {
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive", 440);
        var paper = _pc.Song("Paper Planets.mp3", "Paper Planets", 550);
        _pc.Plays.Add(ocean, 100, 60_000);
        await _pc.OpenAsync();
        var services = await ServicesAsync(_pc.Library);
        var song = _pc.Library.FindTrack(ocean)!;
        var added = song.DateAddedUtcTicks;
        services.Likes.SetLiked([song], true);
        var roadTrip = services.Playlists.Create("Road trip");
        services.Playlists.Add(roadTrip, [_pc.Library.FindTrack(paper)!, song]);
        var louder = new SoundSettings(true, [6, 3, 0, 0, 0, 0, 0, 0, 0, 0], false);
        services.Sounds.Set(song, louder);
        var events = new List<string>();
        _pc.Library.TrackRenamed += (_, e) => events.Add($"renamed {Path.GetFileName(e.OldPath)} to {Path.GetFileName(e.Track.FilePath)}");
        _pc.Library.Changed += (_, e) => events.Add($"-{e.Removed.Count} +{e.Added.Count} ~{e.Updated.Count}");

        var renamed = Path.Combine(_pc.Music, "Kai Rivers", "Ocean Drive (2025).mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(renamed)!);
        File.Move(ocean, renamed);
        await _pc.Library.ScanAsync();

        Assert.Equal(["renamed Ocean Drive.mp3 to Ocean Drive (2025).mp3", "-0 +0 ~1"], events);
        Assert.Same(song, _pc.Library.FindTrack(renamed)); // the same song, so the queue and the player keep it
        Assert.Null(_pc.Library.FindTrack(ocean));
        Assert.Equal(2, _pc.Library.Tracks.Count);
        Assert.True(song.IsLiked);
        Assert.Equal(["Paper Planets.mp3", "Ocean Drive (2025).mp3"], roadTrip.Entries.Select(e => Path.GetFileName(e.FilePath)));
        Assert.Same(song, roadTrip.Entries[1].Track);
        Assert.Equal(renamed, Assert.Single(services.History.Plays).Path);
        Assert.True(services.Sounds.For(song)!.Matches(louder));
        Assert.Equal(added, song.DateAddedUtcTicks);

        // All of it is stored: Ambertune started again finds the same.
        using var restarted = new LibraryService(_pc.Tracks, _pc.Scanner, _pc.Hidden);
        await restarted.LoadCacheAsync();
        var again = await ServicesAsync(restarted);
        var stored = restarted.FindTrack(renamed)!;
        Assert.Equal(song.Id, stored.Id);
        Assert.Equal(added, stored.DateAddedUtcTicks);
        Assert.True(stored.IsLiked);
        Assert.Equal(["Paper Planets.mp3", "Ocean Drive (2025).mp3"],
            again.Playlists.Playlists.Single().Entries.Select(e => Path.GetFileName(e.FilePath)));
        Assert.Equal([renamed], _pc.Plays.GetAll().Select(p => p.Path));
        Assert.True(again.Sounds.For(stored)!.Matches(louder));
        Assert.Null(restarted.FindTrack(ocean));
    }

    [Fact]
    public async Task CopiesOfOneFileMovedToAnotherFolder_EachKeepTheirOwnSong()
    {
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive");
        var copy = Path.Combine(_pc.Music, "Ocean Drive (copy).mp3");
        File.Copy(ocean, copy); // the same size and time
        await _pc.OpenAsync();
        var services = await ServicesAsync(_pc.Library);
        services.Likes.SetLiked([_pc.Library.FindTrack(copy)!], true);

        var moved = Directory.CreateDirectory(Path.Combine(_pc.Music, "Moved")).FullName;
        File.Move(copy, Path.Combine(moved, "Ocean Drive (copy).mp3"));
        File.Move(ocean, Path.Combine(moved, "Ocean Drive.mp3"));
        await _pc.Library.ScanAsync();

        Assert.True(_pc.Library.FindTrack(Path.Combine(moved, "Ocean Drive (copy).mp3"))!.IsLiked);
        Assert.False(_pc.Library.FindTrack(Path.Combine(moved, "Ocean Drive.mp3"))!.IsLiked);
        Assert.Equal(2, _pc.Library.Tracks.Count);
    }

    [Fact]
    public async Task AFileAnotherAppRetaggedAndRenamed_IsFoundByItsSound_AndADifferentSongOfTheSameLengthIsNot()
    {
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive", 440);
        var paper = _pc.Song("Paper Planets.mp3", "Paper Planets", 550);
        await _pc.OpenAsync();
        _pc.HashAll(); // as Ambertune does in the background
        var services = await ServicesAsync(_pc.Library);
        var song = _pc.Library.FindTrack(ocean)!;
        services.Likes.SetLiked([song, _pc.Library.FindTrack(paper)!], true);
        var fingerprint = _pc.Tracks.GetAudioHash(ocean);

        // Another app writes new song info and names the file after it; meanwhile Paper Planets is replaced by another
        // song just as long.
        TestAudio.Tag(ocean, title: "Ocean Drive (Remastered)", artist: "Kai Rivers");
        File.SetLastWriteTimeUtc(ocean, DateTime.UtcNow.AddMinutes(1));
        var renamed = Path.Combine(_pc.Music, "Kai Rivers - Ocean Drive (Remastered).mp3");
        File.Move(ocean, renamed);
        File.Delete(paper);
        var other = _pc.Song("Other Song.mp3", "Other Song", 660);
        await _pc.Library.ScanAsync();

        Assert.Same(song, _pc.Library.FindTrack(renamed));
        Assert.Equal("Ocean Drive (Remastered)", song.Title);
        Assert.True(song.IsLiked);
        Assert.NotNull(fingerprint);
        Assert.Equal(fingerprint, _pc.Tracks.GetAudioHash(renamed)); // worked out by the scan, kept
        Assert.False(_pc.Library.FindTrack(other)!.IsLiked); // a new song
        Assert.NotNull(_pc.Tracks.GetAudioHash(other)); // fingerprinted to compare: kept too
        Assert.Null(_pc.Library.FindTrack(paper));
        Assert.Contains(paper, _pc.Likes.GetAll().Keys); // its like waits for it, as for any song that left
        Assert.Equal([renamed, other], _pc.Library.Tracks.Select(t => t.FilePath).Order());
    }

    [Fact]
    public async Task ARetaggedFile_WhoseSoundWasntFingerprintedYet_ComesBackAsANewSong()
    {
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive");
        await _pc.OpenAsync();
        var services = await ServicesAsync(_pc.Library);
        var song = _pc.Library.FindTrack(ocean)!;
        services.Likes.SetLiked([song], true);

        TestAudio.Tag(ocean, title: "Ocean Drive (Remastered)", artist: "Kai Rivers");
        File.SetLastWriteTimeUtc(ocean, DateTime.UtcNow.AddMinutes(1));
        var renamed = Path.Combine(_pc.Music, "Ocean Drive (Remastered).mp3");
        File.Move(ocean, renamed);
        await _pc.Library.ScanAsync();

        Assert.NotSame(song, _pc.Library.FindTrack(renamed));
        Assert.False(_pc.Library.FindTrack(renamed)!.IsLiked);
        Assert.Null(_pc.Library.FindTrack(ocean));
    }

    [Fact]
    public async Task AHiddenSongRenamedInFileExplorer_StaysHidden()
    {
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive", 440);
        _pc.Song("Paper Planets.mp3", "Paper Planets", 550);
        await _pc.OpenAsync();
        var hidden = Assert.Single(_pc.Library.Hide([_pc.Library.FindTrack(ocean)!]));

        var renamed = Path.Combine(_pc.Music, "Kai Rivers - Ocean Drive.mp3");
        File.Move(ocean, renamed);
        await _pc.Library.ScanAsync();

        Assert.True(_pc.Library.IsHidden(renamed));
        Assert.False(_pc.Library.IsHidden(ocean));
        Assert.Same(hidden, Assert.Single(_pc.Library.HiddenTracks));
        Assert.Equal(renamed, hidden.FilePath);
        Assert.Equal([renamed], _pc.Hidden.GetAll().Keys);
        Assert.Null(_pc.Library.FindTrack(renamed)); // still not in the library
    }

    [Fact]
    public async Task ChangingTheMusicFolderToACopyOfIt_TheSongsKeepWhatTheyHad()
    {
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive");
        await _pc.OpenAsync();
        var services = await ServicesAsync(_pc.Library);
        var song = _pc.Library.FindTrack(ocean)!;
        services.Likes.SetLiked([song], true);
        var newFolder = Directory.CreateDirectory(_temp.Combine("New drive", "Music")).FullName;
        var copied = Path.Combine(newFolder, "Ocean Drive.mp3");
        File.Copy(ocean, copied);

        await _pc.Library.SetRootFolderAsync(newFolder);

        Assert.Same(song, _pc.Library.FindTrack(copied));
        Assert.True(song.IsLiked);
        Assert.Equal([copied], _pc.Likes.GetAll().Keys);
    }

    [Fact]
    public async Task ASongAmbertuneMovedMeanwhile_IsntMovedAgain()
    {
        // A scan that started before Ambertune renamed a file (Save and rename) finds it renamed too: the database
        // already has it under the new name, with its like, and that stays.
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive");
        await _pc.OpenAsync();
        var services = await ServicesAsync(_pc.Library);
        var song = _pc.Library.FindTrack(ocean)!;
        services.Likes.SetLiked([song], true);
        var renamed = Path.Combine(_pc.Music, "Kai Rivers - Ocean Drive.mp3");
        File.Move(ocean, renamed);
        _pc.Tracks.RenamePath(ocean, renamed);

        _pc.Tracks.FollowRenames([new RenamedFile(ocean, _pc.Scanner.ReadTrack(new FileInfo(renamed)))]);

        var stored = Assert.Single(_pc.Tracks.GetAll());
        Assert.Equal(renamed, stored.FilePath);
        Assert.Equal(song.Id, stored.Id);
        Assert.Equal([renamed], _pc.Likes.GetAll().Keys);
    }

    [Fact]
    public async Task ARename_MovesSongInfoWaitingForTheFile_AndPlaylistPlaces()
    {
        var ocean = _pc.Song("Ocean Drive.mp3", "Ocean Drive");
        await _pc.OpenAsync();
        var pending = new PendingTagWriteRepository(_pc.Database);
        pending.Save(ocean, new TagChanges { Title = "Ocean Drive (Live)" });
        var roadTrip = _pc.Playlists.Create("Road trip");
        _pc.Playlists.SaveEntries(roadTrip, [ocean]);
        var renamed = Path.Combine(_pc.Music, "Kai Rivers - Ocean Drive.mp3");

        _pc.Tracks.RenamePath(ocean, renamed);

        Assert.Null(pending.Get(ocean));
        Assert.Equal("Ocean Drive (Live)", pending.Get(renamed)!.Title);
        Assert.Equal([renamed], _pc.Playlists.Get(roadTrip)!.Paths);
    }
}
