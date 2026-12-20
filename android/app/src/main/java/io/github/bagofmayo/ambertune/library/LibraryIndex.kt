package io.github.bagofmayo.ambertune.library

import java.text.Collator

/** An album: songs sharing an album title and album artist, in disc and track order. */
class AlbumGroup(
    /** The same key as on the PC (album artist and title, in lower case), so likes and pictures can match up later. */
    val key: String,
    val title: String,
    /** The album artist, the one artist of its songs, or "Various Artists". */
    val artist: String,
    songs: List<Song>,
    /** The songs without an album ("Unknown Album"). */
    val isUnknown: Boolean,
    /** For an artist's own selection of songs from an album: the album the first song is on in the Albums tab. */
    val source: AlbumGroup? = null,
) {
    val songs: List<Song> = songs.sortedWith(LibraryIndex.albumOrder)

    /** The year most of its songs have (the later one when it's a tie), or 0. */
    val year: Int = this.songs.filter { it.year > 0 }.groupingBy { it.year }.eachCount()
        .maxWithOrNull(compareBy<Map.Entry<Int, Int>> { it.value }.thenBy { it.key })?.key ?: 0

    /** Its own picture (set on the phone or the PC), else the first song's cover (in album order), or "". */
    var cover: String = this.songs.firstOrNull { it.cover.isNotEmpty() }?.cover.orEmpty()
        internal set

    /** Whether [cover] is a picture of its own. */
    var hasOwnPicture: Boolean = false
        internal set

    val durationMs: Long = this.songs.sumOf { it.durationMs }
    val latestAdded: Long = this.songs.maxOfOrNull { it.added } ?: 0

    /** "Artist · 1997", or just the artist. */
    val subtitle: String get() = if (year > 0) "$artist · $year" else artist

    /** How many discs its songs are on (2 or more: the album page shows "Disc 1", "Disc 2"). */
    val discs: Int = this.songs.map { maxOf(it.disc, 1) }.distinct().size

    override fun toString() = "$artist - $title"
}

/** An artist with every song they perform on (featured ones too), their albums, and the albums they're only on as a guest. */
class ArtistGroup(
    val key: String,
    val name: String,
    songs: List<Song>,
    /** Their albums, newest first; their songs without an album last, as an "Unknown Album" (not counted as an album). */
    val albums: List<AlbumGroup>,
    /** The albums they're only featured on, newest first, each with just their songs; then such songs without an album. */
    val featuredAlbums: List<AlbumGroup>,
    val isUnknown: Boolean,
) {
    val songs: List<Song> = songs.sortedWith(LibraryIndex.artistOrder)
    val albumCount: Int get() = albums.count { !it.isUnknown }

    /** Their own picture, else the first album's cover, else the first song's cover, else "". */
    var cover: String = albums.firstOrNull { it.cover.isNotEmpty() }?.cover
        ?: this.songs.firstOrNull { it.cover.isNotEmpty() }?.cover.orEmpty()
        internal set

    var hasOwnPicture: Boolean = false
        internal set

    override fun toString() = name
}

/**
 * The library grouped into albums and artists, by the desktop app's rules (LibraryIndex.cs): an album is the songs
 * with one album title and album artist; without an album artist tag, the songs with that title in the same folder
 * decide (one artist: theirs; several with distinct track numbers: "Various Artists"). An artist is everyone a song
 * names: its main artist and the ones featured ("A feat. B", "Song (ft. B & C)"). Rebuilt when the songs change.
 */
