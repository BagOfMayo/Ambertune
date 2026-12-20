package io.github.bagofmayo.ambertune.library

import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import java.time.Instant

/** Smart playlists (checked against the PC's own engine), .m3u files, the song page's lists, and the database's version 5. */
@RunWith(RobolectricTestRunner::class)
class SmartAndM3uTest {
    private val context = RuntimeEnvironment.getApplication()
    private val name = "smart-test.db"
    private var db: LibraryDatabase? = null

    @After
    fun cleanUp() {
        db?.close()
        context.deleteDatabase(name)
    }

    private fun reference(): JSONObject =
        JSONObject(javaClass.classLoader!!.getResourceAsStream("desktop-reference/smart.json")!!.use { it.readBytes() }.toString(Charsets.UTF_8))

    @Test
    fun smartPlaylistsPickTheSameSongsInTheSameOrderAsThePc() {
        val ref = reference()
        val now = Instant.parse(ref.getString("now")).toEpochMilli()
        val day = 86_400_000L
        val json = ref.getJSONArray("songs")
        val songs = (0 until json.length()).map { i ->
            val s = json.getJSONObject(i)
            // The PC's full path, so Random's order (a hash of the path) can be compared too.
            Song(
                uri = "song:$i", path = s.getString("path"), title = s.getString("title"), artist = s.getString("artist"), album = s.getString("album"),
                genre = s.getString("genre"), year = s.getInt("year"), track = s.getInt("track"), disc = s.getInt("disc"),
                durationMs = s.getLong("seconds") * 1000, added = now - s.getLong("addedDaysAgo") * day,
            )
        }
        val likes = (0 until json.length()).filter { json.getJSONObject(it).getBoolean("liked") }.associate { "song:$it" to now - day }
        val plays = ref.getJSONArray("plays").let { a -> (0 until a.length()).map { val p = a.getJSONArray(it); Play(it.toLong(), "song:${p.getInt(0)}", now - p.getLong(1) * day, p.getLong(2) * 1000) } }
        val short = ref.getJSONArray("shortListens").let { a -> (0 until a.length()).map { val p = a.getJSONArray(it); ShortListen("song:${p.getInt(0)}", 0, p.getLong(1) * 1000) } }
        val stats = SmartPlaylists.statsFrom(plays, short)
        val sets = ref.getJSONArray("sets")
        for (i in 0 until sets.length()) {
            val set = sets.getJSONObject(i)
            val rules = SmartRules.fromJson(set.getJSONObject("rules"))!!
            val expected = set.getJSONArray("songs").let { a -> (0 until a.length()).map { a.getInt(it) } }
            val actual = SmartPlaylists.select(rules, songs, stats, likes, now).map { songs.indexOf(it) }
            assertEquals("set $i: ${set.getJSONObject("rules")}", expected, actual)
            // The rules come back from the phone's JSON as they were.
            assertEquals(rules, SmartRules.fromJson(rules.toJson()))
        }
    }

    @Test
    fun rulesNeedTheirValues() {
        assertTrue(SmartPlaylists.isComplete(SmartRule(SmartField.Liked, SmartOperator.Is)))
        assertTrue(!SmartPlaylists.isComplete(SmartRule(SmartField.Genre, SmartOperator.Contains, " ")))
        assertTrue(!SmartPlaylists.isComplete(SmartRule(SmartField.Rating, SmartOperator.AtLeast, "6")))
        assertTrue(!SmartPlaylists.isComplete(SmartRule(SmartField.Plays, SmartOperator.Contains, "3"))) // not one of its operators
        assertEquals(210L, SmartPlaylists.length("3:30"))
        assertEquals(210L, SmartPlaylists.length("3,5"))
        assertEquals(3720L, SmartPlaylists.length("1:02:00"))
        assertNull(SmartPlaylists.length("3:x"))
        assertNull(SmartRules.fromJson("not json"))
    }

    @Test
    fun m3uFilesGoBothWays() {
        val a = Song("a", "Neon Harbor/Night/01 Afterglow.mp3", "Afterglow", "Neon Harbor", durationMs = 214_000)
        val b = Song("b", "Loose/Song – Two.flac", "Two", "Zed", durationMs = 100_000)
        val c = Song("c", "Elsewhere/Two.flac", "Two", "Zed", durationMs = 300_000)
        val text = M3uPlaylist.write("Road\ntrip", listOf(a.path to a, "Gone/Away.mp3" to null))
        assertEquals("#EXTM3U\r\n#PLAYLIST:Road trip\r\n#EXTINF:214,Neon Harbor - Afterglow\r\nNeon Harbor/Night/01 Afterglow.mp3\r\nGone/Away.mp3\r\n", text)

        val file = M3uPlaylist.read(
            (
                "\uFEFF#EXTM3U\n#PLAYLIST:From the PC\n" +
                    "#EXTINF:214,Neon Harbor - Afterglow\nD:\\Music\\Neon Harbor\\Night\\01 Afterglow.mp3\n" + // a PC's full path
                    "#EXTINF:290 tvg-name=\"x\",Zed - Two\nE:\\Other\\Two.flac\n" + // by file name, the closest length
                    "#EXTINF:99,zed  -  TWO\nsomewhere/else.mp3\n" + // by "Artist - Title"
                    "http://radio.example/stream\n" + // a web address: skipped
                    "missing.mp3\n"
                ).toByteArray(),
            "playlist.m3u8",
        )
        assertEquals("From the PC", file.name)
        assertEquals(1, file.skipped)
        val songs = listOf(a, b, c)
        assertEquals(listOf("a", "c", "b", null), file.entries.map { M3uPlaylist.match(it, songs)?.uri })
        // An old .m3u in Windows' Western code page.
        val old = M3uPlaylist.read("Café/Song.mp3\n".toByteArray(Charsets.ISO_8859_1), "old.m3u")
        assertEquals("Café/Song.mp3", old.entries.single().path)
        assertEquals("old", old.name)
    }

