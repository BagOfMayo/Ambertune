using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

public sealed class LibraryIndexTests
{
    private static Track Song(string title, string artist, string album = Track.UnknownAlbum, int number = 0,
        string folder = @"C:\Music", string? albumArtist = null, int disc = 0, int year = 0, string? cover = null) => new()
    {
        FilePath = $@"{folder}\{artist} - {title}.mp3",
        Title = title,
        Artist = artist,
        Album = album,
        AlbumArtist = albumArtist,
        TrackNumber = number,
        DiscNumber = disc,
        Year = year,
        EmbeddedCoverId = cover,
        Duration = TimeSpan.FromMinutes(3),
    };

    [Fact]
    public void RefreshCovers_UpdatesAlbumAndArtistCoversInPlace()
    {
        var first = Song("First", "Queen", "Jazz", 1);
        var index = LibraryIndex.Build([first, Song("Second", "Queen", "Jazz", 2)]);
        var album = Assert.Single(index.Albums);
        var artist = Assert.Single(index.Artists);
        var changes = new List<string?>();
        album.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        Assert.Null(album.CoverId);

        first.CustomCoverId = "new.jpg";
        index.RefreshCovers();

        Assert.Equal("new.jpg", album.CoverId);
        Assert.Equal("new.jpg", artist.CoverId);
        Assert.Equal(["CoverId"], changes); // bound tiles update without rebuilding the index
    }

    [Fact]
    public void Albums_GroupByAlbumArtistAndTitle_InTrackOrder()
    {
        var index = LibraryIndex.Build(
        [
            Song("Second", "Queen", "Jazz", 2, year: 1978, cover: "jazz.jpg"),
            Song("First", "Queen", "Jazz", 1, year: 1978),
            Song("Other", "Queen", "News of the World", 1, year: 1977),
        ]);

        var jazz = Assert.Single(index.Albums, a => a.Title == "Jazz");
        Assert.Equal("Queen", jazz.Artist);
        Assert.Equal(new[] { "First", "Second" }, jazz.Tracks.Select(t => t.Title));
        Assert.Equal(1978, jazz.Year);
        Assert.Equal("jazz.jpg", jazz.CoverId);
        Assert.Equal(2, index.Albums.Count);
    }

    [Fact]
    public void UntaggedCompilation_WithDistinctTrackNumbers_BecomesOneVariousArtistsAlbum()
    {
        var index = LibraryIndex.Build(
        [
            Song("One", "Artist A", "Summer Hits", 1, folder: @"C:\Music\Hits"),
            Song("Two", "Artist B", "Summer Hits", 2, folder: @"C:\Music\Hits"),
            Song("Three", "Artist C", "Summer Hits", 3, folder: @"C:\Music\Hits"),
        ]);

        var album = Assert.Single(index.Albums);
        Assert.Equal(LibraryIndex.VariousArtists, album.Artist);
        Assert.Equal(3, album.Tracks.Count);
    }

    [Fact]
    public void SameTitleByDifferentArtists_InOneFolder_StaysSeparate()
    {
        // Two "Greatest Hits" albums in a flat phone folder: track numbers clash, so they are different albums.
        var index = LibraryIndex.Build(
        [
            Song("Bohemian Rhapsody", "Queen", "Greatest Hits", 1),
            Song("Another One Bites the Dust", "Queen", "Greatest Hits", 2),
            Song("Dancing Queen", "ABBA", "Greatest Hits", 1),
            Song("Waterloo", "ABBA", "Greatest Hits", 2),
            Song("No Numbers", "Someone", "Greatest Hits"),
        ]);

        Assert.Equal(new[] { "ABBA", "Queen", "Someone" }, index.Albums.Select(a => a.Artist).Order());
        Assert.All(index.Albums, a => Assert.Equal("Greatest Hits", a.Title));
    }