class LibraryIndex private constructor(
    val albums: List<AlbumGroup>,
    val artists: List<ArtistGroup>,
    /** The Genres page's genres, "No genre" last (see [TagGroups]). */
    val genres: List<TagGroup> = emptyList(),
    /** The Years page's decades and years, newest first, "No year" last. */
    val years: List<TagGroup> = emptyList(),
) {
    private val tagsByKey = (genres + years).associateBy { it.key }

    /** A genre, year or decade by its key. */
    fun tag(key: String): TagGroup? = tagsByKey[key]

    private val albumsByKey = HashMap<String, AlbumGroup>().apply {
        albums.forEach { put(it.key, it) }
        artists.forEach { a -> (a.albums + a.featuredAlbums).forEach { if (it.source != null) put(it.key, it) } }
    }
    private val artistsByKey = artists.associateBy { it.key }
    private val albumByUri = HashMap<String, AlbumGroup>().apply { albums.forEach { album -> album.songs.forEach { put(it.uri, album) } } }

    fun album(key: String): AlbumGroup? = albumsByKey[key]

    fun artist(key: String): ArtistGroup? = artistsByKey[key]

    /** The artist page for a name ("Queen", or a song's artist "A feat. B" → A). */
    fun artistNamed(name: String): ArtistGroup? = artistsByKey[normalize(name)]

    /** The album a song is on in the Albums tab. */
    fun albumOf(uri: String): AlbumGroup? = albumByUri[uri]

    /**
     * Gives albums, artists, genres and years the pictures set for them (by key), as the PC's ApplyArtwork; the
     * others keep their songs' covers. An artist or tag without one of its own shows its first album's (own) cover.
     */
    /** Every album, artist, genre and year key in the library (what likes and pictures are kept for). */
    fun keysInUse(): Set<String> = buildSet {
        for (album in albums + artists.flatMap { it.albums + it.featuredAlbums }) {
            add(album.key)
            album.source?.let { add(it.key) }
        }
        for (artist in artists) add(artist.key)
        for (tag in genres + years) add(tag.key)
    }

    fun applyPictures(pictures: List<OwnPicture>): LibraryIndex {
        if (pictures.isEmpty()) return this
        val byKind = pictures.groupBy { it.kind }.mapValues { (_, list) -> list.associate { it.key to it.cover } }
        val albumPictures = byKind[PictureKind.Album].orEmpty()
        val allAlbums = albums + artists.flatMap { it.albums + it.featuredAlbums }
        for (album in allAlbums) {
            val own = albumPictures[album.key] ?: album.source?.let { albumPictures[it.key] }
            if (own != null) {
                album.cover = own
                album.hasOwnPicture = albumPictures.containsKey(album.key)
            }
        }
        val artistPictures = byKind[PictureKind.Artist].orEmpty()
        for (artist in artists) {
            val own = artistPictures[artist.key]
            artist.hasOwnPicture = own != null
            artist.cover = own ?: artist.albums.firstOrNull { it.cover.isNotEmpty() }?.cover ?: artist.cover
        }
        for (tag in genres + years) {
            val own = byKind[OwnPicture.kindOf(tag.key)]?.get(tag.key)
            tag.hasOwnPicture = own != null
            tag.cover = own ?: tag.albums.firstOrNull { it.cover.isNotEmpty() }?.cover ?: tag.cover
        }
        return this
    }

    companion object {
        const val VARIOUS_ARTISTS = "Various Artists"
        const val UNKNOWN_ALBUM_KEY = "\u001Funknown"

        val EMPTY = LibraryIndex(emptyList(), emptyList())

        private val collator: Collator get() = Collator.getInstance().apply { strength = Collator.PRIMARY }
        private val featureSeparators = Regex(",|&| and |;")
        // As on the PC; \s and \b spelled out, because .NET's mean every language's spaces and letters.
        private const val S = DotNetText.SPACE
        private val featuringInArtist = Regex("""^(?<main>.+?)$S*[(\[]?$S*${DotNetText.WORD_START}(?:featuring|featured|feat\.?|ft\.?|starring)$S+(?<rest>.+?)[)\]]?$S*$""", RegexOption.IGNORE_CASE)
        private val featuringInTitle = Regex("""[(\[]$S*(?:featuring|featured|feat\.?|ft\.?|starring)$S+(?<rest>[^)\]]+)[)\]]""", RegexOption.IGNORE_CASE)

        /** A name in a key, exactly as on the PC: trimmed and in lower case. */
        fun normalize(value: String): String = DotNetText.lowerInvariant(DotNetText.trim(value))

        private fun numberOrLast(number: Int) = if (number > 0) number else Int.MAX_VALUE

        val albumOrder: Comparator<Song> = Comparator { a, b ->
            compareValues(maxOf(a.disc, 1), maxOf(b.disc, 1)).takeIf { it != 0 }
                ?: compareValues(numberOrLast(a.track), numberOrLast(b.track)).takeIf { it != 0 }
                ?: collator.compare(a.title, b.title).takeIf { it != 0 }
                ?: a.path.compareTo(b.path, ignoreCase = true)
        }

        val artistOrder: Comparator<Song> = Comparator { a, b ->
            compareValues(isUnknownAlbum(a), isUnknownAlbum(b)).takeIf { it != 0 }
                ?: collator.compare(a.album, b.album).takeIf { it != 0 }
                ?: albumOrder.compare(a, b)
        }

        /** The name used for sorting: without a leading "The ". */
        fun sortName(name: String): String = if (name.startsWith("The ", ignoreCase = true) && name.length > 4) name.substring(4) else name

        fun isUnknownAlbum(song: Song) = DotNetText.isBlank(song.album) || song.album == Song.UNKNOWN_ALBUM

        /** The performer a song belongs to, without featured guests ("A feat. B" → "A"). */
        fun mainArtist(song: Song): String {
            val artist = DotNetText.trim(song.artist)
            val match = featuringInArtist.find(artist)
            val main = match?.groups?.get("main")?.value?.let(DotNetText::trim) ?: artist
            return main.ifEmpty { Song.UNKNOWN_ARTIST }
        }

        /** The main artist first, then the featured ones, from the artist ("A feat. B") and the title ("(ft. C)"). */
        fun artistNames(song: Song): List<String> {
            val names = mutableListOf(mainArtist(song))
            featuringInArtist.find(DotNetText.trim(song.artist))?.groups?.get("rest")?.value?.let { addFeatured(names, it) }
            featuringInTitle.findAll(song.title).forEach { m -> m.groups["rest"]?.value?.let { addFeatured(names, it) } }
            return names
        }

        private fun addFeatured(names: MutableList<String>, featured: String) {
            for (part in featured.split(featureSeparators)) {
                val name = DotNetText.trim(part).trim('(', ')', '[', ']', ' ')
                if (name.isNotEmpty() && names.none { normalize(it) == normalize(name) }) names += name
            }
        }

        private fun folderOf(song: Song) = normalize(song.path.substringBeforeLast('/', ""))

        fun build(songs: List<Song>): LibraryIndex {
            val albums = buildAlbums(songs)
            val artists = buildArtists(songs, albums)
            val c = collator
            val sorted = albums.sortedWith(compareBy<AlbumGroup> { it.isUnknown }.thenComparator { a, b -> c.compare(a.title, b.title) })
            return LibraryIndex(sorted, artists, TagGroups.genres(songs, albums), TagGroups.years(songs, albums))
        }

        private fun buildAlbums(songs: List<Song>): List<AlbumGroup> {
            // Each song's album artist: its tag; without one, the songs with the same title in the same folder decide.
            val artistOf = LinkedHashMap<Song, String>()
            val unknown = ArrayList<Song>()
            val untagged = LinkedHashMap<String, MutableList<Song>>()
            for (song in songs) {
                when {
                    isUnknownAlbum(song) -> unknown += song
                    !DotNetText.isBlank(song.albumArtist) -> artistOf[song] = DotNetText.trim(song.albumArtist)
                    else -> untagged.getOrPut(folderOf(song) + "\u001F" + normalize(song.album)) { ArrayList() } += song
                }
            }
            for (bucket in untagged.values) {
                val artistCount = bucket.map { normalize(mainArtist(it)) }.distinct().size
                val compilation = artistCount > 1 && hasDistinctTrackNumbers(bucket)
                for (song in bucket) artistOf[song] = if (compilation) VARIOUS_ARTISTS else mainArtist(song)
            }
            // Grouped by album artist and title: this also joins an album split over folders (CD1, CD2).
            val albums = artistOf.entries.groupBy { normalize(it.value) + "\u001F" + normalize(it.key.album) }
                .map { (key, group) -> AlbumGroup(key, DotNetText.trim(group[0].key.album), group[0].value, group.map { it.key }, isUnknown = false) }
                .toMutableList()
            if (unknown.isNotEmpty()) {
                val artists = unknown.map(::mainArtist).distinctBy(DotNetText::ignoreCaseKey)
                albums += AlbumGroup(UNKNOWN_ALBUM_KEY, Song.UNKNOWN_ALBUM, artists.singleOrNull() ?: VARIOUS_ARTISTS, unknown, isUnknown = true)
            }
            return albums
        }

        private fun hasDistinctTrackNumbers(songs: List<Song>) =
            songs.all { it.track > 0 } && songs.map { maxOf(it.disc, 1) to it.track }.distinct().size == songs.size

        private fun buildArtists(songs: List<Song>, albums: List<AlbumGroup>): List<ArtistGroup> {
            val byKey = LinkedHashMap<String, Pair<String, MutableList<Song>>>()
            for (song in songs) {
                for (name in artistNames(song)) byKey.getOrPut(normalize(name)) { name to ArrayList() }.second += song
            }
            val credited = albums.filter { !it.isUnknown }.groupBy { normalize(it.artist) }
            val albumOf = HashMap<Song, AlbumGroup>().apply { albums.forEach { a -> a.songs.forEach { put(it, a) } } }
            val unknownKey = normalize(Song.UNKNOWN_ARTIST)
            val c = collator
            return byKey.map { (key, entry) ->
                val (own, featured) = artistAlbums(key, entry.first, entry.second, albumOf, credited[key].orEmpty())
                ArtistGroup(key, entry.first, entry.second, own, featured, key == unknownKey)
            }.sortedWith(compareBy<ArtistGroup> { it.isUnknown }.thenComparator { a, b -> c.compare(sortName(a.name), sortName(b.name)) })
        }

        // An artist's albums, as on the PC: their songs by album title. An album credited to them that holds all of a
        // title's songs is shown whole; otherwise an album of just their songs. A title where they're only a guest goes
        // to the featured albums. Albums credited to them without a song of theirs are shown whole too.
        private fun artistAlbums(
            artistKey: String,
            artistName: String,
            songs: List<Song>,
            albumOf: Map<Song, AlbumGroup>,
            credited: List<AlbumGroup>,
        ): Pair<List<AlbumGroup>, List<AlbumGroup>> {
            val own = ArrayList<AlbumGroup>()
            val featured = ArrayList<AlbumGroup>()
            fun isMain(song: Song) = normalize(mainArtist(song)) == artistKey
            for ((title, titleSongs) in songs.filter { !isUnknownAlbum(it) }.groupBy { normalize(it.album) }) {
                val homes = titleSongs.map { albumOf[it] }.distinct()
                val source = homes.firstOrNull { it != null }
                val key = "\u001Eartist\u001F$artistKey\u001F$title"
                val home = homes.singleOrNull()
                when {
                    home != null && normalize(home.artist) == artistKey -> own += home
                    titleSongs.any(::isMain) || homes.any { it != null && normalize(it.artist) == artistKey } ->
                        own += AlbumGroup(key, DotNetText.trim(titleSongs[0].album), artistName, titleSongs, false, source)
                    else -> featured += AlbumGroup(key, DotNetText.trim(titleSongs[0].album), source?.artist ?: mainArtist(titleSongs[0]), titleSongs, false, source)
                }
            }
            val titles = (own + featured).map { normalize(it.title) }.toSet()
            own += credited.filter { normalize(it.title) !in titles }
            val c = collator
            val newestFirst = compareByDescending<AlbumGroup> { it.year }.thenComparator { a, b -> c.compare(a.title, b.title) }
            val ownSorted = own.sortedWith(newestFirst).toMutableList()
            val featuredSorted = featured.sortedWith(newestFirst).toMutableList()

            val loose = songs.filter(::isUnknownAlbum)
            val ownLoose = loose.filter(::isMain)
            val featuredLoose = loose.filterNot(::isMain)
            if (ownLoose.isNotEmpty()) {
                ownSorted += AlbumGroup("\u001Eartist\u001F$artistKey\u001F$UNKNOWN_ALBUM_KEY", Song.UNKNOWN_ALBUM, artistName, ownLoose, true, albumOf[ownLoose[0]])
            }
            if (featuredLoose.isNotEmpty()) {
                val by = featuredLoose.map(::mainArtist).distinctBy(DotNetText::ignoreCaseKey)
                featuredSorted += AlbumGroup(
                    "\u001Eartist\u001F$artistKey\u001Ffeatured$UNKNOWN_ALBUM_KEY", Song.UNKNOWN_ALBUM,
                    by.singleOrNull() ?: VARIOUS_ARTISTS, featuredLoose, true, albumOf[featuredLoose[0]],
                )
            }
            return ownSorted to featuredSorted
        }
    }
}
