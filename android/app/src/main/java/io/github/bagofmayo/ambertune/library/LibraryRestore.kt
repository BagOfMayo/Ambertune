package io.github.bagofmayo.ambertune.library

import android.net.Uri
import android.provider.DocumentsContract
import java.io.File
import java.util.Locale

/** Song addresses and places in the music folder ("Artist/Album/01 Song.mp3"), both ways. */
interface SongAddresses {
    /** Where a song address is inside the music folder, or null when it isn't in it. */
    fun pathOf(uri: String): String?

    /** The address a file at [path] inside the music folder has (or will have when it's there), or null when unknown. */
    fun uriOf(path: String): String?
}

/**
 * Addresses inside the music folder chosen in Android's folder picker. On the phone's own storage and memory cards a
 * file's id is the folder's id plus its path, so a song that isn't there yet already has its address: its playlist
 * places, likes and plays come to life when the file arrives, as on the PC.
 */
class TreeAddresses(private val tree: Uri) : SongAddresses {
    private val treeId: String? = runCatching { DocumentsContract.getTreeDocumentId(tree) }.getOrNull()
    private val pathIds = treeId?.contains(':') == true

    override fun pathOf(uri: String): String? {
        val id = runCatching { DocumentsContract.getDocumentId(Uri.parse(uri)) }.getOrNull() ?: return null
        val root = treeId ?: return null
        if (!pathIds) return null
        val prefix = if (root.endsWith(":") || root.endsWith("/")) root else "$root/"
        return id.removePrefix(prefix).takeIf { id.startsWith(prefix) && it.isNotEmpty() }
    }

    override fun uriOf(path: String): String? {
        val root = treeId?.takeIf { pathIds } ?: return null
        val id = if (root.endsWith(":") || root.endsWith("/")) root + path else "$root/$path"
        return DocumentsContract.buildDocumentUriUsingTree(tree, id).toString()
    }
}

/** Addresses of files in a folder on the PC's disk (the tests; see [FileMusicSource]). */
class FileAddresses(private val root: File) : SongAddresses {
    override fun pathOf(uri: String): String? {
        val file = Uri.parse(uri).path?.let(::File) ?: return null
        return file.relativeToOrNull(root)?.invariantSeparatorsPath?.takeIf { it.isNotEmpty() && !it.startsWith("..") }
    }

    override fun uriOf(path: String): String = Uri.fromFile(File(root, path)).toString()
}

/** What to restore, and whether it's added to what's there or replaces it. */
data class RestoreOptions(
    val playlists: Boolean = true,
    val likes: Boolean = true,
    val plays: Boolean = true,
    /** Album, artist, genre and year pictures (playlists' come with the playlists). */
    val pictures: Boolean = true,
    val replace: Boolean = false,
    /** Songs' own sound settings (the equalizer's "Only this song"). */
    val songSounds: Boolean = true,
    /** Liked albums (with [likes]) and album pictures (with [pictures]); off: what's here about albums stays as it is. */
    val albums: Boolean = true,
    /** Liked songs (with [likes]; off: only albums' likes). */
    val likedSongs: Boolean = true,
    /** Artist, genre and year pictures (with [pictures]; off: only album pictures). */
    val otherPictures: Boolean = true,
) {
    fun wants(kind: PictureKind) = if (kind == PictureKind.Album) albums else otherPictures
}

/** What a restore did. */
data class RestoreResult(
    val playlists: Int = 0,
    val likes: Int = 0,
    val plays: Int = 0,
    /** Songs the restored parts point at that aren't on the phone (their places come back when the files are there). */
    val missingSongs: Int = 0,
    val likedAlbums: Int = 0,
    val pictures: Int = 0,
    val songSounds: Int = 0,
)

/**
 * Brings a library file's playlists, likes and plays into the library, by the PC's rules (docs/library-format.md,
 * "Restoring"):
 * 1. Each song is found on the phone by its place in the music folder (case doesn't matter, as on Windows); else, when
 *    the fingerprint rules are the same, by its sound fingerprint (it was moved or renamed). Songs still not found are
 *    missing: what points at them points at where the file would be, and comes to life when it's there.
 * 2. The chosen parts are either **added** to what's there (nothing is removed; a playlist in both, by id and else
 *    by name, keeps its songs and gets the backup's others at its end; a like or a play already there stays as it
 *    is) or **replace** what's there (they become exactly as in the file; a playlist in both keeps its place here).
 * 3. Always: each found song's date added becomes the earlier of the two.
 * Everything happens in one database transaction.
 */
