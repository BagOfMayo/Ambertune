using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

public sealed class FileNameGuessTests
{
    [Theory]
    [InlineData("Divine Beast Dancing Lion - Elden Ring Shadow Of The Erdtree OST Official Soundtrack.mp3", "Divine Beast Dancing Lion", null)]
    [InlineData("Kai Rivers - Ocean Drive.mp3", "Ocean Drive", null)] // e.g. "Save and rename", then the artist was cleared
    [InlineData("Kai Rivers - Ocean Drive (Official Video).mp3", "Ocean Drive", null)]
    [InlineData("Kai Rivers - Ocean Drive.mp3", null, "Kai Rivers")]
    public void TheArtistInAFileName_OnlyCountsForAFileWithoutTags(string fileName, string? taggedTitle, string? expectedArtist)
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(fileName);
        File.WriteAllBytes(path, []);
        var tags = new Ambertune.Core.Library.TrackMetadata(taggedTitle, null, null, null, 0, 0, 0, null, TimeSpan.Zero, null);
        var track = Ambertune.Core.Library.LibraryScanner.BuildTrack(new FileInfo(path), taggedTitle is null ? null : tags, null);
        Assert.Equal(expectedArtist ?? Ambertune.Core.Models.Track.UnknownArtist, track.Artist);
    }
}

public sealed class FileNameParserTests
{
    [Theory]
    [InlineData(@"C:\m\Artist - Title.mp3", "Artist", "Title")]
    [InlineData(@"C:\m\01 - Artist - Title.mp3", "Artist", "Title")]
    [InlineData(@"C:\m\01. Title Only.mp3", null, "Title Only")]
    [InlineData(@"C:\m\07 Title Only.mp3", null, "Title Only")]
    [InlineData(@"C:\m\50 Cent - In Da Club.mp3", "50 Cent", "In Da Club")]
    [InlineData(@"C:\m\311 - Amber.mp3", "311", "Amber")]
    [InlineData(@"C:\m\Blink-182 - All the Small Things.mp3", "Blink-182", "All the Small Things")]
    [InlineData(@"C:\m\Some_Song_Name.mp3", null, "Some Song Name")]
    [InlineData(@"C:\m\Artist - Title (Official Video).mp3", "Artist", "Title")]
    [InlineData(@"C:\m\Artist – Title [Lyrics].mp3", "Artist", "Title")]
    [InlineData(@"C:\m\Just A Title.m4a", null, "Just A Title")]
    public void Parse_GuessesArtistAndTitle(string path, string? expectedArtist, string expectedTitle)
    {
        var (artist, title) = FileNameParser.Parse(path);

        Assert.Equal(expectedArtist, artist);
        Assert.Equal(expectedTitle, title);
    }
}

public sealed class TextSearchTests
{
    [Theory]
    [InlineData("Žalgiris", "zalgiris")]
    [InlineData("Ąžuolas", "AZUOLAS")]
    [InlineData("Beyoncé", "beyonce")]
    [InlineData("AC/DC", "ac/dc")]
    public void Contains_IgnoresCaseAndAccents(string text, string term) =>
        Assert.True(TextSearch.Contains(text, term));

    [Fact]
    public void Matches_RequiresEveryTerm_InAnyField()
    {
        var track = new Track { Title = "Bohemian Rhapsody", Artist = "Queen", Album = "A Night at the Opera" };

        Assert.True(TextSearch.Matches(track, TextSearch.SplitTerms("queen opera")));
        Assert.True(TextSearch.Matches(track, TextSearch.SplitTerms("  rhapsody  ")));
        Assert.False(TextSearch.Matches(track, TextSearch.SplitTerms("queen beatles")));
    }

    [Theory]
    [InlineData("song.MP3", true)]
    [InlineData("song.flac", true)]
    [InlineData("song.m4a", true)]
    [InlineData("cover.jpg", false)]
    [InlineData("._song.mp3", false)]
    public void AudioFormats_RecognizesSupportedFiles(string name, bool expected) =>
        Assert.Equal(expected, AudioFormats.IsSupported(name));
}
