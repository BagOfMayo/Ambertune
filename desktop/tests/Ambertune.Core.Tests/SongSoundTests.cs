using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;
using Ambertune.Core.Playback;

namespace Ambertune.Core.Tests;

public sealed class SongSoundTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly LibraryDatabase _database;
    private readonly TrackRepository _tracks;

    public SongSoundTests()
    {
        _database = new LibraryDatabase(_temp.Combine("library.db"));
        _tracks = new TrackRepository(_database);
    }

    public void Dispose() => _temp.Dispose();

    private static Track Song(string title) => new()
    {
        FilePath = $@"C:\Music\{title}.mp3",
        Title = title,
        Artist = "Artist",
        Duration = TimeSpan.FromMinutes(3),
        DateAddedUtcTicks = 1,
    };

    private async Task<(LibraryService Library, SongSoundService Sounds)> OpenAsync()
    {
        var library = new LibraryService(_tracks, new LibraryScanner(_tracks, new CoverStore(_temp.Combine("covers"))));
        await library.LoadCacheAsync();
        var sounds = new SongSoundService(new SongSoundRepository(_database), library);
        await sounds.LoadAsync();
        return (library, sounds);
    }

    private static readonly SoundSettings Rock = new(true, EqualizerPresets.All.Single(p => p.Name == "Rock").Gains, false);

    [Fact]
    public async Task ASongsOwnSettings_AreSaved_MarkTheSong_AndComeBackAfterRestart()
    {
        _tracks.Upsert([Song("A"), Song("B")]);
        var (library, sounds) = await OpenAsync();
        var a = library.FindTrack(@"C:\Music\A.mp3")!;
        var changed = new List<Track>();
        sounds.Changed += (_, t) => changed.Add(t);

        sounds.Set(a, Rock with { Mono = true });
        Assert.True(a.HasOwnSound);
        Assert.False(library.FindTrack(@"C:\Music\B.mp3")!.HasOwnSound);
        Assert.Equal([a], changed);
        Assert.Null(sounds.For(library.FindTrack(@"C:\Music\B.mp3")));

        var (reopened, again) = await OpenAsync();
        var loaded = reopened.FindTrack(@"c:\music\a.mp3")!;
        Assert.True(loaded.HasOwnSound);
        Assert.True(again.For(loaded)!.Matches(Rock with { Mono = true }));
        Assert.Equal("Rock · mono", again.For(loaded)!.Describe());

        again.Remove(loaded);
        Assert.False(loaded.HasOwnSound);
        var (_, third) = await OpenAsync();
        Assert.Equal(0, third.Count);
    }

    [Fact]
    public async Task ARenamedFile_KeepsItsSettings_AndADuplicatesSettingsMoveToTheCopyKept()
    {
        _tracks.Upsert([Song("A"), Song("B"), Song("C")]);
        var (library, sounds) = await OpenAsync();
        sounds.Set(library.FindTrack(@"C:\Music\A.mp3")!, Rock);

        library.ApplyRename(@"C:\Music\A.mp3", Song("A renamed"));
        var renamed = library.FindTrack(@"C:\Music\A renamed.mp3")!;
        Assert.True(renamed.HasOwnSound);
        var (_, reopened) = await OpenAsync();
        Assert.NotNull(reopened.For(Song("A renamed")));
        Assert.Null(reopened.For(Song("A")));

        // B (with settings) goes, C stays: C gets them. A copy whose keeper has its own keeps the keeper's.
        var b = library.FindTrack(@"C:\Music\B.mp3")!;
        var c = library.FindTrack(@"C:\Music\C.mp3")!;
        sounds.Set(b, SoundSettings.Default with { Mono = true });
        sounds.Move(b, c);
        Assert.True(c.HasOwnSound && sounds.For(c)!.Mono && sounds.For(b) is null);
        sounds.Set(b, Rock);
        sounds.Move(b, c);
        Assert.True(sounds.For(c)!.Mono && !sounds.For(c)!.EqualizerOn);
    }

    [Fact]
    public async Task ASongComingIntoTheLibrary_GetsItsMarkBack()
    {
        new SongSoundRepository(_database).Set(@"C:\Music\Later.mp3", Rock); // its file was away
        var library = new LibraryService(_tracks, new LibraryScanner(_tracks, new CoverStore(_temp.Combine("covers"))));
        var sounds = new SongSoundService(new SongSoundRepository(_database), library);
        await sounds.LoadAsync(); // before the library, as Ambertune starts
        _tracks.Upsert([Song("Later")]);
        await library.LoadCacheAsync();
        Assert.True(library.FindTrack(@"C:\Music\Later.mp3")!.HasOwnSound);
    }

    [Fact]
    public void Mono_GivesBothEarsEverything()
    {
        var equalizer = new Equalizer { Mono = true };
        var samples = new float[] { 0.8f, 0f, 0f, 0.4f, -0.2f, 0.6f };
        new EqualizerFilter(equalizer).Process(samples, 44100, 2);
        Assert.All(samples.Zip(new[] { 0.4f, 0.4f, 0.2f, 0.2f, 0.2f, 0.2f }), pair => Assert.Equal(pair.Second, pair.First, 5));

        var stereo = new float[] { 0.8f, 0f };
        new EqualizerFilter(new Equalizer()).Process(stereo, 44100, 2);
        Assert.Equal([0.8f, 0f], stereo); // off: left stays left
    }

    [Fact]
    public void SoundSettings_ApplyAtOnce_AndDescribeThemselves()
    {
        var equalizer = new Equalizer();
        var changes = 0;
        equalizer.Changed += (_, _) => changes++;
        equalizer.Apply(Rock with { Mono = true });
        Assert.Equal(1, changes);
        Assert.True(equalizer.Settings.Matches(Rock with { Mono = true }));
        Assert.Equal("Off", SoundSettings.Default.Describe());
        Assert.Equal("Mono", (SoundSettings.Default with { Mono = true }).Describe());
        Assert.Equal("Custom", new SoundSettings(true, [1], false).Describe());
        Assert.False(Rock.Matches(Rock with { Gains = new double[10] }));
    }
}
