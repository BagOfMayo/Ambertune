package io.github.bagofmayo.ambertune.library

import java.text.Collator
import java.text.Normalizer
import java.util.Locale

/** Searching the songs, as on the PC: every word must be in the title, artist, album or album artist. */
object TextSearch {
    private val marks = Regex("""\p{Mn}+""")

    /** Lower case without accents: "Žalgiris" → "zalgiris", "Beyoncé" → "beyonce". */
    fun fold(text: String): String =
        marks.replace(Normalizer.normalize(text, Normalizer.Form.NFD), "").lowercase(Locale.ROOT)

    fun terms(query: String): List<String> = query.trim().split(Regex("""\s+""")).filter { it.isNotEmpty() }.map(::fold)

    fun matches(song: Song, terms: List<String>): Boolean {
        if (terms.isEmpty()) return true
        val text = fold(song.title) + "\n" + fold(song.artist) + "\n" + fold(song.album) + "\n" + fold(song.albumArtist)
        return terms.all { text.contains(it) }
    }
}

/** The ways the Songs list can be sorted. */
enum class SongSort {
    Title, Artist, Album, DateAdded, Length;

    /** Newest first and longest first read best for these; A to Z for the rest. */
    val startsDescending get() = this == DateAdded || this == Length
}

object SongOrder {
    /**
     * Sorts [songs] by [sort]; [descending] turns that order round. Songs that tie keep a natural order whichever
     * way round it is (an album's songs stay in track order).
     */
    fun sorted(songs: List<Song>, sort: SongSort, descending: Boolean): List<Song> {
        val collator = Collator.getInstance().apply { strength = Collator.PRIMARY } // ignores case and accents
        val keys = HashMap<String, java.text.CollationKey>()
        fun key(text: String) = keys.getOrPut(text) { collator.getCollationKey(text) }
        val byText = { pick: (Song) -> String -> Comparator<Song> { a, b -> key(pick(a)).compareTo(key(pick(b))) } }

        val inAlbum = compareBy<Song> { it.disc }.thenBy { it.track }.then(byText { it.title })
        val primary: Comparator<Song> = when (sort) {
            SongSort.Title -> byText { it.title }
            SongSort.Artist -> byText { it.artist }
            SongSort.Album -> byText { it.album }
            SongSort.DateAdded -> compareBy { it.added }
            SongSort.Length -> compareBy { it.durationMs }
        }
        val ties: Comparator<Song> = when (sort) {
            SongSort.Title -> byText { it.artist }
            SongSort.Album -> byText { it.artist }.then(inAlbum)
            SongSort.Length -> byText { it.title }
            else -> byText { it.artist }.then(byText { it.album }).then(inAlbum)
        }
        val order = (if (descending) primary.reversed() else primary).then(ties).thenBy { it.uri }
        return songs.sortedWith(order)
    }
}

/** "3:07", "1:02:45". */
fun formatLength(durationMs: Long): String {
    if (durationMs <= 0) return ""
    val seconds = durationMs / 1000
    val hours = seconds / 3600
    return if (hours > 0) "%d:%02d:%02d".format(hours, seconds / 60 % 60, seconds % 60)
    else "%d:%02d".format(seconds / 60, seconds % 60)
}
