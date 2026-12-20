package io.github.bagofmayo.ambertune.library.lookup

import com.sun.net.httpserver.HttpServer
import io.github.bagofmayo.ambertune.library.FileNamePattern
import io.github.bagofmayo.ambertune.library.tags.FileTags
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import java.net.InetSocketAddress

/** Find online, as the PC's LookupTests: ranking, reading an album, matching songs to tracks, asking politely. */
@RunWith(RobolectricTestRunner::class)
class LookupTest {
    @Test
    fun aSongSearchPutsTheOriginalAlbumAboveRemixesCompilationsAndBootlegs() {
        val list = MbJson.recordings(JSONObject(
            """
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
            """,
        ))
        val found = LookupMatcher.rankSongs(list, "Ocean Drive", "Kai Rivers", 214_400)
        assertEquals(listOf("rel-coastline", "rel-single", "rel-bootleg", "rel-hits"), found.map { it.releaseId })
        val album = found[0]
        assertEquals(listOf("Ocean Drive", "Kai Rivers", "Coastline", 2019, "Album", "CD"), listOf(album.title, album.artist, album.album, album.year, album.kind, album.format))
        assertEquals(listOf(1, 3, "rec-original", "rg-coastline"), listOf(album.disc, album.trackNumber, album.recordingId, album.releaseGroupId))
        assertEquals(214_000L, album.lengthMs)
        assertEquals(listOf("Compilation", 2, 7), listOf(found[3].kind, found[3].disc, found[3].trackNumber))
    }

    @Test
    fun anAlbumSearchPrefersTheEditionWithAsManyTracksAndShowsLookAlikesOnce() {
        val list = MbJson.releases(JSONObject(
            """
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
            """,
        ))
        val found = LookupMatcher.rankAlbums(list, "Night Signals", "Neon Harbor", 4)
        assertEquals(listOf("digital", "vinyl", "bootleg", "deluxe"), found.map { it.releaseId })
        assertEquals(listOf("Night Signals", 2019, "XW", "Digital", 4), listOf(found[0].album, found[0].year, found[0].country, found[0].format, found[0].trackCount))
        assertEquals("2×12\" Vinyl", found[1].format)
    }

    @Test
    fun anAlbumIsReadWithItsTracksDiscsArtistsGenreAndFirstYear() {
        val album = LookupMatcher.toAlbum(MbJson.release(JSONObject(NIGHT_SIGNALS)))
        assertEquals(listOf("rel-night", "rg-night", "Night Signals", "Neon Harbor"), listOf(album.releaseId, album.releaseGroupId, album.title, album.albumArtist))
        assertEquals(listOf(2019, 2021, "Synthwave; Electronic", true, 2), listOf(album.year, album.releaseYear, album.genre, album.hasFrontCover, album.discCount))
        assertEquals(
            listOf(
                AlbumTrack(1, 1, "Afterglow Avenue", "Neon Harbor", 214_000, "r1", "Synth-pop"),
                AlbumTrack(1, 2, "Static Hearts", "Neon Harbor feat. Luna Park", 241_000, "r2", null),
                AlbumTrack(2, 1, "Harbour Lights", "Neon Harbor", 199_000, "r3", null),
                AlbumTrack(2, 2, "Signal Lost", "Neon Harbor", 300_000, "r4", null),
            ),
            album.tracks,
        )
    }

    @Test
    fun songsAreMatchedToTracksByTitleOrFileNameTrackNumberAndLength() {
        val album = album(
            AlbumTrack(1, 1, "Afterglow Avenue", "Neon Harbor", 214_000, "r1", null),
            AlbumTrack(1, 2, "Static Hearts", "Neon Harbor", 241_000, "r2", null),
            AlbumTrack(1, 3, "Harbour Lights", "Neon Harbor", 199_000, "r3", null),
            AlbumTrack(1, 4, "Signal Lost", "Neon Harbor", 300_000, "r4", null),
        )
        val songs = listOf(
            SongToMatch("Unknown Track", null, 1, 0, 214_400, "01 - Unknown Track.mp3"),
            SongToMatch("static hearts", "Neon Harbor", 0, 0, 0, "x.mp3"),
            SongToMatch("Harbor Lights", null, 3, 0, 0, "y.mp3"),
            SongToMatch("Some Other Song", null, 0, 0, 120_000, "z.mp3"),
            SongToMatch("", null, 0, 0, 300_000, "04 Signal Lost.mp3"),
        )
        assertEquals(listOf(1, 2, 3, 0, 4), LookupMatcher.matchSongs(songs, album).map { it?.number ?: 0 })
    }

    @Test
    fun eachTrackGoesToOneSongAtMostTheMostAlikeFirst() {
        val album = album(AlbumTrack(1, 1, "Paper Boats", "The Quiet Ferns", 180_000, "r1", null))
        val matched = LookupMatcher.matchSongs(
            listOf(SongToMatch("Paper Boats (demo)", null, 0, 0, 0, "a.mp3"), SongToMatch("Paper Boats", null, 0, 0, 180_000, "b.mp3")),
            album,
        )
        assertNull(matched[0])
        assertSame(album.tracks[0], matched[1])
    }