    @Test
    fun theSongPageListsTheArtistsOtherSongsAndAlbums() {
        fun song(i: Int, artist: String, album: String, year: Int, genre: String = "") =
            Song("s$i", "$artist/$album/$i.mp3", "Song $i", artist, album = album, year = year, track = i, genre = genre)
        val songs = listOf(
            song(1, "Band", "First", 2010, "Rock"), song(2, "Band", "First", 2010), song(3, "Band", "Second", 2015),
            song(4, "Other feat. Band", "Guest", 2020), song(5, "Other", "Rocky", 2018, "rock"), song(6, "Third", "Pop", 2019, "Pop"),
        )
        val index = LibraryIndex.build(songs)
        val band = index.artistNamed("Band")!!
        val plays = mapOf("s3" to 2, "s4" to 1)
        assertEquals(listOf("s3", "s4", "s2"), MoreByArtist.order(band.songs, songs[0], plays).map { it.uri })
        val likeIt = MoreByArtist.albumsLikeIt(index, band, songs[0], plays)
        assertEquals(listOf("Second", "Guest"), likeIt.map { it.title })
        // Under three albums: one of the song's genre comes after them.
        assertEquals(listOf("Second", "Guest", "Rocky"), MoreByArtist.withSameGenre(likeIt, index, songs[0], plays).map { it.title })
    }

    @Test
    fun version5KeepsAlbumLikesPicturesAndPlaylistsOrderLikesAndRules() {
        val database = LibraryDatabase(context, name).also { db = it }
        database.setAlbumLiked("band\u001Falbum", 5)
        database.setAlbumLiked("other\u001Fx", 6)
        database.setAlbumLiked("other\u001Fx", null)
        assertEquals(mapOf("band\u001Falbum" to 5L), database.albumLikes())
        database.setPicture(PictureKind.Artist, "band", "abc")
        database.setPicture(PictureKind.Artist, "band", "def")
        database.setPicture(PictureKind.Year, "decade\u001F1990", "ghi")
        assertEquals(setOf(OwnPicture(PictureKind.Artist, "band", "def"), OwnPicture(PictureKind.Year, "decade\u001F1990", "ghi")), database.pictures().toSet())

        val rules = SmartRules(false, listOf(SmartRule(SmartField.Genre, SmartOperator.Is, "Rock")), 10, SmartOrder.Random, 99)
        val first = database.createPlaylist("First", 1)
        val smart = database.createPlaylist("Smart", 2, smart = rules, liked = 7)
        val third = database.createPlaylist("Third", 3)
        assertEquals(listOf("First", "Smart", "Third"), database.playlists().map { it.name }) // new ones last
        database.setPlaylistOrder(listOf(third, first, smart))
        database.setPlaylistLiked(first, 8)
        val list = database.playlists()
        assertEquals(listOf("Third", "First", "Smart"), list.map { it.name })
        assertEquals(listOf(null, 8L, 7L), list.map { it.liked })
        assertEquals(rules, list.last().smart)
        database.setPlaylistRules(smart, null)
        assertTrue(!database.playlists().last().isSmart)
    }

    @Test
    fun theNewPartsTravelInLibraryFiles() {
        val a = Song("a", "Band/Album/01.mp3", "One", "Band", album = "Album")
        val rules = SmartRules(rules = listOf(SmartRule(SmartField.Plays, SmartOperator.AtLeast, "2")), order = SmartOrder.MostPlayed, limit = 5)
        val folder = java.nio.file.Files.createTempDirectory("pictures").toFile()
        val pictureFile = java.io.File(folder, "pic").apply { writeBytes(byteArrayOf(1, 2, 3)) }
        val out = java.io.ByteArrayOutputStream()
        val counts = LibraryPackageWriter.write(
            out,
            BackupSnapshot(
                listOf(a),
                listOf(Playlist(1, "Mine", "", listOf("a"), 10, "4d3b1c2a-1111-4222-8333-944455556666", 10, liked = 11), Playlist(2, "Top", "", emptyList(), 12, "9e8d7c6b-2222-4333-8444-a55566667777", 12, smart = rules)),
                emptyMap(), emptyList(), emptyList(),
                mapOf("band\u001Falbum" to 13L), listOf(OwnPicture(PictureKind.Artist, "band", "pic")),
            ),
            pathOf = { null }, pictureFile = { if (it == "pic") pictureFile else null }, createdBy = "test", libraryId = "id",
        )
        assertEquals(1, counts.likedAlbums)
        assertEquals(1, counts.pictures)
        val file = java.io.File(folder, "x.ambertune").apply { writeBytes(out.toByteArray()) }
        try {
            LibraryPackageReader(file).use { reader ->
                val library = reader.library()
                assertEquals(listOf(11L, null), library.playlists.map { it.liked })
                assertEquals(listOf(null, rules), library.playlists.map { it.smart })
                assertEquals(listOf(emptyList(), emptyList<Int>()).first(), library.playlists[1].songs)
                assertEquals(listOf(PackageAlbumLike("band\u001Falbum", 13)), library.albumLikes)
                assertEquals(listOf(PackagePicture("Artist", "band", "pictures/pic")), library.pictures)
                assertEquals(listOf<Byte>(1, 2, 3), reader.picture("pictures/pic")!!.toList())
            }
        } finally {
            folder.deleteRecursively()
        }
    }

    @Suppress("unused")
    private fun ids(a: JSONArray) = (0 until a.length()).map { a.getInt(it) }
}
