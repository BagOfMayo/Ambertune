using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

/// <summary>"More by ARTIST" on a song's page: the artist's other songs, the most played first.</summary>
public sealed class MoreByArtistTests
{
    private static Track Song(string title, string artist = "Neon Harbor", string album = "Night Drive", int number = 0, int year = 2020) => new()
    {
        FilePath = $@"C:\Music\{artist} - {title}.mp3",
        Title = title,
        Artist = artist,
        Album = album,
        TrackNumber = number,
        Year = year,
        Duration = TimeSpan.FromMinutes(3),
    };

    private static Track OnAlbum(string title, string artist, string albumArtist, string album, int number, string folder = @"C:\Music\Stage") => new()
    {
        FilePath = $@"{folder}\{number:00} {title}.mp3",
        Title = title,
        Artist = artist,
        AlbumArtist = albumArtist,
        Album = album,
        TrackNumber = number,
        Year = 2019,
        Duration = TimeSpan.FromMinutes(3),
    };

    private static PlayRecord Play(Track track) => new(0, track.FilePath, DateTime.UtcNow.Ticks, 60_000);

    [Fact]
    public void Order_LeavesTheSongOut()
    {
        var a = Song("A");
        var b = Song("B");
        var c = Song("C");

        var more = MoreByArtist.Order([a, b, c], b, new Dictionary<string, int>());

        Assert.Equal([a, c], more);
    }

    [Fact]
    public void Order_LeavesTheSongOut_ByItsPath_WhenTheIndexHasANewerCopy()
    {
        var a = Song("A");
        var b = Song("B");
        var oldB = Song("B"); // the page's copy from before the library was read again

        var more = MoreByArtist.Order([a, b], oldB, new Dictionary<string, int>());

        Assert.Equal([a], more);
    }

    [Fact]
    public void Order_PutsTheMostPlayedFirst()
    {
        var a = Song("A");
        var b = Song("B");
        var c = Song("C");
        var d = Song("D");
        var plays = MoreByArtist.CountPlays([Play(c), Play(c), Play(c), Play(b), Play(d), Play(d)]);

        var more = MoreByArtist.Order([a, b, c, d], a, plays);

        Assert.Equal([c, d, b], more);
    }

    [Fact]
    public void Order_SongsPlayedAsOften_GoInTheAlbumsOrder()
    {
        var songs = Enumerable.Range(1, 6).Select(i => Song($"Song {i}", number: i)).ToList();
        var plays = MoreByArtist.CountPlays([Play(songs[4]), Play(songs[2])]); // two played once, the rest never

        var more = MoreByArtist.Order([songs[5], songs[3], songs[0], songs[4], songs[1], songs[2]], songs[0], plays);

        Assert.Equal([songs[2], songs[4], songs[1], songs[3], songs[5]], more);
    }

    [Fact]
    public void Order_SongsPlayedAsOften_NewestAlbumFirst_SongsWithoutAYearLast()
    {
        var old = Song("Old", album: "First", number: 1, year: 2015);
        var newer2 = Song("New 2", album: "Second", number: 2, year: 2022);
        var newer1 = Song("New 1", album: "Second", number: 1, year: 2022);
        var undated = Song("Undated", album: "Demos", number: 1, year: 0);
        var song = Song("The song", album: "Second", number: 3, year: 2022);

        var more = MoreByArtist.Order([undated, old, newer2, song, newer1], song, new Dictionary<string, int>());

        Assert.Equal([newer1, newer2, old, undated], more);
    }

    [Fact]
    public void Order_ListsEveryOtherSong_TheCallerTakesTheFirstTen()
    {
        var songs = Enumerable.Range(1, 15).Select(i => Song($"Song {i}", number: i)).ToList();

        var more = MoreByArtist.Order(songs, songs[0], new Dictionary<string, int>());

        Assert.Equal(14, more.Count); // "Show all 15 songs" counts them all
        Assert.Equal(10, MoreByArtist.Shown);
        Assert.Equal(songs.Skip(1).Take(10), more.Take(MoreByArtist.Shown));
    }

    [Fact]
    public void Order_TheArtistsOnlySong_LeavesNothing()
    {
        var only = Song("Only");

        Assert.Empty(MoreByArtist.Order([only], only, new Dictionary<string, int>()));
    }

