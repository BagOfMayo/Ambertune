package io.github.bagofmayo.ambertune.library

import java.text.Collator

/** A song's page, as the PC's (MoreByArtist.cs): "More songs by ARTIST" and "More like it". */
object MoreByArtist {
    /** How many of the artist's songs the song page lists (the artist's page has them all). */
    const val SHOWN = 10

    /** "More like it" lists at least this many albums when other albums share the song's genre... */
    const val FEW_ALBUMS = 3

    /** ...adding at most this many of them. */
    const val MAX_SAME_GENRE = 2

    private val names: Collator get() = Collator.getInstance().apply { strength = Collator.SECONDARY }

    /**
     * The artist's songs without [song], the most played first; songs played as often go newest album first, then
     * in the album's own order.
     */
    fun order(artistSongs: List<Song>, song: Song, plays: Map<String, Int>): List<Song> {
        val c = names
        return artistSongs.filter { it.uri != song.uri }.sortedWith(
            compareByDescending<Song> { plays[it.uri] ?: 0 }.thenByDescending { it.year }
                .then { a, b -> c.compare(a.album, b.album) }.thenBy { it.disc }.thenBy { it.track }.then { a, b -> c.compare(a.title, b.title) },
        )
    }

    /** Albums, the most played first (all their songs' plays together); albums played as often keep their order. */
    fun orderAlbums(albums: List<AlbumGroup>, plays: Map<String, Int>): List<AlbumGroup> =
        albums.sortedByDescending { a -> a.songs.sumOf { plays[it.uri] ?: 0 } }

    /**
     * "More like it": every album [artist] is on (their own, ones they're featured on, ones credited to them), but
     * not the song's own; the most played first, then the newest, then by title.
     */
    fun albumsLikeIt(index: LibraryIndex, artist: ArtistGroup, song: Song, plays: Map<String, Int>): List<AlbumGroup> {
        val songAlbum = index.albumOf(song.uri)
        val c = names
        val albums = (artist.songs.mapNotNull { index.albumOf(it.uri) } + index.albums.filter { !it.isUnknown && LibraryIndex.normalize(it.artist) == artist.key })
            .filter { !it.isUnknown && it !== songAlbum && it.songs.none { s -> s.uri == song.uri } }
            .distinct()
            .sortedWith(compareByDescending<AlbumGroup> { it.year }.then { a, b -> c.compare(a.title, b.title) })
        return orderAlbums(albums, plays)
    }

    /**
     * A short "More like it" (under [FEW_ALBUMS]) gets albums with songs of the song's genre (any of them), the most
     * played first, up to [FEW_ALBUMS] in all and never more than [MAX_SAME_GENRE] added.
     */
    fun withSameGenre(albums: List<AlbumGroup>, index: LibraryIndex, song: Song, plays: Map<String, Int>): List<AlbumGroup> {
        val wanted = minOf(MAX_SAME_GENRE, FEW_ALBUMS - albums.size)
        val genres = TagGroups.split(song.genre).mapTo(HashSet()) { it.lowercase() }
        if (wanted <= 0 || genres.isEmpty()) return albums
        val songAlbum = index.albumOf(song.uri)
        val c = names
        val added = index.albums
            .filter { !it.isUnknown && it !== songAlbum && it !in albums && it.songs.none { s -> s.uri == song.uri } }
            .filter { a -> a.songs.any { s -> TagGroups.split(s.genre).any { it.lowercase() in genres } } }
            .sortedWith(compareByDescending<AlbumGroup> { it.year }.then { a, b -> c.compare(a.title, b.title) })
        return albums + orderAlbums(added, plays).take(wanted)
    }
}
