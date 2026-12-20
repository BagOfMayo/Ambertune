package io.github.bagofmayo.ambertune.library

import android.content.ContentValues
import android.database.sqlite.SQLiteDatabase
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment

/** Liked songs, playlists and plays in the library database, and the update that adds them to an older one. */
@RunWith(RobolectricTestRunner::class)
class LibraryDatabaseTest {
    private val context = RuntimeEnvironment.getApplication()
    private val name = "library-test.db"

    @After
    fun cleanUp() {
        context.deleteDatabase(name)
    }

    private fun song(n: Int) = Song("content://test/$n", "Song $n.mp3", "Song $n")

    @Test
    fun anOlderLibraryKeepsItsSongsWhenItGetsTheNewTables() {
        // A version 1 library: just the songs.
        context.openOrCreateDatabase(name, 0, null).use { db ->
            db.execSQL(
                "CREATE TABLE songs (uri TEXT PRIMARY KEY NOT NULL, path TEXT NOT NULL, title TEXT NOT NULL, artist TEXT NOT NULL, " +
                    "album TEXT NOT NULL, album_artist TEXT NOT NULL, genre TEXT NOT NULL, year INTEGER NOT NULL, track INTEGER NOT NULL, " +
                    "disc INTEGER NOT NULL, duration_ms INTEGER NOT NULL, size INTEGER NOT NULL, modified INTEGER NOT NULL, " +
                    "added INTEGER NOT NULL, cover TEXT NOT NULL)",
            )
            db.insert("songs", null, ContentValues().apply {
                put("uri", "content://old"); put("path", "Old.mp3"); put("title", "Old"); put("artist", "A"); put("album", "B")
                put("album_artist", ""); put("genre", ""); put("year", 0); put("track", 0); put("disc", 0); put("duration_ms", 1000)
                put("size", 1); put("modified", 1); put("added", 1); put("cover", "")
            })
            db.version = 1
        }
        val database = LibraryDatabase(context, name)
        try {
            assertEquals(listOf("Old"), database.allSongs().map { it.title })
            database.setLiked(listOf("content://old"), 5)
            assertEquals(mapOf("content://old" to 5L), database.likes())
        } finally {
            database.close()
        }
    }

    @Test
    fun likesPlaylistsAndPlaysAreKept() {
        val database = LibraryDatabase(context, name)
        try {
            database.update(listOf(song(1), song(2), song(3)), emptyList())
            database.setLiked(listOf(song(1).uri, song(2).uri), 100)
            database.setLiked(listOf(song(1).uri), 200) // liked already: keeps when it was liked first
            database.setLiked(listOf(song(2).uri), null)
            assertEquals(mapOf(song(1).uri to 100L), database.likes())

            val id = database.createPlaylist("Road trip", 10)
            database.setPlaylistSongs(id, listOf(song(3).uri, song(1).uri))
            database.renamePlaylist(id, "Summer")
            database.setPlaylistCover(id, "abc")
            val other = database.createPlaylist("Empty", 20)
            val lists = database.playlists()
            assertEquals(listOf("Summer", "Empty"), lists.map { it.name })
            assertEquals(listOf(song(3).uri, song(1).uri), lists[0].uris)
            assertEquals("abc", lists[0].cover)
            assertTrue(lists[1].uris.isEmpty())
            database.deletePlaylist(other)
            assertEquals(listOf(id), database.playlists().map { it.id })

            val play = database.addPlay(song(1).uri, 1000, 90_000)
            database.addPlay(song(2).uri, 500, 60_000)
            database.setPlayListened(play, 180_000)
            assertEquals(listOf(song(2).uri to 60_000L, song(1).uri to 180_000L), database.plays().map { it.uri to it.listenedMs })

            // Reading the songs again (another scan) leaves them alone.
            database.update(emptyList(), listOf(song(1).uri))
            assertEquals(1, database.likes().size)
            assertEquals(2, database.plays().size)
        } finally {
            database.close()
        }
    }
}