    [Fact]
    public void WholeAlbumOf_AnAlbumSplitByItsAlbumArtistTags_HasEverySong()
    {
        var one = OnAlbum("One", "Neon Harbor", "Neon Harbor", "Shared Stage", 1);
        var two = OnAlbum("Two", "Guest", "Guest", "Shared Stage", 2);
        var three = OnAlbum("Three", "Neon Harbor", "Neon Harbor", "Shared Stage", 3);
        var index = LibraryIndex.Build([one, two, three]);
        Assert.Equal(2, index.FindAlbumOf(one)!.Tracks.Count); // the library has it as two albums

        var whole = index.WholeAlbumOf(one);

        Assert.NotNull(whole);
        Assert.Equal([one, two, three], whole.Tracks); // in track order
        Assert.Equal("Shared Stage", whole.Title);
        Assert.Equal(LibraryIndex.VariousArtists, whole.Artist);
        Assert.Same(whole, index.WholeAlbumOf(two));
        Assert.Same(whole, index.FindAlbum(whole.Key)); // it opens by its key
        Assert.DoesNotContain(whole.Key, index.AllAlbumKeys); // pictures and likes stay with the library's albums
    }

    [Fact]
    public void WholeAlbumOf_TheSameTitleInAnotherFolder_IsAnotherAlbum()
    {
        var one = OnAlbum("One", "Neon Harbor", "Neon Harbor", "Greatest Hits", 1, @"C:\Music\Neon");
        var other = OnAlbum("Other", "Guest", "Guest", "Greatest Hits", 1, @"C:\Music\Guest");
        var index = LibraryIndex.Build([one, other]);

        Assert.Same(index.FindAlbumOf(one), index.WholeAlbumOf(one));
    }

    [Fact]
    public void WholeAlbumOf_AnAlbumWithEverySong_IsTheLibrarysAlbum_AndNoAlbumIsNone()
    {
        var one = OnAlbum("One", "Neon Harbor", "Neon Harbor", "Night Drive", 1);
        var two = OnAlbum("Two", "Neon Harbor", "Neon Harbor", "Night Drive", 2);
        var loose = Song("Loose", album: Track.UnknownAlbum);
        var index = LibraryIndex.Build([one, two, loose]);

        Assert.Same(index.FindAlbumOf(one), index.WholeAlbumOf(one));
        Assert.Null(index.WholeAlbumOf(loose));
    }

    [Fact]
    public void OrderAlbums_TheMostPlayedFirst_AsOftenKeepTheirOrder()
    {
        var a = OnAlbum("A", "Neon Harbor", "Neon Harbor", "Alpha", 1, @"C:\Music\A");
        var b = OnAlbum("B", "Neon Harbor", "Neon Harbor", "Beta", 1, @"C:\Music\B");
        var b2 = OnAlbum("B2", "Neon Harbor", "Neon Harbor", "Beta", 2, @"C:\Music\B");
        var c = OnAlbum("C", "Neon Harbor", "Neon Harbor", "Gamma", 1, @"C:\Music\C");
        var index = LibraryIndex.Build([a, b, b2, c]);
        AlbumGroup Of(Track t) => index.FindAlbumOf(t)!;
        var plays = MoreByArtist.CountPlays([Play(b), Play(b2), Play(c)]); // Beta 2 (its songs together), Gamma 1

        var ordered = MoreByArtist.OrderAlbums([Of(a), Of(c), Of(b)], plays);

        Assert.Equal([Of(b), Of(c), Of(a)], ordered);
        Assert.Equal([Of(c), Of(a)], MoreByArtist.OrderAlbums([Of(c), Of(a)], new Dictionary<string, int>()));
    }

    [Fact]
    public void AlbumsLikeIt_EveryAlbumTheArtistIsOn_Whole_NotTheSongsOwn()
    {
        var song = OnAlbum("Song", "Neon Harbor", "Neon Harbor", "Night Drive", 1, @"C:\Music\Night");
        var sameAlbum = OnAlbum("Song 2", "Neon Harbor", "Neon Harbor", "Night Drive", 2, @"C:\Music\Night");
        var own = OnAlbum("Own", "Neon Harbor", "Neon Harbor", "Second Album", 1, @"C:\Music\Second");
        var duet = OnAlbum("Duet (feat. Neon Harbor)", "Other Band", "Other Band", "Band Album", 1, @"C:\Music\Band");
        var bandSolo = OnAlbum("Band Solo", "Other Band", "Other Band", "Band Album", 2, @"C:\Music\Band");
        var tribute1 = OnAlbum("Cover 1", "Singer A", "Neon Harbor", "Tribute", 1, @"C:\Music\Tribute"); // credited to them
        var tribute2 = OnAlbum("Cover 2", "Singer B", "Neon Harbor", "Tribute", 2, @"C:\Music\Tribute");
        var unrelated = OnAlbum("Elsewhere", "Somebody", "Somebody", "Unrelated", 1, @"C:\Music\Else");
        var index = LibraryIndex.Build([song, sameAlbum, own, duet, bandSolo, tribute1, tribute2, unrelated]);
        var artist = index.FindArtist("Neon Harbor")!;

        var albums = MoreByArtist.AlbumsLikeIt(index, artist, song, MoreByArtist.CountPlays([Play(bandSolo)]));

        Assert.Equal("Band Album", albums[0].Title); // played
        Assert.Equal(["Band Album", "Second Album", "Tribute"], albums.Select(a => a.Title).Order());
        Assert.Equal(2, albums.Single(a => a.Title == "Band Album").Tracks.Count); // whole: the band's own song too
        Assert.Equal(2, albums.Single(a => a.Title == "Tribute").Tracks.Count);
    }

