using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ambertune.Core.Backup;
using Ambertune.Core.Library;
using Ambertune.Core.Models;

// The PC app's own results, for the phone app's tests (AudioHashTest, DesktopKeysTest) to compare with:
//  - audiohash.json: the audio fingerprint of every file in app/src/test/resources/audiohash (made by
//    tools/make_audiohash_fixtures.py), or of the files in a folder given as the first argument (printed instead);
//  - library.json: library-cases.json's songs, grouped into albums and artists by the PC's LibraryIndex;
//  - pc-backup.ambertune: a library file written with the PC's own format classes (LibraryPackage), as LibraryBackup
//    writes it, for the phone to read.
// "check <file>" reads a library file (one the phone made) with the PC's classes and prints what's in it.
var here = AppContext.BaseDirectory;
var android = Path.GetFullPath(Path.Combine(here, "..", "..", "..", "..", ".."));
var resources = Path.Combine(android, "app", "src", "test", "resources");
var output = Path.Combine(resources, "desktop-reference");
var json = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

// "pair-server <data folder> [music folder]": the PC's own pairing listener, on this PC only (127.0.0.1, so Windows
// asks nothing), for the virtual phone, which reaches this PC as 10.0.2.2. It prints the code and the QR code's text,
// and runs until stopped. With a music folder, the phone can send to it and get from it too (a library of its own in
// the data folder, with the PC's own restore).
if (args is ["pair-server", var pairData, ..] && args.Length <= 3)
{
    Ambertune.Core.Library.LibraryService? testLibrary = null;
    Ambertune.Core.Pairing.ITransferHost? testHost = null;
    if (args.Length == 3)
    {
        var paths = new Ambertune.Core.AppPaths(Path.Combine(pairData, "data"));
        var database = new Ambertune.Core.Data.LibraryDatabase(paths.DatabaseFile);
        var tracks = new Ambertune.Core.Data.TrackRepository(database);
        var covers = new Ambertune.Core.Covers.CoverStore(paths.CoversDirectory);
        var scanner = new LibraryScanner(tracks, covers);
        testLibrary = new Ambertune.Core.Library.LibraryService(tracks, scanner, new Ambertune.Core.Data.HiddenSongRepository(database));
        var backup = new LibraryBackup(database, testLibrary, scanner, tracks, new Ambertune.Core.Data.PlaylistRepository(database),
            new Ambertune.Core.Data.LikeRepository(database), new Ambertune.Core.Data.ArtworkRepository(database), new Ambertune.Core.Data.PlayRepository(database),
            new Ambertune.Core.Data.KeptDuplicateRepository(database), covers);
        await testLibrary.SetRootFolderAsync(Path.GetFullPath(args[2]));
        // (no audio fingerprints: songs are matched by their place in the music folder)
        testHost = new Ambertune.Core.Pairing.LibraryTransferHost(backup, paths.BackupsDirectory);
        Console.WriteLine($"LIBRARY {testLibrary.Tracks.Count} songs");
    }

    var pcIdentity = Ambertune.Core.Pairing.PcIdentity.LoadOrCreate(Path.Combine(pairData, "pairing"), "Test PC");
    var trusted = new Ambertune.Core.Pairing.TrustedPhones(Path.Combine(pairData, "pairing"));
    await using var pairServer = new Ambertune.Core.Pairing.PairingServer(pcIdentity, trusted, System.Net.IPAddress.Loopback)
    {
        Transfers = testHost,
        IncomingFolder = Path.Combine(pairData, "pairing", "incoming"),
    };
    pairServer.TransferEnded += (_, e) => Console.WriteLine(
        $"TRANSFER {e.Direction} {(e.Stopped?.ToString() ?? "done")} {(e.Result is { } r ? JsonSerializer.Serialize(r, LibraryPackage.Json) : "")}");
    pairServer.Start();
    pairServer.Paired += (_, e) => Console.WriteLine($"PAIRED {e.Phone.Name}");
    pairServer.Seen += (_, e) => Console.WriteLine($"SEEN {e.Phone.Name}");
    var pairSession = pairServer.StartPairing();
    Console.WriteLine($"PORT {pairServer.Port}");
    Console.WriteLine($"CODE {Ambertune.Core.Pairing.PairingProtocol.ShowCode(pairSession.Code)}");
    Console.WriteLine($"QR {Ambertune.Core.Pairing.PairingProtocol.QrText(["10.0.2.2"], pairServer.Port, pairSession.Code, pcIdentity.Fingerprint, pcIdentity.Name)}");
    Console.Out.Flush();
    await Task.Delay(Timeout.Infinite);
}

