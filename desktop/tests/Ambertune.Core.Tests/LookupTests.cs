using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using Ambertune.Core.Lookup;

namespace Ambertune.Core.Tests;

/// <summary>"Find online": asking MusicBrainz and the Cover Art Archive politely, ranking what they find, matching songs to tracks.</summary>
public sealed class LookupTests
{
    // ---------- Ranking

    [Fact]
    public void ASongSearch_PutsTheOriginalAlbumAboveRemixesCompilationsAndBootlegs()
    {
        var list = Parse<MbRecordingList>("""
        {"recordings": [
          {"id": "rec-extended", "score": 100, "title": "Ocean Drive", "length": 381000,
           "artist-credit": [{"name": "Kai Rivers"}],
           "releases": [{"id": "rel-hits", "title": "Summer Hits 2020", "status": "Official", "date": "2020-06-01",
                         "release-group": {"id": "rg-hits", "primary-type": "Album", "secondary-types": ["Compilation"]},
                         "track-count": 40, "media": [{"position": 2, "format": "CD", "track-count": 20, "track-offset": 6,
                                                       "track": [{"id": "t1", "number": "7", "title": "Ocean Drive (Extended Mix)", "length": 381000}]}]}]},
          {"id": "rec-original", "score": 100, "title": "Ocean Drive", "length": 214000,
           "artist-credit": [{"name": "Kai Rivers"}],
           "releases": [
             {"id": "rel-coastline-deluxe", "title": "Coastline (Deluxe)", "status": "Official", "date": "2020-11-20",
              "release-group": {"id": "rg-coastline", "primary-type": "Album"}, "track-count": 14,
              "media": [{"position": 1, "format": "Digital Media", "track-offset": 2, "track": [{"id": "t2", "number": "3", "title": "Ocean Drive", "length": 214000}]}]},
             {"id": "rel-coastline", "title": "Coastline", "status": "Official", "date": "2019-06-01",
              "release-group": {"id": "rg-coastline", "primary-type": "Album"}, "track-count": 10,
              "media": [{"position": 1, "format": "CD", "track-offset": 2, "track": [{"id": "t3", "number": "3", "title": "Ocean Drive", "length": 214000}]}]},
             {"id": "rel-single", "title": "Ocean Drive", "status": "Official", "date": "2019-03-01",
              "release-group": {"id": "rg-single", "primary-type": "Single"}, "track-count": 2,
              "media": [{"position": 1, "format": "Digital Media", "track-offset": 0, "track": [{"id": "t4", "number": "1", "title": "Ocean Drive", "length": 213500}]}]}]},
          {"id": "rec-live", "score": 100, "title": "Ocean Drive", "length": 215000,
           "artist-credit": [{"name": "Kai Rivers"}],
           "releases": [{"id": "rel-bootleg", "title": "Live in Riga", "status": "Bootleg",
                         "release-group": {"id": "rg-bootleg", "primary-type": "Album", "secondary-types": ["Live"]},
                         "media": [{"position": 1, "track-offset": 0, "track": [{"id": "t5", "number": "1", "title": "Ocean Drive (live)", "length": 215000}]}]}]}
        ]}
        """);

        var found = LookupMatcher.RankSongs(list.Recordings, "Ocean Drive", "Kai Rivers", TimeSpan.FromSeconds(214.4));

        Assert.Equal(["rel-coastline", "rel-single", "rel-bootleg", "rel-hits"], found.Select(c => c.ReleaseId));
        var album = found[0];
        Assert.Equal(("Ocean Drive", "Kai Rivers", "Coastline", 2019, "Album", "CD"), (album.Title, album.Artist, album.Album, album.Year, album.Kind, album.Format));
        Assert.Equal((1, 3, "rec-original", "rg-coastline"), (album.Disc, album.TrackNumber, album.RecordingId, album.ReleaseGroupId));
        Assert.Equal(TimeSpan.FromSeconds(214), album.Length);
        Assert.Equal(("Compilation", 2, 7), (found[3].Kind, found[3].Disc, found[3].TrackNumber));
    }

