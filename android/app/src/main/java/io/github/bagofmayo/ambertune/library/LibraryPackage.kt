package io.github.bagofmayo.ambertune.library

import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.io.Closeable
import java.io.File
import java.io.IOException
import java.io.OutputStream
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneOffset
import java.time.format.DateTimeParseException
import java.util.UUID
import java.util.zip.CRC32
import java.util.zip.ZipEntry
import java.util.zip.ZipException
import java.util.zip.ZipFile
import java.util.zip.ZipOutputStream

/**
 * The "Ambertune library" file (.ambertune), exactly as the PC app reads and writes it (docs/library-format.md,
 * version 1): a zip holding
 * - manifest.json: what's inside (format, version, kind, when, counts), read first to show a backup before restoring;
 * - library.json: the songs (path inside the music folder, sound fingerprint), playlists, likes and plays;
 * - pictures/…: the pictures the app keeps itself (here: playlists' own pictures);
 * - music/…: the song files (only in some PC backups; the phone doesn't copy them yet).
 * Everything refers to a song by its id (its index in library.json's songs). Times are UTC, ISO 8601.
 */
object LibraryPackage {
    const val FORMAT_NAME = "Ambertune library"
    const val FORMAT_VERSION = 1
    const val EXTENSION = ".ambertune"
    const val MANIFEST = "manifest.json"
    const val LIBRARY = "library.json"
    const val PICTURES = "pictures/"
    const val MUSIC = "music/"
    const val BACKUP_KIND = "backup"

    /** As on the PC: bigger pictures, and a bigger library.json, aren't taken in. */
    const val MAX_PICTURE_BYTES = 64L * 1024 * 1024
    const val MAX_LIBRARY_BYTES = 1024L * 1024 * 1024
    const val MAX_MANIFEST_BYTES = 1024L * 1024

    /** "Ambertune backup 2026-12-10.ambertune". */
    fun suggestedFileName(date: java.time.LocalDate) = "Ambertune backup $date$EXTENSION"

    fun time(millis: Long): String = Instant.ofEpochMilli(millis).toString()

    /** A time as the PC writes it ("2026-11-24T19:05:00.1234567Z"); one without a zone is taken as UTC. */
    fun parseTime(text: String?): Long? {
        if (text.isNullOrBlank()) return null
        return try {
            Instant.parse(text).toEpochMilli()
        } catch (_: DateTimeParseException) {
            try {
                LocalDateTime.parse(text).toInstant(ZoneOffset.UTC).toEpochMilli()
            } catch (_: DateTimeParseException) {
                null
            }
        }
    }

    /**
     * A stored song path, if it's a safe place inside the music folder ("Artist/Album/01 Song.mp3"), with "/"
     * separators. Null for a full path (a file that was outside the PC's music folder) and for anything that would
     * lead outside it (".." or "." parts, empty parts, characters Windows doesn't allow, trailing dots or spaces), as
     * on the PC.
     */
    fun safePath(path: String): String? {
        if (path.isBlank() || path.startsWith("/") || path.startsWith("\\") || (path.length >= 2 && path[1] == ':')) return null
        val parts = path.split('/', '\\')
        val bad = parts.any { part ->
            part.isEmpty() || part == "." || part == ".." || part.endsWith('.') || part.endsWith(' ') ||
                part.any { it < ' ' || it in "<>:\"|?*" }
        }
        return if (bad) null else parts.joinToString("/")
    }

    fun isUid(text: String?): Boolean = text != null && runCatching { UUID.fromString(text) }.isSuccess && text.length == 36
}

/** Why a file can't be used: shown to the user. */
class BackupException(val reason: Reason, cause: Throwable? = null) : Exception(reason.name, cause) {
    enum class Reason {
        /** Not an Ambertune library file at all. */
        NotABackup,

        /** Made by a newer Ambertune (a higher format version). */
        Newer,

        /** An Ambertune file, but damaged. */
        Damaged,
    }
}

