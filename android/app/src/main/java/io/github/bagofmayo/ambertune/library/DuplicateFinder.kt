package io.github.bagofmayo.ambertune.library

import java.text.Collator
import java.util.Locale

/** How sure Find duplicates is that the copies are one song. */
enum class DuplicateKind {
    /** Every copy has exactly the same sound (the same fingerprint): only the tags or file name differ. */
    Identical,

    /** The same title and artist and about the same length: probably the same song, from another source. */
    Likely,
}

/** Copies of one song, the suggested one to keep first. */
class DuplicateGroup internal constructor(val kind: DuplicateKind, val copies: List<Song>) {
    val suggested: Song get() = copies[0]

    /** Identifies the group by its files (to remember "keep them all"). */
    val signature: String = DuplicateFinder.signatureOf(copies.map { it.uri })

    /** About how many kilobits a second of sound the copy holds (copies that sound the same get the same number). */
    fun soundBitrate(copy: Song): Int = DuplicateFinder.soundBitrate(copy, copies)

    /** The copy sounds exactly like another copy in the group (worth knowing in a "likely" group). */
    fun soundsIdenticalToAnother(copy: Song): Boolean =
        copy.audioHash.isNotEmpty() && copies.any { it !== copy && it.audioHash == copy.audioHash }
}

/**
 * Finds songs that are in the library more than once, as the PC's DuplicateFinder: exact copies by sound fingerprint,
 * likely copies by title, main artist and length (within 3 seconds). A song is in one group at most.
 */
object DuplicateFinder {
    const val LENGTH_TOLERANCE_MS = 3000L

    // How much lower a copy's estimated bitrate may be than the best copy's and still count as the same quality.
    private const val SAME_QUALITY = 0.85
    private val lossless = setOf("flac", "wav", "aif", "aiff", "ape", "wv")
    private val videoExtras = Regex("""[(\[][^)\]]*\b(?:official|video|audio|lyrics?|visuali[sz]er|hd|hq|4k|mv)\b[^)\]]*[)\]]""")
    private val wordRuns = Regex("""[\p{L}\p{N}]+""")

    /** The files of a group, lowercase and sorted, one per line. */
    fun signatureOf(uris: Collection<String>): String = uris.map { it.lowercase(Locale.ROOT) }.sorted().joinToString("\n")

    /**
     * @param kept signatures of groups the user chose to keep whole: those aren't returned.
     * @param likes liked songs (a liked copy is a better one to keep); [playlistCounts] how many playlists each is in.
     */
    fun find(songs: List<Song>, kept: Set<String> = emptySet(), likes: Set<String> = emptySet(), playlistCounts: Map<String, Int> = emptyMap()): List<DuplicateGroup> {
        val parent = IntArray(songs.size) { it }
        fun root(start: Int): Int {
            var i = start
            while (parent[i] != i) {
                parent[i] = parent[parent[i]]
                i = parent[i]
            }
            return i
        }
        fun join(a: Int, b: Int) {
            parent[root(a)] = root(b)
        }

        // Exact copies: the same fingerprint.
        val byHash = HashMap<String, Int>()
        songs.forEachIndexed { i, song ->
            if (song.audioHash.isNotEmpty()) {
                val first = byHash[song.audioHash]
                if (first != null) join(i, first) else byHash[song.audioHash] = i
            }
        }
        // Likely copies: the same title and main artist (known), lengths within the tolerance of the next one.
        val byName = HashMap<String, MutableList<Int>>()
        songs.forEachIndexed { i, song ->
            val title = titleKey(song.title)
            val main = LibraryIndex.mainArtist(song)
            val artist = TagGroups.genreKey(main) // letters and digits, lowercase
            if (title.isEmpty() || song.durationMs <= 0 || main.equals(Song.UNKNOWN_ARTIST, ignoreCase = true) || artist.isEmpty()) return@forEachIndexed
            byName.getOrPut(artist + "\u001F" + title) { ArrayList() } += i
        }
        for (list in byName.values) {
            if (list.size < 2) continue
            list.sortBy { songs[it].durationMs }
            for (k in 1 until list.size) {
                if (songs[list[k]].durationMs - songs[list[k - 1]].durationMs <= LENGTH_TOLERANCE_MS) join(list[k], list[k - 1])
            }
        }

        val groups = ArrayList<DuplicateGroup>()
        for (members in songs.indices.groupBy(::root).values) {
            if (members.size < 2) continue
            val copies = members.map { songs[it] }
            val best = bestQuality(copies)
            val sorted = copies.sortedWith { a, b -> compareForKeeping(a, b, best, likes, playlistCounts) }
            val firstHash = sorted[0].audioHash
            val identical = firstHash.isNotEmpty() && sorted.all { it.audioHash == firstHash }
            val group = DuplicateGroup(if (identical) DuplicateKind.Identical else DuplicateKind.Likely, sorted)
            if (group.signature !in kept) groups += group
        }
        // Exact copies first, then by title.
        val collator = Collator.getInstance().apply { strength = Collator.SECONDARY }
        return groups.sortedWith(
            compareBy<DuplicateGroup> { it.kind }
                .thenComparator { a, b -> collator.compare(a.suggested.title, b.suggested.title) }
                .thenComparator { a, b -> collator.compare(a.suggested.artist, b.suggested.artist) },
        )
    }