    [Fact]
    public void AnAlbumSearch_PrefersTheEditionWithAsManyTracks_AndShowsLookAlikesOnce()
    {
        var list = Parse<MbReleaseList>("""
        {"releases": [
          {"id": "deluxe", "score": 100, "title": "Night Signals (Deluxe)", "status": "Official", "date": "2021", "country": "XW",
           "artist-credit": [{"name": "Neon Harbor"}], "release-group": {"id": "rg", "primary-type": "Album"}, "track-count": 8,
           "media": [{"format": "Digital Media", "track-count": 8}]},
          {"id": "bootleg", "score": 100, "title": "Night Signals", "status": "Bootleg", "date": "2019",
           "artist-credit": [{"name": "Neon Harbor"}], "release-group": {"id": "rg", "primary-type": "Album"}, "track-count": 4,
           "media": [{"format": "CD", "track-count": 4}]},
          {"id": "digital", "score": 100, "title": "Night Signals", "status": "Official", "date": "2019-05-17", "country": "XW",
           "artist-credit": [{"name": "Neon Harbor"}], "release-group": {"id": "rg", "primary-type": "Album"}, "track-count": 4,
           "media": [{"format": "Digital Media", "track-count": 4}]},
          {"id": "digital-again", "score": 100, "title": "Night Signals", "status": "Official", "date": "2019-05-20", "country": "XW",
           "artist-credit": [{"name": "Neon Harbor"}], "release-group": {"id": "rg", "primary-type": "Album"}, "track-count": 4,
           "media": [{"format": "Digital Media", "track-count": 4}]},
          {"id": "vinyl", "score": 95, "title": "Night Signals", "status": "Official", "date": "2020", "country": "DE",
           "artist-credit": [{"name": "Neon Harbor"}], "release-group": {"id": "rg", "primary-type": "Album"}, "track-count": 4,
           "media": [{"format": "12\" Vinyl", "track-count": 2}, {"format": "12\" Vinyl", "track-count": 2}]}
        ]}
        """);

        var found = LookupMatcher.RankAlbums(list.Releases, "Night Signals", "Neon Harbor", 4);

        Assert.Equal(["digital", "vinyl", "bootleg", "deluxe"], found.Select(c => c.ReleaseId));
        Assert.Equal(("Night Signals", 2019, "XW", "Digital", 4), (found[0].Album, found[0].Year, found[0].Country, found[0].Format, found[0].TrackCount));
        Assert.Equal("2×12\" Vinyl", found[1].Format);
    }

    // ---------- A release's details

    [Fact]
    public void AnAlbum_IsReadWithItsTracksDiscsArtistsGenreAndFirstYear()
    {
        var release = Parse<MbRelease>(NightSignalsRelease);

        var album = LookupMatcher.ToAlbum(release);

        Assert.Equal(("rel-night", "rg-night", "Night Signals", "Neon Harbor"), (album.ReleaseId, album.ReleaseGroupId, album.Title, album.AlbumArtist));
        Assert.Equal((2019, 2021, "Synthwave; Electronic", true, 2), (album.Year, album.ReleaseYear, album.Genre, album.HasFrontCover, album.DiscCount)); // both well voted
        Assert.Equal(
            [
                new AlbumTrack(1, 1, "Afterglow Avenue", "Neon Harbor", TimeSpan.FromSeconds(214), "r1", "Synth-pop"),
                new AlbumTrack(1, 2, "Static Hearts", "Neon Harbor feat. Luna Park", TimeSpan.FromSeconds(241), "r2", null),
                new AlbumTrack(2, 1, "Harbour Lights", "Neon Harbor", TimeSpan.FromSeconds(199), "r3", null),
                new AlbumTrack(2, 2, "Signal Lost", "Neon Harbor", TimeSpan.FromSeconds(300), "r4", null),
            ],
            album.Tracks);
    }

    // ---------- Matching songs to tracks

