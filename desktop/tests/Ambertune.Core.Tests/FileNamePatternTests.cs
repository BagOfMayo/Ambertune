using Ambertune.Core.Library;

namespace Ambertune.Core.Tests;

public sealed class FileNamePatternTests
{
    private static readonly SongTags Full = new("Ocean Drive", "Kai Rivers", "Sunset Tapes", "Various Artists", 3, 2, 2022, "Synthwave");

    [Theory]
    [InlineData("{artist} - {title}", "Kai Rivers - Ocean Drive")]
    [InlineData("{track}. {title}", "03. Ocean Drive")]
    [InlineData("{albumartist} - {album} - {track} - {title}", "Various Artists - Sunset Tapes - 03 - Ocean Drive")]
    [InlineData("{title} ({year}) [{genre}]", "Ocean Drive (2022) [Synthwave]")]
    [InlineData("{disc}-{track} {artist} - {title}", "2-03 Kai Rivers - Ocean Drive")]
    [InlineData("{ Artist } - {TITLE}", "Kai Rivers - Ocean Drive")] // spaces and letter case in a field don't matter
    public void Apply_FillsInTheFields(string pattern, string expected) =>
        Assert.Equal(expected, FileNamePattern.Apply(pattern, Full));

    [Theory]
    [InlineData("{artist} - {title}", "Ocean Drive")] // no artist: just the title, as before
    [InlineData("{track}. {artist} - {title}", "Ocean Drive")]
    [InlineData("{title} ({year})", "Ocean Drive")] // the brackets go with the year
    [InlineData("[{year}] {artist} - {title}", "Ocean Drive")]
    [InlineData("{artist} - {album} - {title}", "Ocean Drive")]
    [InlineData("{title} [{album}] ({genre})", "Ocean Drive")]
    public void Apply_LeavesOutMissingFields_WithTheirSeparatorsAndBrackets(string pattern, string expected) =>
        Assert.Equal(expected, FileNamePattern.Apply(pattern, new SongTags("Ocean Drive", null, null, null, 0, 0, 0, null)));

    [Fact]
    public void Apply_KeepsTheSeparatorBetweenTheFieldsThatAreThere()
    {
        var noTrack = Full with { TrackNumber = 0 };
        var noArtist = Full with { Artist = null };
        var noYear = Full with { Year = 0 };

        Assert.Equal("Kai Rivers - Ocean Drive", FileNamePattern.Apply("{track}. {artist} - {title}", noTrack));
        Assert.Equal("03 - Ocean Drive", FileNamePattern.Apply("{track}. {artist} - {title}", noArtist));
        Assert.Equal("Kai Rivers - Ocean Drive", FileNamePattern.Apply("{artist} - {album} - {title}", Full with { Album = null }));
        Assert.Equal("Kai Rivers - Ocean Drive [Synthwave]", FileNamePattern.Apply("{artist} - {title} ({year}) [{genre}]", noYear));
        Assert.Equal("Music - Ocean Drive", FileNamePattern.Apply("Music - {title}", noArtist)); // plain text stays
    }

    [Fact]
    public void Apply_FallsBackForTheAlbumArtist_AndCleansUpNames()
    {
        Assert.Equal("Kai Rivers - Ocean Drive", FileNamePattern.Apply("{albumartist} - {title}", Full with { AlbumArtist = null }));
        Assert.Equal("AC-DC - Back - Forth", FileNamePattern.Apply(null, Full with { Artist = "AC/DC", Title = "Back / Forth" }));
        Assert.Equal("CON - Song", FileNamePattern.Apply(null, Full with { Artist = "CON", Title = "Song" })); // only a whole name can be a device
        Assert.Null(FileNamePattern.Apply("{artist} - {title}", Full with { Title = " " }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{oops} - {title}")]
    [InlineData("{artist} - {album}")]
    [InlineData("{artist} - {title")]
    [InlineData("artist} - {title}")]
    [InlineData("{artist}/{title}")]
    [InlineData("{artist}: {title}")]
    public void InvalidPatterns_AreExplained_AndFallBackToTheDefault(string? pattern)
    {
        Assert.NotNull(FileNamePattern.Validate(pattern));
        Assert.Equal(FileNamePattern.Default, FileNamePattern.OrDefault(pattern));
        Assert.Equal("Kai Rivers - Ocean Drive", FileNamePattern.Apply(pattern, Full));
    }

    [Fact]
    public void Validate_NamesTheProblem()
    {
        Assert.Contains("{title}", FileNamePattern.Validate("{artist} - {album}"));
        Assert.Contains("{oops}", FileNamePattern.Validate("{oops} {title}"));
        Assert.Contains(":", FileNamePattern.Validate("{artist}: {title}"));
        Assert.Null(FileNamePattern.Validate(" {track}. {title} "));
        Assert.Equal("{track}. {title}", FileNamePattern.OrDefault(" {track}. {title} "));
    }
}