if (args is ["check", var checkFile])
{
    var info = await LibraryBackup.ReadInfoAsync(checkFile);
    Console.WriteLine($"manifest: {JsonSerializer.Serialize(info.Manifest, LibraryPackage.Json)}");
    using var zip = ZipFile.OpenRead(checkFile);
    Console.WriteLine("entries: " + string.Join(", ", zip.Entries.Select(e => $"{e.FullName} ({e.Length})")));
    using var libraryStream = zip.GetEntry(LibraryPackage.LibraryEntry)!.Open();
    var read = JsonSerializer.Deserialize<PackageLibrary>(libraryStream, LibraryPackage.Json)!;
    Console.WriteLine($"songs {read.Songs.Count}, playlists {read.Playlists.Count}, likes {read.Likes.Count}, plays {read.Plays.Count}, in order {read.PlaylistsInOrder}");
    foreach (var song in read.Songs.Take(5))
    {
        Console.WriteLine($"  song {song.Id}: {song.Path} -> {LibraryPackage.ToLocalPath(song.Path, @"C:\Music") ?? "(not safe)"}, hash {song.AudioHash ?? "-"}, added {song.Added:o}, missing {song.Missing}");
    }

    foreach (var playlist in read.Playlists)
    {
        Console.WriteLine($"  playlist {playlist.Uid} '{playlist.Name}' created {playlist.Created:o} modified {playlist.Modified:o} cover {playlist.Cover ?? "-"} songs [{string.Join(", ", playlist.Songs)}]");
    }

    foreach (var like in read.Likes.Take(3))
    {
        Console.WriteLine($"  like {like.Song} {like.Liked:o} ({like.Liked.Kind})");
    }

    foreach (var play in read.Plays.Take(3))
    {
        Console.WriteLine($"  play {play.Song} {play.Played:o} {play.ListenedMs} ms");
    }

    return;
}

if (args is ["tags", var tagFolder])
{
    // What the PC reads from song files (the phone's written ones), as tags.json has it.
    Console.WriteLine(TagsOfFolder(tagFolder, _ => true).ToJsonString(json));
    return;
}