    [Fact]
    public void Songs_AreMatchedToTracks_ByTitleOrFileName_TrackNumberAndLength()
    {
        var album = Album(
            new AlbumTrack(1, 1, "Afterglow Avenue", "Neon Harbor", TimeSpan.FromSeconds(214), "r1", null),
            new AlbumTrack(1, 2, "Static Hearts", "Neon Harbor", TimeSpan.FromSeconds(241), "r2", null),
            new AlbumTrack(1, 3, "Harbour Lights", "Neon Harbor", TimeSpan.FromSeconds(199), "r3", null),
            new AlbumTrack(1, 4, "Signal Lost", "Neon Harbor", TimeSpan.FromSeconds(300), "r4", null));
        SongToMatch[] songs =
        [
            new("Unknown Track", null, 1, 0, TimeSpan.FromSeconds(214.4), "01 - Unknown Track.mp3"), // its place and length
            new("static hearts", "Neon Harbor", 0, 0, TimeSpan.Zero, "x.mp3"),                     // its title
            new("Harbor Lights", null, 3, 0, TimeSpan.Zero, "y.mp3"),                              // a spelling apart, in its place
            new("Some Other Song", null, 0, 0, TimeSpan.FromSeconds(120), "z.mp3"),                // not on the album
            new("", null, 0, 0, TimeSpan.FromSeconds(300), "04 Signal Lost.mp3"),                  // its file name
        ];

        var matched = LookupMatcher.MatchSongs(songs, album);

        Assert.Equal([1, 2, 3, 0, 4], matched.Select(t => t?.Number ?? 0));
    }

    [Fact]
    public void EachTrack_GoesToOneSongAtMost_TheMostAlikeFirst()
    {
        var album = Album(new AlbumTrack(1, 1, "Paper Boats", "The Quiet Ferns", TimeSpan.FromSeconds(180), "r1", null));
        SongToMatch[] songs =
        [
            new("Paper Boats (demo)", null, 0, 0, TimeSpan.Zero, "a.mp3"), // alike enough on its own
            new("Paper Boats", null, 0, 0, TimeSpan.FromSeconds(180), "b.mp3"),
        ];

        var matched = LookupMatcher.MatchSongs(songs, album);

        Assert.Null(matched[0]);
        Assert.Same(album.Tracks[0], matched[1]);
    }

    [Fact]
    public void OneSongFromASongSearch_IsTheTrackOfItsRecording_ElseTheTrackAtItsPlace()
    {
        var album = Album(
            new AlbumTrack(1, 1, "Intro", "Midnight Atlas", null, "r-intro", null),
            new AlbumTrack(1, 2, "Paper Planets", "Midnight Atlas", null, "r-planets", null));
        SongToMatch[] song = [new("Track 7", null, 7, 0, TimeSpan.Zero, "track07.mp3")];

        var byRecording = new LookupCandidate { ReleaseId = "rel", RecordingId = "r-planets", Title = "Paper Planets", Artist = "Midnight Atlas", Album = "x" };
        var byPlace = byRecording with { RecordingId = "gone", Disc = 1, TrackNumber = 1 };

        Assert.Equal("Paper Planets", LookupMatcher.MatchSongs(song, album, byRecording)[0]?.Title);
        Assert.Equal("Intro", LookupMatcher.MatchSongs(song, album, byPlace)[0]?.Title);
    }

    [Fact]
    public void Proposals_ChangeTheDiscNumberOnlyWhereItMatters()
    {
        var track = new AlbumTrack(1, 3, "Harbour Lights", "Neon Harbor", null, "r3", "Synth-pop");
        var oneDisc = Album(track) with { Genre = null };
        var twoDiscs = oneDisc with { DiscCount = 2, Genre = "Synthwave" };

        Assert.Equal(new SongProposal("Harbour Lights", "Neon Harbor", "Night Signals", "Neon Harbor", 3, null, 2019, "Synth-pop"),
            LookupMatcher.Propose(oneDisc, track, currentDisc: 0));
        Assert.Equal(1, LookupMatcher.Propose(oneDisc, track, currentDisc: 2).DiscNumber); // a one-disc album has no disc 2
        var onTwoDiscs = LookupMatcher.Propose(twoDiscs, track, currentDisc: 0);
        Assert.Equal(1, onTwoDiscs.DiscNumber);
        Assert.Equal("Synthwave", onTwoDiscs.Genre); // the album's genre before the song's
        Assert.Null(LookupMatcher.Propose(oneDisc with { Year = 0 }, track, 0).Year);
    }

