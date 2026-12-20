using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

public sealed class ArtworkServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly CoverStore _store;

    public ArtworkServiceTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _store = new CoverStore(_temp.Combine("covers"));
    }

    public void Dispose() => _temp.Dispose();

    private async Task<ArtworkService> OpenAsync()
    {
        var artwork = new ArtworkService(_store, new ArtworkRepository(_database));
        await artwork.LoadAsync();
        return artwork;
    }

    private static Track Song(string title, int number, string? cover) => new()
    {
        FilePath = $@"C:\Music\Jazz\{number:00} {title}.mp3",
        Title = title,
        Artist = "Queen",
        Album = "Jazz",
        TrackNumber = number,
        EmbeddedCoverId = cover,
    };

    [Fact]
    public async Task AlbumCover_ShowsForTheAlbumOnly_AndTheSongsKeepTheirOwnCovers()
    {
        var first = Song("One", 1, "one.jpg");
        var second = Song("Two", 2, "two.jpg"); // songs on one album can have different covers
        var index = LibraryIndex.Build([first, second]);
        var album = Assert.Single(index.Albums);
        Assert.Equal("one.jpg", album.CoverId);

        var artwork = await OpenAsync();
        var id = await artwork.SetAsync(ArtworkKind.Album, album.Key, TestAudio.FakeJpeg(1));
        index.ApplyArtwork(artwork.AlbumCovers, artwork.ArtistPictures);

        Assert.Equal(id, album.CoverId);
        Assert.Equal(id, album.OwnCoverId);
        Assert.Equal("one.jpg", first.CoverId);
        Assert.Equal("two.jpg", second.CoverId);
        Assert.Equal(id, Assert.Single(index.Artists).CoverId); // an artist without a picture of its own shows it

        // Remembered after a restart, and applied again to a rebuilt index.
        var reopened = await OpenAsync();
        var rebuilt = LibraryIndex.Build([first, second]);
        rebuilt.ApplyArtwork(reopened.AlbumCovers, reopened.ArtistPictures);
        Assert.Equal(id, Assert.Single(rebuilt.Albums).CoverId);

        // Removing it goes back to the songs' cover.
        reopened.Clear(ArtworkKind.Album, album.Key);
        rebuilt.ApplyArtwork(reopened.AlbumCovers, reopened.ArtistPictures);
        Assert.Equal("one.jpg", rebuilt.Albums[0].CoverId);
        Assert.Null(rebuilt.Albums[0].OwnCoverId);
        Assert.Empty((await OpenAsync()).AlbumCovers);
    }

    [Fact]
    public async Task ArtistPicture_WinsOverTheAlbumCover_WithoutChangingTheAlbum()
    {
        var index = LibraryIndex.Build([Song("One", 1, "one.jpg")]);
        var artist = Assert.Single(index.Artists);
        var artwork = await OpenAsync();
        var changes = 0;
        artwork.Changed += (_, _) => changes++;

        var id = await artwork.SetAsync(ArtworkKind.Artist, artist.Key, TestAudio.FakeJpeg(2));
        index.ApplyArtwork(artwork.AlbumCovers, artwork.ArtistPictures);

        Assert.Equal(id, artist.CoverId);
        Assert.Equal("one.jpg", index.Albums[0].CoverId);
        Assert.Equal(1, changes);
        Assert.Equal(id, (await OpenAsync()).ArtistPictures[artist.Key]);
    }

    [Fact]
    public async Task GenreAndYearCovers_ShowForThemOnly_AreRemembered_AndStayWhileTheGenreOrYearIsThere()
    {
        var song = new Track
        {
            FilePath = @"C:\Music\Jazz\01 One.mp3", Title = "One", Artist = "Queen", Album = "Jazz", TrackNumber = 1,
            EmbeddedCoverId = "one.jpg", Genre = "Rock", Year = 1994,
        };
        var index = LibraryIndex.Build([song]);
        var rock = Assert.Single(index.Genres);
        var decade = index.Years.Single(g => g.IsDecade);
        var year = index.Years.Single(g => g.Kind == TagGroupKind.Year);
        var artwork = await OpenAsync();

        var genreId = await artwork.SetAsync(ArtworkKind.Genre, rock.Key, TestAudio.FakeJpeg(3));
        var decadeId = await artwork.SetAsync(ArtworkKind.Year, decade.Key, TestAudio.FakeJpeg(4));
        index.ApplyArtwork(artwork.AlbumCovers, artwork.ArtistPictures, artwork.GenreCovers, artwork.YearCovers);

        Assert.Equal(genreId, rock.CoverId);
        Assert.Equal(genreId, rock.OwnCoverId);
        Assert.Equal(decadeId, decade.CoverId);
        Assert.Equal("one.jpg", year.CoverId); // 1994 itself has none: its album's cover
        Assert.Equal("one.jpg", index.Albums[0].CoverId); // the album and the song keep theirs
        Assert.Equal("one.jpg", song.CoverId);

        // Remembered after a restart.
        var reopened = await OpenAsync();
        Assert.Equal(genreId, reopened.GenreCovers[rock.Key]);
        Assert.Equal(decadeId, reopened.YearCovers[decade.Key]);

        // The cleanup keeps them while the genre and the decade are in the library, and forgets one that's gone.
        var cleanup = new CoverCleanupService(_store, _database);
        var none = new HashSet<string>();
        cleanup.Run(TimeSpan.Zero, none, none, DateTime.UtcNow, dryRun: false, index.Genres.Concat(index.Years).Select(g => g.Key).ToHashSet());
        Assert.True(_store.Exists(genreId));
        Assert.True(_store.Exists(decadeId));
        var report = cleanup.Run(TimeSpan.Zero, none, none, DateTime.UtcNow, dryRun: false, new HashSet<string> { rock.Key });
        Assert.True(report.ArtworkRemoved);
        var after = await OpenAsync();
        Assert.Single(after.GenreCovers);
        Assert.Empty(after.YearCovers);
        Assert.False(_store.Exists(decadeId));

        // Removing the genre's own cover goes back to its songs' cover.
        after.Clear(ArtworkKind.Genre, rock.Key);
        index.ApplyArtwork(after.AlbumCovers, after.ArtistPictures, after.GenreCovers, after.YearCovers);
        Assert.Null(rock.OwnCoverId);
        Assert.Equal("one.jpg", rock.CoverId);
        Assert.Equal("genre\u001F", TagGroup.KeyPrefix(rock.Key));
        Assert.Equal("decade\u001F", TagGroup.KeyPrefix(decade.Key));
    }
}