    [Fact]
    public void CountPlays_CountsEachFile_PathsWithoutCase()
    {
        var a = Song("A");
        var b = Song("B");
        var plays = new[]
        {
            Play(a),
            new PlayRecord(0, a.FilePath.ToUpperInvariant(), DateTime.UtcNow.Ticks, 60_000),
            Play(b),
        };

        var counts = MoreByArtist.CountPlays(plays);

        Assert.Equal(2, counts[a.FilePath]);
        Assert.Equal(2, counts[a.FilePath.ToLowerInvariant()]);
        Assert.Equal(1, counts[b.FilePath]);
        Assert.False(counts.ContainsKey(@"C:\Music\never.mp3"));
    }

    [Fact]
    public void Order_WorksOnTheIndexsArtist_TheirAlbumsNewestFirst()
    {
        var old1 = Song("Old 1", album: "First", number: 1, year: 2015);
        var old2 = Song("Old 2", album: "First", number: 2, year: 2015);
        var new1 = Song("New 1", album: "Second", number: 1, year: 2022);
        var new2 = Song("New 2", album: "Second", number: 2, year: 2022);
        var other = Song("Elsewhere", artist: "Someone Else", album: "Third");
        var index = LibraryIndex.Build([old1, old2, new1, new2, other]);
        var artist = index.FindArtist("Neon Harbor");
        Assert.NotNull(artist);

        var more = MoreByArtist.Order(artist.Tracks, old1, MoreByArtist.CountPlays([Play(old2)]));

        Assert.Equal([old2, new1, new2], more); // played, then the newest album
        Assert.DoesNotContain(other, more);
        Assert.DoesNotContain(old1, more);
    }

    [Fact]
    public void WithSameGenre_FewAlbums_AddsUpToTwoOfTheGenre_TheMostPlayed()
    {
        var song = OnAlbum("Song", "Neon Harbor", "Neon Harbor", "Night Drive", 1, @"C:\Music\Night");
        song.Genre = "Synthwave; Pop";
        var own = OnAlbum("Own", "Neon Harbor", "Neon Harbor", "Second Album", 1, @"C:\Music\Second");
        var a = OnAlbum("A", "Band A", "Band A", "Alpha", 1, @"C:\Music\A");
        a.Genre = "synthwave";
        var b = OnAlbum("B", "Band B", "Band B", "Beta", 1, @"C:\Music\B");
        b.Genre = "Rock; Pop";
        var c = OnAlbum("C", "Band C", "Band C", "Gamma", 1, @"C:\Music\C");
        c.Genre = "Synthwave";
        var rock = OnAlbum("R", "Band R", "Band R", "Rocks", 1, @"C:\Music\R");
        rock.Genre = "Rock";
        var index = LibraryIndex.Build([song, own, a, b, c, rock]);
        AlbumGroup Of(Track t) => index.FindAlbumOf(t)!;
        var plays = MoreByArtist.CountPlays([Play(c), Play(c), Play(b)]);

        // One album of their own: two more of the genre, the most played first.
        Assert.Equal([Of(own), Of(c), Of(b)], MoreByArtist.WithSameGenre([Of(own)], index, song, plays));
        // None: still two at most.
        Assert.Equal([Of(c), Of(b)], MoreByArtist.WithSameGenre([], index, song, plays));
        // Two: one more. Three: none.
        Assert.Equal([Of(own), Of(rock), Of(c)], MoreByArtist.WithSameGenre([Of(own), Of(rock)], index, song, plays));
        Assert.Equal(3, MoreByArtist.WithSameGenre([Of(own), Of(rock), Of(a)], index, song, plays).Count);
        // No genre: nothing added.
        song.Genre = null;
        Assert.Equal([Of(own)], MoreByArtist.WithSameGenre([Of(own)], index, song, plays));
    }
}