    [Fact]
    public void AlbumSplitAcrossDiscFolders_IsMerged()
    {
        var index = LibraryIndex.Build(
        [
            Song("Disc Two Opener", "Band", "Double Album", 1, folder: @"C:\Music\Band\Double Album\CD2", disc: 2),
            Song("Opener", "Band", "Double Album", 1, folder: @"C:\Music\Band\Double Album\CD1", disc: 1),
            Song("Closer", "Band", "Double Album", 2, folder: @"C:\Music\Band\Double Album\CD1", disc: 1),
        ]);

        var album = Assert.Single(index.Albums);
        Assert.Equal(new[] { "Opener", "Closer", "Disc Two Opener" }, album.Tracks.Select(t => t.Title));
    }

    [Fact]
    public void SongsWithoutAlbum_ShareOneUnknownAlbum_ListedLast()
    {
        var index = LibraryIndex.Build(
        [
            Song("Loose One", "Artist A"),
            Song("Loose Two", "Artist B"),
            Song("Tagged", "Artist A", "Zebra"),
        ]);

        Assert.Equal(new[] { "Zebra", Track.UnknownAlbum }, index.Albums.Select(a => a.Title));
        var unknown = index.Albums[^1];
        Assert.True(unknown.IsUnknown);
        Assert.Equal(LibraryIndex.VariousArtists, unknown.Artist);
        Assert.Same(unknown, index.FindAlbum(LibraryIndex.UnknownAlbumKey));
    }

    [Theory]
    [InlineData("Artist A feat. Artist B", "Song", new[] { "Artist A", "Artist B" })]
    [InlineData("Artist A ft. B & C", "Song", new[] { "Artist A", "B", "C" })]
    [InlineData("Artist A", "Song (feat. Guest)", new[] { "Artist A", "Guest" })]
    [InlineData("Artist A featuring B", "Song [ft. C]", new[] { "Artist A", "B", "C" })]
    [InlineData("Justice", "Neverender (Starring Tame Impala)", new[] { "Justice", "Tame Impala" })]
    [InlineData("Justice starring Tame Impala", "Neverender", new[] { "Justice", "Tame Impala" })]
    [InlineData("Justice", "Neverender [STARRING Tame Impala & Guest]", new[] { "Justice", "Tame Impala", "Guest" })]
    [InlineData("Artist A Ft B", "Song (Featured C)", new[] { "Artist A", "B", "C" })]
    [InlineData("Daft Punk", "Lift", new[] { "Daft Punk" })]
    [InlineData("AC/DC", "Thunderstruck", new[] { "AC/DC" })]
    [InlineData("Simon & Garfunkel", "The Boxer", new[] { "Simon & Garfunkel" })]
    public void ArtistNames_SplitsFeaturedArtistsOnly(string artist, string title, string[] expected) =>
        Assert.Equal(expected, LibraryIndex.ArtistNames(Song(title, artist)));

    [Fact]
    public void Artists_IncludeFeatures_AndListTheirOwnAlbumsNewestFirst()
    {
        var feature = Song("Duet", "Star feat. Guest", "Star Album", 3, year: 2020);
        var index = LibraryIndex.Build(
        [
            Song("Old", "Star", "Debut", 1, year: 2010),
            Song("New", "Star", "Star Album", 1, year: 2020),
            feature,
        ]);

        var star = index.FindArtist("star")!;
        Assert.Equal(new[] { "Star Album", "Debut" }, star.Albums.Select(a => a.Title));
        Assert.Equal(3, star.Tracks.Count);
        Assert.Equal("2 albums · 3 songs", star.Summary);

        var guest = index.FindArtist("Guest")!;
        Assert.Same(feature, Assert.Single(guest.Tracks));
        Assert.Empty(guest.Albums); // only featured: not one of their albums...
        var appearance = Assert.Single(guest.FeaturedAlbums); // ...but the album they're featured on, with just their song
        Assert.Equal(("Star Album", "Star", true), (appearance.Title, appearance.Artist, appearance.IsArtistSelection));
        Assert.Same(feature, Assert.Single(appearance.Tracks));
        Assert.Equal("1 song", guest.Summary);
        Assert.Equal("Star Album", index.FindAlbumOf(feature)!.Title);
    }

    [Theory]
    [InlineData("Justice starring Tame Impala", "Justice")]
    [InlineData("Justice (Starring Tame Impala)", "Justice")]
    [InlineData("Star feat. Guest", "Star")]
    public void MainArtist_LeavesOutWhoIsFeaturedOrStarring(string artist, string main) =>
        Assert.Equal(main, LibraryIndex.MainArtist(Song("Song", artist)));

