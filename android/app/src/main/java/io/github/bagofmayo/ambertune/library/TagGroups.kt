package io.github.bagofmayo.ambertune.library

import android.icu.text.Collator

/** What a [TagGroup] is: a genre, a year, or ten years ("1990s": every song from 1990 to 1999). */
enum class TagKind { Genre, Year, Decade }

/**
 * A genre, a year or a decade, for the Genres and Years pages (as on the PC, TagGroup.cs): every song tagged with it,
 * and the albums that mostly are (an album shows under the genres at least half its songs have, and under its year).
 */
class TagGroup(
    val kind: TagKind,
    /** The same key as on the PC: "genre\u001Fhiphop", "year\u001F1994", "decade\u001F1990" ("year\u001F0": no year). */
    val key: String,
    /** "Rock", "1994", "1990s", "No genre", "No year" (the last two are shown in the phone's words). */
    val name: String,
    songs: List<Song>,
    /** Its albums, newest first. */
    val albums: List<AlbumGroup>,
    /** Songs without a genre, or without a year. */
    val isUnknown: Boolean,
) {
    /** By artist (without a leading "The"), then album, then album order. */
    val songs: List<Song> = songs.sortedWith(TagGroups.browseOrder)

    /** The first album's cover, else the first song's, else "". */
    var cover: String = albums.firstOrNull { it.cover.isNotEmpty() }?.cover ?: this.songs.firstOrNull { it.cover.isNotEmpty() }?.cover.orEmpty()
        internal set

    var hasOwnPicture: Boolean = false
        internal set

    val durationMs: Long = this.songs.sumOf { it.durationMs }

    override fun toString() = name
}

/** Genres and years, by the PC's rules (LibraryIndex's BuildGenres and BuildYears). */
object TagGroups {
    const val NO_GENRE = "No genre"
    const val NO_YEAR = "No year"

    // ICU's alphabet, as Windows' (the PC sorts with the current culture's, which is ICU's too).
    private val collator: Collator get() = Collator.getInstance().apply { strength = Collator.PRIMARY }
    private val exact: Collator get() = Collator.getInstance()

    val browseOrder: Comparator<Song> = Comparator { a, b ->
        collator.compare(LibraryIndex.sortName(LibraryIndex.mainArtist(a)), LibraryIndex.sortName(LibraryIndex.mainArtist(b))).takeIf { it != 0 }
            ?: LibraryIndex.artistOrder.compare(a, b)
    }

    /**
     * A song's genres: several are written apart by ";" ("Rock; Pop"), as on the PC. Trimmed; blanks and repeats (in
     * any case) left out.
     */
    fun split(genres: String): List<String> =
        genres.split(';').map(DotNetText::trim).filter { it.isNotEmpty() }.distinctBy { it.lowercase() }

    /**
     * The genre songs are grouped by: letters and digits only, in lower case, so "Hip-Hop", "Hip Hop" and "hip hop"
     * are one genre. "" for no genre.
     */
    fun genreKey(genre: String): String =
        if (DotNetText.isBlank(genre)) "" else DotNetText.lowerInvariant(genre.filter { it.isLetterOrDigit() })

    // A song's genres as (key, spelling); one blank pair for a song without one.
    private fun genresOf(song: Song): List<Pair<String, String>> {
        val genres = split(song.genre).map { genreKey(it) to it }.filter { it.first.isNotEmpty() }.distinctBy { it.first }
        return genres.ifEmpty { listOf("" to "") }
    }

    private fun newestFirst(albums: Iterable<AlbumGroup>): List<AlbumGroup> {
        val c = collator
        return albums.sortedWith(compareByDescending<AlbumGroup> { it.year }.thenComparator { a, b -> c.compare(a.title, b.title) })
    }

    // The most common value; a tie goes to the one first seen, but a known (non-blank) value beats a blank one.
    private fun mostCommon(values: List<String>): String {
        val counts = LinkedHashMap<String, Int>()
        for (value in values) counts[value] = (counts[value] ?: 0) + 1
        var best = ""
        var bestCount = 0
        for ((value, count) in counts) {
            if (count > bestCount || (count == bestCount && best.isEmpty() && value.isNotEmpty())) {
                best = value
                bestCount = count
            }
        }
        return best
    }

    /**
     * Genres by name, "No genre" last. Each is spelled the way most of its songs spell it. A song with several genres
     * is in each; an album is in every genre at least half its songs have (else its most common one).
     */
    fun genres(songs: List<Song>, albums: List<AlbumGroup>): List<TagGroup> {
        val albumsByKey = HashMap<String, MutableList<AlbumGroup>>()
        for (album in albums.filter { !it.isUnknown }) {
            val counts = album.songs.flatMap { s -> genresOf(s).map { it.first } }.groupingBy { it }.eachCount()
            val keys = counts.filter { it.value * 2 >= album.songs.size }.keys.ifEmpty { setOf(mostCommon(album.songs.map { genresOf(it).first().first })) }
            for (key in keys) albumsByKey.getOrPut(key) { ArrayList() } += album
        }
        val c = collator
        return songs.flatMap { song -> genresOf(song).map { (key, name) -> Triple(key, name, song) } }
            .groupBy { it.first }
            .map { (key, entries) ->
                val unknown = key.isEmpty()
                val e = exact
                val name = if (unknown) NO_GENRE else entries.groupingBy { it.second }.eachCount().entries
                    .sortedWith(compareByDescending<Map.Entry<String, Int>> { it.value }.thenComparator { a, b -> e.compare(a.key, b.key) })
                    .first().key
                TagGroup(TagKind.Genre, "genre\u001F$key", name, entries.map { it.third }, newestFirst(albumsByKey[key].orEmpty()), unknown)
            }
            .sortedWith(compareBy<TagGroup> { it.isUnknown }.thenComparator { a, b -> c.compare(a.name, b.name) })
    }

    /** Newest decade first, each followed by its years (newest first); "No year" last. */
    fun years(songs: List<Song>, albums: List<AlbumGroup>): List<TagGroup> {
        val known = albums.filter { !it.isUnknown }
        val result = ArrayList<TagGroup>()
        for ((decade, decadeSongs) in songs.filter { it.year > 0 }.groupBy { it.year / 10 * 10 }.toSortedMap(reverseOrder())) {
            result += TagGroup(TagKind.Decade, "decade\u001F$decade", "${decade}s", decadeSongs,
                newestFirst(known.filter { it.year > 0 && it.year / 10 * 10 == decade }), isUnknown = false)
            for ((year, yearSongs) in decadeSongs.groupBy { it.year }.toSortedMap(reverseOrder())) {
                result += TagGroup(TagKind.Year, "year\u001F$year", year.toString(), yearSongs, newestFirst(known.filter { it.year == year }), isUnknown = false)
            }
        }
        val undated = songs.filter { it.year <= 0 }
        if (undated.isNotEmpty()) result += TagGroup(TagKind.Year, "year\u001F0", NO_YEAR, undated, newestFirst(known.filter { it.year <= 0 }), isUnknown = true)
        return result
    }
}
