package io.github.bagofmayo.ambertune.library

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import java.io.File

/**
 * The phone gives the same audio fingerprints and album and artist keys as the PC app. The expected values were made
 * by the PC app's own code (tools/desktop-reference, on the files tools/make_audiohash_fixtures.py makes, and the songs
 * in tools/desktop-reference/library-cases.json).
 */
@RunWith(RobolectricTestRunner::class)
class DesktopReferenceTest {
    private fun resource(name: String): File = File(javaClass.classLoader!!.getResource(name)!!.toURI())

    private fun json(name: String) = resource("desktop-reference/$name").readText()

    @Test
    fun fingerprintsAreThePcs() {
        val expected = JSONObject(json("audiohash.json"))
        assertEquals(AudioHash.VERSION, expected.getInt("audioHashVersion"))
        val files = expected.getJSONObject("files")
        val folder = resource("audiohash")
        val names = folder.list()!!.sorted()
        assertEquals("every file has the PC's result", files.keys().asSequence().sorted().toList(), names)
        val wrong = names.filter { AudioHash.compute(File(folder, it)) != files.getString(it) }
        assertEquals("files whose fingerprint differs from the PC's", emptyList<String>(), wrong)
    }

    @Test
    fun theSameSoundWithOtherTagsHasTheSameFingerprint() {
        val folder = resource("audiohash")
        val plain = AudioHash.compute(File(folder, "mp3-plain.mp3"))
        for (name in listOf("mp3-id3v2-id3v1.mp3", "mp3-other-tags.mp3", "mp3-every-trailing-tag.mp3", "mp3-two-id3v2-zeros-between.mp3")) {
            assertEquals(name, plain, AudioHash.compute(File(folder, name)))
        }
        assertEquals(AudioHash.compute(File(folder, "flac.flac")), AudioHash.compute(File(folder, "flac-with-id3.flac")))
        // An empty file: SHA-256 of nothing.
        assertEquals("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", AudioHash.compute(File(folder, "empty.mp3")))
    }

    @Test
    fun albumAndArtistKeysAreThePcs() {
        val cases = JSONArray(json("library.json"))
        for (c in 0 until cases.length()) {
            val case = cases.getJSONObject(c)
            val name = case.getString("name")
            val input = case.getJSONArray("songs")
            val songs = (0 until input.length()).map { i ->
                val s = input.getJSONObject(i)
                Song(
                    uri = "content://test/$i",
                    path = s.getString("path"),
                    title = s.optString("title"),
                    artist = s.optString("artist", Song.UNKNOWN_ARTIST),
                    album = s.optString("album", Song.UNKNOWN_ALBUM),
                    albumArtist = s.optString("albumArtist"),
                    track = s.optInt("track"),
                    disc = s.optInt("disc"),
                    year = s.optInt("year"),
                    genre = s.optString("genre"),
                )
            }
            fun ids(list: List<Song>) = list.map { it.uri.substringAfterLast('/').toInt() }.sorted()
            fun ids(array: JSONArray) = (0 until array.length()).map { array.getInt(it) }.sorted()

            val index = LibraryIndex.build(songs)
            val expectedAlbums = case.getJSONArray("albums").objects().map {
                listOf(it.getString("key"), it.getString("title"), it.getString("artist"), it.getBoolean("unknown"), ids(it.getJSONArray("songs")))
            }.sortedBy { it.toString() }
            val albums = index.albums.map { listOf(it.key, it.title, it.artist, it.isUnknown, ids(it.songs)) }.sortedBy { it.toString() }
            assertEquals("$name: albums", expectedAlbums.joinToString("\n"), albums.joinToString("\n"))

            fun groups(array: JSONArray) = array.objects().map { it.getString("key") to ids(it.getJSONArray("songs")) }
            val expectedArtists = case.getJSONArray("artists").objects().map {
                listOf(it.getString("key"), it.getString("name"), it.getBoolean("unknown"), ids(it.getJSONArray("songs")),
                    groups(it.getJSONArray("albums")), groups(it.getJSONArray("featured")))
            }.sortedBy { it.toString() }
            val artists = index.artists.map { a ->
                listOf(a.key, a.name, a.isUnknown, ids(a.songs), a.albums.map { it.key to ids(it.songs) }, a.featuredAlbums.map { it.key to ids(it.songs) })
            }.sortedBy { it.toString() }
            assertEquals("$name: artists", expectedArtists.joinToString("\n"), artists.joinToString("\n"))

            // Genres and years, in the PC's order (their albums as a set: albums of the same year are in A-to-Z order,
            // and Android's and Windows' alphabets differ for letters like full-width ones).
            fun tags(array: JSONArray?) = array?.objects().orEmpty().map {
                listOf(it.getString("key"), it.getString("name"), it.getBoolean("unknown"), ids(it.getJSONArray("songs")),
                    it.getJSONArray("albums").let { a -> (0 until a.length()).map { i -> a.getString(i) } }.sorted())
            }
            fun tags(groups: List<TagGroup>) = groups.map { listOf(it.key, it.name, it.isUnknown, ids(it.songs), it.albums.map { a -> a.key }.sorted()) }
            assertEquals("$name: genres", tags(case.optJSONArray("genres")).joinToString("\n"), tags(index.genres).joinToString("\n"))
            assertEquals("$name: years", tags(case.optJSONArray("years")).joinToString("\n"), tags(index.years).joinToString("\n"))
        }
    }

    private fun JSONArray.objects() = (0 until length()).map { getJSONObject(it) }
}