data class PackageCounts(
    val songs: Int = 0,
    val songFiles: Int = 0,
    val songBytes: Long = 0,
    val playlists: Int = 0,
    val likedSongs: Int = 0,
    val likedAlbums: Int = 0,
    val pictures: Int = 0,
    val plays: Int = 0,
    val keptDuplicates: Int = 0,
    val songSounds: Int = 0,
)

/** manifest.json. */
data class PackageManifest(
    val format: String = LibraryPackage.FORMAT_NAME,
    val version: Int = LibraryPackage.FORMAT_VERSION,
    val kind: String = LibraryPackage.BACKUP_KIND,
    val created: Long = 0,
    /** "Ambertune 1.0.0" (the PC), "Ambertune for Android 0.1.0" (the phone). */
    val createdBy: String? = null,
    val libraryId: String? = null,
    val audioHashVersion: Int = 0,
    val counts: PackageCounts = PackageCounts(),
)

/** A song in library.json. [id] is its index there. */
data class PackageSong(
    val id: Int,
    val path: String,
    val audioHash: String? = null,
    val title: String? = null,
    val artist: String? = null,
    val album: String? = null,
    val durationMs: Long = 0,
    val size: Long = 0,
    val added: Long? = null,
    /** Its file inside the package (music/…), when the songs are in it. */
    val file: String? = null,
    /** A file that wasn't in the library (a playlist, like or play still points at it). */
    val missing: Boolean = false,
)

data class PackagePlaylist(
    val uid: String?,
    val name: String,
    val created: Long,
    val modified: Long,
    /** Its own picture (pictures/…), if it has one. */
    val cover: String? = null,
    /** When it was liked, or null. */
    val liked: Long? = null,
    /** A smart playlist's rules (its songs are picked by them), or null. */
    val smart: SmartRules? = null,
    val songs: List<Int> = emptyList(),
)

/** A liked album, by its key (album artist and title, as in LibraryIndex). */
data class PackageAlbumLike(val key: String, val liked: Long)

/** An album's, artist's, genre's or year's own picture: [kind] as the PC writes it, [file] its entry (pictures/…). */
data class PackagePicture(val kind: String, val key: String, val file: String)

data class PackageLike(val song: Int, val liked: Long)

data class PackagePlay(val song: Int, val played: Long, val listenedMs: Long)

/** A song's listening on one day that didn't become a play ([day]: that day's local midnight). */
data class PackageShortListen(val song: Int, val day: Long, val listenedMs: Long)

/** library.json: what a library file holds besides its pictures and songs. */
data class PackageLibrary(
    val songs: List<PackageSong> = emptyList(),
    val playlists: List<PackagePlaylist> = emptyList(),
    val likes: List<PackageLike> = emptyList(),
    val plays: List<PackagePlay> = emptyList(),
    val shortListens: List<PackageShortListen> = emptyList(),
    val albumLikes: List<PackageAlbumLike> = emptyList(),
    val pictures: List<PackagePicture> = emptyList(),
    /** Groups of copies kept whole in Find duplicates (song ids), with when. */
    val keptDuplicates: List<Pair<List<Int>, Long>> = emptyList(),
    /** Songs' own sound settings (the equalizer's "Only this song"), by song id. */
    val songSounds: List<Pair<Int, io.github.bagofmayo.ambertune.playback.SoundSettings>> = emptyList(),
)

/** Reads a library file. Throws [BackupException] when it isn't one the app can use. */
class LibraryPackageReader(file: File) : Closeable {
    private val zip: ZipFile = try {
        ZipFile(file)
    } catch (e: ZipException) {
        throw BackupException(BackupException.Reason.NotABackup, e)
    }

    val manifest: PackageManifest = try {
        readManifest()
    } catch (e: Exception) {
        zip.close()
        throw e
    }

    override fun close() = zip.close()

