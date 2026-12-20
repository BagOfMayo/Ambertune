package io.github.bagofmayo.ambertune.library.tags

import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import java.io.File
import java.io.FileOutputStream
import java.io.RandomAccessFile
import java.util.Base64

/**
 * Song files' tags against the desktop app's own TagLib#: tags/tags.json is what the PC reads from the files the PC
 * wrote (tools/desktop-reference). The phone must read the same from them, and, writing the same changes into the
 * plain files itself, end up with files that read the same. The phone's files are left in build/phone-written, for
 * `dotnet run -- tags <that folder>` to check with the PC's own reader.
 */
@RunWith(RobolectricTestRunner::class)
class SongFilesTest {
    private val folder = File(javaClass.classLoader!!.getResource("tags/tags.json")!!.toURI()).parentFile!!
    private val expected = JSONObject(File(folder, "tags.json").readText())
    private val coverA = File(folder, "cover-a.png").readBytes()
    private val coverB = File(folder, "cover-b.png").readBytes()
    private val before = TagChanges(
        title = "Café Song", artist = "Neon Harbor", album = "Night Signals", albumArtist = "Various Artists", track = 3, disc = 1,
        year = 2001, genre = "Rock; Pop", rating = 4, lyrics = "[00:01.00]Hello\n[00:02.50]World ☀",
    )
    private val after = TagChanges(title = "New Title", artist = "", genre = "Jazz", year = 0, track = 12, rating = 0, lyrics = "Plain words\nSecond line")

    private fun read(file: File): FileTags = RandomAccessFile(file, "r").use { SongFiles.read(TagSource(it.channel), file.name) }

    private fun write(from: File, to: File, changes: TagChanges?, cover: ByteArray?) {
        RandomAccessFile(from, "r").use { input ->
            val source = TagSource(input.channel)
            val pieces = SongFiles.write(source, from.name, changes, cover)
            FileOutputStream(to).use { pieces.writeTo(source, it) }
        }
    }

    private fun expectedOf(name: String): FileTags {
        val e = expected.getJSONObject(name)
        fun text(key: String) = if (e.isNull(key)) null else e.getString(key)
        return FileTags(
            title = text("title"), artist = text("artist"), album = text("album"), albumArtist = text("albumArtist"),
            track = e.getInt("track"), disc = e.getInt("disc"), year = e.getInt("year"), genre = text("genre"),
            rating = e.getInt("rating"), lyrics = text("lyrics"), cover = text("cover")?.let { Base64.getDecoder().decode(it) },
        )
    }

    @Test
    fun readsWhatThePcWroteAsThePcDoes() {
        for (name in expected.keys()) {
            assertEquals(name, expectedOf(name), read(File(folder, name)))
        }
    }

    @Test
    fun writesWhatThePcWrites() {
        val out = File("build/phone-written").apply {
            deleteRecursively()
            mkdirs()
        }
        for (plain in folder.listFiles()!!.filter { it.name.startsWith("plain") }.sortedBy { it.name }) {
            val rest = plain.name.removePrefix("plain")
            if (!SongFiles.canWrite(plain.name)) continue
            val tagged = File(out, "pc-tagged$rest")
            write(plain, tagged, before, coverA)
            assertEquals(tagged.name, expectedOf(tagged.name), read(tagged))
            val edited = File(out, "pc-edited$rest")
            write(tagged, edited, after, coverB)
            assertEquals(edited.name, expectedOf(edited.name), read(edited))
            // Writing again with nothing new changes nothing; the sound is untouched.
            val again = File(out, "again$rest")
            write(edited, again, TagChanges(title = "New Title"), null)
            assertArrayEquals(again.name, edited.readBytes(), again.readBytes())
        }
        for (ext in listOf(".mp3", ".flac", ".m4a")) {
            val genres = File(out, "pc-genres$ext")
            write(File(folder, "plain$ext"), genres, TagChanges(title = "Genres", genre = "Synthwave; Rock; Hip-Hop"), null)
            assertEquals(genres.name, expectedOf(genres.name), read(genres))
        }
    }

