using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;

namespace Ambertune.Core.Tests;

public sealed class LyricsTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;
    private readonly CoverStore _store;
    private readonly string _music;

    public LyricsTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
        _store = new CoverStore(_temp.Combine("covers"));
        _music = Directory.CreateDirectory(_temp.Combine("music")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    // ----- Parsing -----

    [Fact]
    public void PlainLyrics_KeepTheirStanzaBreaks_WithoutBlankLinesAroundThem()
    {
        var lyrics = SongLyrics.Parse("\r\n\r\nFirst line  \r\nSecond line\r\n\r\nNew verse\r\n\r\n")!;

        Assert.False(lyrics.IsSynced);
        Assert.Equal("First line\nSecond line\n\nNew verse", lyrics.Text);
        Assert.Equal(["First line", "Second line", "", "New verse"], lyrics.Lines.Select(l => l.Text));
        Assert.All(lyrics.Lines, l => Assert.Null(l.Time));
        Assert.Equal(-1, lyrics.LineAt(TimeSpan.FromMinutes(1)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \r\n \n ")]
    public void NoText_IsNoLyrics(string? text)
    {
        Assert.Null(SongLyrics.Parse(text));
        Assert.Null(SongLyrics.Normalize(text));
    }

    [Fact]
    public void TimeStampedLyrics_AreSortedByTime_AndFollowTheSong()
    {
        var lyrics = SongLyrics.Parse("""
            [ti:Ocean Drive]
            [ar:Kai Rivers]
            [00:12.50]Second
            [00:05.00]First
            [00:20.00][01:00.00]Chorus
            [00:30]Third
            """)!;

        Assert.True(lyrics.IsSynced);
        Assert.Equal(["First", "Second", "Chorus", "Third", "Chorus"], lyrics.Lines.Select(l => l.Text)); // headers left out
        Assert.Equal(TimeSpan.FromSeconds(12.5), lyrics.Lines[1].Time);
        Assert.Equal(TimeSpan.FromSeconds(30), lyrics.Lines[3].Time);

        Assert.Equal(-1, lyrics.LineAt(TimeSpan.FromSeconds(4.99)));
        Assert.Equal(0, lyrics.LineAt(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, lyrics.LineAt(TimeSpan.FromSeconds(19)));
        Assert.Equal(2, lyrics.LineAt(TimeSpan.FromSeconds(29)));
        Assert.Equal(4, lyrics.LineAt(TimeSpan.FromMinutes(3)));
    }

    [Fact]
    public void TheOffset_WordTimes_AndOtherWaysToWriteTimes_AreUnderstood()
    {
        var lyrics = SongLyrics.Parse("""
            [offset:+500]
            [00:01.5]Tenths
            [00:02.250]Thousandths <00:02.50>with <00:03.00>word times
            [0:04:10]A colon
            [Chorus: Someone]
            [00:06.00]
            """)!;

        Assert.Equal(
            [
                (TimeSpan.FromSeconds(1), "Tenths"),
                (TimeSpan.FromSeconds(1.75), "Thousandths with word times"),
                (TimeSpan.FromSeconds(3.6), "A colon"),
                ((TimeSpan?)null, "[Chorus: Someone]"), // not a header: a line without a time, kept in its place
                (TimeSpan.FromSeconds(5.5), ""), // a break in the singing
            ],
            lyrics.Lines.Select(l => (l.Time, l.Text)));
        Assert.Equal(2, lyrics.LineAt(TimeSpan.FromSeconds(4))); // a line without a time is never "being sung"
        Assert.Equal("[01:23.45]", SongLyrics.FormatTime(new TimeSpan(0, 0, 1, 23, 450)));
    }

    // ----- Files -----

    private string Song(string name)
    {
        var path = Path.Combine(_music, name + ".mp3");
        TestAudio.WriteMp3(path, TimeSpan.FromSeconds(1));
        TestAudio.Tag(path, title: name, artist: "Artist");
        return path;
    }

    private static void SetLyrics(string path, string? plain, IEnumerable<(int Ms, string Text)>? synced = null)
    {
        using var file = TagLib.File.Create(path);
        var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2, create: true);
        id3.Lyrics = plain;
        if (synced is not null)
        {
            var frame = TagLib.Id3v2.SynchronisedLyricsFrame.Get(id3, "", "eng", TagLib.Id3v2.SynchedTextType.Lyrics, create: true);
            frame.Format = TagLib.Id3v2.TimestampFormat.AbsoluteMilliseconds;
            frame.Text = synced.Select(s => new TagLib.Id3v2.SynchedText(s.Ms, s.Text)).ToArray();
        }

        file.Save();
    }

    private async Task<(LibraryService Library, TagEditService Edits)> OpenAsync()
    {
        var scanner = new LibraryScanner(_tracks, _store);
        scanner.Scan(_music, _tracks.GetAll().Select(t => new KnownFile(t.FilePath, t.FileSize, t.ModifiedUtcTicks)).ToList());
        var library = new LibraryService(_tracks, scanner);
        await library.LoadCacheAsync();
        return (library, new TagEditService(library, scanner, _tracks, new PendingTagWriteRepository(_database), new PlaylistRepository(_database)));
    }

    [Fact]
    public async Task LyricsInTheFile_AreRead_TimeStampedID3LyricsAsLrcLines()
    {
        var plain = Song("Plain");
        SetLyrics(plain, "One\r\nTwo");
        var synced = Song("Synced");
        SetLyrics(synced, null, [(1500, "First"), (61250, "Second")]);
        var both = Song("Both");
        SetLyrics(both, "[00:01.00]Typed with times", [(9000, "Older SYLT")]);
        var (_, edits) = await OpenAsync();

        Assert.Equal("One\nTwo", TagReader.ReadTags(plain).Lyrics);
        Assert.Equal("[00:01.50]First\n[01:01.25]Second", TagReader.ReadTags(synced).Lyrics);
        Assert.Equal("[00:01.00]Typed with times", TagReader.ReadTags(both).Lyrics); // time-stamped text wins

        var shown = (await edits.ReadLyricsAsync(synced))!;
        Assert.True(shown.IsSynced);
        Assert.Null(shown.LrcFile);
        Assert.Equal(["First", "Second"], shown.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task ALrcFileNextToTheSong_IsShown_WhenTheFileHasNoLyrics()
    {
        var song = Song("Lonely");
        var lrc = Path.Combine(_music, "Lonely.lrc");
        File.WriteAllText(lrc, "[00:02.00]From the side\n");
        var (_, edits) = await OpenAsync();

        var shown = (await edits.ReadLyricsAsync(song))!;
        Assert.Equal((lrc, true), (shown.LrcFile, shown.IsSynced));
        Assert.Null(TagReader.ReadTags(song).Lyrics); // the editor only shows what's in the song file

        SetLyrics(song, "In the file");
        Assert.Null((await edits.ReadLyricsAsync(song))!.LrcFile);
        Assert.Equal(LyricsReader.LrcFileFor(song), lrc);
        Assert.Null(LyricsReader.LrcFileFor(Song("Other")));
    }

    [Fact]
    public async Task SavedLyrics_GoIntoTheFile_ReplacingTimeStampedOnes_AndClearingRemovesThem()
    {
        var path = Song("Tune");
        SetLyrics(path, "Old words", [(1000, "Old synced")]);
        var (library, edits) = await OpenAsync();
        var song = library.FindTrack(path)!;
        var saved = new List<string>();
        edits.Saved += (_, paths) => saved.AddRange(paths);

        await edits.SaveAsync([(song, new TagChanges { Lyrics = "[00:00.50]New\r\n[00:00.90]Words\r\n" })]);

        Assert.Equal("[00:00.50]New\n[00:00.90]Words", TagReader.ReadTags(path).Lyrics);
        using (var file = TagLib.File.Create(path))
        {
            var id3 = (TagLib.Id3v2.Tag)file.GetTag(TagLib.TagTypes.Id3v2);
            Assert.Empty(id3.GetFrames<TagLib.Id3v2.SynchronisedLyricsFrame>()); // what was typed is what players show
        }

        Assert.Equal([path], saved);
        Assert.Equal(["New", "Words"], (await edits.ReadLyricsAsync(path))!.Lines.Select(l => l.Text));

        await edits.SaveAsync([(song, new TagChanges { Lyrics = "" })]);
        Assert.Null(TagReader.ReadTags(path).Lyrics);
        Assert.Null(await edits.ReadLyricsAsync(path));
    }

    [Fact]
    public async Task LyricsForAPlayingSong_ShowAtOnce_AndReachTheFileOnceItsFree()
    {
        var path = Song("Playing");
        var (library, edits) = await OpenAsync();
        var song = library.FindTrack(path)!;

        TagEditResult result;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            result = await edits.SaveAsync([(song, new TagChanges { Lyrics = "Waiting words" })]);
            Assert.Equal("Waiting words", (await edits.ReadLyricsAsync(path))!.Text); // shown while the file is busy
            Assert.Equal("Waiting words", (await edits.ReadTagsAsync([song]))[0].Lyrics); // and in the editor
        }

        Assert.Equal(new TagEditResult(0, 1, 0), result);
        await edits.RetryWaitingAsync();
        Assert.Equal("Waiting words", TagReader.ReadTags(path).Lyrics);
    }

    [Fact]
    public void LyricsChanges_MergeAndCount()
    {
        var older = new TagChanges { Title = "A", Lyrics = "Old" };
        var merged = older.MergedWith(new TagChanges { Lyrics = "" });
        Assert.Equal(("A", ""), (merged.Title, merged.Lyrics));
        Assert.True(new TagChanges { Lyrics = "x" }.HasFieldChanges);
        Assert.Null(new TagChanges { Lyrics = "" }.ApplyTo(SongTags.Empty with { Lyrics = "Was" }).Lyrics);
    }
}