    [Fact]
    public void AnArtistsPage_SplitsTheirAlbums_TheAlbumsTheyreFeaturedOn_AndSongsWithoutAnAlbum()
    {
        var solo = Song("Solo", "Kai", "Sunset", 1, year: 2020);
        var demo = Song("Demo", "Kai"); // no album
        var harbor = Song("Harbor Lights (feat. Kai)", "Neon", "Night Signals", 3, year: 2021);
        var static_ = Song("Static Hearts", "Neon", "Night Signals", 2, year: 2021);
        var rain = Song("Summer Rain (Starring Kai)", "Luna"); // featured, no album
        var duet = Song("Duet", "Velvet feat. Kai", "Mixtape", 1, year: 2019, albumArtist: "Velvet");
        var cut = Song("Kai's Cut", "Kai", "Mixtape", 2, year: 2019, albumArtist: "Velvet"); // one song as the main artist
        var index = LibraryIndex.Build([solo, demo, harbor, static_, rain, duet, cut]);

        var kai = index.FindArtist("Kai")!;
        Assert.Equal(["Sunset", "Mixtape", Track.UnknownAlbum], kai.Albums.Select(a => a.Title)); // newest first, loose songs last
        var mixtape = kai.Albums[1];
        Assert.Equal([duet, cut], mixtape.Tracks); // they're the main artist of one song on it: their album
        var ownLoose = kai.Albums[^1];
        Assert.True(ownLoose.IsUnknown);
        Assert.Equal([demo], ownLoose.Tracks);
        Assert.Equal(2, kai.AlbumCount); // "Unknown Album" isn't an album
        Assert.Equal("2 albums · 6 songs", kai.Summary);

        Assert.Equal(["Night Signals", Track.UnknownAlbum], kai.FeaturedAlbums.Select(a => a.Title));
        var night = kai.FeaturedAlbums[0];
        Assert.Equal(("Neon", false), (night.Artist, night.IsUnknown));
        Assert.Equal([harbor], night.Tracks);
        Assert.Same(index.FindAlbumOf(harbor), night.Source);
        var featuredLoose = kai.FeaturedAlbums[^1];
        Assert.True(featuredLoose.IsUnknown);
        Assert.Equal("Luna", featuredLoose.Artist);
        Assert.Equal([rain], featuredLoose.Tracks);

        // Every tile can be found again after a rebuild (an opened one stays open) and can have a picture.
        var tiles = kai.Albums.Concat(kai.FeaturedAlbums).Where(a => a.IsArtistSelection).ToList();
        Assert.Equal(tiles.Count, tiles.Select(a => a.Key).Distinct().Count());
        var rebuilt = LibraryIndex.Build([solo, demo, harbor, static_, rain, duet, cut]);
        Assert.All(tiles, t => Assert.Equal(t.Title, rebuilt.FindAlbum(t.Key)?.Title));
        Assert.All(tiles, t => Assert.Contains(t.Key, index.AllAlbumKeys));

        // The others: Neon's album is theirs as a whole; Luna has only a song without an album.
        Assert.Same(index.FindAlbumOf(static_), Assert.Single(index.FindArtist("Neon")!.Albums));
        Assert.Empty(index.FindArtist("Neon")!.FeaturedAlbums);
        var luna = index.FindArtist("Luna")!;
        Assert.True(Assert.Single(luna.Albums).IsUnknown);
        Assert.Equal((0, "1 song"), (luna.AlbumCount, luna.Summary));
    }

    [Fact]
    public void AnAlbumCreditedToTheArtist_StaysTheirs_EvenWhereTheyreOnlyFeatured()
    {
        var song = Song("Intro (feat. Kai)", "Someone", "Kai Presents", 1, albumArtist: "Kai");
        var index = LibraryIndex.Build([song]);

        var kai = index.FindArtist("Kai")!;
        Assert.Equal("Kai Presents", Assert.Single(kai.Albums).Title);
        Assert.Empty(kai.FeaturedAlbums);
    }

