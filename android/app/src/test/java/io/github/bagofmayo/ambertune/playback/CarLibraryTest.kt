package io.github.bagofmayo.ambertune.playback

import io.github.bagofmayo.ambertune.library.LibraryIndex
import io.github.bagofmayo.ambertune.library.Play
import io.github.bagofmayo.ambertune.library.Playlist
import io.github.bagofmayo.ambertune.library.SmartField
import io.github.bagofmayo.ambertune.library.SmartOperator
import io.github.bagofmayo.ambertune.library.SmartRule
import io.github.bagofmayo.ambertune.library.SmartRules
import io.github.bagofmayo.ambertune.library.Song
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** What a car (Android Auto) lists, and what plays when something is picked or said. */
@RunWith(RobolectricTestRunner::class)
class CarLibraryTest {
    private fun song(n: Int, title: String, artist: String, album: String, track: Int = n, genre: String = "") =
        Song("content://m/$n", "$artist/$album/$title.flac", title, artist, album, track = track, genre = genre, cover = if (n % 2 == 0) "c$n" else "")

    private val songs = listOf(
        song(1, "Airbag", "Radiohead", "OK Computer", 1),
        song(2, "Paranoid Android", "Radiohead", "OK Computer", 2),
        song(3, "15 Step", "Radiohead", "In Rainbows", 1),
        song(4, "Ärger", "Die Band", "Erste", 1, genre = "Rock"),
        song(5, "Don't Stop Me Now", "Queen", "Jazz", 12, genre = "Rock"),
    )

    private fun car(
        list: List<Song> = songs,
        playlists: List<Playlist> = emptyList(),
        likes: Map<String, Long> = emptyMap(),
        plays: List<Play> = emptyList(),
    ) = CarLibrary(list, LibraryIndex.build(list), playlists, likes, plays)

    @Test
    fun theCarsTabsAndLists() {
        val car = car()
        assertEquals(listOf("Songs", "Albums", "Artists", "Playlists"), car.children(CarLibrary.ROOT)!!.map { it.title })
        assertTrue(car.children(CarLibrary.ROOT)!!.all { it.browsable && !it.playable && it.icon.isNotEmpty() })
        // Songs: Shuffle all, then every song by title (few songs: no letters).
        val list = car.children(CarLibrary.SONGS)!!
        assertEquals("Shuffle all", list[0].title)
        assertEquals(listOf("15 Step", "Airbag", "Ärger", "Don't Stop Me Now", "Paranoid Android"), list.drop(1).map { it.title })
        // Albums open to their songs in track order; covers come along.
        val ok = car.children(CarLibrary.ALBUMS)!!.first { it.title == "OK Computer" }
        assertTrue(ok.browsable && !ok.playable)
        assertEquals(listOf("Airbag", "Paranoid Android"), car.children(ok.id)!!.map { it.title })
        assertEquals("c2", car.children(ok.id)!![1].cover)
        // Artists: All songs, then their albums.
        val radiohead = car.children(CarLibrary.ARTISTS)!!.first { it.title == "Radiohead" }
        assertEquals(listOf("All songs", "In Rainbows", "OK Computer"), car.children(radiohead.id)!!.map { it.title }.let { listOf(it[0]) + it.drop(1).sorted() })
        assertNull(car.children("nothing/like this"))
    }

    @Test
    fun manySongsAreFiledByLetter() {
        val many = (1..150).map { song(100 + it, (if (it % 3 == 0) "Zebra $it" else if (it % 3 == 1) "Échelle $it" else "9 Lives $it"), "A", "B") }
        val car = car(many)
        val letters = car.children(CarLibrary.SONGS)!!.drop(1)
        assertEquals(listOf("E", "Z", "#"), letters.map { it.title }) // accents filed with their letter, numbers last
        assertEquals("50 songs", letters[0].subtitle)
        assertEquals(50, car.children(letters[2].id)!!.size)
    }