    @Test
    fun theSoundStaysTheSame() {
        val out = File("build/phone-written-sound").apply {
            deleteRecursively()
            mkdirs()
        }
        // An MP3's frames, a FLAC's frames and an M4A's sound keep their bytes; an M4A's moov grows and its offsets move.
        val m4a = File(out, "x.m4a")
        write(File(folder, "plain.m4a"), m4a, before, coverA)
        val plainBytes = File(folder, "plain.m4a").readBytes()
        val newBytes = m4a.readBytes()
        val mdat = plainBytes.size - 2258 // the sound box is the last 2258 bytes in both
        assertArrayEquals(plainBytes.copyOfRange(mdat, plainBytes.size), newBytes.copyOfRange(newBytes.size - 2258, newBytes.size))
        val mp3 = File(out, "x.mp3")
        write(File(folder, "plain.mp3"), mp3, before, coverA)
        val mp3Bytes = mp3.readBytes()
        assertArrayEquals(File(folder, "plain.mp3").readBytes(), mp3Bytes.copyOfRange(mp3Bytes.size - 8340, mp3Bytes.size))
    }

    @Test
    fun oggIsReadNotWritten() {
        val tags = read(File(folder, "plain.opus"))
        assertNull(tags.title)
        assertTrue(!SongFiles.canWrite("a.opus"))
        assertTrue(SongFiles.canWrite("a.MP3"))
    }

    @Test
    fun lyricsFollowTheSong() {
        val lyrics = SongLyrics.parse("[ar: Someone]\n[offset:+500]\n[00:10.00][00:30.00]Chorus\n[00:20.5]Verse\nUntimed\n<00:21.00>")!!
        assertTrue(lyrics.isSynced)
        assertEquals(listOf(9500L, 20000L, null, 29500L), lyrics.lines.map { it.timeMs })
        assertEquals(listOf("Chorus", "Verse", "Untimed", "Chorus"), lyrics.lines.map { it.text })
        assertEquals(-1, lyrics.lineAt(9000))
        assertEquals(1, lyrics.lineAt(25000))
        assertEquals(3, lyrics.lineAt(99000))
        assertEquals("[01:02.34]", SongLyrics.formatTime(62_345))
        assertNull(SongLyrics.parse("  \n "))
        assertEquals(4, SongRating.scale("3.5")) // halves to even, as .NET
        assertEquals(2, SongRating.scale("2.5"))
        assertEquals(4, SongRating.scale("80"))
    }
}

@RunWith(RobolectricTestRunner::class)
class SongFilesOddFilesTest {
    private fun read(file: File): FileTags = RandomAccessFile(file, "r").use { SongFiles.read(TagSource(it.channel), file.name) }

    @Test
    fun oggCommentsAreRead() {
        val folder = File(javaClass.classLoader!!.getResource("tags/tags.json")!!.toURI()).parentFile!!
        for (name in listOf("tagged.ogg", "tagged.opus")) {
            val tags = read(File(folder, name))
            assertEquals(name, FileTags(title = "Ogg Song", artist = "Band", album = "Tidal", genre = "Folk", year = 2019, track = 5, rating = 4, lyrics = "La la"), tags)
        }
    }

    @Test
    fun oddFilesAreReadOrRefusedNeverBroken() {
        val folder = File(javaClass.classLoader!!.getResource("audiohash/mp3-plain.mp3")!!.toURI()).parentFile!!
        val out = File("build/phone-written-odd").apply {
            deleteRecursively()
            mkdirs()
        }
        for (file in folder.listFiles()!!.sortedBy { it.name }) {
            if (SongFiles.kindOf(file.name) == null) continue
            try {
                read(file)
            } catch (_: TagException) {
            }
            if (!SongFiles.canWrite(file.name)) continue
            val target = File(out, file.name)
            val written = try {
                RandomAccessFile(file, "r").use { input ->
                    val source = TagSource(input.channel)
                    val pieces = SongFiles.write(source, file.name, TagChanges(title = "Changed", genre = "Rock"), null)
                    java.io.FileOutputStream(target).use { pieces.writeTo(source, it) }
                }
                true
            } catch (_: TagException) {
                false
            }
            if (written) assertEquals(file.name, "Changed", read(target).title)
        }
        // An old ID3v1 tag at the end is kept in step, as TagLib# does.
        val v1 = File(out, "mp3-id3v2-id3v1.mp3").readBytes()
        assertEquals("TAG", String(v1, v1.size - 128, 3, Charsets.ISO_8859_1))
        assertEquals("Changed", String(v1, v1.size - 125, 7, Charsets.ISO_8859_1))
        assertEquals(17, v1[v1.size - 1].toInt() and 0xFF)
    }
}
