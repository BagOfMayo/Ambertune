package io.github.bagofmayo.ambertune.library

import io.github.bagofmayo.ambertune.pairing.TransferFrames
import io.github.bagofmayo.ambertune.pairing.TransferOptions
import io.github.bagofmayo.ambertune.pairing.TransferSong
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File

/**
 * Sending with the PC: the messages (the same as the PC's, Ambertune.Core.Pairing.TransferFrames), which songs go,
 * and the options as restore options (albums apart from liked songs and other pictures).
 */
@RunWith(RobolectricTestRunner::class)
class TransferTest {
    @get:Rule
    val temp = TemporaryFolder()

    private val context = RuntimeEnvironment.getApplication()
    private val databases = ArrayList<LibraryDatabase>()

    @After
    fun cleanUp() {
        databases.forEach { it.close() }
        context.databaseList().filter { it.startsWith("transfer-test") }.forEach { context.deleteDatabase(it) }
    }

    @Test
    fun messagesGoBothWays() {
        val out = ByteArrayOutputStream()
        TransferFrames.write(out, JSONObject().put("type", "library"), byteArrayOf(1, 2, 3))
        TransferFrames.write(out, JSONObject().put("type", "end"))
        assertEquals("{\"type\":\"library\",\"size\":3}\n", String(out.toByteArray(), 0, out.size() - 3 - 15))
        val input = ByteArrayInputStream(out.toByteArray())
        val header = TransferFrames.read(input)!!
        assertEquals("library", header.getString("type"))
        assertArrayEquals(byteArrayOf(1, 2, 3), TransferFrames.readBytes(input, header.getLong("size"), 10))
        assertEquals("end", TransferFrames.read(input)!!.getString("type"))
        assertNull(TransferFrames.read(input)) // closed
    }

    @Test
    fun onlyTheSongsTheOtherSideHasntGo() {
        val mine = listOf(
            TransferSong("Band/Album/01 Song.mp3", "hash-1", 10, "u1"), // there, other capitals
            TransferSong("Moved.mp3", "hash-2", 10, "u2"), // the same sound elsewhere there
            TransferSong("New.mp3", "hash-3", 10, "u3"),
            TransferSong("No fingerprint.mp3", "", 10, "u4"),
        )
        val theirs = TransferFrames.readSongList(
            TransferFrames.songList(
                listOf(TransferSong("band/album/01 song.MP3", "", 1, ""), TransferSong("Somewhere/else.mp3", "hash-2", 1, "")),
                mapOf("New.mp3" to 4L),
            ),
        )
        assertEquals(listOf("New.mp3", "No fingerprint.mp3"), TransferFrames.missing(mine, theirs).map { it.path })
        assertEquals(4L, theirs.partial["new.mp3"])
        // Fingerprints made by other rules don't count: only places do.
        val older = theirs.copy(hashVersion = AudioHash.VERSION - 1)
        assertEquals(listOf("Moved.mp3", "New.mp3", "No fingerprint.mp3"), TransferFrames.missing(mine, older).map { it.path })
    }

    @Test
    fun optionsBecomeRestoreOptions() {
        assertEquals(TransferOptions(), TransferOptions.from(JSONObject()))
        val options = TransferOptions(likes = false, albums = true, pictures = false, replace = true)
        assertEquals(options, TransferOptions.from(options.toJson()))
        val restore = options.toRestore()
        assertTrue(restore.likes && !restore.likedSongs && restore.albums) // only albums' likes
        assertTrue(restore.pictures && !restore.otherPictures) // only album pictures
        assertTrue(restore.wants(PictureKind.Album) && !restore.wants(PictureKind.Artist))
        assertTrue(restore.replace)
    }

    @Test
    fun albumsLeftOutStayAsTheyAre_EvenWhenMadeTheSame() = runBlocking {
        val root = temp.newFolder()
        val db = LibraryDatabase(context, "transfer-test.db").also { databases += it }
        val addresses = FileAddresses(root)
        val covers = CoverStore(temp.newFolder())
        val mine = addresses.uriOf("Mine.mp3")
        db.setLiked(listOf(mine), 7)
        db.setAlbumLiked("here\u001Falbum", 8)
        fun restore(options: TransferOptions) = LibraryPackageReader(reference()).use {
            runBlocking { LibraryRestore(db, covers, addresses).restore(it, options.toRestore(), db.allSongs()) }
        }

        // Made the same without albums: the liked songs are the PC's, the album like here stays.
        restore(TransferOptions(albums = false, replace = true))
        assertFalse(mine in db.likes())
        assertTrue("here\u001Falbum" in db.albumLikes())

        // Made the same with albums but not liked songs: the song like here stays, the albums are the PC's.
        db.setLiked(listOf(mine), 9)
        restore(TransferOptions(likes = false, albums = true, replace = true))
        assertTrue(mine in db.likes())
        assertFalse("here\u001Falbum" in db.albumLikes())
    }

    private fun reference(): File = File(javaClass.classLoader!!.getResource("desktop-reference/pc-backup.ambertune")!!.toURI())
}
