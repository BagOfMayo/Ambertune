package io.github.bagofmayo.ambertune.library

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** The library's rules, the same as the desktop app's where both have them (its FileNameAndSearchTests). */
class LibraryRulesTest {
    @Test
    fun fileNamesGiveArtistAndTitle() {
        val cases = listOf(
            "Artist - Title.mp3" to ("Artist" to "Title"),
            "01 - Artist - Title.mp3" to ("Artist" to "Title"),
            "01. Title Only.mp3" to (null to "Title Only"),
            "07 Title Only.mp3" to (null to "Title Only"),
            "50 Cent - In Da Club.mp3" to ("50 Cent" to "In Da Club"),
            "311 - Amber.mp3" to ("311" to "Amber"),
            "Blink-182 - All the Small Things.mp3" to ("Blink-182" to "All the Small Things"),
            "Some_Song_Name.mp3" to (null to "Some Song Name"),
            "Artist - Title (Official Video).mp3" to ("Artist" to "Title"),
            "Artist – Title [Lyrics].mp3" to ("Artist" to "Title"),
            "Just A Title.m4a" to (null to "Just A Title"),
            "Rock/Queen/Queen - Bohemian Rhapsody.flac" to ("Queen" to "Bohemian Rhapsody"),
        )
        for ((name, expected) in cases) assertEquals(name, expected, FileNameParser.parse(name))
    }

    @Test
    fun searchIgnoresCaseAndAccents() {
        assertEquals("zalgiris", TextSearch.fold("Žalgiris"))
        assertEquals("azuolas", TextSearch.fold("ĄŽUOLAS"))
        assertEquals("beyonce", TextSearch.fold("Beyoncé"))
        assertEquals("ac/dc", TextSearch.fold("AC/DC"))
    }

    @Test
    fun searchNeedsEveryWordInAnyField() {
        val song = Song(uri = "u", path = "p", title = "Bohemian Rhapsody", artist = "Queen", album = "A Night at the Opera")
        assertTrue(TextSearch.matches(song, TextSearch.terms("queen opera")))
        assertTrue(TextSearch.matches(song, TextSearch.terms("  rhapsody  ")))
        assertTrue(TextSearch.matches(song, TextSearch.terms("")))
        assertFalse(TextSearch.matches(song, TextSearch.terms("queen beatles")))
        assertTrue(TextSearch.matches(song.copy(albumArtist = "Freddie"), TextSearch.terms("freddie")))
    }

    @Test
    fun songFilesAreRecognised() {
        assertTrue(AudioFormats.isSupported("song.MP3"))
        assertTrue(AudioFormats.isSupported("song.flac"))
        assertTrue(AudioFormats.isSupported("song.m4a"))
        assertTrue(AudioFormats.isSupported("song.opus"))
        assertFalse(AudioFormats.isSupported("cover.jpg"))
        assertFalse(AudioFormats.isSupported("._song.mp3"))
        assertFalse(AudioFormats.isSupported("song.wma")) // Android can't play it
        assertFalse(AudioFormats.isSupported("mp3"))
    }

    @Test
    fun tagTextIsTidied() {
        assertEquals(3, TagText.number("3/12"))
        assertEquals(7, TagText.number("07"))
        assertEquals(0, TagText.number(""))
        assertEquals(1975, TagText.year("1975"))
        assertEquals(1975, TagText.year("1975-10-31"))
        assertEquals(2004, TagText.year("20040615T000000.000Z"))
        assertEquals(0, TagText.year("unknown"))
        assertEquals("Rock", TagText.genre("(17)"))
        assertEquals("Pop", TagText.genre("13"))
        assertEquals("Synthwave", TagText.genre("Synthwave"))
    }

    @Test
    fun lengthsReadLikeOnThePc() {
        assertEquals("3:07", formatLength(187_400))
        assertEquals("0:09", formatLength(9_000))
        assertEquals("1:02:45", formatLength(3_765_000))
        assertEquals("", formatLength(0))
    }

    @Test
    fun sortingKeepsAlbumsInTrackOrder() {
        fun song(title: String, artist: String, album: String, track: Int, added: Long = 0, length: Long = 0) =
            Song(uri = title, path = title, title = title, artist = artist, album = album, track = track, added = added, durationMs = length)

        val songs = listOf(
            song("Lanterns", "The Quiet Ferns", "Moss & Light", 3, added = 30, length = 200_000),
            song("Morning Dew", "The Quiet Ferns", "Moss & Light", 1, added = 10, length = 150_000),
            song("Ąžuolas", "Ąžuolų Aidas", "Šviesa", 3, added = 20, length = 400_000),
            song("afterglow Avenue", "Neon Harbor", "Night Signals", 1, added = 40, length = 100_000),
        )
        fun titles(sort: SongSort, descending: Boolean = false) = SongOrder.sorted(songs, sort, descending).map { it.title }

        // Case and accents don't change the order: "afterglow" and "Ąžuolas" sort with the A's.
        assertEquals(listOf("afterglow Avenue", "Ąžuolas", "Lanterns", "Morning Dew"), titles(SongSort.Title))
        assertEquals(listOf("Morning Dew", "Lanterns", "Ąžuolas", "afterglow Avenue"), titles(SongSort.Title, descending = true))
        assertEquals(listOf("Ąžuolas", "afterglow Avenue", "Morning Dew", "Lanterns"), titles(SongSort.Artist))
        assertEquals(listOf("Morning Dew", "Lanterns", "afterglow Avenue", "Ąžuolas"), titles(SongSort.Album))
        assertEquals(listOf("afterglow Avenue", "Lanterns", "Ąžuolas", "Morning Dew"), titles(SongSort.DateAdded, true))
        assertEquals(listOf("Ąžuolas", "Lanterns", "Morning Dew", "afterglow Avenue"), titles(SongSort.Length, true))
        // Turned round, an album's songs still read in track order.
        val sameDay = songs.map { it.copy(added = 5) }
        assertEquals(
            listOf("Ąžuolas", "afterglow Avenue", "Morning Dew", "Lanterns"),
            SongOrder.sorted(sameDay, SongSort.DateAdded, descending = true).map { it.title },
        )
        assertEquals(
            listOf("Morning Dew", "Lanterns", "afterglow Avenue", "Ąžuolas"),
            SongOrder.sorted(songs, SongSort.Artist, descending = true).map { it.title },
        )
        assertTrue(SongSort.DateAdded.startsDescending && SongSort.Length.startsDescending && !SongSort.Title.startsDescending)
    }
}