    [Fact]
    public void TitlesCompare_WithoutCaseAccentsPunctuationOrVersionNotes()
    {
        Assert.Equal(0.9, LookupMatcher.Similarity("Don’t Stop (Remastered 2011)", "Don't stop"));
        Assert.Equal(0.9, LookupMatcher.Similarity("Signal Lost - Live at Riga", "Signal Lost"));
        Assert.Equal(0.9, LookupMatcher.Similarity("Ocean Drive feat. Luna Park", "Ocean Drive"));
        Assert.Equal(1, LookupMatcher.Similarity("Žiemos Daina", "ziemos daina"));
        Assert.Equal(0, LookupMatcher.Similarity("Morning Dew", "Slow River"));
        Assert.Equal("ac dc and friends", LookupMatcher.Fold("AC/DC & Friends!"));
        Assert.Equal("R&B; Soul", LookupMatcher.TopGenre([new MbGenre { Name = "r&b", Count = 2 }, new MbGenre { Name = "soul", Count = 1 }]));
        Assert.Equal("Rock", LookupMatcher.TopGenre([new MbGenre { Name = "rock", Count = 5 }, new MbGenre { Name = "pop", Count = 1 }]));
        Assert.Equal("Dream pop; Shoegaze; Indie", LookupMatcher.TopGenre(
            [new MbGenre { Name = "dream pop", Count = 4 }, new MbGenre { Name = "shoegaze", Count = 3 }, new MbGenre { Name = "indie", Count = 2 },
             new MbGenre { Name = "pop", Count = 2 }]));
        Assert.Equal("Synth-pop", LookupMatcher.TopGenre([new MbGenre { Name = "synth-pop", Count = 1 }]));
        Assert.Null(LookupMatcher.TopGenre([]));
    }

    // ---------- Asking MusicBrainz

    [Fact]
    public async Task Questions_WaitTheirTurn_BusyAnswersAreAskedAgain_AndAnswersAreRemembered()
    {
        var server = new FakeServer();
        server.Answer = (request, n) => n == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Json(OceanDriveSearch);
        var client = server.Client(interval: TimeSpan.FromMilliseconds(250));
        var statuses = new List<LookupStatus>();

        var found = await client.FindSongsAsync("Ocean Drive", "Kai Rivers", null, new SyncProgress<LookupStatus>(statuses.Add));

        Assert.Equal("rel-single", found.Single().ReleaseId);
        Assert.Equal(2, server.Requests.Count);
        Assert.True(server.Requests[1].At - server.Requests[0].At >= TimeSpan.FromMilliseconds(200), "the second question waited its turn");
        Assert.Contains(LookupStatus.Busy, statuses);
        var asked = server.Requests[0];
        Assert.StartsWith("Ambertune/", asked.UserAgent);
        Assert.Contains("( https://github.com/BagOfMayo/Ambertune )", asked.UserAgent); // MusicBrainz asks for a contact
        Assert.Equal("application/json", asked.Accept);
        Assert.Equal("/ws/2/recording", asked.Path);
        Assert.Contains("query=recording:\"Ocean Drive\" AND artist:\"Kai Rivers\"", asked.Query);

        await client.FindSongsAsync("Ocean Drive", "Kai Rivers", null);
        Assert.Equal(2, server.Requests.Count); // remembered

        await client.FindSongsAsync("Paper Planets", null, null);
        Assert.Equal(3, server.Requests.Count);
        Assert.True(server.Requests[2].At - server.Requests[1].At >= TimeSpan.FromMilliseconds(200), "MusicBrainz is asked one question at a time");
    }

    [Fact]
    public async Task WhenNothingHasTheExactWords_AnyOfThemAreSearchedFor()
    {
        var server = new FakeServer();
        server.Answer = (_, n) => Json(n == 1 ? """{"recordings": []}""" : OceanDriveSearch);
        var client = server.Client();

        var found = await client.FindSongsAsync("Ocean Drive (feat. Luna Park)", "Kai Rivers feat. Luna Park", null);

        Assert.Single(found);
        Assert.Contains("query=recording:\"Ocean Drive\" AND artist:\"Kai Rivers\"", server.Requests[0].Query); // without "(feat. …)"
        Assert.Contains("query=recording:(Ocean Drive) AND artist:(Kai Rivers)", server.Requests[1].Query);
        Assert.Empty(await client.FindSongsAsync("  ", null, null)); // nothing to search for: nothing asked
        Assert.Equal(2, server.Requests.Count);
    }

