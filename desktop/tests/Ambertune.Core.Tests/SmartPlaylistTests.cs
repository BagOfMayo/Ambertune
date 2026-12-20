using Ambertune.Core.Covers;
using Ambertune.Core.Data;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

namespace Ambertune.Core.Tests;

/// <summary>Smart playlists: the rules, picking and ordering songs, the playlist service, and backups.</summary>
public sealed class SmartPlaylistTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static Track Song(string title, string genre = "", int year = 0, int rating = 0, int seconds = 180, string ext = "mp3",
        bool liked = false, int addedDaysAgo = 400, string artist = "Artist") => new()
    {
        FilePath = $@"C:\Music\{title}.{ext}",
        Title = title,
        Artist = artist,
        Album = "Album",
        Genre = genre,
        Year = year,
        Rating = rating,
        Duration = TimeSpan.FromSeconds(seconds),
        LikedUtcTicks = liked ? Now.AddDays(-1).Ticks : null,
        DateAddedUtcTicks = Now.AddDays(-addedDaysAgo).Ticks,
    };

    private static SmartRules Rules(params SmartRule[] rules) => new() { Rules = [.. rules] };

    private static SmartRule Rule(SmartField field, SmartOperator op, string value = "", string value2 = "") =>
        new() { Field = field, Operator = op, Value = value, Value2 = value2 };

    private static string[] Pick(SmartRules rules, IEnumerable<Track> songs, IReadOnlyDictionary<string, SongStats>? stats = null) =>
        SmartPlaylistEngine.Select(rules, songs, stats ?? new Dictionary<string, SongStats>(), Now).Select(t => t.Title).ToArray();

    private static readonly Track[] Songs =
    [
        Song("Žalgiris", "Pop; Rock", 1995, rating: 5, seconds: 150, liked: true, addedDaysAgo: 3),
        Song("Rockabilly Night", "Rockabilly", 1958, rating: 3, seconds: 200, ext: "flac"),
        Song("Quiet", "Ambient", 2010, seconds: 420),
        Song("Unknown", "", 0, rating: 4, seconds: 175, addedDaysAgo: 0),
    ];

    [Fact]
    public void Text_IgnoresCaseAndAccents_AndAGenreIsOneOfASongsGenres()
    {
        Assert.Equal(["Žalgiris"], Pick(Rules(Rule(SmartField.Genre, SmartOperator.Is, "rock")), Songs));
        Assert.Equal(["Rockabilly Night", "Žalgiris"], Pick(Rules(Rule(SmartField.Genre, SmartOperator.Contains, "ROCK")), Songs).Order().ToArray());
        Assert.Equal(["Žalgiris"], Pick(Rules(Rule(SmartField.Title, SmartOperator.Contains, "zalgir")), Songs));
        Assert.Equal(["Quiet", "Unknown"], Pick(Rules(Rule(SmartField.Genre, SmartOperator.DoesNotContain, "rock")), Songs).Order().ToArray());
        Assert.Equal(["Rockabilly Night"], Pick(Rules(Rule(SmartField.Title, SmartOperator.StartsWith, "rock")), Songs));
        Assert.Equal(3, Pick(Rules(Rule(SmartField.Genre, SmartOperator.IsNot, "Rock")), Songs).Length);
    }

    [Fact]
    public void Numbers_Lengths_Days_LikedAndFileTypes()
    {
        Assert.Equal(["Žalgiris"], Pick(Rules(Rule(SmartField.Year, SmartOperator.Between, "1999", "1990")), Songs)); // either way round
        Assert.Equal(["Unknown", "Žalgiris"], Pick(Rules(Rule(SmartField.Rating, SmartOperator.AtLeast, "4")), Songs).Order().ToArray());
        Assert.Equal(["Žalgiris"], Pick(Rules(Rule(SmartField.Liked, SmartOperator.Is)), Songs));
        Assert.Equal(3, Pick(Rules(Rule(SmartField.Liked, SmartOperator.IsNot)), Songs).Length);
        Assert.Equal(["Unknown", "Žalgiris"], Pick(Rules(Rule(SmartField.Length, SmartOperator.AtMost, "3:00")), Songs).Order().ToArray());
        Assert.Equal(["Unknown", "Žalgiris"], Pick(Rules(Rule(SmartField.Length, SmartOperator.AtMost, "3")), Songs).Order().ToArray());
        Assert.Equal(["Žalgiris"], Pick(Rules(Rule(SmartField.Length, SmartOperator.AtMost, "2.5")), Songs));
        Assert.Equal(["Unknown", "Žalgiris"], Pick(Rules(Rule(SmartField.Added, SmartOperator.InTheLast, "7")), Songs).Order().ToArray());
        Assert.Equal(["Rockabilly Night"], Pick(Rules(Rule(SmartField.FileType, SmartOperator.Is, ".FLAC")), Songs));

        var stats = new Dictionary<string, SongStats>(StringComparer.OrdinalIgnoreCase)
        {
            [Songs[0].FilePath] = new(3, Now.AddDays(-2).Ticks),
            [Songs[2].FilePath] = new(1, Now.AddDays(-60).Ticks),
        };
        Assert.Equal(["Žalgiris"], Pick(Rules(Rule(SmartField.Plays, SmartOperator.AtLeast, "2")), Songs, stats));
        Assert.Equal(["Rockabilly Night", "Unknown"], Pick(Rules(Rule(SmartField.Plays, SmartOperator.Is, "0")), Songs, stats).Order().ToArray());
        Assert.Equal(["Žalgiris"], Pick(Rules(Rule(SmartField.LastPlayed, SmartOperator.InTheLast, "7")), Songs, stats));
        // Not played in the last 30 days: never played counts.
        Assert.Equal(["Quiet", "Rockabilly Night", "Unknown"], Pick(Rules(Rule(SmartField.LastPlayed, SmartOperator.NotInTheLast, "30")), Songs, stats).Order().ToArray());
    }

    [Fact]
    public void AllOrAny_AndRulesNotFilledIn_AreLeftOut()
    {
        var both = Rules(Rule(SmartField.Genre, SmartOperator.Contains, "rock"), Rule(SmartField.Rating, SmartOperator.AtLeast, "5"));
        Assert.Equal(["Žalgiris"], Pick(both, Songs));
        both.MatchAll = false;
        Assert.Equal(2, Pick(both, Songs).Length);

        var unfinished = Rules(Rule(SmartField.Rating, SmartOperator.AtLeast, "4"), Rule(SmartField.Plays, SmartOperator.AtLeast, ""),
            Rule(SmartField.Rating, SmartOperator.AtLeast, "9"), Rule(SmartField.Title, SmartOperator.Contains, "  "));
        Assert.False(SmartPlaylistEngine.IsComplete(unfinished.Rules[1]));
        Assert.False(SmartPlaylistEngine.IsComplete(unfinished.Rules[2])); // 9 stars: there's no such rating
        Assert.Equal(2, Pick(unfinished, Songs).Length);
        Assert.Equal(4, Pick(new SmartRules(), Songs).Length); // no rules: every song
    }

    [Fact]
    public void TimePlayed_AddsUpPlaysAndShortListens_ForRulesAndOrder()
    {
        // Quiet: 1 long play (20 min); Rockabilly: 3 short plays (3 min) + short listens (2 min); Žalgiris: only short listens.
        var plays = new List<PlayRecord>
        {
            new(1, Songs[2].FilePath, 10, 20 * 60_000),
            new(2, Songs[1].FilePath, 11, 60_000),
            new(3, Songs[1].FilePath, 12, 60_000),
            new(4, Songs[1].FilePath, 13, 60_000),
        };
        var shortListens = new List<ShortListen> { new(Songs[1].FilePath, 0, 2 * 60_000), new(Songs[0].FilePath.ToUpperInvariant(), 0, 30_000) };
        var stats = SmartPlaylistEngine.StatsFrom(plays, shortListens);
        Assert.Equal(new SongStats(3, 13, 5 * 60_000), stats[Songs[1].FilePath]);
        Assert.Equal(new SongStats(0, 0, 30_000), stats[Songs[0].FilePath]); // short listens alone: time, no plays

        Assert.Equal(["Quiet", "Rockabilly Night"], Pick(Rules(Rule(SmartField.TimePlayed, SmartOperator.AtLeast, "5")), Songs, stats));
        Assert.Equal(["Quiet"], Pick(Rules(Rule(SmartField.TimePlayed, SmartOperator.AtLeast, "0:10:00")), Songs, stats));
        Assert.Equal(["Rockabilly Night"], Pick(Rules(Rule(SmartField.TimePlayed, SmartOperator.Between, "1", "10")), Songs, stats));
        Assert.Equal(["Unknown", "Žalgiris"], Pick(Rules(Rule(SmartField.TimePlayed, SmartOperator.AtMost, "1")), Songs, stats));

        // Most played is by count (Rockabilly 3 plays), most time played by time (Quiet 20 min).
        Assert.Equal("Rockabilly Night", Pick(new SmartRules { Order = SmartOrder.MostPlayed }, Songs, stats)[0]);
        Assert.Equal(["Quiet", "Rockabilly Night", "Žalgiris", "Unknown"], Pick(new SmartRules { Order = SmartOrder.MostTimePlayed }, Songs, stats));
        Assert.Equal(["Unknown", "Žalgiris", "Rockabilly Night", "Quiet"], Pick(new SmartRules { Order = SmartOrder.LeastTimePlayed }, Songs, stats));

        Assert.True(SmartPlaylistEngine.UsesTimePlayed(new SmartRules { Order = SmartOrder.MostTimePlayed }));
        Assert.True(SmartPlaylistEngine.UsesTimePlayed(Rules(Rule(SmartField.TimePlayed, SmartOperator.AtLeast, "5"))));
        Assert.False(SmartPlaylistEngine.UsesTimePlayed(new SmartRules { Order = SmartOrder.MostPlayed }));

        var json = new SmartRules { Order = SmartOrder.LeastTimePlayed, Rules = [Rule(SmartField.TimePlayed, SmartOperator.AtMost, "3")] }.ToJson();
        var back = SmartRules.FromJson(json)!;
        Assert.Equal(SmartOrder.LeastTimePlayed, back.Order);
        Assert.Equal(SmartField.TimePlayed, back.Rules[0].Field);
    }

    [Fact]
    public void Order_Limit_AndARandomOrderThatStaysTheSame()
    {
        var stats = new Dictionary<string, SongStats>(StringComparer.OrdinalIgnoreCase)
        {
            [Songs[2].FilePath] = new(9, 1),
            [Songs[1].FilePath] = new(4, 1),
        };
        Assert.Equal(["Quiet", "Rockabilly Night"], Pick(new SmartRules { Order = SmartOrder.MostPlayed, Limit = 2 }, Songs, stats));
        Assert.Equal(["Quiet", "Žalgiris", "Rockabilly Night", "Unknown"], Pick(new SmartRules { Order = SmartOrder.Newest }, Songs)); // no year last
        Assert.Equal("Quiet", Pick(new SmartRules { Order = SmartOrder.Longest }, Songs)[0]);

        var many = Enumerable.Range(1, 40).Select(i => Song($"Song {i:00}")).ToList();
        var random = new SmartRules { Order = SmartOrder.Random, Seed = 12345 };
        var first = Pick(random, many);
        Assert.Equal(first, Pick(random, many)); // the same every time
        Assert.NotEqual(many.Select(s => s.Title), first); // not just the songs' order
        Assert.NotEqual(first, Pick(new SmartRules { Order = SmartOrder.Random, Seed = 999 }, many));
        // A new song doesn't shuffle the others.
        Assert.Equal(first, Pick(random, [.. many, Song("New one")]).Where(t => t != "New one").ToArray());
    }

    [Fact]
    public void Rules_AreSavedAsJson_AndComeBack()
    {
        var rules = new SmartRules
        {
            MatchAll = false,
            Order = SmartOrder.Random,
            Seed = 77,
            Limit = 25,
            Rules = [Rule(SmartField.Year, SmartOperator.Between, "1990", "1999"), Rule(SmartField.Liked, SmartOperator.IsNot)],
        };
        var json = rules.ToJson();
        Assert.Contains("\"between\"", json, StringComparison.OrdinalIgnoreCase);
        var back = SmartRules.FromJson(json)!;
        Assert.Equal(json, back.ToJson());
        Assert.Null(SmartRules.FromJson("not json"));
        Assert.Null(SmartRules.FromJson(null));
        Assert.True(SmartPlaylistEngine.TryLength("1:02:03", out var length) && length == new TimeSpan(1, 2, 3));
        Assert.False(SmartPlaylistEngine.TryLength("3:xx", out _));
    }

    private async Task<(LibraryService Library, PlaylistService Playlists, TrackRepository Tracks)> OpenAsync(LibraryDatabase database)
    {
        var tracks = new TrackRepository(database);
        var library = new LibraryService(tracks, new LibraryScanner(tracks, new CoverStore(_temp.Combine("covers"))));
        await library.LoadCacheAsync();
        var playlists = new PlaylistService(new PlaylistRepository(database), library, utcNow: () => Now);
        await playlists.LoadAsync();
        return (library, playlists, tracks);
    }

    [Fact]
    public async Task ASmartPlaylist_FillsItself_IsSaved_AndTakesNoSongsByHand()
    {
        var database = new LibraryDatabase(_temp.Combine("library.db"));
        new TrackRepository(database).Upsert(Songs.Select(s => Song(s.Title, s.Genre!, s.Year, s.Rating, (int)s.Duration.TotalSeconds,
            Path.GetExtension(s.FilePath).TrimStart('.'))).ToList());
        var (library, playlists, _) = await OpenAsync(database);

        var rocking = playlists.CreateSmart("Rocking", Rules(Rule(SmartField.Genre, SmartOperator.Contains, "rock")));
        Assert.True(rocking.IsSmart);
        Assert.Equal(["Rockabilly Night", "Žalgiris"], rocking.Entries.Select(e => e.Track.Title).Order().ToArray());
        var regular = playlists.Create("Mine");
        playlists.Add(regular, [library.Tracks.First()]);

        // Songs aren't added, removed or moved by hand; it doesn't count as a playlist songs were put in.
        Assert.Empty(playlists.Add(rocking, library.Tracks.ToList()));
        Assert.Empty(playlists.Remove(rocking, rocking.Entries.ToList()));
        Assert.False(playlists.Move(rocking, rocking.Entries[1], 0));
        Assert.Equal(2, rocking.Entries.Count);
        Assert.Equal(1, playlists.PlaylistCounts().Values.Sum());

        // New rules: its songs follow; the entries that stay are the same ones (a list showing it keeps its place).
        var kept = rocking.Entries.Single(e => e.Track.Title == "Žalgiris");
        playlists.SetRules(rocking, Rules(Rule(SmartField.Year, SmartOperator.AtLeast, "1990")));
        Assert.Equal(["Quiet", "Žalgiris"], rocking.Entries.Select(e => e.Track.Title).Order().ToArray());
        Assert.Same(kept, rocking.Entries.Single(e => e.Track.Title == "Žalgiris"));

        // Plays: "played at least once".
        playlists.PlayStats = () => new Dictionary<string, SongStats>(StringComparer.OrdinalIgnoreCase) { [library.Tracks.Single(t => t.Title == "Quiet").FilePath] = new(1, Now.Ticks) };
        var played = playlists.CreateSmart("Played", Rules(Rule(SmartField.Plays, SmartOperator.AtLeast, "1")));
        Assert.Equal(["Quiet"], played.Entries.Select(e => e.Track.Title));

        // After a restart: the rules and the songs are back.
        var (_, reopened, _) = await OpenAsync(database);
        var loaded = reopened.Playlists.Single(p => p.Name == "Rocking");
        Assert.True(loaded.IsSmart);
        Assert.Equal(SmartField.Year, Assert.Single(loaded.Rules!.Rules).Field);
        Assert.Equal(["Quiet", "Žalgiris"], loaded.Entries.Select(e => e.Track.Title).Order().ToArray());
        Assert.False(reopened.Playlists.Single(p => p.Name == "Mine").IsSmart);

        // Deleted and brought back (undo): smart again, with its rules.
        var record = reopened.Delete(loaded)!;
        var back = reopened.Restore(record);
        Assert.True(back.IsSmart);
        Assert.Equal(2, back.Entries.Count);
    }

    [Fact]
    public async Task NewSongs_AreAddedWhenTheSmartPlaylistsAreFilledAgain()
    {
        var database = new LibraryDatabase(_temp.Combine("library.db"));
        var tracks = new TrackRepository(database);
        tracks.Upsert([Song("One", "Jazz")]);
        var (library, playlists, _) = await OpenAsync(database);
        var jazz = playlists.CreateSmart("Jazz", Rules(Rule(SmartField.Genre, SmartOperator.Is, "jazz")));
        var one = Assert.Single(jazz.Entries);

        tracks.Upsert([Song("Two", "Jazz"), Song("Three", "Rock")]);
        await library.LoadCacheAsync();
        playlists.RefreshSmart();
        Assert.Equal(["One", "Two"], jazz.Entries.Select(e => e.Track.Title).Order().ToArray());
        Assert.Same(one, jazz.Entries.Single(e => e.Track.Title == "One"));
        Assert.All(jazz.Entries, e => Assert.Same(library.FindTrack(e.FilePath), e.Track));
    }

    [Fact]
    public async Task ABackup_BringsBackASmartPlaylist_WithItsRules_AndRestoringItAgainDoesntDoubleIt()
    {
        using var first = new TestAmbertune(_temp.Combine("pc1"), _temp.Combine("pc1", "Music"));
        using var second = new TestAmbertune(_temp.Combine("pc2"), _temp.Combine("pc2", "Music"));
        first.Song("Ocean Drive.mp3", "Ocean Drive");
        await first.OpenAsync();
        var rules = new SmartRules { Order = SmartOrder.MostPlayed, Limit = 10, Rules = [Rule(SmartField.Plays, SmartOperator.AtLeast, "1")] };
        first.Playlists.Create("Top 10", rules.ToJson());
        first.Playlists.Create("Plain");

        var file = _temp.Combine("backup.ambertune");
        var backup = await first.Backup.CreateAsync(file, includeSongs: false);
        Assert.Equal(2, backup.Counts.Playlists);

        await second.OpenAsync();
        var result = await second.Backup.RestoreAsync(file, second.Options());
        Assert.Equal(2, result.Playlists);
        var restored = second.Playlists.GetAll().Single(p => p.Name == "Top 10");
        Assert.Empty(restored.Paths);
        Assert.Equal(rules.ToJson(), SmartRules.FromJson(restored.Smart)!.ToJson());
        Assert.Null(second.Playlists.GetAll().Single(p => p.Name == "Plain").Smart);

        // Again: the same playlists (by their ids everywhere), merged, not doubled; a smart one keeps its rules.
        var again = await second.Backup.RestoreAsync(file, second.Options());
        Assert.Equal((0, 2), (again.Playlists, again.PlaylistsMerged));
        Assert.Equal(2, second.Playlists.GetAll().Count);
        Assert.NotNull(second.Playlists.GetAll().Single(p => p.Name == "Top 10").Smart);
    }
}