if (args.Length == 1)
{
    // Fingerprints of real song files (to compare with the ones the phone stored).
    foreach (var file in Directory.EnumerateFiles(args[0], "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        Console.WriteLine($"{AudioHash.Compute(file)}  {Path.GetRelativePath(args[0], file).Replace('\\', '/')}");
    }

    return;
}

Directory.CreateDirectory(output);

var hashes = new JsonObject { ["audioHashVersion"] = AudioHash.Version };
var files = new JsonObject();
foreach (var file in Directory.EnumerateFiles(Path.Combine(resources, "audiohash")).Order(StringComparer.Ordinal))
{
    files[Path.GetFileName(file)] = AudioHash.Compute(file);
}

hashes["files"] = files;
File.WriteAllText(Path.Combine(output, "audiohash.json"), hashes.ToJsonString(json) + "\n");

// pairing.json: the PC's pairing proofs for fixed inputs, for PairingTest.
{
    const string code = "ABCDEFGHJKLMNPQR";
    var pairingCases = new JsonArray();
    foreach (var (fingerprint, phoneId, token) in new[] { ("fp-1", "phone-1", "token-1"), ("Zx_9-AbC", "6f1c2d3e-0000-4000-8000-123456789abc", "t0k3n") })
    {
        pairingCases.Add(new JsonObject
        {
            ["code"] = code, ["typed"] = "abcd efgh-jklm npqr", ["fingerprint"] = fingerprint, ["phoneId"] = phoneId, ["token"] = token,
            ["phoneProof"] = Ambertune.Core.Pairing.PairingProtocol.PhoneProof(code, fingerprint, phoneId),
            ["pcProof"] = Ambertune.Core.Pairing.PairingProtocol.PcProof(code, fingerprint, phoneId, token),
            ["tokenHash"] = Ambertune.Core.Pairing.PairingProtocol.TokenHash(token),
            ["qr"] = Ambertune.Core.Pairing.PairingProtocol.QrText(["192.168.1.20", "10.0.0.5"], 47321, code, fingerprint, "Living room PC"),
        });
    }

    File.WriteAllText(Path.Combine(output, "pairing.json"), pairingCases.ToJsonString(json) + "\n");
}

var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(here, "..", "..", "..", "library-cases.json")))!.AsArray();
var results = new JsonArray();
foreach (var libraryCase in cases)
{
    var songs = libraryCase!["songs"]!.AsArray();
    var tracks = new List<Track>();
    foreach (var song in songs)
    {
        tracks.Add(new Track
        {
            FilePath = @"C:\Music\" + ((string)song!["path"]!).Replace('/', '\\'),
            Title = (string?)song["title"] ?? "",
            Artist = (string?)song["artist"] ?? Track.UnknownArtist,
            Album = (string?)song["album"] ?? Track.UnknownAlbum,
            AlbumArtist = (string?)song["albumArtist"],
            TrackNumber = (int?)song["track"] ?? 0,
            DiscNumber = (int?)song["disc"] ?? 0,
            Year = (int?)song["year"] ?? 0,
            Genre = (string?)song["genre"],
        });
    }

    int IndexOf(Track track) => tracks.IndexOf(track);
    JsonArray Songs(IEnumerable<Track> list) => new(list.Select(t => (JsonNode)IndexOf(t)).ToArray());

    var index = LibraryIndex.Build(tracks);
    var albums = new JsonArray();
    foreach (var album in index.Albums)
    {
        albums.Add(new JsonObject
        {
            ["key"] = album.Key,
            ["title"] = album.Title,
            ["artist"] = album.Artist,
            ["unknown"] = album.IsUnknown,
            ["songs"] = Songs(album.Tracks),
        });
    }

    var artists = new JsonArray();
    foreach (var artist in index.Artists)
    {
        artists.Add(new JsonObject
        {
            ["key"] = artist.Key,
            ["name"] = artist.Name,
            ["unknown"] = artist.IsUnknown,
            ["songs"] = Songs(artist.Tracks),
            ["albums"] = new JsonArray(artist.Albums.Select(a => (JsonNode)new JsonObject { ["key"] = a.Key, ["songs"] = Songs(a.Tracks) }).ToArray()),
            ["featured"] = new JsonArray(artist.FeaturedAlbums.Select(a => (JsonNode)new JsonObject { ["key"] = a.Key, ["songs"] = Songs(a.Tracks) }).ToArray()),
        });
    }

    JsonArray Tags(IEnumerable<TagGroup> groups) => new(groups.Select(g => (JsonNode)new JsonObject
    {
        ["key"] = g.Key,
        ["name"] = g.Name,
        ["unknown"] = g.IsUnknown,
        ["songs"] = Songs(g.Tracks),
        ["albums"] = new JsonArray(g.Albums.Select(a => (JsonNode)a.Key).ToArray()),
    }).ToArray());

    results.Add(new JsonObject
    {
        ["name"] = (string?)libraryCase["name"],
        ["songs"] = songs.DeepClone(),
        ["albums"] = albums,
        ["artists"] = artists,
        ["genres"] = Tags(index.Genres),
        ["years"] = Tags(index.Years),
    });
}

File.WriteAllText(Path.Combine(output, "library.json"), results.ToJsonString(json) + "\n");