    private fun text(name: String, maxBytes: Long): String {
        val entry = zip.getEntry(name) ?: throw BackupException(BackupException.Reason.NotABackup)
        if (entry.size > maxBytes) throw BackupException(BackupException.Reason.Damaged)
        return try {
            zip.getInputStream(entry).use { it.readBytes() }.toString(Charsets.UTF_8).removePrefix("\uFEFF")
        } catch (e: IOException) {
            throw BackupException(BackupException.Reason.Damaged, e)
        }
    }

    private fun readManifest(): PackageManifest {
        val json = try {
            JSONObject(text(LibraryPackage.MANIFEST, LibraryPackage.MAX_MANIFEST_BYTES))
        } catch (e: JSONException) {
            throw BackupException(BackupException.Reason.NotABackup, e)
        }
        val format = json.optString("format")
        if (format != LibraryPackage.FORMAT_NAME) throw BackupException(BackupException.Reason.NotABackup)
        val version = json.optInt("version", 1)
        if (version > LibraryPackage.FORMAT_VERSION) throw BackupException(BackupException.Reason.Newer)
        val counts = json.optJSONObject("counts") ?: JSONObject()
        return PackageManifest(
            format = format,
            version = version,
            kind = json.optString("kind", LibraryPackage.BACKUP_KIND),
            created = LibraryPackage.parseTime(json.optStringOrNull("created")) ?: 0,
            createdBy = json.optStringOrNull("createdBy"),
            libraryId = json.optStringOrNull("libraryId"),
            audioHashVersion = json.optInt("audioHashVersion"),
            counts = PackageCounts(
                songs = counts.optInt("songs"),
                songFiles = counts.optInt("songFiles"),
                songBytes = counts.optLong("songBytes"),
                playlists = counts.optInt("playlists"),
                likedSongs = counts.optInt("likedSongs"),
                likedAlbums = counts.optInt("likedAlbums"),
                pictures = counts.optInt("pictures"),
                plays = counts.optInt("plays"),
                keptDuplicates = counts.optInt("keptDuplicates"),
                songSounds = counts.optInt("songSounds"),
            ),
        )
    }