    [Fact]
    public void AnArtistsAlbum_HoldsAllTheirSongsWithThatAlbumName_WhoeverTheAlbumIsCreditedTo()
    {
        // Song A got the album artist "DLC1"; B and C have none: in the Albums tab that's two albums.
        var a = Song("A", "Chris Christodoulou", "DLC1", 1, albumArtist: "DLC1");
        var b = Song("B", "Chris Christodoulou", "DLC1", 2);
        var c = Song("C", "Chris Christodoulou", "DLC1", 3);
        var solo = Song("Solo Song", "Chris Christodoulou", "Solo", 1);
        var index = LibraryIndex.Build([a, b, c, solo]);

        Assert.Equal(2, index.Albums.Count(x => x.Title == "DLC1"));
        var chris = index.FindArtist("Chris Christodoulou")!;
        Assert.Equal(["DLC1", "Solo"], chris.Albums.Select(x => x.Title).Order());
        var dlc = chris.Albums.Single(x => x.Title == "DLC1");
        Assert.Equal([a, b, c], dlc.Tracks);
        Assert.True(dlc.IsArtistSelection);
        Assert.Same(dlc, index.FindAlbum(dlc.Key)); // found again after a rebuild (the page keeps it open)
        Assert.Contains(dlc.Key, index.AllAlbumKeys);
        Assert.Same(index.FindAlbumOf(solo), chris.Albums.Single(x => x.Title == "Solo")); // their own album, as it is
    }

    [Fact]
    public void AnArtistKeepsTheirAlbum_WhenAllItsSongsAreCreditedToSomeoneElse()
    {
        var songs = new[] { "A", "B", "C" }.Select((t, i) => Song(t, "Chris Christodoulou", "DLC1", i + 1, albumArtist: "Game Studio")).ToList();
        var index = LibraryIndex.Build(songs);

        var dlc = Assert.Single(index.FindArtist("Chris Christodoulou")!.Albums);
        Assert.Equal(songs, dlc.Tracks);
        Assert.Same(Assert.Single(index.Albums), dlc.Source);
        Assert.Equal("1 album · 3 songs", index.FindArtist("Chris Christodoulou")!.Summary);
    }

    [Fact]
    public void AnArtistsAlbum_ShowsItsOwnPicture_OrElseTheAlbumsPicture()
    {
        var a = Song("A", "Chris", "DLC1", 1, albumArtist: "Game Studio");
        var index = LibraryIndex.Build([a]);
        var real = Assert.Single(index.Albums);
        var mine = Assert.Single(index.FindArtist("Chris")!.Albums);

        index.ApplyArtwork(new Dictionary<string, string> { [real.Key] = "studio.jpg" }, new Dictionary<string, string>());
        Assert.Equal("studio.jpg", mine.CoverId);

        index.ApplyArtwork(new Dictionary<string, string> { [real.Key] = "studio.jpg", [mine.Key] = "chris.jpg" }, new Dictionary<string, string>());
        Assert.Equal("chris.jpg", mine.CoverId);
        Assert.Equal("studio.jpg", real.CoverId);
    }

    [Fact]
    public void Artists_SortIgnoringThe_WithUnknownArtistLast()
    {
        var index = LibraryIndex.Build(
        [
            Song("a", Track.UnknownArtist),
            Song("b", "The Beatles"),
            Song("c", "Adele"),
            Song("d", "Coldplay"),
            Song("e", "beatles tribute"),
        ]);

        Assert.Equal(new[] { "Adele", "The Beatles", "beatles tribute", "Coldplay", Track.UnknownArtist }, index.Artists.Select(a => a.Name));
        Assert.True(index.Artists[^1].IsUnknown);
    }

    [Fact]
    public void Keys_AreStableAcrossRebuilds()
    {
        var tracks = new List<Track> { Song("Song", "Artist", "Album", 1) };
        var first = LibraryIndex.Build(tracks);
        var second = LibraryIndex.Build(tracks);

        Assert.Equal(first.Albums[0].Key, second.Albums[0].Key);
        Assert.NotNull(second.FindAlbum(first.Albums[0].Key));
        Assert.NotNull(second.FindArtist("ARTIST"));
    }
}