// Smart playlists: the PC's engine on made-up songs, with rule sets covering every field, operator and order.
{
    var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    var day = TimeSpan.TicksPerDay;
    var smartSongs = new (string Path, string Title, string Artist, string Album, string? Genre, int Year, int Track, int Disc, int Seconds, int AddedDaysAgo, bool Liked)[]
    {
        ("Neon Harbor/Night/01 Afterglow.mp3", "Afterglow", "Neon Harbor", "Night", "Synthwave; Rock", 2021, 1, 1, 214, 3, true),
        ("Neon Harbor/Night/02 Static Hearts.flac", "Static Hearts", "Neon Harbor", "Night", "Rock", 2021, 2, 1, 180, 3, false),
        ("Ferns/Moss/01 Morning Dew.mp3", "Morning Dew", "The Quiet Ferns", "Moss & Light", "Folk", 2019, 1, 1, 260, 40, true),
        ("Ferns/Moss/02 Café Lanterns.mp3", "Café Lanterns", "The Quiet Ferns", "Moss & Light", "folk, Indie", 2019, 2, 1, 199, 40, false),
        ("Copper/Tidal/01 Low Tide.m4a", "Low Tide", "copper coast", "Tidal", "ROCK", 2015, 1, 2, 305, 400, false),
        ("Copper/Tidal/02 Saltwater.mp3", "Saltwater", "Copper Coast", "Tidal", null, 2015, 2, 1, 95, 400, false),
        ("Loose/Électro Song.wav", "Électro Song", "Ｗｉｄｅ Band", "Unknown Album", "Électro", 0, 0, 0, 3600, 1, true),
        ("Loose/love me.ogg", "love me", "Zed", "Unknown Album", "Pop", 1999, 0, 0, 150, 10, false),
    };
    var smartTracks = smartSongs.Select(s => new Track
    {
        FilePath = @"C:\Music\" + s.Path.Replace('/', '\\'),
        Title = s.Title, Artist = s.Artist, Album = s.Album, Genre = s.Genre, Year = s.Year, TrackNumber = s.Track, DiscNumber = s.Disc,
        Duration = TimeSpan.FromSeconds(s.Seconds), DateAddedUtcTicks = now.Ticks - s.AddedDaysAgo * day,
        LikedUtcTicks = s.Liked ? now.Ticks - day : null,
    }).ToList();
    // Plays: (song, days ago, listened seconds); short listens: (song, seconds).
    var smartPlays = new (int Song, int DaysAgo, int Seconds)[] { (0, 1, 200), (0, 2, 200), (0, 50, 200), (2, 5, 130), (4, 100, 300), (1, 1, 90), (7, 0, 75) };
    var smartShort = new (int Song, int Seconds)[] { (3, 40), (5, 20), (1, 15) };
    var records = smartPlays.Select(p => new PlayRecord(0, smartTracks[p.Song].FilePath, now.Ticks - p.DaysAgo * day, p.Seconds * 1000L)).ToList();
    var shorts = smartShort.Select(p => new ShortListen(smartTracks[p.Song].FilePath, now.Date.Ticks, p.Seconds * 1000L)).ToList();
    var stats = SmartPlaylistEngine.StatsFrom(records, shorts);

    SmartRule R(SmartField f, SmartOperator o, string v = "", string v2 = "") => new() { Field = f, Operator = o, Value = v, Value2 = v2 };
    var sets = new List<SmartRules>
    {
        new(),
        new() { Rules = [R(SmartField.Genre, SmartOperator.Is, "rock")] },
        new() { Rules = [R(SmartField.Genre, SmartOperator.Contains, "electro")], Order = SmartOrder.Title },
        new() { Rules = [R(SmartField.Title, SmartOperator.StartsWith, "cafe")] },
        new() { Rules = [R(SmartField.Artist, SmartOperator.Is, "wide band")] },
        new() { Rules = [R(SmartField.Artist, SmartOperator.DoesNotContain, "coast"), R(SmartField.Album, SmartOperator.IsNot, "night")], Order = SmartOrder.Album },
        new() { MatchAll = false, Rules = [R(SmartField.Year, SmartOperator.Between, "2016", "2020"), R(SmartField.Year, SmartOperator.Is, "0")], Order = SmartOrder.Newest },
        new() { Rules = [R(SmartField.Year, SmartOperator.AtMost, "2015"), R(SmartField.Year, SmartOperator.IsNot, "0")], Order = SmartOrder.Oldest },
        new() { Rules = [R(SmartField.Liked, SmartOperator.Is)], Order = SmartOrder.RecentlyAdded },
        new() { Rules = [R(SmartField.Liked, SmartOperator.IsNot)], Order = SmartOrder.Longest },
        new() { Rules = [R(SmartField.Plays, SmartOperator.AtLeast, "1")], Order = SmartOrder.MostPlayed },
        new() { Order = SmartOrder.LeastPlayed, Limit = 5 },
        new() { Rules = [R(SmartField.LastPlayed, SmartOperator.InTheLast, "7")], Order = SmartOrder.LastPlayed },
        new() { Rules = [R(SmartField.LastPlayed, SmartOperator.NotInTheLast, "7")] },
        new() { Rules = [R(SmartField.Added, SmartOperator.InTheLast, "30")], Order = SmartOrder.Shortest },
        new() { Rules = [R(SmartField.Length, SmartOperator.Between, "3", "4:30")] },
        new() { Rules = [R(SmartField.Length, SmartOperator.AtLeast, "1:00:00")] },
        new() { Rules = [R(SmartField.TimePlayed, SmartOperator.AtLeast, "1.5")], Order = SmartOrder.MostTimePlayed },
        new() { Order = SmartOrder.LeastTimePlayed },
        new() { Rules = [R(SmartField.FileType, SmartOperator.Is, ".MP3")] },
        new() { Rules = [R(SmartField.FileType, SmartOperator.IsNot, "mp3")], Order = SmartOrder.Random, Seed = 42 },
        new() { Order = SmartOrder.Random, Seed = -7 },
        new() { Rules = [R(SmartField.Genre, SmartOperator.Contains, ""), R(SmartField.Year, SmartOperator.AtLeast, "x")] }, // not filled in: left out
        new() { Order = SmartOrder.Artist },
    };
    var smartJson = new JsonObject
    {
        ["now"] = now.ToString("o"),
        ["songs"] = new JsonArray(smartSongs.Select(s => (JsonNode)new JsonObject
        {
            ["path"] = @"C:\Music\" + s.Path.Replace('/', '\\'), ["title"] = s.Title, ["artist"] = s.Artist, ["album"] = s.Album, ["genre"] = s.Genre ?? "",
            ["year"] = s.Year, ["track"] = s.Track, ["disc"] = s.Disc, ["seconds"] = s.Seconds, ["addedDaysAgo"] = s.AddedDaysAgo, ["liked"] = s.Liked,
        }).ToArray()),
        ["plays"] = new JsonArray(smartPlays.Select(p => (JsonNode)new JsonArray(p.Song, p.DaysAgo, p.Seconds)).ToArray()),
        ["shortListens"] = new JsonArray(smartShort.Select(p => (JsonNode)new JsonArray(p.Song, p.Seconds)).ToArray()),
        ["sets"] = new JsonArray(sets.Select(set => (JsonNode)new JsonObject
        {
            ["rules"] = JsonNode.Parse(set.ToJson()),
            ["songs"] = new JsonArray(SmartPlaylistEngine.Select(set, smartTracks, stats, now).Select(t => (JsonNode)smartTracks.IndexOf(t)).ToArray()),
        }).ToArray()),
    };
    File.WriteAllText(Path.Combine(output, "smart.json"), smartJson.ToJsonString(json) + "\n");
}