    /** library.json's songs, playlists, likes and plays. */
    fun library(): PackageLibrary {
        try {
            val json = JSONObject(text(LibraryPackage.LIBRARY, LibraryPackage.MAX_LIBRARY_BYTES))
            val songs = json.array("songs").mapObjects { s ->
                PackageSong(
                    id = s.getInt("id"),
                    path = s.optString("path"),
                    audioHash = s.optStringOrNull("audioHash"),
                    title = s.optStringOrNull("title"),
                    artist = s.optStringOrNull("artist"),
                    album = s.optStringOrNull("album"),
                    durationMs = s.optLong("durationMs"),
                    size = s.optLong("size"),
                    added = LibraryPackage.parseTime(s.optStringOrNull("added")),
                    file = s.optStringOrNull("file"),
                    missing = s.optBoolean("missing"),
                )
            }
            val playlists = json.array("playlists").mapObjects { p ->
                val created = LibraryPackage.parseTime(p.optStringOrNull("created")) ?: 0
                PackagePlaylist(
                    uid = p.optStringOrNull("uid"),
                    name = p.optString("name"),
                    created = created,
                    modified = LibraryPackage.parseTime(p.optStringOrNull("modified")) ?: created,
                    cover = p.optStringOrNull("cover"),
                    liked = LibraryPackage.parseTime(p.optStringOrNull("liked")),
                    smart = if (p.has("smart") && !p.isNull("smart")) SmartRules.fromJson(p.optJSONObject("smart")) ?: SmartRules() else null,
                    songs = p.array("songs").let { a -> (0 until a.length()).map { a.getInt(it) } },
                )
            }.let { list ->
                // Files from before playlists could be ordered list them in no particular order: by name then.
                if (json.optBoolean("playlistsInOrder")) list else list.sortedWith(compareBy(String.CASE_INSENSITIVE_ORDER) { it.name })
            }
            val likes = json.array("likes").mapObjects { PackageLike(it.getInt("song"), LibraryPackage.parseTime(it.optStringOrNull("liked")) ?: 0) }
            val plays = json.array("plays").mapObjects {
                PackagePlay(it.getInt("song"), LibraryPackage.parseTime(it.optStringOrNull("played")) ?: 0, it.optLong("listenedMs"))
            }
            val shortListens = json.array("shortListens").mapObjects {
                PackageShortListen(it.getInt("song"), LibraryPackage.parseTime(it.optStringOrNull("day")) ?: 0, it.optLong("listenedMs"))
            }
            val albumLikes = json.array("albumLikes").mapObjects { PackageAlbumLike(it.optString("key"), LibraryPackage.parseTime(it.optStringOrNull("liked")) ?: 0) }
                .filter { it.key.isNotEmpty() }
            val pictures = json.array("pictures").mapObjects { PackagePicture(it.optString("kind"), it.optString("key"), it.optString("file")) }
            val kept = json.array("keptDuplicates").mapObjects { k ->
                k.array("songs").let { a -> (0 until a.length()).map { a.getInt(it) } } to (LibraryPackage.parseTime(k.optStringOrNull("kept")) ?: 0)
            }.filter { it.first.size > 1 }
            val sounds = json.array("songSounds").mapObjects { o ->
                val gains = o.optJSONArray("gains")
                o.getInt("song") to io.github.bagofmayo.ambertune.playback.SoundSettings(
                    o.optBoolean("equalizerOn"),
                    List(10) { i -> (gains?.optDouble(i, 0.0) ?: 0.0).takeIf { !it.isNaN() }?.coerceIn(-12.0, 12.0) ?: 0.0 },
                    o.optBoolean("mono"),
                )
            }
            return PackageLibrary(songs, playlists, likes, plays, shortListens, albumLikes, pictures, kept, sounds)
        } catch (e: JSONException) {
            throw BackupException(BackupException.Reason.Damaged, e)
        }
    }

    /** A picture inside the package (pictures/…), or null when it isn't there, isn't one, or is far too big. */
    fun picture(name: String): ByteArray? {
        if (!name.startsWith(LibraryPackage.PICTURES)) return null
        val entry = zip.getEntry(name) ?: return null
        if (entry.isDirectory || entry.size > LibraryPackage.MAX_PICTURE_BYTES) return null
        return try {
            zip.getInputStream(entry).use { input ->
                // The size in the zip may not be told: read no more than the most a picture may have.
                val out = java.io.ByteArrayOutputStream()
                val buffer = ByteArray(1 shl 16)
                while (true) {
                    val read = input.read(buffer)
                    if (read < 0) break
                    out.write(buffer, 0, read)
                    if (out.size() > LibraryPackage.MAX_PICTURE_BYTES) return null
                }
                out.toByteArray()
            }
        } catch (_: IOException) {
            null
        }
    }

    private fun JSONObject.array(name: String): JSONArray = optJSONArray(name) ?: JSONArray()

    private fun <T> JSONArray.mapObjects(map: (JSONObject) -> T): List<T> = (0 until length()).map { map(getJSONObject(it)) }
}

private fun JSONObject.optStringOrNull(name: String): String? = if (has(name) && !isNull(name)) optString(name) else null

/** What a backup holds, read from the library database. */
data class BackupSnapshot(
    val songs: List<Song>,
    val playlists: List<Playlist>,
    val likes: Map<String, Long>,
    val plays: List<Play>,
    val shortListens: List<ShortListen> = emptyList(),
    val albumLikes: Map<String, Long> = emptyMap(),
    val pictures: List<OwnPicture> = emptyList(),
    /** Hidden songs: nothing about them goes into a backup, as on the PC. */
    val hidden: Set<String> = emptySet(),
    /** Duplicate groups kept whole: signature (the songs' addresses, one per line) → when. */
    val keptDuplicates: Map<String, Long> = emptyMap(),
    /** Songs' own sound settings, by address. */
    val songSounds: Map<String, io.github.bagofmayo.ambertune.playback.SoundSettings> = emptyMap(),
)

