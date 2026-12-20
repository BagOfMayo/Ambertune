using TagLib;
using Ambertune.Core.Covers;
using Ambertune.Core.Library;
using Ambertune.Core.Playback;
using File = System.IO.File;

namespace Ambertune.Core.Tests;

public sealed class CoverWriterTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Song(string name)
    {
        var path = _temp.Combine(name);
        TestAudio.Write(path, TimeSpan.FromSeconds(1));
        TestAudio.Tag(path, title: "Title", artist: "Artist", album: "Album");
        return path;
    }

    [Theory]
    [InlineData("song.mp3")]
    [InlineData("song.m4a")]
    [InlineData("song.flac")]
    [InlineData("song.wav")]
    public void Write_PutsTheCoverIntoEachFormat_AndKeepsTheOtherTags(string name)
    {
        var path = Song(name);
        var image = TestAudio.FakeJpeg(1);

        TagWriter.WriteCover(path, image);

        var tags = TagReader.Read(path);
        Assert.Equal(image, tags.CoverData);
        Assert.Equal("Title", tags.Title);
        Assert.Equal("Artist", tags.Artist);
        Assert.Equal("Album", tags.Album);
        Assert.True(tags.Duration > TimeSpan.FromSeconds(0.5), $"duration {tags.Duration}");
        Assert.False(File.Exists(path + TagWriter.TempExtension));
    }

    [Fact]
    public void Write_ReplacesTheFrontCover_ButKeepsOtherPictures()
    {
        var path = Song("song.mp3");
        using (var file = TagLib.File.Create(path))
        {
            file.Tag.Pictures =
            [
                new Picture(new ByteVector(TestAudio.FakeJpeg(1))) { Type = PictureType.FrontCover, MimeType = "image/jpeg" },
                new Picture(new ByteVector(TestAudio.TinyPng)) { Type = PictureType.BackCover, MimeType = "image/png" },
            ];
            file.Save();
        }

        TagWriter.WriteCover(path, TestAudio.FakeJpeg(2));

        using var result = TagLib.File.Create(path);
        Assert.Collection(
            result.Tag.Pictures,
            front =>
            {
                Assert.Equal(PictureType.FrontCover, front.Type);
                Assert.Equal("image/jpeg", front.MimeType);
                Assert.Equal(TestAudio.FakeJpeg(2), front.Data.Data);
            },
            back => Assert.Equal(PictureType.BackCover, back.Type));
    }

    [Fact]
    public void Write_DoesNotAddTagTypesTheFileDidNotHave()
    {
        var path = _temp.Combine("untagged.mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        using (var file = TagLib.File.Create(path))
        {
            file.RemoveTags(TagTypes.AllTags); // Windows' encoder writes a small ID3v2 tag; start from none at all
            file.Save();
        }

        using (var before = TagLib.File.Create(path))
        {
            Assert.Equal(TagTypes.None, before.TagTypesOnDisk);
        }

        TagWriter.WriteCover(path, TestAudio.FakeJpeg(1));

        using var after = TagLib.File.Create(path);
        Assert.Equal(TagTypes.Id3v2, after.TagTypesOnDisk); // no ID3v1 tag appended
        Assert.Equal(3, ((TagLib.Id3v2.Tag)after.GetTag(TagTypes.Id3v2)).Version); // the most compatible version
    }

    [Theory]
    [InlineData("playing.mp3")] // decoded by Media Foundation, which opens the file on the first read
    [InlineData("playing.wav")] // read by NAudio itself
    public void Write_WaitsWhileThePlayerHasTheFileOpen(string name)
    {
        var path = Song(name);
        var before = File.ReadAllBytes(path);
        using (var source = TrackSampleSource.Open(path))
        {
            Assert.True(source.Read(new float[4096]) > 0); // playing
            var error = Assert.Throws<TagWriteException>(() => TagWriter.WriteCover(path, TestAudio.FakeJpeg(1)));
            Assert.Equal(TagWriteFailure.InUse, error.Reason);
        }

        Assert.Equal(before, File.ReadAllBytes(path)); // untouched
        Assert.False(File.Exists(path + TagWriter.TempExtension));

        TagWriter.WriteCover(path, TestAudio.FakeJpeg(1)); // fine once the player let go
        Assert.Equal(TestAudio.FakeJpeg(1), TagReader.Read(path).CoverData);
    }

    [Fact]
    public void Write_RefusesReadOnlyFiles()
    {
        var path = Song("read-only.mp3");
        var before = File.ReadAllBytes(path);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            var error = Assert.Throws<TagWriteException>(() => TagWriter.WriteCover(path, TestAudio.FakeJpeg(1)));
            Assert.Equal(TagWriteFailure.ReadOnly, error.Reason);
            Assert.Equal(before, File.ReadAllBytes(path));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Write_LeavesAFileItCantReadAlone()
    {
        var path = _temp.Combine("damaged.flac"); // no "fLaC" header: TagLib# can't parse it
        File.WriteAllBytes(path, Enumerable.Range(0, 4096).Select(i => (byte)(i * 7)).ToArray());
        var before = File.ReadAllBytes(path);

        var error = Assert.Throws<TagWriteException>(() => TagWriter.WriteCover(path, TestAudio.FakeJpeg(1)));

        Assert.Equal(TagWriteFailure.Failed, error.Reason);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + TagWriter.TempExtension));
    }

    [Fact]
    public void Write_ReportsMissingFiles()
    {
        var error = Assert.Throws<TagWriteException>(() => TagWriter.WriteCover(_temp.Combine("gone.mp3"), TestAudio.FakeJpeg(1)));
        Assert.Equal(TagWriteFailure.Missing, error.Reason);
    }
}