// Song files' tags: the PC's TagWriter on little real files (tags/plain.*, made with ffmpeg and by hand), and what its
// TagReader then reads, in tags/tags.json. pc-tagged.* get the "before" info and a cover, pc-edited.* then the "after"
// changes and another cover; pc-tagged-v24.mp3 is pc-tagged.mp3 with an ID3v2.4 tag.
{
    var tagsDir = Path.Combine(resources, "tags");
    foreach (var old in Directory.EnumerateFiles(tagsDir, "pc-*"))
    {
        File.Delete(old);
    }

    var coverA = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    var coverB = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR42mNgYPgPAAEDAQAIicLsAAAAAElFTkSuQmCC");
    File.WriteAllBytes(Path.Combine(tagsDir, "cover-a.png"), coverA);
    File.WriteAllBytes(Path.Combine(tagsDir, "cover-b.png"), coverB);
    var before = new TagChanges
    {
        Title = "Café Song", Artist = "Neon Harbor", Album = "Night Signals", AlbumArtist = "Various Artists", TrackNumber = 3, DiscNumber = 1,
        Year = 2001, Genre = "Rock; Pop", Rating = 4, Lyrics = "[00:01.00]Hello\n[00:02.50]World ☀",
    };
    var after = new TagChanges { Title = "New Title", Artist = "", Genre = "Jazz", Year = 0, TrackNumber = 12, Rating = 0, Lyrics = "Plain words\nSecond line" };
    foreach (var plain in Directory.EnumerateFiles(tagsDir, "plain*").Order(StringComparer.Ordinal))
    {
        var name = Path.GetFileName(plain)["plain".Length..]; // ".mp3", "-moov-at-end.m4a"
        if (name is ".ogg" or ".opus")
        {
            continue; // the PC doesn't write tags into Ogg files ("This kind of file can't hold tags")
        }

        var tagged = Path.Combine(tagsDir, "pc-tagged" + name);
        File.Copy(plain, tagged);
        TagWriter.WriteTags(tagged, before);
        TagWriter.WriteCover(tagged, coverA);
        var edited = Path.Combine(tagsDir, "pc-edited" + name);
        File.Copy(tagged, edited);
        TagWriter.WriteTags(edited, after);
        TagWriter.WriteCover(edited, coverB);
    }

    // Genres the old ID3 list doesn't have, and one it does.
    foreach (var ext in new[] { ".mp3", ".flac", ".m4a" })
    {
        var genres = Path.Combine(tagsDir, "pc-genres" + ext);
        File.Copy(Path.Combine(tagsDir, "plain" + ext), genres);
        TagWriter.WriteTags(genres, new TagChanges { Title = "Genres", Genre = "Synthwave; Rock; Hip-Hop" });
    }

    TagLib.Id3v2.Tag.DefaultVersion = 4;
    TagLib.Id3v2.Tag.ForceDefaultVersion = true;
    var v24 = Path.Combine(tagsDir, "pc-tagged-v24.mp3");
    File.Copy(Path.Combine(tagsDir, "pc-tagged.mp3"), v24);
    TagWriter.WriteTags(v24, new TagChanges { Album = "Night Signals (2.4)" });
    TagLib.Id3v2.Tag.DefaultVersion = 3;
    TagLib.Id3v2.Tag.ForceDefaultVersion = false;
    File.WriteAllText(Path.Combine(tagsDir, "tags.json"), TagsOfFolder(tagsDir, f => Path.GetFileName(f).StartsWith("pc-", StringComparison.Ordinal)).ToJsonString(json) + "\n");
}

