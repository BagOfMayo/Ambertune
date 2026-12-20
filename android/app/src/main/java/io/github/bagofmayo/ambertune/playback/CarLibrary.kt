package io.github.bagofmayo.ambertune.playback

import io.github.bagofmayo.ambertune.library.AlbumGroup
import io.github.bagofmayo.ambertune.library.ArtistGroup
import io.github.bagofmayo.ambertune.library.LibraryIndex
import io.github.bagofmayo.ambertune.library.Play
import io.github.bagofmayo.ambertune.library.Playlist
import io.github.bagofmayo.ambertune.library.ShortListen
import io.github.bagofmayo.ambertune.library.SmartPlaylists
import io.github.bagofmayo.ambertune.library.Song
import java.text.Collator
import java.text.Normalizer

/**
 * What a car (Android Auto) shows of the library: Songs, Albums, Artists and Playlists as the car's tabs, the lists in
 * them, and what plays when something is picked. The car draws it all in its own style; this only says what's there.
 *
 * Ids: a list is "songs", "letter/A", "albums", "album/KEY", "artists", "artist/KEY", "playlists", "liked",
 * "recent", "most", "playlist/ID"; a song in a list is the list's id, [SEP] and the song's address, and playing it
 * plays the list from that song. "shuffle" plays every song shuffled; "all/KEY" an artist's songs.
 */