    @Test
    fun pickingASongPlaysItsListFromThere() {
        val car = car()
        val album = car.children(CarLibrary.ALBUMS)!!.first { it.title == "OK Computer" }
        val pick = car.children(album.id)!![1]
        val queue = car.queueFor(pick.id)!!
        assertEquals(listOf("Airbag", "Paranoid Android"), queue.songs.map { it.title })
        assertEquals(1, queue.start)
        assertEquals(pick.title, car.item(pick.id)!!.title) // the car can ask for it again
        val shuffle = car.queueFor(CarLibrary.SHUFFLE)!!
        assertTrue(shuffle.shuffle)
        assertEquals(5, shuffle.songs.size)
        assertNull(car.queueFor("content://m/1")) // the app's own songs aren't the car's
        assertTrue(CarLibrary.isCarId(pick.id))
        assertTrue(!CarLibrary.isCarId("content://m/1"))
    }

    @Test
    fun playlistsLikedRecentAndMostPlayed() {
        val mine = Playlist(7, "Drive", "", listOf("content://m/5", "content://m/1", "content://m/gone"), 0)
        val smart = Playlist(8, "Rock", "", emptyList(), 0, smart = SmartRules(rules = listOf(SmartRule(SmartField.Genre, SmartOperator.Is, "Rock"))))
        val plays = listOf(Play(1, "content://m/3", 100, 1), Play(2, "content://m/3", 200, 1), Play(3, "content://m/1", 300, 1))
        val car = car(playlists = listOf(mine, smart), likes = mapOf("content://m/2" to 5L, "content://m/4" to 9L), plays = plays)
        assertEquals(listOf("Liked songs", "Recently played", "Most played", "Drive", "Rock"), car.children(CarLibrary.PLAYLISTS)!!.map { it.title })
        assertEquals(listOf("Ärger", "Paranoid Android"), car.children(CarLibrary.LIKED)!!.map { it.title }) // newest like first
        assertEquals(listOf("Airbag", "15 Step"), car.children(CarLibrary.RECENT)!!.map { it.title })
        assertEquals(listOf("15 Step", "Airbag"), car.children(CarLibrary.MOST)!!.map { it.title })
        assertEquals(listOf("Don't Stop Me Now", "Airbag"), car.children("playlist/7")!!.map { it.title }) // a gone song is left out
        assertEquals(setOf("Ärger", "Don't Stop Me Now"), car.children("playlist/8")!!.map { it.title }.toSet())
        // Nothing liked or played: those rows aren't shown.
        assertEquals(emptyList<String>(), car().children(CarLibrary.PLAYLISTS)!!.map { it.title })
    }

    @Test
    fun searchAndVoice() {
        val car = car(playlists = listOf(Playlist(7, "Drive", "", listOf("content://m/5"), 0)))
        val found = car.search("radiohead")
        assertEquals("Radiohead", found[0].title) // the artist first
        assertTrue(found.any { it.title == "Airbag" && it.playable })
        assertEquals(listOf("Ärger"), car.search("arger").map { it.title }) // without accents too
        assertTrue(car.search("   ").isEmpty())
        // A song found by search plays with the others found.
        val pick = found.first { it.title == "Paranoid Android" }
        assertEquals("Paranoid Android", car.queueFor(pick.id)!!.let { it.songs[it.start].title })

        assertEquals(3, car.voice("Radiohead")!!.songs.size) // an artist
        assertEquals(listOf("Airbag", "Paranoid Android"), car.voice("ok computer")!!.songs.map { it.title }) // an album
        assertEquals(listOf("Don't Stop Me Now"), car.voice("drive")!!.songs.map { it.title }) // a playlist
        assertEquals(listOf("Don't Stop Me Now"), car.voice("dont stop me now")!!.songs.map { it.title }) // a song, said without the '
        assertTrue(car.voice("")!!.shuffle) // "play music on Ambertune"
        assertNull(car.voice("nothing like this at all"))
        assertNotNull(car.item(CarLibrary.SONGS))
    }
}