// A PC backup: written as LibraryBackup writes one (song files and pictures stored, the JSON compressed, the manifest
// last). Times have the PC's seven decimals.
var fixtures = Path.Combine(resources, "audiohash");
string Hash(string name) => AudioHash.Compute(Path.Combine(fixtures, name));
DateTime At(string text) => DateTime.SpecifyKind(DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
var picture = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
var package = new PackageLibrary
{
    PlaylistsInOrder = true,
    Songs =
    [
        // 0: at the same place on the phone.
        new PackageSong { Id = 0, Path = "Band/Album/01 Plain.mp3", AudioHash = Hash("mp3-plain.mp3"), Title = "Plain", Artist = "Band", Album = "Album", DurationMs = 1000, Size = 3000, Added = At("2020-01-02T03:04:05.1234567") },
        // 1: renamed on the phone: found by its sound (the FLAC fixture).
        new PackageSong { Id = 1, Path = "Old Name/Song.flac", AudioHash = Hash("flac.flac"), Title = "Song", Added = At("2030-01-01T00:00:00") },
        // 2: not on the phone, its file in the backup (not copied yet).
        new PackageSong { Id = 2, Path = "Band/Album/02 Only On PC.mp3", AudioHash = "0000000000000000000000000000000000000000000000000000000000000000", Title = "Only On PC", File = "music/Band/Album/02 Only On PC.mp3" },
        // 3: outside the PC's music folder.
        new PackageSong { Id = 3, Path = @"D:\Elsewhere\Outside.mp3", Title = "Outside" },
        // 4: a path that would lead outside the music folder: never used.
        new PackageSong { Id = 4, Path = "../Evil.mp3", Title = "Evil" },
        // 5: missing on the PC too (a playlist points at it).
        new PackageSong { Id = 5, Path = "Gone/Gone.mp3", Title = "Gone", Missing = true },
    ],
    Playlists =
    [
        new PackagePlaylist { Uid = "4d3b1c2a-1111-4222-8333-944455556666", Name = "Road trip", Created = At("2025-05-05T05:05:05.5555555"), Modified = At("2025-06-06T06:06:06"), Liked = At("2025-05-05T05:05:06"), Cover = "pictures/abc123", Songs = [1, 0, 2, 3, 4, 5] },
        new PackagePlaylist { Uid = "9e8d7c6b-2222-4333-8444-a55566667777", Name = "Smart one", Created = At("2025-01-01T00:00:00"), Modified = At("2025-01-01T00:00:00"), Smart = new SmartRules
        {
            MatchAll = false,
            Rules = [new SmartRule { Field = SmartField.Genre, Operator = SmartOperator.Is, Value = "Rock" }, new SmartRule { Field = SmartField.Plays, Operator = SmartOperator.AtLeast, Value = "2" }],
            Limit = 25,
            Order = SmartOrder.MostPlayed,
            Seed = 1234,
        } },
        new PackagePlaylist { Uid = "not-a-guid", Name = "Calm", Created = At("2024-01-01T00:00:00"), Modified = At("2024-02-01T00:00:00"), Songs = [0] },
    ],
    Likes = [new PackageLike(0, At("2025-07-07T07:07:07.7777777")), new PackageLike(2, At("2025-07-08T00:00:00"))],
    AlbumLikes = [new PackageAlbumLike("band\u001falbum", At("2025-07-07T00:00:00"))],
    Pictures = [new PackagePicture("Artist", "band", "pictures/abc123")],
    Plays = [new PackagePlay(0, At("2025-08-08T08:08:08.8888888"), 200000), new PackagePlay(1, At("2025-08-09T00:00:00"), 120000), new PackagePlay(2, At("2025-08-10T00:00:00"), 90000)],
    ShortListens = [new PackageShortListen(0, At("2025-08-08T00:00:00"), 5000)],
    KeptDuplicates = [new PackageKeptDuplicate([0, 1], At("2025-09-09T00:00:00"))],
    SongSounds = [new PackageSongSound(0, true, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10], false)],
};
var backupPath = Path.Combine(output, "pc-backup.ambertune");
File.Delete(backupPath);
using (var zip = new ZipArchive(File.Create(backupPath), ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8))
{
    void Stored(string name, byte[] bytes)
    {
        using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
        entry.Write(bytes);
    }

    void Json<T>(string name, T value)
    {
        using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        JsonSerializer.Serialize(entry, value, LibraryPackage.Json);
    }

    Stored("music/Band/Album/02 Only On PC.mp3", File.ReadAllBytes(Path.Combine(fixtures, "mp3-id3v2-id3v1.mp3")));
    Stored("pictures/abc123", picture);
    Json(LibraryPackage.LibraryEntry, package);
    Json(LibraryPackage.ManifestEntry, new PackageManifest
    {
        Created = At("2026-12-01T12:00:00.1234567"),
        CreatedBy = "Ambertune 0.1.0",
        LibraryId = "6f1c0000-aaaa-4bbb-8ccc-dddddddddddd",
        AudioHashVersion = AudioHash.Version,
        Counts = new PackageCounts { Songs = 6, SongFiles = 1, SongBytes = 3794, Playlists = 3, LikedSongs = 2, LikedAlbums = 1, Pictures = 1, Plays = 3, KeptDuplicates = 1, SongSounds = 1 },
    });
}
Console.WriteLine($"Written to {output}");

