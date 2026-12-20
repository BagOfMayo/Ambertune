using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

/// <summary>The Genres and Years pages' groups.</summary>
public sealed class TagGroupTests
{
    private static Track Song(string title, string artist, string? genre = null, int year = 0, string album = Track.UnknownAlbum,
        int number = 0, string? cover = null) => new()
    {
        FilePath = $@"C:\Music\{artist} - {title}.mp3",
        Title = title,
        Artist = artist,
        Album = album,
        TrackNumber = number,
        Genre = genre,
        Year = year,
        EmbeddedCoverId = cover,
        Duration = TimeSpan.FromMinutes(3),
    };

    [Fact]
    public void Genres_JoinSpellings_AreNamedTheWayMostSongsSpellThem_AndNoGenreComesLast()
    {
        var index = LibraryIndex.Build(
        [
            Song("A", "Queen", "Rock"), Song("B", "Queen", "rock"), Song("C", "Abba", "Rock "),
            Song("D", "Outkast", "Hip-Hop"), Song("E", "Nas", "Hip-Hop"), Song("F", "Jay", "hip hop"),
            Song("G", "Untagged"), Song("H", "Dashes", "--"),
        ]);

        Assert.Equal(["Hip-Hop", "Rock", LibraryIndex.NoGenre], index.Genres.Select(g => g.Name));
        Assert.Equal(["Jay", "Nas", "Outkast"], index.Genres[0].Tracks.Select(t => t.Artist)); // by artist
        Assert.Equal(3, index.Genres[1].Tracks.Count);
        var none = index.Genres[2];
        Assert.True(none.IsUnknown);
        Assert.Equal(["Dashes", "Untagged"], none.Tracks.Select(t => t.Artist)); // a genre of no letters counts as none
        Assert.Same(index.Genres[1], index.FindTagGroup(index.Genres[1].Key));
    }

    [Fact]
    public void AnAlbum_ShowsUnderTheGenreOfMostOfItsSongs_WhileEverySongIsUnderItsOwnGenre()
    {
        var index = LibraryIndex.Build(
        [
            Song("One", "Band", "Rock", album: "Mixed", number: 1),
            Song("Two", "Band", "Rock", album: "Mixed", number: 2),
            Song("Three", "Band", "Jazz", album: "Mixed", number: 3),
            Song("Solo", "Other", "Jazz", album: "Smooth", number: 1),
        ]);

        var rock = index.Genres.Single(g => g.Name == "Rock");
        var jazz = index.Genres.Single(g => g.Name == "Jazz");
        Assert.Equal(["Mixed"], rock.Albums.Select(a => a.Title));
        Assert.Equal(["Smooth"], jazz.Albums.Select(a => a.Title));
        Assert.Equal(["Three", "Solo"], jazz.Tracks.Select(t => t.Title));
        Assert.Equal("1 album · 2 songs", jazz.Summary);
    }

    [Fact]
    public void Years_ListDecadesNewestFirst_EachFollowedByItsYears_AndNoYearLast()
    {
        var index = LibraryIndex.Build(
        [
            Song("A", "X", year: 1994, album: "Nineties", number: 1),
            Song("B", "X", year: 1994, album: "Nineties", number: 2),
            Song("C", "Y", year: 1999),
            Song("D", "Z", year: 2021, album: "Now", number: 1),
            Song("E", "Z"),
        ]);

        Assert.Equal(["2020s", "2021", "1990s", "1999", "1994", LibraryIndex.NoYear], index.Years.Select(g => g.Name));
        Assert.Equal([TagGroupKind.Decade, TagGroupKind.Year, TagGroupKind.Decade, TagGroupKind.Year, TagGroupKind.Year, TagGroupKind.Year],
            index.Years.Select(g => g.Kind));
        var nineties = index.Years[2];
        Assert.Equal(3, nineties.Tracks.Count);
        Assert.Equal(["Nineties"], nineties.Albums.Select(a => a.Title));
        Assert.Empty(index.Years[3].Albums); // 1999 has a song but no album
        Assert.True(index.Years[^1].IsUnknown);
        Assert.Equal(["E"], index.Years[^1].Tracks.Select(t => t.Title));
    }

    [Fact]
    public void Artists_CanBeOrderedByMostSongs_TiesByName_UnknownArtistLast()
    {
        var index = LibraryIndex.Build(
        [
            Song("A", "Abba"), Song("B", "The Zombies"), Song("C", "The Zombies"), Song("D", "Queen"), Song("E", "Queen"),
            Song("F", "Queen"), Song("G", Track.UnknownArtist), Song("H", Track.UnknownArtist), Song("I", Track.UnknownArtist),
            Song("J", Track.UnknownArtist), Song("K", "Blur"), Song("L", "Blur"),
        ]);

        var ordered = index.Artists.ToList();
        ordered.Sort(LibraryIndex.CompareByMostSongs);

        Assert.Equal(["Queen", "Blur", "The Zombies", "Abba", Track.UnknownArtist], ordered.Select(a => a.Name)); // "The" doesn't count
    }

    [Fact]
    public void GroupCovers_FollowAlbumAndSongCovers_InPlace()
    {
        var song = Song("A", "X", "Pop", 2001);
        var index = LibraryIndex.Build([song]);
        var pop = index.Genres.Single();
        Assert.Null(pop.CoverId);

        song.CustomCoverId = "new.jpg";
        index.RefreshCovers();

        Assert.Equal("new.jpg", pop.CoverId);
        Assert.Equal("new.jpg", index.Years[0].CoverId);
    }

    [Fact]
    public void ASongWithSeveralGenres_IsInEachOfThem_AndAnAlbumInEveryGenreHalfItsSongsHave()
    {
        var index = LibraryIndex.Build(
        [
            Song("A", "Band", "Rock; Pop", album: "Mixed", number: 1), Song("B", "Band", "Rock", album: "Mixed", number: 2),
            Song("C", "Band", "Pop; Jazz", album: "Mixed", number: 3), Song("D", "Solo", "Jazz"),
        ]);

        Assert.Equal(["Jazz", "Pop", "Rock"], index.Genres.Select(g => g.Name));
        Assert.Equal(["C", "D"], index.Genres[0].Tracks.Select(t => t.Title));
        Assert.Equal(["A", "C"], index.Genres[1].Tracks.Select(t => t.Title));
        Assert.Equal(["A", "B"], index.Genres[2].Tracks.Select(t => t.Title));
        Assert.Empty(index.Genres[0].Albums); // 1 of its 3 songs is jazz
        Assert.Equal("Mixed", Assert.Single(index.Genres[1].Albums).Title); // 2 of 3 are pop
        Assert.Equal("Mixed", Assert.Single(index.Genres[2].Albums).Title); // 2 of 3 are rock
    }
}