    @Test
    fun oneSongFromASongSearchIsTheTrackOfItsRecordingElseTheTrackAtItsPlace() {
        val album = album(AlbumTrack(1, 1, "Intro", "Midnight Atlas", null, "r-intro", null), AlbumTrack(1, 2, "Paper Planets", "Midnight Atlas", null, "r-planets", null))
        val song = listOf(SongToMatch("Track 7", null, 7, 0, 0, "track07.mp3"))
        val byRecording = LookupCandidate("rel", null, "r-planets", "Paper Planets", "Midnight Atlas", "x", 0, null, null, null, null, 0, rank = 0.0)
        val byPlace = byRecording.copy(recordingId = "gone", disc = 1, trackNumber = 1)
        assertEquals("Paper Planets", LookupMatcher.matchSongs(song, album, byRecording)[0]?.title)
        assertEquals("Intro", LookupMatcher.matchSongs(song, album, byPlace)[0]?.title)
    }

    @Test
    fun proposalsChangeTheDiscNumberOnlyWhereItMatters() {
        val track = AlbumTrack(1, 3, "Harbour Lights", "Neon Harbor", null, "r3", "Synth-pop")
        val oneDisc = album(track).copy(genre = null)
        val twoDiscs = oneDisc.copy(discCount = 2, genre = "Synthwave")
        assertEquals(SongProposal("Harbour Lights", "Neon Harbor", "Night Signals", "Neon Harbor", 3, null, 2019, "Synth-pop"), LookupMatcher.propose(oneDisc, track, 0))
        assertEquals(1, LookupMatcher.propose(oneDisc, track, 2).discNumber)
        val onTwo = LookupMatcher.propose(twoDiscs, track, 0)
        assertEquals(1, onTwo.discNumber)
        assertEquals("Synthwave", onTwo.genre)
        assertNull(LookupMatcher.propose(oneDisc.copy(year = 0), track, 0).year)
    }

    @Test
    fun titlesCompareWithoutCaseAccentsPunctuationOrVersionNotes() {
        assertEquals(0.9, LookupMatcher.similarity("Don’t Stop (Remastered 2011)", "Don't stop"), 0.0)
        assertEquals(0.9, LookupMatcher.similarity("Signal Lost - Live at Riga", "Signal Lost"), 0.0)
        assertEquals(0.9, LookupMatcher.similarity("Ocean Drive feat. Luna Park", "Ocean Drive"), 0.0)
        assertEquals(1.0, LookupMatcher.similarity("Žiemos Daina", "ziemos daina"), 0.0)
        assertEquals(0.0, LookupMatcher.similarity("Morning Dew", "Slow River"), 0.0)
        assertEquals("ac dc and friends", LookupMatcher.fold("AC/DC & Friends!"))
        assertEquals("R&B; Soul", LookupMatcher.topGenre(listOf(MbGenre("r&b", 2), MbGenre("soul", 1))))
        assertEquals("Rock", LookupMatcher.topGenre(listOf(MbGenre("rock", 5), MbGenre("pop", 1))))
        assertEquals("Dream pop; Shoegaze; Indie", LookupMatcher.topGenre(listOf(MbGenre("dream pop", 4), MbGenre("shoegaze", 3), MbGenre("indie", 2), MbGenre("pop", 2))))
        assertEquals("Synth-pop", LookupMatcher.topGenre(listOf(MbGenre("synth-pop", 1))))
        assertNull(LookupMatcher.topGenre(emptyList()))
    }

    /** A local stand-in for MusicBrainz: busy once, then the answer; every question must name Ambertune and its page. */
    @Test
    fun questionsNameAmbertuneBusyAnswersAreAskedAgainAndAnswersAreRemembered() = runBlocking {
        val asked = ArrayList<String>()
        val agents = ArrayList<String>()
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { exchange ->
            asked += exchange.requestURI.toString()
            agents += exchange.requestHeaders.getFirst("User-Agent").orEmpty()
            val body = if (asked.size == 1) "" else
                """{"recordings": [{"id": "rec", "score": 100, "title": "Ocean Drive", "length": 214000, "artist-credit": [{"name": "Kai Rivers"}],
                  "releases": [{"id": "rel-single", "title": "Ocean Drive", "status": "Official", "date": "2019",
                  "release-group": {"id": "rg", "primary-type": "Single"},
                  "media": [{"position": 1, "track-offset": 0, "track": [{"id": "t", "number": "1", "title": "Ocean Drive"}]}]}]}]}"""
            val bytes = body.toByteArray()
            exchange.sendResponseHeaders(if (asked.size == 1) 503 else 200, if (bytes.isEmpty()) -1 else bytes.size.toLong())
            if (bytes.isNotEmpty()) exchange.responseBody.use { it.write(bytes) } else exchange.close()
        }
        server.start()
        try {
            val client = MusicBrainzClient("1.2.3")
            client.musicBrainzAddress = "http://127.0.0.1:${server.address.port}/ws/2/"
            val first = client.findSongs("Ocean Drive (Remastered)", "Kai Rivers", null)
            val again = client.findSongs("Ocean Drive (Remastered)", "Kai Rivers", null)
            assertEquals(listOf("rel-single"), first.map { it.releaseId })
            assertEquals(first, again)
            assertEquals(2, asked.size) // busy, then the answer; the second search was remembered
            assertTrue(asked[1], asked[1].contains("recording%3A%22Ocean%20Drive%22%20AND%20artist%3A%22Kai%20Rivers%22"))
            assertTrue(agents.all { it == "Ambertune/1.2.3 ( https://github.com/BagOfMayo/Ambertune )" })
        } finally {
            server.stop(0)
        }
    }