    [Fact]
    public async Task Quotes_AndSearchCharacters_CantChangeTheSearch()
    {
        var server = new FakeServer { Answer = (_, _) => Json("""{"releases": []}""") };
        var client = server.Client();

        await client.FindAlbumsAsync("Say \"Hi\" \\ Bye", "AC/DC", 1);

        Assert.Contains("query=release:\"Say \\\"Hi\\\" \\\\ Bye\" AND artist:\"AC/DC\"", server.Requests[0].Query);
        Assert.Contains("query=release:(Say Hi Bye) AND artist:(AC DC)", server.Requests[1].Query);
    }

    [Fact]
    public async Task AStillBusyMusicBrainz_NoConnection_OrAnUnreadableAnswer_EndInAPlainMessage()
    {
        var busy = new FakeServer { Answer = (_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) };
        var client = busy.Client();
        client.MaxAttempts = 3;
        var error = await Assert.ThrowsAsync<LookupException>(() => client.GetAlbumAsync("rel-night"));
        Assert.Equal((LookupFailure.Busy, 3), (error.Reason, busy.Requests.Count));
        Assert.Equal("MusicBrainz is busy right now. Try again in a minute.", error.Message);

        var offline = new FakeServer { Answer = (_, _) => throw new HttpRequestException("No such host is known.") };
        Assert.Equal(LookupFailure.NoConnection, (await Assert.ThrowsAsync<LookupException>(() => offline.Client().GetAlbumAsync("rel-night"))).Reason);

        var gone = new FakeServer { Answer = (_, _) => new HttpResponseMessage(HttpStatusCode.NotFound) };
        Assert.Equal(LookupFailure.NotFound, (await Assert.ThrowsAsync<LookupException>(() => gone.Client().GetAlbumAsync("rel-night"))).Reason);

        var garbled = new FakeServer { Answer = (_, _) => Json("<html>maintenance</html>") };
        var garbledClient = garbled.Client();
        Assert.Equal(LookupFailure.Failed, (await Assert.ThrowsAsync<LookupException>(() => garbledClient.GetAlbumAsync("rel-night"))).Reason);
        await Assert.ThrowsAsync<LookupException>(() => garbledClient.GetAlbumAsync("rel-night"));
        Assert.Equal(2, garbled.Requests.Count); // an answer that can't be read isn't remembered
    }

    [Fact]
    public async Task AnAlbum_IsAskedForWithItsTracksArtistsReleaseGroupAndGenres()
    {
        var server = new FakeServer { Answer = (_, _) => Json(NightSignalsRelease) };

        var album = await server.Client().GetAlbumAsync("rel-night");

        Assert.Equal(4, album.Tracks.Count);
        Assert.Equal("/ws/2/release/rel-night", server.Requests[0].Path);
        Assert.Contains("inc=recordings+artist-credits+release-groups+genres", server.Requests[0].Query);
    }

    [Fact]
    public async Task TheCover_IsTheReleasesOwn_ElseItsReleaseGroups_ElseNone()
    {
        var server = new FakeServer();
        server.Answer = (request, _) => request.RequestUri!.AbsolutePath switch
        {
            "/release/with-front/front-500" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) },
            "/release-group/group-with-front/front-1200" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([4]) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
        var client = server.Client();
        var withFront = Album() with { ReleaseId = "with-front", HasFrontCover = true };
        var groupOnly = Album() with { ReleaseId = "no-front", ReleaseGroupId = "group-with-front", HasFrontCover = false };
        var none = Album() with { ReleaseId = "nothing", ReleaseGroupId = "group-without", HasFrontCover = false };