class CarLibrary(
    songs: List<Song>,
    private val index: LibraryIndex,
    private val playlists: List<Playlist>,
    private val likes: Map<String, Long>,
    private val plays: List<Play>,
    private val shortListens: List<ShortListen> = emptyList(),
    private val now: Long = System.currentTimeMillis(),
) {
    /** One thing in a car list: a list to open ([browsable]) or something to play. */
    data class Node(
        val id: String,
        val title: String,
        val subtitle: String = "",
        val cover: String = "",
        val browsable: Boolean = false,
        val playable: Boolean = true,
        /** Show its lists as a grid of covers (albums, artists) rather than rows. */
        val grid: Boolean = false,
        /** The tab's icon (a drawable's name), for the car's tabs. */
        val icon: String = "",
        val song: Song? = null,
    )

    /** What to play: the songs, the one to start at, and whether to shuffle. */
    data class Queue(val songs: List<Song>, val start: Int, val shuffle: Boolean = false)

    private val collator = Collator.getInstance().apply { strength = Collator.PRIMARY }
    private val songs = songs.sortedWith { a, b -> collator.compare(a.title, b.title) }
    private val byUri = songs.associateBy { it.uri }

    val root = Node(ROOT, "Ambertune", browsable = true, playable = false)

    fun children(id: String): List<Node>? = when {
        id == ROOT -> listOf(
            Node(SONGS, "Songs", browsable = true, playable = false, icon = "ic_music_note"),
            Node(ALBUMS, "Albums", browsable = true, playable = false, grid = true, icon = "ic_album"),
            Node(ARTISTS, "Artists", browsable = true, playable = false, grid = true, icon = "ic_person"),
            Node(PLAYLISTS, "Playlists", browsable = true, playable = false, icon = "ic_library_music"),
        )
        id == SONGS -> buildList {
            if (songs.isNotEmpty()) add(Node(SHUFFLE, "Shuffle all", "${songs.size} songs", icon = "ic_shuffle"))
            if (songs.size <= LETTERS_FROM) addAll(songNodes(SONGS, songs))
            else for ((letter, group) in songs.groupBy { letterOf(it.title) }.toSortedMap(compareBy<String> { it == "#" }.thenComparator { a, b -> collator.compare(a, b) })) {
                add(Node("$LETTER/$letter", letter, songCount(group.size), browsable = true, playable = false))
            }
        }
        id.startsWith("$LETTER/") -> songNodes(id, songsOfLetter(id.substringAfter('/')))
        id == ALBUMS -> index.albums.map(::albumNode)
        id.startsWith("$ALBUM/") -> index.album(id.substringAfter('/'))?.let { songNodes(id, it.songs) }
        id == ARTISTS -> index.artists.map { Node("$ARTIST/${it.key}", it.name, artistLine(it), it.cover, browsable = true, playable = false, grid = true) }
        id.startsWith("$ARTIST/") -> index.artist(id.substringAfter('/'))?.let { artist ->
            listOf(Node("$ALL/${artist.key}", "All songs", songCount(artist.songs.size), artist.cover, icon = "ic_shuffle")) +
                (artist.albums + artist.featuredAlbums).map(::albumNode)
        }
        id == PLAYLISTS -> buildList {
            if (likes.isNotEmpty()) add(Node(LIKED, "Liked songs", songCount(liked().size), browsable = true, playable = false))
            if (plays.isNotEmpty()) {
                add(Node(RECENT, "Recently played", browsable = true, playable = false))
                add(Node(MOST, "Most played", browsable = true, playable = false))
            }
            for (p in playlists) add(Node("$PLAYLIST/${p.id}", p.name, songCount(playlistSongs(p).size), p.cover, browsable = true, playable = false))
        }
        id == LIKED || id == RECENT || id == MOST || id.startsWith("$PLAYLIST/") -> listSongs(id)?.let { songNodes(id, it) }
        else -> null
    }

    /** One item by its id (the car asks for it again, e.g. after a restart). */
    fun item(id: String): Node? {
        if (id == ROOT) return root
        children(ROOT)!!.firstOrNull { it.id == id }?.let { return it }
        if (id == SHUFFLE) return children(SONGS)?.firstOrNull()
        if (SEP in id) {
            val song = byUri[id.substringAfter(SEP)] ?: return null
            return songNode(id.substringBefore(SEP), song)
        }
        index.album(id.removePrefix("$ALBUM/")).takeIf { id.startsWith("$ALBUM/") }?.let { return albumNode(it) }
        return null
    }

    /** What plays when [id] is picked: a song in a list plays that list from it; "shuffle" all songs shuffled. */
    fun queueFor(id: String): Queue? {
        if (id == SHUFFLE) return songs.takeIf { it.isNotEmpty() }?.let { Queue(it, it.indices.random(), shuffle = true) }
        if (id.startsWith("$ALL/")) return index.artist(id.substringAfter('/'))?.songs?.takeIf { it.isNotEmpty() }?.let { Queue(it, 0) }
        if (SEP !in id) return null
        val list = listSongs(id.substringBefore(SEP)) ?: return null
        val start = list.indexOfFirst { it.uri == id.substringAfter(SEP) }
        return if (start < 0) null else Queue(list, start)
    }

    /** The car's search: artists, then albums, then songs whose names have every word of [query]. */
    fun search(query: String): List<Node> {
        val words = wordsOf(query)
        if (words.isEmpty()) return emptyList()
        fun hit(vararg text: String) = words.all { w -> text.any { t -> wordsOf(t).joinToString(" ").contains(w) } }
        val artists = index.artists.filter { hit(it.name) }.map { Node("$ARTIST/${it.key}", it.name, artistLine(it), it.cover, browsable = true, playable = false) }
        val albums = index.albums.filter { hit(it.title, it.artist) }.map(::albumNode)
        val found = songs.filter { hit(it.title, it.artist, it.album) }
        return (artists + albums).take(SEARCH_LISTS) + songNodes("$FOUND/$query", found).take(SEARCH_SONGS)
    }

    /**
     * "Play … on Ambertune" (said or typed): an artist's songs, an album, a playlist or a song (with the songs it
     * was found with after it); nothing said, every song shuffled. Null: nothing matches.
     */
    fun voice(query: String): Queue? {
        val words = wordsOf(query)
        if (words.isEmpty()) return queueFor(SHUFFLE)
        val said = words.joinToString(" ")
        fun key(text: String) = wordsOf(text).joinToString(" ")
        index.artists.firstOrNull { key(it.name) == said }?.let { return Queue(it.songs, 0) }
        index.albums.firstOrNull { key(it.title) == said }?.let { return Queue(it.songs, 0) }
        playlists.firstOrNull { key(it.name) == said }?.let { p -> playlistSongs(p).takeIf { it.isNotEmpty() }?.let { return Queue(it, 0) } }
        songs.firstOrNull { key(it.title) == said }?.let { return Queue(listOf(it), 0) }
        // Not said exactly: the first artist, album or songs with every word.
        fun hit(vararg text: String) = words.all { w -> text.any { t -> key(t).contains(w) } }
        index.artists.firstOrNull { hit(it.name) }?.let { return Queue(it.songs, 0) }
        index.albums.firstOrNull { hit(it.title, it.artist) }?.let { return Queue(it.songs, 0) }
        val found = songs.filter { hit(it.title, it.artist, it.album) }
        return found.takeIf { it.isNotEmpty() }?.let { Queue(it, 0) }
    }

    // ---- The lists' songs ----

    private fun listSongs(id: String): List<Song>? = when {
        id == SONGS -> songs
        id.startsWith("$LETTER/") -> songsOfLetter(id.substringAfter('/'))
        id.startsWith("$ALBUM/") -> index.album(id.substringAfter('/'))?.songs
        id == LIKED -> liked()
        id == RECENT -> plays.sortedByDescending { it.played }.map { it.uri }.distinct().mapNotNull { byUri[it] }.take(TOP)
        id == MOST -> plays.groupBy { it.uri }.entries
            .sortedWith(compareByDescending<Map.Entry<String, List<Play>>> { it.value.size }.thenByDescending { e -> e.value.maxOf { it.played } })
            .mapNotNull { byUri[it.key] }.take(TOP)
        id.startsWith("$PLAYLIST/") -> playlists.firstOrNull { it.id.toString() == id.substringAfter('/') }?.let(::playlistSongs)
        id.startsWith("$FOUND/") -> wordsOf(id.substringAfter('/')).let { words -> songs.filter { s -> words.all { w -> listOf(s.title, s.artist, s.album).any { wordsOf(it).joinToString(" ").contains(w) } } } }
        else -> null
    }

    private fun liked() = likes.entries.sortedByDescending { it.value }.mapNotNull { byUri[it.key] }

    private val stats by lazy { SmartPlaylists.statsFrom(plays, shortListens) }

    private fun playlistSongs(p: Playlist): List<Song> =
        p.smart?.let { SmartPlaylists.select(it, songs, stats, likes, now) } ?: p.uris.mapNotNull { byUri[it] }

    private fun songsOfLetter(letter: String) = songs.filter { letterOf(it.title) == letter }

    // ---- Nodes ----

    private fun songNodes(list: String, songs: List<Song>) = songs.map { songNode(list, it) }

    private fun songNode(list: String, song: Song) = Node("$list$SEP${song.uri}", song.title, "${song.artist} · ${song.album}", song.cover, song = song)

    private fun albumNode(album: AlbumGroup) = Node("$ALBUM/${album.key}", album.title, album.subtitle, album.cover, browsable = true, playable = false)

    private fun artistLine(artist: ArtistGroup) = songCount(artist.songs.size)

    private fun songCount(n: Int) = if (n == 1) "1 song" else "$n songs"

    companion object {
        const val ROOT = "root"
        const val SONGS = "songs"
        const val ALBUMS = "albums"
        const val ARTISTS = "artists"
        const val PLAYLISTS = "playlists"
        const val SHUFFLE = "shuffle"
        const val LIKED = "liked"
        const val RECENT = "recent"
        const val MOST = "most"
        private const val LETTER = "letter"
        private const val ALBUM = "album"
        private const val ARTIST = "artist"
        private const val ALL = "all"
        private const val PLAYLIST = "playlist"
        private const val FOUND = "found"

        /** Between a list's id and a song's address in a song's id. */
        const val SEP = "\u001E"

        /** Songs are split by first letter when there are more than this (cars scroll long lists slowly). */
        const val LETTERS_FROM = 100

        /** Recently played and Most played: this many songs. */
        const val TOP = 100
        private const val SEARCH_LISTS = 10
        private const val SEARCH_SONGS = 50

        /** Whether [id] is one of the car's (not a song's own address, as the app's screens send). */
        fun isCarId(id: String) = id == SHUFFLE || SEP in id || id.startsWith("$ALL/")

        /** The letter a title is filed under: its first letter without accents, or "#" for anything else. */
        fun letterOf(title: String): String {
            val first = fold(title).firstOrNull { !it.isWhitespace() } ?: return "#"
            return if (first in 'a'..'z' || first.isLetter()) first.uppercase() else "#"
        }

        private fun fold(text: String) = Normalizer.normalize(text, Normalizer.Form.NFD).replace(Regex("\\p{M}+"), "").lowercase()

        // Apostrophes join a word ("don't" is "dont"), as when it's said.
        private fun wordsOf(query: String) = fold(query).replace(Regex("['\u2019]"), "").split(Regex("[^\\p{L}\\p{N}]+")).filter { it.isNotEmpty() }
    }
}