class LibraryRestore(
    private val database: LibraryDatabase,
    private val covers: CoverStore,
    private val addresses: SongAddresses,
    private val now: () -> Long = System::currentTimeMillis,
) {
    /**
     * Restores from [reader]. [songs] are the library's songs; [fingerprinted] works out the fingerprints still
     * missing and returns the songs again (called only when a song can't be found by its place, and could be by its
     * fingerprint).
     */
    suspend fun restore(
        reader: LibraryPackageReader,
        options: RestoreOptions,
        songs: List<Song>,
        fingerprinted: suspend () -> List<Song> = { songs },
    ): RestoreResult {
        val library = reader.library()
        val sameRules = reader.manifest.audioHashVersion == AudioHash.VERSION

        var local = songs
        val byPath = HashMap<String, Song>()
        fun index() {
            byPath.clear()
            for (song in local) byPath.putIfAbsent(song.path.lowercase(Locale.ROOT), song)
        }
        index()
        val safePaths = library.songs.associate { it.id to LibraryPackage.safePath(it.path) }
        val needHashes = sameRules && library.songs.any { s ->
            !s.audioHash.isNullOrEmpty() && safePaths[s.id]?.lowercase(Locale.ROOT)?.let(byPath::get) == null
        }
        if (needHashes && local.any { it.audioHash.isEmpty() }) {
            local = fingerprinted()
            index()
        }
        val byHash = if (sameRules) local.filter { it.audioHash.isNotEmpty() }.groupBy { it.audioHash }.mapValues { it.value.first() } else emptyMap()

        val present = local.mapTo(HashSet()) { it.uri }
        val targets = HashMap<Int, String>()
        for (song in library.songs) {
            val path = safePaths[song.id]
            val target = path?.lowercase(Locale.ROOT)?.let(byPath::get)?.uri
                ?: song.audioHash?.takeIf { it.isNotEmpty() }?.let(byHash::get)?.uri
                ?: path?.let(addresses::uriOf)
            if (target != null) targets[song.id] = target
        }

        val referenced = HashSet<Int>()
        fun target(id: Int): String? = targets[id].also { referenced += id }

        // A playlist's picture from the file, saved in the cover store; "" when it isn't usable.
        fun picture(entry: String): String = reader.picture(entry)?.let(covers::save).orEmpty()

        return database.inTransaction {
            var playlists = 0
            if (options.playlists) {
                val existing = database.playlists()
                val merged = HashSet<Long>()
                val uids = existing.mapTo(HashSet()) { it.uid.lowercase(Locale.ROOT) }
                val order = ArrayList<Long>() // replacing: the backup's order
                for (playlist in library.playlists) {
                    val smart = playlist.smart
                    val uris = if (smart != null) emptyList() else playlist.songs.mapNotNull(::target).distinct()
                    // By id everywhere; else by name, only a playlist of the same kind (smart or not), as on the PC.
                    val match = existing.firstOrNull { it.id !in merged && playlist.uid != null && it.uid.equals(playlist.uid, ignoreCase = true) }
                        ?: existing.firstOrNull { it.id !in merged && it.isSmart == (smart != null) && it.name.equals(playlist.name, ignoreCase = true) }
                    if (match != null) {
                        merged += match.id
                        order += match.id
                        if (options.replace) {
                            val cover = playlist.cover?.let(::picture).orEmpty()
                            database.setPlaylistInfo(match.id, playlist.name, cover, playlist.created, playlist.modified)
                            database.setPlaylistLiked(match.id, playlist.liked)
                            database.setPlaylistRules(match.id, smart, playlist.modified)
                            database.setPlaylistSongs(match.id, uris, playlist.modified)
                        } else {
                            // It keeps its songs (a smart one its rules) and gets the backup's songs it doesn't have.
                            if (!match.isSmart && smart == null) {
                                val new = uris.filter { it !in match.uris }
                                if (new.isNotEmpty()) database.setPlaylistSongs(match.id, match.uris + new, now())
                            }
                            if (match.liked == null && playlist.liked != null) database.setPlaylistLiked(match.id, playlist.liked)
                            if (match.cover.isEmpty()) playlist.cover?.let(::picture)?.takeIf { it.isNotEmpty() }?.let { database.setPlaylistCover(match.id, it, match.modified) }
                        }
                    } else {
                        val uid = playlist.uid?.takeIf { LibraryPackage.isUid(it) && uids.add(it.lowercase(Locale.ROOT)) } ?: LibraryDatabase.newUid()
                        val cover = playlist.cover?.let(::picture).orEmpty()
                        val id = database.createPlaylist(playlist.name.ifBlank { "Playlist" }, playlist.created, uid, playlist.modified, cover, playlist.liked, smart)
                        database.setPlaylistSongs(id, uris, playlist.modified)
                        order += id
                    }
                    playlists++
                }
                if (options.replace) {
                    for (old in existing) if (old.id !in merged) database.deletePlaylist(old.id)
                    database.setPlaylistOrder(order)
                }
            }

            var likes = 0
            var likedAlbums = 0
            // Replacing keeps what's kept about hidden songs here (they aren't in backups), as on the PC.
            val hidden = database.hiddenSongs().keys
            val hiddenLikes = database.likes().filterKeys { it in hidden }
            val hiddenPlays = database.plays().filter { it.uri in hidden }
            val hiddenListens = database.shortListens().filter { it.uri in hidden }
            if (options.likes) {
                if (options.replace) {
                    if (options.likedSongs) {
                        database.deleteAllLikes()
                        for ((uri, liked) in hiddenLikes) database.setLiked(listOf(uri), liked)
                    }
                    if (options.albums) database.deleteAllAlbumLikes()
                }
                val albumsThere = database.albumLikes()
                for (like in if (options.albums) library.albumLikes else emptyList()) {
                    if (like.key in albumsThere) continue
                    database.setAlbumLiked(like.key, like.liked)
                    likedAlbums++
                }
                val there = database.likes()
                for (like in if (options.likedSongs) library.likes else emptyList()) {
                    val uri = target(like.song) ?: continue
                    if (uri in there) continue
                    database.setLiked(listOf(uri), like.liked)
                    likes++
                }
            }

            var pictures = 0
            if (options.pictures) {
                if (options.replace) {
                    for (old in database.pictures()) if (options.wants(old.kind)) database.setPicture(old.kind, old.key, null)
                }
                val there = database.pictures().mapTo(HashSet()) { it.kind to it.key }
                for (entry in library.pictures) {
                    val kind = PictureKind.entries.firstOrNull { it.name == entry.kind }?.takeIf(options::wants) ?: continue
                    if (entry.key.isEmpty() || !there.add(kind to entry.key)) continue
                    val cover = picture(entry.file).ifEmpty { null } ?: continue
                    database.setPicture(kind, entry.key, cover)
                    pictures++
                }
            }

            var plays = 0
            if (options.plays) {
                if (options.replace) {
                    database.deleteAllPlays()
                    database.deleteAllShortListens()
                    for (play in hiddenPlays) database.addPlay(play.uri, play.played, play.listenedMs)
                    for (listen in hiddenListens) database.addShortListen(listen.uri, listen.day, listen.listenedMs)
                }
                // Short listening (time played that isn't plays) comes with the play history, per song and day; as on the
                // PC, a day already here keeps the larger time, so restoring the same backup twice doesn't add it up twice.
                val days = database.shortListens().associateTo(HashMap()) { (it.uri to it.day) to it.listenedMs }
                for (listen in library.shortListens) {
                    val uri = target(listen.song) ?: continue
                    val here = days[uri to listen.day] ?: 0
                    if (listen.listenedMs > here) {
                        database.addShortListen(uri, listen.day, listen.listenedMs - here)
                        days[uri to listen.day] = listen.listenedMs
                    }
                }
                val there = database.plays().mapTo(HashSet()) { it.uri to it.played }
                for (play in library.plays) {
                    val uri = target(play.song) ?: continue
                    if (!there.add(uri to play.played)) continue
                    database.addPlay(uri, play.played, play.listenedMs)
                    plays++
                }
            }

            for (song in library.songs) {
                val added = song.added ?: continue
                val uri = targets[song.id] ?: continue
                if (uri in present) database.setAdded(uri, added)
            }

            // Songs' own sound settings: when adding, a song that has its own here keeps them (as on the PC).
            var sounds = 0
            if (options.songSounds) {
                val here = database.songSounds()
                if (options.replace) {
                    database.deleteAllSongSounds()
                    for ((uri, sound) in here) if (uri in hidden) database.setSongSound(uri, sound)
                }
                for ((id, sound) in library.songSounds) {
                    val uri = target(id) ?: continue
                    if (!options.replace && uri in here) continue
                    database.setSongSound(uri, sound)
                    sounds++
                }
            }

            // Always: the groups kept whole in Find duplicates are added (as on the PC).
            for ((members, kept) in library.keptDuplicates) {
                val uris = members.mapNotNull(::target).distinct()
                if (uris.size > 1) database.addKeptDuplicate(DuplicateFinder.signatureOf(uris), kept.takeIf { it > 0 } ?: System.currentTimeMillis())
            }

            RestoreResult(
                playlists = playlists,
                likes = likes,
                plays = plays,
                missingSongs = referenced.count { id -> targets[id]?.let { it !in present } == true }, // as on the PC: places it can't have aren't counted
                likedAlbums = likedAlbums,
                pictures = pictures,
                songSounds = sounds,
            )
        }
    }
}