        Assert.Equal(new byte[] { 1, 2, 3 }, await client.GetFrontCoverAsync(withFront)); // no 1200-pixel one: the 500-pixel one
        Assert.Equal(new byte[] { 4 }, await client.GetFrontCoverAsync(groupOnly));
        Assert.Null(await client.GetFrontCoverAsync(none));
        var asked = server.Requests.Count;
        Assert.Equal(new byte[] { 1, 2, 3 }, await client.GetFrontCoverAsync(withFront));
        Assert.Null(await client.GetFrontCoverAsync(none));
        Assert.Equal(asked, server.Requests.Count); // remembered, also that there's none
        Assert.All(server.Requests, r => Assert.StartsWith("Ambertune/", r.UserAgent));
    }

    // ---------- Helpers

    private const string OceanDriveSearch = """
        {"recordings": [{"id": "rec", "score": 100, "title": "Ocean Drive", "length": 214000, "artist-credit": [{"name": "Kai Rivers"}],
          "releases": [{"id": "rel-single", "title": "Ocean Drive", "status": "Official", "date": "2019",
                        "release-group": {"id": "rg", "primary-type": "Single"},
                        "media": [{"position": 1, "track-offset": 0, "track": [{"id": "t", "number": "1", "title": "Ocean Drive"}]}]}]}]}
        """;

    private const string NightSignalsRelease = """
        {"id": "rel-night", "title": "Night Signals", "status": "Official", "date": "2021-05-17", "country": "XW",
         "artist-credit": [{"name": "Neon Harbor", "joinphrase": ""}],
         "release-group": {"id": "rg-night", "title": "Night Signals", "primary-type": "Album", "secondary-types": [],
                           "first-release-date": "2019-05-17",
                           "genres": [{"name": "electronic", "count": 3}, {"name": "synthwave", "count": 5}]},
         "genres": [{"name": "electronic", "count": 1}],
         "cover-art-archive": {"artwork": true, "front": true, "back": false, "count": 1},
         "media": [
           {"position": 1, "format": "12\" Vinyl", "track-count": 2, "tracks": [
             {"id": "t1", "position": 1, "number": "A1", "title": "Afterglow Avenue", "length": 214000,
              "artist-credit": [{"name": "Neon Harbor"}],
              "recording": {"id": "r1", "title": "Afterglow Avenue", "length": 214000, "genres": [{"name": "synth-pop", "count": 2}]}},
             {"id": "t2", "position": 2, "number": "A2", "title": "Static Hearts", "length": 241000,
              "artist-credit": [{"name": "Neon Harbor", "joinphrase": " feat. "}, {"name": "Luna Park"}],
              "recording": {"id": "r2", "title": "Static Hearts"}}]},
           {"position": 2, "format": "12\" Vinyl", "track-count": 2, "tracks": [
             {"id": "t3", "position": 1, "number": "B1", "title": "Harbour Lights",
              "recording": {"id": "r3", "title": "Harbor Lights", "length": 199000, "artist-credit": [{"name": "Neon Harbor"}]}},
             {"id": "t4", "position": 2, "number": "B2", "title": "Signal Lost", "length": 300000,
              "artist-credit": [{"name": "Neon Harbor"}], "recording": {"id": "r4", "title": "Signal Lost"}}]}
         ]}
        """;

    private static T Parse<T>(string json) => System.Text.Json.JsonSerializer.Deserialize<T>(json)!;

    private static AlbumInfo Album(params AlbumTrack[] tracks) =>
        new("rel", "rg", "Night Signals", "Neon Harbor", 2019, 2019, null, false, 1, tracks);

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>Stands in for MusicBrainz and the Cover Art Archive, and remembers what was asked and when.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public Func<HttpRequestMessage, int, HttpResponseMessage> Answer { get; set; } = (_, _) => new HttpResponseMessage(HttpStatusCode.NotFound);

        public List<(string Path, string Query, string UserAgent, string Accept, TimeSpan At)> Requests { get; } = [];

        public MusicBrainzClient Client(TimeSpan? interval = null) => new(new HttpClient(this))
        {
            MusicBrainzAddress = new Uri("https://mb.test/ws/2/"),
            CoverArtAddress = new Uri("https://caa.test/"),
            MinimumInterval = interval ?? TimeSpan.Zero,
            FirstRetryPause = TimeSpan.FromMilliseconds(10),
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add((uri.AbsolutePath, Uri.UnescapeDataString(uri.Query), request.Headers.UserAgent.ToString(),
                request.Headers.Accept.ToString(), _clock.Elapsed));
            return Task.FromResult(Answer(request, Requests.Count));
        }
    }
}
