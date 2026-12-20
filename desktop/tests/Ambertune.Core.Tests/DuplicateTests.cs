using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

/// <summary>The duplicate finder: which songs are copies, which copy to suggest, and removing the others.</summary>
public sealed class DuplicateTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static Track Song(string file, string title, string artist, double seconds = 180, long size = 7_200_000, string? album = null,
        int year = 0, long added = 1) => new()
    {
        FilePath = $@"C:\Music\{file}",
        Title = title,
        Artist = artist,
        Album = album ?? Track.UnknownAlbum,
        Year = year,
        Duration = TimeSpan.FromSeconds(seconds),
        FileSize = size,
        DateAddedUtcTicks = added,
    };

    private static Dictionary<string, string> Hashes(params (Track Track, string Hash)[] pairs) =>
        pairs.ToDictionary(p => p.Track.FilePath, p => p.Hash, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void IdenticalCopies_SoundTheSame_SoTheBiggerFile_IsNotTheBetterOne()
    {
        // A short song with a big cover in one copy: its file holds far more bits a second, but not more sound.
        var covered = Song("covered.mp3", "S", "A", seconds: 9, size: 400_000);
        var tagged = Song("tagged.mp3", "S", "A", seconds: 9, size: 150_000, album: "Album");

        var group = DuplicateFinder.Find([covered, tagged], Hashes((covered, "h"), (tagged, "h"))).Single();

        Assert.Equal(DuplicateKind.Identical, group.Kind);
        Assert.Same(tagged, group.Suggested);
        Assert.Equal(133, group.SoundBitrate(covered)); // shown the same for both
        Assert.Equal(133, group.SoundBitrate(tagged));
    }

    [Fact]
    public void IdenticalCopies_AreFoundByTheirSound_WhateverTheirTags()
    {
        var a = Song("a.mp3", "Lanterns", "Neon Harbor");
        var b = Song("Copy of a.mp3", "Totally different", "Someone else");
        var c = Song("c.mp3", "Other", "Band");

        var group = Assert.Single(DuplicateFinder.Find([a, b, c], Hashes((a, "h1"), (b, "h1"), (c, "h2"))));

        Assert.Equal(DuplicateKind.Identical, group.Kind);
        Assert.Equal(2, group.Copies.Count);
    }

    [Fact]
    public void LikelyCopies_HaveTheSameTitleAndArtist_AndAboutTheSameLength()
    {
        var studio = Song("1.mp3", "Lanterns", "Neon Harbor", 200);
        var video = Song("2.m4a", "Lanterns (Official Music Video)", "neon harbor", 202);
        var lyrics = Song("3.mp3", "LANTERNS [Lyrics]", "Neon Harbor feat. Guest", 199);
        var live = Song("4.mp3", "Lanterns (Live)", "Neon Harbor", 201);
        var longer = Song("5.mp3", "Lanterns", "Neon Harbor", 260);
        var unknown1 = Song("6.mp3", "Intro", Track.UnknownArtist, 60);
        var unknown2 = Song("7.mp3", "Intro", Track.UnknownArtist, 60);

        var group = Assert.Single(DuplicateFinder.Find([studio, video, lyrics, live, longer, unknown1, unknown2], Hashes()));

        Assert.Equal(DuplicateKind.Likely, group.Kind);
        Assert.Equal(["1.mp3", "2.m4a", "3.mp3"], group.Copies.Select(c => Path.GetFileName(c.FilePath)).Order());
    }

    [Fact]
    public void ASongIsInOneGroupAtMost_AndAGroupMixingKindsSaysWhichCopiesSoundTheSame()
    {
        var a = Song("a.mp3", "Song", "Artist", 180);
        var b = Song("b.mp3", "Song", "Artist", 180);
        var c = Song("c.mp3", "Song (Audio)", "Artist", 182);

        var group = Assert.Single(DuplicateFinder.Find([a, b, c], Hashes((a, "same"), (b, "same"), (c, "other"))));

        Assert.Equal(DuplicateKind.Likely, group.Kind);
        Assert.True(group.SoundsIdenticalToAnother(a));
        Assert.True(group.SoundsIdenticalToAnother(b));
        Assert.False(group.SoundsIdenticalToAnother(c));
    }

    [Fact]
    public void TheSuggestedCopy_IsLossless_ThenHigherQuality_ThenFullerInfo_ThenLiked_ThenInPlaylists_ThenTheOldest()
    {
        // Likely copies (each its own sound), so every rule counts.
        Track Suggest(params Track[] copies) =>
            DuplicateFinder.Find(copies, Hashes(copies.Select((c, i) => (c, $"h{i}")).ToArray()),
                playlistCounts: new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [@"C:\Music\inlist.mp3"] = 2 }).Single().Suggested;

        Assert.Equal("song.flac", Path.GetFileName(Suggest(Song("song.mp3", "S", "A", size: 7_200_000), Song("song.flac", "S", "A", size: 1_000)).FilePath));
        Assert.Equal("320.mp3", Path.GetFileName(Suggest(Song("128.mp3", "S", "A", size: 2_880_000), Song("320.mp3", "S", "A", size: 7_200_000)).FilePath));
        Assert.Equal("tagged.mp3", Path.GetFileName(Suggest(Song("bare.mp3", "S", "A"), Song("tagged.mp3", "S", "A", album: "Album", year: 2001)).FilePath));
        // 320 against about 290 kbps: the same quality as far as a file's size can tell, so the song info decides.
        Assert.Equal("tagged.mp3", Path.GetFileName(Suggest(Song("bare.mp3", "S", "A", size: 7_200_000),
            Song("tagged.mp3", "S", "A", size: 6_500_000, album: "Album")).FilePath));
        var liked = Song("liked.mp3", "S", "A");
        liked.LikedUtcTicks = 5;
        Assert.Same(liked, Suggest(Song("plain.mp3", "S", "A"), liked));
        Assert.Equal("inlist.mp3", Path.GetFileName(Suggest(Song("plain.mp3", "S", "A"), Song("inlist.mp3", "S", "A")).FilePath));
        Assert.Equal("old.mp3", Path.GetFileName(Suggest(Song("new.mp3", "S", "A", added: 9), Song("old.mp3", "S", "A", added: 2)).FilePath));
    }

    [Fact]
    public void AGroupKeptWhole_IsNotOfferedAgain_UntilAnotherCopyComes()
    {
        var a = Song("a.mp3", "S", "A");
        var b = Song("b.mp3", "S", "A");
        var kept = new HashSet<string> { DuplicateGroup.SignatureOf([b, a]) };

        Assert.Empty(DuplicateFinder.Find([a, b], Hashes(), kept));
        Assert.Single(DuplicateFinder.Find([a, b, Song("c.mp3", "S", "A")], Hashes(), kept));
    }

    [Fact]
    public void KeptGroups_AreRemembered_InTheLibrary()
    {
        var database = new LibraryDatabase(_temp.Combine("library.db"));
        var repository = new KeptDuplicateRepository(database);
        repository.Add("a\nb");
        repository.Add("a\nb");

        Assert.Equal(["a\nb"], new KeptDuplicateRepository(database).GetAll());
        Assert.Equal(1, repository.Clear());
        Assert.Empty(repository.GetAll());
    }

    private sealed class FakeRecycler : IFileRecycler
    {
        public List<string> Recycled { get; } = [];

        public string? Failing { get; set; }

        public void Recycle(string path)
        {
            if (string.Equals(path, Failing, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("the file is in use by another program");
            }

            Recycled.Add(path);
        }
    }

    [Fact]
    public async Task RemovingCopies_RecyclesThem_AndMovesTheirLikesPlaylistPlacesAndPlaysToTheKeptCopy()
    {
        var database = new LibraryDatabase(_temp.Combine("library.db"));
        var tracks = new TrackRepository(database);
        tracks.Upsert([Song("keep.mp3", "S", "A"), Song("copy1.mp3", "S", "A"), Song("copy2.mp3", "S", "A"), Song("other.mp3", "O", "B")]);
        var library = new LibraryService(tracks, new LibraryScanner(tracks, new CoverStore(_temp.Combine("covers"))));
        var likes = new LikeService(new LikeRepository(database), library);
        await likes.LoadAsync();
        await library.LoadCacheAsync();
        var playlists = new PlaylistService(new PlaylistRepository(database), library);
        await playlists.LoadAsync();
        var player = new PlayerService(new FakeAudioEngine());
        var plays = new PlayRepository(database);
        var history = new PlayHistoryService(plays, player, library);
        var recycler = new FakeRecycler();
        var remover = new DuplicateRemover(library, likes, playlists, history, player, recycler);
        Track Find(string file) => library.Tracks.Single(t => t.FilePath.EndsWith(file, StringComparison.Ordinal));
        var keep = Find("keep.mp3");
        var copy1 = Find("copy1.mp3");
        var copy2 = Find("copy2.mp3");

        likes.SetLiked([copy1], true);
        var withCopy = playlists.Create("With a copy");
        playlists.Add(withCopy, [Find("other.mp3"), copy1]);
        var withBoth = playlists.Create("With both");
        playlists.Add(withBoth, [copy2, keep]);
        plays.Add(copy2.FilePath, 100, 90_000);
        await history.LoadAsync();
        player.Queue.Enqueue([copy1, keep]);

        var result = remover.Remove(keep, [keep, copy1, copy2]);

        Assert.Equal(2, result.Removed.Count);
        Assert.Empty(result.Failed);
        Assert.Equal([copy1.FilePath, copy2.FilePath], recycler.Recycled);
        Assert.True(keep.IsLiked); // the copy's like moved
        Assert.False(copy1.IsLiked);
        Assert.Equal(["other.mp3", "keep.mp3"], withCopy.Entries.Select(e => Path.GetFileName(e.FilePath))); // took the copy's place
        Assert.Equal(["keep.mp3"], withBoth.Entries.Select(e => Path.GetFileName(e.FilePath))); // each song once
        Assert.Equal(keep.FilePath, Assert.Single(history.Plays).Path);
        Assert.Equal([keep], player.Queue.Items.Select(i => i.Track));
        Assert.Equal(2, library.Tracks.Count);
        Assert.Null(library.FindTrack(copy1.FilePath));

        // All of it is saved: a restart finds the same.
        var reopened = new LibraryService(tracks, new LibraryScanner(tracks, new CoverStore(_temp.Combine("covers"))));
        var reliked = new LikeService(new LikeRepository(database), reopened);
        await reliked.LoadAsync();
        await reopened.LoadCacheAsync();
        var replaylists = new PlaylistService(new PlaylistRepository(database), reopened);
        await replaylists.LoadAsync();
        Assert.Equal(2, reopened.Tracks.Count);
        Assert.Equal(["keep.mp3"], reliked.LikedTracks.Select(t => Path.GetFileName(t.FilePath)));
        Assert.Equal(["other.mp3", "keep.mp3"], replaylists.Playlists.Single(p => p.Name == "With a copy").Entries.Select(e => Path.GetFileName(e.FilePath)));
        Assert.Equal([keep.FilePath], plays.GetAll().Select(p => p.Path));
    }

    [Fact]
    public async Task ACopyThatCantBeMoved_OrIsInThePlayer_StaysWithEverythingThatBelongsToIt()
    {
        var database = new LibraryDatabase(_temp.Combine("library.db"));
        var tracks = new TrackRepository(database);
        var folder = _temp.Combine("music");
        Directory.CreateDirectory(folder);
        TestAudio.Write(Path.Combine(folder, "playing.wav"), TimeSpan.FromSeconds(1));
        tracks.Upsert([Song("keep.mp3", "S", "A"), Song("busy.mp3", "S", "A"), new Track
        {
            FilePath = Path.Combine(folder, "playing.wav"), Title = "S", Artist = "A", Duration = TimeSpan.FromSeconds(1), FileSize = 1,
        }]);
        var library = new LibraryService(tracks, new LibraryScanner(tracks, new CoverStore(_temp.Combine("covers"))));
        var likes = new LikeService(new LikeRepository(database), library);
        await likes.LoadAsync();
        await library.LoadCacheAsync();
        var playlists = new PlaylistService(new PlaylistRepository(database), library);
        await playlists.LoadAsync();
        var player = new PlayerService(new FakeAudioEngine());
        var history = new PlayHistoryService(new PlayRepository(database), player, library);
        var recycler = new FakeRecycler();
        var remover = new DuplicateRemover(library, likes, playlists, history, player, recycler);
        var keep = library.Tracks.Single(t => t.FilePath.EndsWith("keep.mp3", StringComparison.Ordinal));
        var busy = library.Tracks.Single(t => t.FilePath.EndsWith("busy.mp3", StringComparison.Ordinal));
        var playing = library.Tracks.Single(t => t.FilePath.EndsWith("playing.wav", StringComparison.Ordinal));
        likes.SetLiked([busy], true);
        recycler.Failing = busy.FilePath;
        await player.PlayAsync([playing], 0);

        var result = remover.Remove(keep, [busy, playing]);

        Assert.Empty(result.Removed);
        Assert.Equal(2, result.Failed.Count);
        Assert.Contains("in use", result.Failed.Single(f => f.Copy == busy).Reason);
        Assert.Contains("in the player", result.Failed.Single(f => f.Copy == playing).Reason);
        Assert.Empty(recycler.Recycled);
        Assert.True(busy.IsLiked);
        Assert.False(keep.IsLiked);
        Assert.Equal(3, library.Tracks.Count);
    }

    [Theory]
    [InlineData("Lanterns (Official Video)", "lanterns")]
    [InlineData("Lanterns [HD]", "lanterns")]
    [InlineData("Lanterns - Remastered", "lanterns remastered")]
    [InlineData("Lanterns (Live at Wembley)", "lanterns live at wembley")]
    [InlineData("  Ąžuolų   aidas! ", "ąžuolų aidas")]
    public void TitleKey_LeavesOutVideoExtras_AndPunctuation(string title, string key) =>
        Assert.Equal(key, DuplicateFinder.TitleKey(title));
}