// What the PC's TagReader reads from each song file in a folder, and the front cover's size and first bytes.
static JsonObject TagsOfFolder(string folder, Func<string, bool> which)
{
    var result = new JsonObject();
    foreach (var file in Directory.EnumerateFiles(folder).Where(f => !f.EndsWith(".json", StringComparison.Ordinal) && !f.EndsWith(".png", StringComparison.Ordinal)).Where(which).Order(StringComparer.Ordinal))
    {
        var tags = TagReader.ReadTags(file);
        using var tagFile = TagLib.File.Create(file);
        var pictures = tagFile.Tag.Pictures ?? [];
        var cover = pictures.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover && p.Data?.Count > 0) ?? pictures.FirstOrDefault(p => p.Data?.Count > 0);
        result[Path.GetFileName(file)] = new JsonObject
        {
            ["title"] = tags.Title, ["artist"] = tags.Artist, ["album"] = tags.Album, ["albumArtist"] = tags.AlbumArtist,
            ["track"] = tags.TrackNumber, ["disc"] = tags.DiscNumber, ["year"] = tags.Year, ["genre"] = tags.Genre,
            ["rating"] = tags.Rating, ["lyrics"] = tags.Lyrics,
            ["cover"] = cover is null ? null : Convert.ToBase64String(cover.Data.Data),
            ["pictures"] = pictures.Length,
        };
    }

    return result;
}