/**
 * Writes a library file the PC app can read: the library's songs (with their fingerprints), playlists with their
 * pictures, likes and plays. Songs that a playlist, like or play points at but that aren't in the library are listed
 * as missing (the PC brings them back when the file is there).
 */
object LibraryPackageWriter {
    fun write(
        output: OutputStream,
        snapshot: BackupSnapshot,
        /** Where a song address is inside the music folder, for songs not in the library (null: unknown, left out). */
        pathOf: (String) -> String?,
        /** A playlist picture's file, or null when it isn't there. */
        pictureFile: (String) -> File?,
        createdBy: String,
        libraryId: String,
        now: Long = System.currentTimeMillis(),
    ): PackageCounts {
        val songs = JSONArray()
        val ids = HashMap<String, Int>()
        for (song in snapshot.songs.filter { it.uri !in snapshot.hidden }.sortedBy { it.path.lowercase() }) {
            ids[song.uri] = songs.length()
            songs.put(
                JSONObject()
                    .put("id", songs.length())
                    .put("path", song.path)
                    .putIfNotEmpty("audioHash", song.audioHash)
                    .put("title", song.title)
                    .put("artist", song.artist)
                    .put("album", song.album)
                    .put("durationMs", song.durationMs)
                    .put("size", song.size)
                    .apply { if (song.added > 0) put("added", LibraryPackage.time(song.added)) },
            )
        }
        fun idOf(uri: String): Int? = ids[uri] ?: if (uri in snapshot.hidden) null else pathOf(uri)?.let { path ->
            val id = songs.length()
            ids[uri] = id
            songs.put(
                JSONObject().put("id", id).put("path", path).put("title", path.substringAfterLast('/').substringBeforeLast('.'))
                    .put("durationMs", 0).put("size", 0).put("missing", true),
            )
            id
        }

        val pictures = LinkedHashMap<String, File>() // entry → file
        val playlists = JSONArray()
        for (playlist in snapshot.playlists) {
            val json = JSONObject()
                .put("uid", playlist.uid.ifEmpty { LibraryDatabase.newUid() })
                .put("name", playlist.name)
                .put("created", LibraryPackage.time(playlist.created))
                .put("modified", LibraryPackage.time(playlist.modified))
            playlist.liked?.let { json.put("liked", LibraryPackage.time(it)) }
            playlist.smart?.let { json.put("smart", it.toJson()) }
            if (playlist.cover.isNotEmpty()) {
                pictureFile(playlist.cover)?.takeIf { it.isFile }?.let { file ->
                    val entry = LibraryPackage.PICTURES + playlist.cover
                    pictures[entry] = file
                    json.put("cover", entry)
                }
            }
            json.put("songs", JSONArray(if (playlist.isSmart) emptyList() else playlist.uris.mapNotNull(::idOf).distinct()))
            playlists.put(json)
        }
        val likes = JSONArray()
        for ((uri, liked) in snapshot.likes.entries.sortedBy { it.value }) {
            idOf(uri)?.let { likes.put(JSONObject().put("song", it).put("liked", LibraryPackage.time(liked))) }
        }
        val plays = JSONArray()
        for (play in snapshot.plays) {
            idOf(play.uri)?.let { plays.put(JSONObject().put("song", it).put("played", LibraryPackage.time(play.played)).put("listenedMs", play.listenedMs)) }
        }

        val shortListens = JSONArray()
        for (listen in snapshot.shortListens) {
            idOf(listen.uri)?.let { shortListens.put(JSONObject().put("song", it).put("day", LibraryPackage.time(listen.day)).put("listenedMs", listen.listenedMs)) }
        }

        val keptDuplicates = JSONArray()
        for ((signature, kept) in snapshot.keptDuplicates.entries.sortedBy { it.value }) {
            // A group left with one song (the others hidden or gone) is dropped, as on the PC.
            val members = signature.split('\n').filter { it.isNotEmpty() }.mapNotNull { ids[it] }.distinct().sorted()
            if (members.size > 1) keptDuplicates.put(JSONObject().put("songs", JSONArray(members)).put("kept", LibraryPackage.time(kept)))
        }

        val songSounds = JSONArray()
        for ((uri, sound) in snapshot.songSounds) {
            val id = idOf(uri) ?: continue
            songSounds.put(
                JSONObject().put("song", id).put("equalizerOn", sound.equalizerOn)
                    .put("gains", JSONArray((0 until 10).map { sound.gain(it) })).put("mono", sound.mono),
            )
        }

        val albumLikes = JSONArray()
        for ((key, liked) in snapshot.albumLikes.entries.sortedBy { it.value }) albumLikes.put(JSONObject().put("key", key).put("liked", LibraryPackage.time(liked)))
        val ownPictures = JSONArray()
        for (picture in snapshot.pictures) {
            val file = pictureFile(picture.cover)?.takeIf { it.isFile } ?: continue
            val entry = LibraryPackage.PICTURES + picture.cover
            pictures[entry] = file
            ownPictures.put(JSONObject().put("kind", picture.kind.name).put("key", picture.key).put("file", entry))
        }

        val library = JSONObject()
            .put("songs", songs)
            .put("playlists", playlists)
            .put("playlistsInOrder", true)
            .put("likes", likes)
            .put("albumLikes", albumLikes)
            .put("pictures", ownPictures)
            .put("plays", plays)
            .put("shortListens", shortListens)
            .put("keptDuplicates", keptDuplicates)
            .put("songSounds", songSounds)
        val counts = PackageCounts(
            songs = songs.length(),
            playlists = playlists.length(),
            likedSongs = likes.length(),
            likedAlbums = albumLikes.length(),
            pictures = ownPictures.length(),
            plays = plays.length(),
            keptDuplicates = keptDuplicates.length(),
            songSounds = songSounds.length(),
        )
        val manifest = JSONObject()
            .put("format", LibraryPackage.FORMAT_NAME)
            .put("version", LibraryPackage.FORMAT_VERSION)
            .put("kind", LibraryPackage.BACKUP_KIND)
            .put("created", LibraryPackage.time(now))
            .put("createdBy", createdBy)
            .put("libraryId", libraryId)
            .put("audioHashVersion", AudioHash.VERSION)
            .put(
                "counts",
                JSONObject().put("songs", counts.songs).put("songFiles", 0).put("songBytes", 0).put("playlists", counts.playlists)
                    .put("likedSongs", counts.likedSongs).put("likedAlbums", counts.likedAlbums).put("pictures", counts.pictures).put("plays", counts.plays)
                    .put("keptDuplicates", counts.keptDuplicates).put("songSounds", counts.songSounds),
            )

        ZipOutputStream(output).use { zip ->
            // Pictures are stored as they are (they're compressed already), the JSON compressed; manifest last, as on the PC.
            for ((entry, file) in pictures) {
                val bytes = file.readBytes()
                zip.putNextEntry(ZipEntry(entry).apply {
                    method = ZipEntry.STORED
                    size = bytes.size.toLong()
                    compressedSize = bytes.size.toLong()
                    crc = CRC32().apply { update(bytes) }.value
                    time = file.lastModified()
                })
                zip.write(bytes)
                zip.closeEntry()
            }
            for ((name, json) in listOf(LibraryPackage.LIBRARY to library, LibraryPackage.MANIFEST to manifest)) {
                zip.putNextEntry(ZipEntry(name))
                zip.write(json.toString().toByteArray(Charsets.UTF_8))
                zip.closeEntry()
            }
        }
        return counts
    }

    private fun JSONObject.putIfNotEmpty(name: String, value: String): JSONObject = if (value.isEmpty()) this else put(name, value)
}
