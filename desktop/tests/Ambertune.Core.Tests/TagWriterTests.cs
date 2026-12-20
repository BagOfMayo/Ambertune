using TagLib;
using Ambertune.Core.Library;
using File = System.IO.File;

namespace Ambertune.Core.Tests;

public sealed class TagWriterTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Song(string name, byte[]? cover = null)
    {
        var path = _temp.Combine(name);
        TestAudio.Write(path, TimeSpan.FromSeconds(1));
        TestAudio.Tag(path, title: "Old Title", artist: "Old Artist", album: "Old Album", track: 3, cover: cover);
        return path;
    }

    [Theory]
    [InlineData("song.mp3")]
    [InlineData("song.m4a")]
    [InlineData("song.flac")]
    [InlineData("song.wav")]
    public void WriteTags_ChangesOnlyWhatIsAsked_InEachFormat(string name)
    {
        var path = Song(name);

        TagWriter.WriteTags(path, new TagChanges { Title = "New Title", Album = " New Album ", AlbumArtist = "Various", Year = 2021, Genre = "Jazz" });

        var tags = TagReader.ReadTags(path);
        Assert.Equal("New Title", tags.Title);
        Assert.Equal("Old Artist", tags.Artist); // not asked: kept
        Assert.Equal("New Album", tags.Album); // trimmed
        Assert.Equal("Various", tags.AlbumArtist);
        Assert.Equal(3, tags.TrackNumber);
        Assert.Equal(2021, tags.Year);
        Assert.Equal("Jazz", tags.Genre);
        Assert.False(File.Exists(path + TagWriter.TempExtension));
    }

    [Fact]
    public void WriteTags_EmptyValuesRemoveFields_AndTheCoverStays()
    {
        var path = Song("song.mp3", cover: TestAudio.TinyPng);

        TagWriter.WriteTags(path, new TagChanges { Artist = "", TrackNumber = 0 });

        var tags = TagReader.ReadTags(path);
        Assert.Null(tags.Artist);
        Assert.Equal(0, tags.TrackNumber);
        Assert.Equal("Old Title", tags.Title);
        Assert.Equal(TestAudio.TinyPng, TagReader.Read(path).CoverData);
    }

    [Fact]
    public void WriteTags_IntoAnUntaggedMp3_AddsJustAnId3v2Tag()
    {
        var path = _temp.Combine("plain.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        using (var file = TagLib.File.Create(path))
        {
            file.RemoveTags(TagTypes.AllTags);
            file.Save();
        }

        TagWriter.WriteTags(path, new TagChanges { Title = "Named", Artist = "AC/DC" });

        Assert.Equal("Named", TagReader.ReadTags(path).Title);
        Assert.Equal("AC/DC", TagReader.ReadTags(path).Artist); // the slash survives
        using var after = TagLib.File.Create(path);
        Assert.Equal(TagTypes.Id3v2, after.TagTypesOnDisk);
    }

    [Fact]
    public void Changes_MergeAndApplyToReadTags()
    {
        var merged = new TagChanges { Title = "A", Album = "X" }.MergedWith(new TagChanges { Album = "Y", Year = 1999 });
        Assert.Equal(new TagChanges { Title = "A", Album = "Y", Year = 1999 }, merged);

        var tags = new TrackMetadata("Old", "Singer", "Album", "Band", 1, 0, 0, null, TimeSpan.Zero, null);
        var shown = new TagChanges { Artist = "" }.ApplyTo(tags);
        Assert.Null(shown.Artist); // a cleared artist stays blank ("Unknown Artist"), it never becomes the album artist
        Assert.Equal("Band", shown.AlbumArtist);
    }

    [Theory]
    [InlineData("song.mp3")]
    [InlineData("song.m4a")]
    [InlineData("song.flac")]
    [InlineData("song.wav")]
    public void Rating_IsWrittenRead_AndCleared_InEachFormat(string name)
    {
        var path = Song(name);
        Assert.Equal(0, TagReader.Read(path).Rating);

        TagWriter.WriteTags(path, new TagChanges { Rating = 4 });
        Assert.Equal(4, TagReader.Read(path).Rating);
        Assert.Equal(4, TagReader.ReadTags(path).Rating);
        Assert.Equal("Old Title", TagReader.ReadTags(path).Title); // nothing else changes

        TagWriter.WriteTags(path, new TagChanges { Rating = 0 });
        Assert.Equal(0, TagReader.Read(path).Rating);
    }

    [Fact]
    public void Rating_InAnMp3_IsTheWindowsPopmFrame()
    {
        var path = Song("song.mp3");
        TagWriter.WriteTags(path, new TagChanges { Rating = 5 });
        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagTypes.Id3v2);
        var frame = Assert.Single(id3.GetFrames<TagLib.Id3v2.PopularimeterFrame>());
        Assert.Equal(SongRating.WindowsPopmUser, frame.User);
        Assert.Equal(255, frame.Rating);
        Assert.Equal(3, SongRating.FromPopm(128));
        Assert.Equal(1, SongRating.FromPopm(1));
    }

    [Theory]
    [InlineData("song.mp3")]
    [InlineData("song.flac")]
    [InlineData("song.m4a")]
    public void Genres_SeveralAreWrittenEachOnItsOwn_AndReadBackTogether(string name)
    {
        var path = Song(name);
        TagWriter.WriteTags(path, new TagChanges { Genre = "Rock;  Pop ; rock" });

        Assert.Equal("Rock; Pop", TagReader.ReadTags(path).Genre);
        Assert.Equal("Rock; Pop", TagReader.Read(path).Genre);
        using var file = TagLib.File.Create(path);
        Assert.Equal(["Rock", "Pop"], file.Tag.Genres);
    }

    [Fact]
    public void Genres_SplitAndJoin()
    {
        Assert.Equal(["Rock", "Pop"], SongGenres.Split(" Rock ;Pop;; rock"));
        Assert.Empty(SongGenres.Split("  "));
        Assert.Equal("Rock; Pop", SongGenres.Join(["Rock", "Pop;rock"]));
        Assert.Null(SongGenres.Join([]));
        Assert.Equal("Rock", SongGenres.First("Rock; Pop"));
    }
}