    @Test
    fun noConnectionEndsInAPlainReason() = runBlocking {
        val client = MusicBrainzClient("1")
        client.musicBrainzAddress = "http://127.0.0.1:1/ws/2/"
        val failure = runCatching { client.findSongs("Song", null, null) }.exceptionOrNull()
        assertEquals(LookupFailure.NoConnection, (failure as LookupException).reason)
    }

    // ---- The file name pattern, as the PC's FileNamePatternTests

    private val full = FileTags("Ocean Drive", "Kai Rivers", "Sunset Tapes", "Various Artists", 3, 2, 2022, "Synthwave")

    @Test
    fun patternsFillInTheFieldsAndLeaveOutMissingOnes() {
        val cases = mapOf(
            "{artist} - {title}" to "Kai Rivers - Ocean Drive",
            "{track}. {title}" to "03. Ocean Drive",
            "{albumartist} - {album} - {track} - {title}" to "Various Artists - Sunset Tapes - 03 - Ocean Drive",
            "{title} ({year}) [{genre}]" to "Ocean Drive (2022) [Synthwave]",
            "{disc}-{track} {artist} - {title}" to "2-03 Kai Rivers - Ocean Drive",
            "{ Artist } - {TITLE}" to "Kai Rivers - Ocean Drive",
        )
        for ((pattern, expected) in cases) assertEquals(pattern, expected, FileNamePattern.apply(pattern, full))
        val bare = FileTags("Ocean Drive", null, null, null, 0, 0, 0, null)
        for (pattern in listOf("{artist} - {title}", "{track}. {artist} - {title}", "{title} ({year})", "[{year}] {artist} - {title}", "{artist} - {album} - {title}", "{title} [{album}] ({genre})")) {
            assertEquals(pattern, "Ocean Drive", FileNamePattern.apply(pattern, bare))
        }
        assertEquals("Kai Rivers - Ocean Drive", FileNamePattern.apply("{track}. {artist} - {title}", full.copy(track = 0)))
        assertEquals("03 - Ocean Drive", FileNamePattern.apply("{track}. {artist} - {title}", full.copy(artist = null)))
        assertEquals("Kai Rivers - Ocean Drive", FileNamePattern.apply("{artist} - {album} - {title}", full.copy(album = null)))
        assertEquals("Kai Rivers - Ocean Drive [Synthwave]", FileNamePattern.apply("{artist} - {title} ({year}) [{genre}]", full.copy(year = 0)))
        assertEquals("Music - Ocean Drive", FileNamePattern.apply("Music - {title}", full.copy(artist = null)))
        assertEquals("Kai Rivers - Ocean Drive", FileNamePattern.apply("{albumartist} - {title}", full.copy(albumArtist = null)))
        assertEquals("AC-DC - Back - Forth", FileNamePattern.apply(null, full.copy(artist = "AC/DC", title = "Back / Forth")))
        assertEquals("CON - Song", FileNamePattern.apply(null, full.copy(artist = "CON", title = "Song")))
        assertNull(FileNamePattern.apply("{artist} - {title}", full.copy(title = " ")))
    }

    @Test
    fun invalidPatternsAreExplainedAndFallBackToTheDefault() {
        for (pattern in listOf(null, "", "{oops} - {title}", "{artist} - {album}", "{artist} - {title", "artist} - {title}", "{artist}/{title}", "{artist}: {title}")) {
            assertNotNull(pattern, FileNamePattern.validate(pattern))
            assertEquals(FileNamePattern.DEFAULT, FileNamePattern.orDefault(pattern))
            assertEquals("Kai Rivers - Ocean Drive", FileNamePattern.apply(pattern, full))
        }
        assertEquals(FileNamePattern.Problem.NoTitle, FileNamePattern.validate("{artist} - {album}"))
        assertEquals(FileNamePattern.Problem.UnknownField("oops"), FileNamePattern.validate("{oops} {title}"))
        assertEquals(FileNamePattern.Problem.BadCharacters(":"), FileNamePattern.validate("{artist}: {title}"))
        assertNull(FileNamePattern.validate(" {track}. {title} "))
        assertEquals("{track}. {title}", FileNamePattern.orDefault(" {track}. {title} "))
    }

    private fun album(vararg tracks: AlbumTrack) = AlbumInfo("rel", "rg", "Night Signals", "Neon Harbor", 2019, 2019, null, false, 1, tracks.toList())

    private companion object {
        const val NIGHT_SIGNALS = """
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
        """
    }
}