    /**
     * The title likely copies are matched by: lowercase letters and digits, without video-site extras in brackets
     * ("(Official Video)", "[Lyrics]", "(HD)"…). "(Live)" or "(Remix)" stay: those are other versions.
     */
    fun titleKey(title: String?): String {
        if (title.isNullOrBlank()) return ""
        val cleaned = videoExtras.replace(DotNetText.lowerInvariant(title), " ")
        return wordRuns.findAll(cleaned).joinToString(" ") { it.value }
    }

    /** "MP3", "FLAC", "M4A"… */
    fun formatOf(song: Song): String = song.path.substringAfterLast('/').substringAfterLast('.', "").uppercase(Locale.ROOT)

    fun isLossless(song: Song): Boolean = song.path.substringAfterLast('.', "").lowercase(Locale.ROOT) in lossless

    /** About how many kilobits a second the file holds (from its size and length; tags count too). 0 if unknown. */
    fun estimatedBitrate(song: Song): Int =
        if (song.durationMs < 1000 || song.size <= 0) 0 else Math.rint(song.size * 8.0 / (song.durationMs / 1000.0) / 1000).toInt()

    /** Copies with the same fingerprint have the same sound, so they all get the smallest file's estimate. */
    internal fun soundBitrate(copy: Song, copies: List<Song>): Int =
        if (copy.audioHash.isNotEmpty()) copies.filter { it === copy || it.audioHash == copy.audioHash }.minOf(::estimatedBitrate)
        else estimatedBitrate(copy)

    /** How much song info a copy has (cover, album, year, genre, track number, artist): more is better. */
    fun infoScore(song: Song): Int =
        (if (song.cover.isNotEmpty()) 1 else 0) +
            (if (song.album.isBlank() || song.album == Song.UNKNOWN_ALBUM) 0 else 1) +
            (if (song.year > 0) 1 else 0) +
            (if (song.genre.isBlank()) 0 else 1) +
            (if (song.track > 0) 1 else 0) +
            (if (song.artist == Song.UNKNOWN_ARTIST) 0 else 1)

    // The copies of the best sound: lossless ones if there are any, and of those the ones close to the highest bitrate.
    private fun bestQuality(copies: List<Song>): Set<Song> {
        val anyLossless = copies.any(::isLossless)
        val candidates = copies.filter { isLossless(it) == anyLossless }
        val highest = candidates.maxOf { soundBitrate(it, candidates) }
        return candidates.filter { soundBitrate(it, candidates) >= highest * SAME_QUALITY }.toCollection(java.util.Collections.newSetFromMap(java.util.IdentityHashMap()))
    }

    // The better copy first: of the best sound, then more song info, liked, in more playlists, added earlier.
    private fun compareForKeeping(a: Song, b: Song, best: Set<Song>, likes: Set<String>, playlistCounts: Map<String, Int>): Int {
        var result = (b in best).compareTo(a in best)
        if (result == 0) result = infoScore(b).compareTo(infoScore(a))
        if (result == 0) result = (b.uri in likes).compareTo(a.uri in likes)
        if (result == 0) result = (playlistCounts[b.uri] ?: 0).compareTo(playlistCounts[a.uri] ?: 0)
        if (result == 0) result = a.added.compareTo(b.added)
        return if (result != 0) result else a.path.compareTo(b.path, ignoreCase = true)
    }
}
