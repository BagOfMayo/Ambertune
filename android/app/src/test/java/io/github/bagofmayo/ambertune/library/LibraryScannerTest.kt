package io.github.bagofmayo.ambertune.library

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.Color
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.GraphicsMode
import java.io.File
import java.io.FileNotFoundException
import java.io.ByteArrayOutputStream
import java.util.concurrent.atomic.AtomicInteger

/**
 * Scanning a music folder into the library database: song info from tags or file names, covers from the files or
 * the folder, and quick rescans that read only new and changed files. The folder is a temporary one on the PC.
 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class LibraryScannerTest {
    @get:Rule
    val temp = TemporaryFolder()

    private val music by lazy { temp.newFolder("Music") }
    private val covers by lazy { CoverStore(temp.newFolder("covers")) }

    /** Pretend tags: by file name. Files not listed have no tags. Counts how many files were read. */
    private class FakeTags(val tags: MutableMap<String, SongTags> = mutableMapOf()) : TagReader {
        val reads = AtomicInteger()
        override fun read(file: MusicFile): SongTags? {
            reads.incrementAndGet()
            return tags[file.path.substringAfterLast('/')]
        }
    }

    private fun file(path: String, bytes: Int = 1000, modified: Long = 1_700_000_000_000): File =
        File(music, path).apply {
            parentFile!!.mkdirs()
            writeBytes(ByteArray(bytes))
            setLastModified(modified)
        }

    private fun picture(color: Int, size: Int = 900): ByteArray {
        val bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
        Canvas(bitmap).drawColor(color)
        return ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    }

    private fun scanner(tags: TagReader, now: Long = 1_800_000_000_000) =
        LibraryScanner(FileMusicSource(music), tags, covers) { now }

    @Test
    fun songInfoComesFromTagsOrTheFileName() = runBlocking {
        file("Queen/A Night at the Opera/11 Bohemian Rhapsody.flac")
        file("Kai Rivers - Ocean Drive (Official Video).mp3")
        file("Tagged Title Only.mp3")
        file("notes.txt")
        file(".thumbnails/hidden.mp3")
        val tags = FakeTags(
            mutableMapOf(
                "11 Bohemian Rhapsody.flac" to SongTags(
                    title = "Bohemian Rhapsody", artist = "Queen", album = "A Night at the Opera",
                    year = 1975, track = 11, durationMs = 354_000,
                ),
                "Tagged Title Only.mp3" to SongTags(title = "Tagged", durationMs = 1000),
            ),
        )

        val result = scanner(tags).scan(emptyList())

        val byPath = result.songs.associateBy { it.path }
        assertEquals(3, result.songs.size)
        val queen = byPath.getValue("Queen/A Night at the Opera/11 Bohemian Rhapsody.flac")
        assertEquals(listOf("Bohemian Rhapsody", "Queen", "A Night at the Opera"), listOf(queen.title, queen.artist, queen.album))
        assertEquals(1975 to 11, queen.year to queen.track)
        val guessed = byPath.getValue("Kai Rivers - Ocean Drive (Official Video).mp3")
        assertEquals(listOf("Ocean Drive", "Kai Rivers", Song.UNKNOWN_ALBUM), listOf(guessed.title, guessed.artist, guessed.album))
        // As on the PC: a file with tags doesn't get an artist from its name, and a blank artist is "Unknown Artist".
        assertEquals(Song.UNKNOWN_ARTIST, byPath.getValue("Tagged Title Only.mp3").artist)
        // A new song's date added is its file's date.
        assertEquals(1_700_000_000_000, queen.added)
    }

    @Test
    fun rescansReadOnlyNewAndChangedFiles() = runBlocking {
        file("A/one.mp3")
        val two = file("A/two.mp3")
        val three = file("B/three.mp3")
        val tags = FakeTags()

        val first = scanner(tags).scan(emptyList())
        assertEquals(3, tags.reads.get())
        assertEquals(3, first.save.size)

        // Nothing changed: nothing is read again.
        tags.reads.set(0)
        val second = scanner(tags).scan(first.songs)
        assertEquals(0, tags.reads.get())
        assertEquals(3, second.unchanged)
        assertTrue(second.save.isEmpty() && second.remove.isEmpty())

        // One file changed, one deleted, one new.
        two.writeBytes(ByteArray(2000))
        three.delete()
        file("B/four.mp3")
        val third = scanner(tags, now = 1_900_000_000_000).scan(second.songs)
        assertEquals(2, tags.reads.get())
        assertEquals(setOf("A/one.mp3", "A/two.mp3", "B/four.mp3"), third.songs.map { it.path }.toSet())
        assertEquals(listOf(Uriish.of(three)), third.remove)
        // A changed file keeps its date added.
        val oldTwo = first.songs.first { it.path == "A/two.mp3" }
        assertEquals(oldTwo.added, third.songs.first { it.path == "A/two.mp3" }.added)
    }

    @Test
    fun coversComeFromTheFiles() = runBlocking {
        file("Album/01 a.mp3")
        file("Album/02 b.mp3")
        file("Album/folder.jpg").writeBytes(picture(Color.GREEN)) // not used, as on the PC
        file("Plain/song.mp3")
        val blue = picture(Color.BLUE)
        val tags = FakeTags(
            mutableMapOf(
                "01 a.mp3" to SongTags(title = "A", picture = blue),
                "02 b.mp3" to SongTags(title = "B", picture = blue),
            ),
        )

        val songs = scanner(tags).scan(emptyList()).songs.associateBy { it.path }

        val a = songs.getValue("Album/01 a.mp3").cover
        assertEquals(CoverStore.nameOf(blue), a)
        assertEquals(a, songs.getValue("Album/02 b.mp3").cover) // one cover file for the album
        assertNear(Color.BLUE, pixel(a))
        assertEquals("", songs.getValue("Plain/song.mp3").cover)

        // Big covers are made smaller for the phone; list covers smaller still.
        val big = covers.bigFile(a).readBytes().let { BitmapFactory.decodeByteArray(it, 0, it.size) }
        val small = covers.smallFile(a).readBytes().let { BitmapFactory.decodeByteArray(it, 0, it.size) }
        assertEquals(CoverStore.BIG, big.width)
        assertEquals(CoverStore.SMALL, small.width)

        // Covers no song uses are deleted.
        covers.save(picture(Color.YELLOW))
        covers.keepOnly(setOf(a))
        assertEquals(setOf("$a.jpg", "$a-small.jpg"), covers.bigFile(a).parentFile!!.list()!!.toSet())
    }

    @Test
    fun theDatabaseKeepsTheSongs() {
        val db = LibraryDatabase(RuntimeEnvironment.getApplication(), name = null) // in memory
        val song = Song(
            uri = "content://x/1", path = "A/1.mp3", title = "Vėjas", artist = "Ąžuolų Aidas", album = "Šviesa",
            albumArtist = "Ąžuolų Aidas", genre = "Folk", year = 2024, track = 1, disc = 1, durationMs = 201_000,
            size = 4_000_000, modified = 5, added = 6, cover = "abc",
        )
        db.update(save = listOf(song, song.copy(uri = "content://x/2", title = "Rytas")), remove = emptyList())
        assertEquals(setOf(song, song.copy(uri = "content://x/2", title = "Rytas")), db.allSongs().toSet())

        db.update(save = listOf(song.copy(title = "Vėjas (2024)")), remove = listOf("content://x/2"))
        assertEquals(listOf(song.copy(title = "Vėjas (2024)")), db.allSongs())

        db.clear()
        assertTrue(db.allSongs().isEmpty())
        db.close()
    }

    @Test(expected = FileNotFoundException::class)
    fun aMissingFolderIsReported() {
        runBlocking { LibraryScanner(FileMusicSource(File(temp.root, "gone")), FakeTags(), covers).scan(emptyList()) }
    }

    private fun pixel(cover: String): Int {
        val bitmap = covers.smallFile(cover).readBytes().let { BitmapFactory.decodeByteArray(it, 0, it.size) }
        return bitmap.getPixel(bitmap.width / 2, bitmap.height / 2) or 0xFF000000.toInt()
    }

    /** JPEG shifts colours a little. */
    private fun assertNear(expected: Int, actual: Int) {
        val close = listOf(16, 8, 0).all { shift -> kotlin.math.abs((expected shr shift and 255) - (actual shr shift and 255)) <= 6 }
        assertTrue("expected #%08x, got #%08x".format(expected, actual), close)
    }

    private object Uriish {
        fun of(file: File) = android.net.Uri.fromFile(file).toString()
    }
}
