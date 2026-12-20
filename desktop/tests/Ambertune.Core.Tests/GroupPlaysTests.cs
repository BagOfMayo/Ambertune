using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

/// <summary>"Most played" on the Artists and Albums pages: their songs' plays together.</summary>
public sealed class GroupPlaysTests
{
    private static Track Song(string title, string artist, string album) => new()
    {
        FilePath = $@"C:\Music\{artist}\{album}\{title}.mp3",
        Title = title,
        Artist = artist,
        AlbumArtist = artist,
        Album = album,
        Duration = TimeSpan.FromMinutes(3),
    };

    private static PlayRecord Play(Track track) => new(0, track.FilePath, DateTime.UtcNow.Ticks, 60_000);

    [Fact]
    public void Artists_TheMostPlayedFirst_AsOftenTheMostSongsThenAToZ_UnknownLast()
    {
        var big1 = Song("B1", "Big", "Big Album");
        var big2 = Song("B2", "Big", "Big Album");
        var big3 = Song("B3", "Big", "Big Album");
        var loud = Song("L1", "Loud", "Loud Album");
        var quiet = Song("Q1", "Quiet", "Quiet Album");
        var zed = Song("Z1", "Zed", "Zed Album");
        var nobody = new Track { FilePath = @"C:\Music\x.mp3", Title = "X", Album = Track.UnknownAlbum };
        var index = LibraryIndex.Build([big1, big2, big3, loud, quiet, zed, nobody]);
        var plays = new List<PlayRecord> { Play(loud), Play(loud), Play(loud), Play(big1), Play(big2), Play(nobody), Play(nobody), Play(nobody), Play(nobody) };
        var sorter = new GroupPlays(() => plays);

        var ordered = index.Artists.ToList();
        ordered.Sort(sorter.CompareArtists);

        Assert.Equal(["Loud", "Big", "Quiet", "Zed", Track.UnknownArtist], ordered.Select(a => a.Name));
        Assert.Equal(3, sorter.Of(index.FindArtist("Loud")!));
        Assert.Equal(2, sorter.Of(index.FindArtist("Big")!)); // two of its songs, once each
    }

    [Fact]
    public void Albums_TheMostPlayedFirst_AsOftenByName()
    {
        var a = Song("A1", "One", "Alpha");
        var b = Song("B1", "One", "Beta");
        var c = Song("C1", "Two", "Gamma");
        var index = LibraryIndex.Build([a, b, c]);
        var sorter = new GroupPlays(() => [Play(c)]);

        var ordered = index.Albums.ToList();
        ordered.Sort(sorter.CompareAlbums);

        Assert.Equal(["Gamma", "Alpha", "Beta"], ordered.Select(x => x.Title));
    }

    [Fact]
    public void Counts_AreKeptUntilReset()
    {
        var a = Song("A1", "One", "Alpha");
        var index = LibraryIndex.Build([a]);
        var plays = new List<PlayRecord>();
        var reads = 0;
        var sorter = new GroupPlays(() =>
        {
            reads++;
            return plays;
        });
        var album = index.Albums.Single();

        Assert.Equal(0, sorter.Of(album));
        plays.Add(Play(a));
        Assert.Equal(0, sorter.Of(album)); // kept
        Assert.Equal(0, sorter.Of(index.Artists.Single())); // the plays aren't read again for another group
        Assert.Equal(1, reads);

        sorter.Reset();
        Assert.Equal(1, sorter.Of(album));
        Assert.Equal(2, reads);
    }
}
