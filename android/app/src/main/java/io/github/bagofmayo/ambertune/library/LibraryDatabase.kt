package io.github.bagofmayo.ambertune.library

import android.content.ContentValues
import android.content.Context
import android.database.Cursor
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import java.util.UUID

/**
 * The library database (library.db in the app's own storage): every song's info, so the app starts with the whole
 * list at once instead of reading every file again; and what's yours: liked songs, playlists and plays. Android's
 * built-in SQLite; no extra library needed. The screens and the player each open it (write-ahead logging lets them).
 */
class LibraryDatabase(context: Context, name: String? = FILE_NAME) :
    SQLiteOpenHelper(context, name, null, VERSION) {

    init {
        setWriteAheadLoggingEnabled(true)
    }

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE songs (
                uri TEXT PRIMARY KEY NOT NULL,
                path TEXT NOT NULL,
                title TEXT NOT NULL,
                artist TEXT NOT NULL,
                album TEXT NOT NULL,
                album_artist TEXT NOT NULL,
                genre TEXT NOT NULL,
                year INTEGER NOT NULL,
                track INTEGER NOT NULL,
                disc INTEGER NOT NULL,
                duration_ms INTEGER NOT NULL,
                size INTEGER NOT NULL,
                modified INTEGER NOT NULL,
                added INTEGER NOT NULL,
                cover TEXT NOT NULL
            )
            """.trimIndent(),
        )
        createVersion2(db)
        createVersion3(db)
        createVersion4(db)
        createVersion5(db)
        createVersion6(db)
        createVersion7(db)
        createVersion8(db)
        createVersion9(db)
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) {
        // Each version adds its changes here, keeping what's there.
        if (oldVersion < 2) createVersion2(db)
        if (oldVersion < 3) createVersion3(db)
        if (oldVersion < 4) createVersion4(db)
        if (oldVersion < 5) createVersion5(db)
        if (oldVersion < 6) createVersion6(db)
        if (oldVersion < 7) createVersion7(db)
        if (oldVersion < 8) createVersion8(db)
        if (oldVersion < 9) createVersion9(db)
    }

    // Version 9: when each song, album like or picture left the library (forgotten [GONE_KEEP_MS] after, as on the PC).
    private fun createVersion9(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE gone_items (kind TEXT NOT NULL, key TEXT NOT NULL, since INTEGER NOT NULL, PRIMARY KEY (kind, key))")
    }

    /** What [forgetGone] forgot. */
    data class GoneReport(val songs: List<String>, val albumLikes: Int, val pictures: Int) {
        val any: Boolean get() = songs.isNotEmpty() || albumLikes + pictures > 0
    }

    /**
     * As the PC's cleanup: forgets everything kept about songs that left the library (likes, plays, places in
     * playlists, their own sound settings, loudness, the hidden mark, "keep all" duplicate groups), likes of albums
     * that left, and pictures of albums, artists, genres and years that left, [keepForMs] after they left. If one
     * comes back in that time it has all of it again. A song that left is one whose file isn't in the music folder
     * now: deleted, or in a folder Ambertune can't see (another music folder was chosen). Run only after a completed
     * look through the music folder. [keysInUse]: the album, artist, genre and year keys in the library now.
     */
    fun forgetGone(keysInUse: Set<String>, now: Long, keepForMs: Long = GONE_KEEP_MS): GoneReport {
        val db = writableDatabase
        val cutoff = now - keepForMs
        db.beginTransaction()
        try {
            // Songs: anything kept for an address the library doesn't have.
            val goneSongs = db.rawQuery(
                """
                SELECT uri FROM likes UNION SELECT uri FROM plays UNION SELECT uri FROM short_listens UNION SELECT uri FROM playlist_songs
                UNION SELECT uri FROM song_sound UNION SELECT uri FROM loudness UNION SELECT uri FROM hidden_songs
                EXCEPT SELECT uri FROM songs
                """.trimIndent(),
                null,
            ).use { c -> buildSet { while (c.moveToNext()) add(c.getString(0)) } }
            val goneAlbums = db.rawQuery("SELECT key FROM album_likes", null).use { c ->
                buildSet { while (c.moveToNext()) c.getString(0).let { if (it !in keysInUse) add(it) } }
            }
            val gonePictures = db.rawQuery("SELECT kind, key FROM pictures", null).use { c ->
                buildSet { while (c.moveToNext()) if (c.getString(1) !in keysInUse) add(c.getString(0) + "\u001F" + c.getString(1)) }
            }
            // The clock: started for what just left, stopped for what came back.
            for ((kind, now_) in listOf("song" to goneSongs, "album" to goneAlbums, "picture" to gonePictures)) {
                val kept = db.rawQuery("SELECT key FROM gone_items WHERE kind = ?", arrayOf(kind)).use { c -> buildList { while (c.moveToNext()) add(c.getString(0)) } }
                for (key in kept) if (key !in now_) db.delete("gone_items", "kind = ? AND key = ?", arrayOf(kind, key))
                for (key in now_) {
                    db.insertWithOnConflict("gone_items", null, ContentValues().apply { put("kind", kind); put("key", key); put("since", now) }, SQLiteDatabase.CONFLICT_IGNORE)
                }
            }
            fun due(kind: String) = db.rawQuery("SELECT key FROM gone_items WHERE kind = ? AND since <= ?", arrayOf(kind, cutoff.toString())).use { c ->
                buildList { while (c.moveToNext()) add(c.getString(0)) }
            }
            val songs = due("song")
            for (uri in songs) {
                for (table in listOf("likes", "plays", "short_listens", "playlist_songs", "song_sound", "loudness", "hidden_songs")) {
                    db.delete(table, "uri = ?", arrayOf(uri))
                }
            }
            if (songs.isNotEmpty()) {
                val lower = songs.mapTo(HashSet()) { it.lowercase(java.util.Locale.ROOT) }
                val stale = db.rawQuery("SELECT signature FROM kept_duplicates", null).use { c ->
                    buildList { while (c.moveToNext()) c.getString(0).let { s -> if (s.split('\n').any { it in lower }) add(s) } }
                }
                for (s in stale) db.delete("kept_duplicates", "signature = ?", arrayOf(s))
            }
            val albums = due("album").sumOf { db.delete("album_likes", "key = ?", arrayOf(it)) }
            val pictures = due("picture").sumOf {
                val (kind, key) = it.split('\u001F', limit = 2)
                db.delete("pictures", "kind = ? AND key = ?", arrayOf(kind, key))
            }
            db.delete("gone_items", "since <= ?", arrayOf(cutoff.toString()))
            db.setTransactionSuccessful()
            return GoneReport(songs, albums, pictures)
        } finally {
            db.endTransaction()
        }
    }

    // Version 2: liked songs, playlists and plays. Kept by song address, so they stay when the songs are read again
    // (and come back to a song that was away).
    private fun createVersion2(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE likes (uri TEXT PRIMARY KEY NOT NULL, liked INTEGER NOT NULL)")
        db.execSQL("CREATE TABLE playlists (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, cover TEXT NOT NULL, created INTEGER NOT NULL)")
        db.execSQL("CREATE TABLE playlist_songs (playlist INTEGER NOT NULL, position INTEGER NOT NULL, uri TEXT NOT NULL, PRIMARY KEY (playlist, position))")
        db.execSQL("CREATE TABLE plays (id INTEGER PRIMARY KEY AUTOINCREMENT, uri TEXT NOT NULL, played INTEGER NOT NULL, listened INTEGER NOT NULL)")
        db.execSQL("CREATE INDEX plays_by_uri ON plays (uri)")
    }

    // Version 3, for library files and the PC: each song's sound fingerprint, each playlist's lasting id and when it
    // was changed, and the library's own id (library_info), as on the PC.
    private fun createVersion3(db: SQLiteDatabase) {
        db.execSQL("ALTER TABLE songs ADD COLUMN audio_hash TEXT NOT NULL DEFAULT ''")
        db.execSQL("ALTER TABLE playlists ADD COLUMN uid TEXT NOT NULL DEFAULT ''")
        db.execSQL("ALTER TABLE playlists ADD COLUMN modified INTEGER NOT NULL DEFAULT 0")
        db.rawQuery("SELECT id, created FROM playlists", null).use { c ->
            while (c.moveToNext()) {
                db.update("playlists", ContentValues().apply { put("uid", newUid()); put("modified", c.getLong(1)) }, "id = ?", arrayOf(c.getLong(0).toString()))
            }
        }
        db.execSQL("CREATE TABLE library_info (key TEXT PRIMARY KEY NOT NULL, value TEXT NOT NULL)")
        db.insert("library_info", null, ContentValues().apply { put("key", "library_id"); put("value", newUid()) })
    }

    // Version 4: listening that didn't become a play, per song and day (as the PC's short_listening): it counts in a
    // song's time played on the Stats page, not in its plays.
    private fun createVersion4(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE short_listens (uri TEXT NOT NULL, day INTEGER NOT NULL, listened INTEGER NOT NULL, PRIMARY KEY (uri, day))")
    }

    // Version 5, as on the PC: liked albums (by album key), your own pictures for albums, artists, genres and years,
    // and playlists' likes, their order and smart playlists' rules (the PC's JSON).
    // Version 6: star ratings, and which reading of the tags a song has (older ones are read again).
    private fun createVersion6(db: SQLiteDatabase) {
        db.execSQL("ALTER TABLE songs ADD COLUMN rating INTEGER NOT NULL DEFAULT 0")
        db.execSQL("ALTER TABLE songs ADD COLUMN tags_version INTEGER NOT NULL DEFAULT 1")
    }

    // Version 7: hidden songs (by address, when hidden) and the duplicate groups the user chose to keep whole (by
    // their files), as on the PC.
    private fun createVersion7(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE hidden_songs (uri TEXT PRIMARY KEY NOT NULL, hidden INTEGER NOT NULL)")
        db.execSQL("CREATE TABLE kept_duplicates (signature TEXT PRIMARY KEY NOT NULL, kept INTEGER NOT NULL)")
    }

    // Version 8: how loud each song is (measured once, for "Even out the volume between songs") and songs'
    // own sound settings (the equalizer's "Only this song"), by address, as on the PC.
    private fun createVersion8(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE loudness (uri TEXT PRIMARY KEY NOT NULL, lufs REAL NOT NULL, peak REAL NOT NULL)")
        db.execSQL("CREATE TABLE song_sound (uri TEXT PRIMARY KEY NOT NULL, equalizer_on INTEGER NOT NULL, gains TEXT NOT NULL, mono INTEGER NOT NULL)")
    }

    /** Each measured song's loudness in LUFS ([io.github.bagofmayo.ambertune.playback.Loudness.NOT_MEASURABLE]: couldn't be). */
    fun loudness(): Map<String, Double> =
        readableDatabase.rawQuery("SELECT uri, lufs FROM loudness", null).use { c ->
            buildMap { while (c.moveToNext()) put(c.getString(0), c.getDouble(1)) }
        }

    fun setLoudness(uri: String, lufs: Double, peak: Double) {
        writableDatabase.insertWithOnConflict(
            "loudness", null, ContentValues().apply { put("uri", uri); put("lufs", lufs); put("peak", peak) }, SQLiteDatabase.CONFLICT_REPLACE,
        )
    }

    /** Songs' own sound settings: equalizer on, its ten gains, mono. */
    fun songSounds(): Map<String, io.github.bagofmayo.ambertune.playback.SoundSettings> =
        readableDatabase.rawQuery("SELECT uri, equalizer_on, gains, mono FROM song_sound", null).use { c ->
            buildMap {
                while (c.moveToNext()) {
                    val gains = c.getString(2).split(';').map { it.toDoubleOrNull() ?: 0.0 }
                    put(c.getString(0), io.github.bagofmayo.ambertune.playback.SoundSettings(c.getInt(1) != 0, List(10) { gains.getOrElse(it) { 0.0 }.coerceIn(-12.0, 12.0) }, c.getInt(3) != 0))
                }
            }
        }

    /** A song's own sound settings (null: it plays with the settings for every song again). */
    fun setSongSound(uri: String, sound: io.github.bagofmayo.ambertune.playback.SoundSettings?) {
        if (sound == null) {
            writableDatabase.delete("song_sound", "uri = ?", arrayOf(uri))
            return
        }
        writableDatabase.insertWithOnConflict(
            "song_sound", null,
            ContentValues().apply {
                put("uri", uri); put("equalizer_on", if (sound.equalizerOn) 1 else 0)
                put("gains", (0 until 10).joinToString(";") { sound.gain(it).toString() }); put("mono", if (sound.mono) 1 else 0)
            },
            SQLiteDatabase.CONFLICT_REPLACE,
        )
    }

    fun deleteAllSongSounds() {
        writableDatabase.delete("song_sound", null, null)
    }

    private fun createVersion5(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE album_likes (key TEXT PRIMARY KEY NOT NULL, liked INTEGER NOT NULL)")
        db.execSQL("CREATE TABLE pictures (kind TEXT NOT NULL, key TEXT NOT NULL, cover TEXT NOT NULL, PRIMARY KEY (kind, key))")
        db.execSQL("ALTER TABLE playlists ADD COLUMN liked INTEGER")
        db.execSQL("ALTER TABLE playlists ADD COLUMN smart TEXT")
        db.execSQL("ALTER TABLE playlists ADD COLUMN position INTEGER NOT NULL DEFAULT 0")
        db.rawQuery("SELECT id FROM playlists ORDER BY created, id", null).use { c ->
            var position = 0
            while (c.moveToNext()) db.update("playlists", ContentValues().apply { put("position", position++) }, "id = ?", arrayOf(c.getLong(0).toString()))
        }
    }

    // ---- Liked albums and your own pictures ----

    fun albumLikes(): Map<String, Long> =
        readableDatabase.rawQuery("SELECT key, liked FROM album_likes", null).use { c ->
            val map = HashMap<String, Long>(c.count)
            while (c.moveToNext()) map[c.getString(0)] = c.getLong(1)
            map
        }

    /** Likes an album (by its key), or ([likedAt] null) takes its like away. */
    fun setAlbumLiked(key: String, likedAt: Long?) {
        if (likedAt == null) writableDatabase.delete("album_likes", "key = ?", arrayOf(key))
        else writableDatabase.insertWithOnConflict("album_likes", null, ContentValues().apply { put("key", key); put("liked", likedAt) }, SQLiteDatabase.CONFLICT_REPLACE)
    }

    fun deleteAllAlbumLikes() {
        writableDatabase.delete("album_likes", null, null)
    }

    fun pictures(): List<OwnPicture> =
        readableDatabase.rawQuery("SELECT kind, key, cover FROM pictures", null).use { c ->
            val list = ArrayList<OwnPicture>(c.count)
            while (c.moveToNext()) {
                val kind = PictureKind.entries.firstOrNull { it.name == c.getString(0) } ?: continue
                list += OwnPicture(kind, c.getString(1), c.getString(2))
            }
            list
        }

    /** Gives an album, artist, genre or year its own picture ([cover] a name in the cover store), or (null) takes it away. */
    fun setPicture(kind: PictureKind, key: String, cover: String?) {
        if (cover == null) writableDatabase.delete("pictures", "kind = ? AND key = ?", arrayOf(kind.name, key))
        else writableDatabase.insertWithOnConflict(
            "pictures", null, ContentValues().apply { put("kind", kind.name); put("key", key); put("cover", cover) }, SQLiteDatabase.CONFLICT_REPLACE,
        )
    }

    fun deleteAllPictures() {
        writableDatabase.delete("pictures", null, null)
    }

    /** Every song's short listening, per day (the day's local midnight, in milliseconds since 1970). */
    fun shortListens(): List<ShortListen> =
        readableDatabase.rawQuery("SELECT uri, day, listened FROM short_listens", null).use { c ->
            val list = ArrayList<ShortListen>(c.count)
            while (c.moveToNext()) list += ShortListen(c.getString(0), c.getLong(1), c.getLong(2))
            list
        }

    /** Adds [deltaMs] (taken off when below zero) to a song's short listening on [day]. */
    fun addShortListen(uri: String, day: Long, deltaMs: Long) = transaction { db ->
        // (no INSERT … ON CONFLICT: Android 8's SQLite is older than that)
        val args = arrayOf(uri, day.toString())
        val old = db.rawQuery("SELECT listened FROM short_listens WHERE uri = ? AND day = ?", args).use { if (it.moveToFirst()) it.getLong(0) else null }
        val new = maxOf(0L, (old ?: 0L) + deltaMs)
        when {
            new == 0L -> db.delete("short_listens", "uri = ? AND day = ?", args)
            old == null -> db.insert("short_listens", null, ContentValues().apply { put("uri", uri); put("day", day); put("listened", new) })
            else -> db.update("short_listens", ContentValues().apply { put("listened", new) }, "uri = ? AND day = ?", args)
        }
    }

    /** Takes all short listening away (a restore that replaces the play history, or Clear history). */
    fun deleteAllShortListens() {
        writableDatabase.delete("short_listens", null, null)
    }

    /** The library's own id (made once), written into library files as on the PC. */
    val libraryId: String
        get() = readableDatabase.rawQuery("SELECT value FROM library_info WHERE key = 'library_id'", null).use { c ->
            if (c.moveToFirst()) c.getString(0) else ""
        }

    // ---- Sound fingerprints ----

    /** A song still waiting for its fingerprint: its address, and the file's size and date the library knows. */
    data class FingerprintWork(val uri: String, val size: Long, val modified: Long)

    fun songsWithoutAudioHash(): List<FingerprintWork> =
        readableDatabase.rawQuery("SELECT uri, size, modified FROM songs WHERE audio_hash = '' ORDER BY path", null).use { c ->
            val list = ArrayList<FingerprintWork>(c.count)
            while (c.moveToNext()) list += FingerprintWork(c.getString(0), c.getLong(1), c.getLong(2))
            list
        }

    /** (songs with a fingerprint, all songs). */
    fun audioHashProgress(): Pair<Int, Int> =
        readableDatabase.rawQuery("SELECT COUNT(*), SUM(audio_hash <> '') FROM songs", null).use { c ->
            c.moveToFirst()
            c.getInt(1) to c.getInt(0)
        }

    /** Stores a song's fingerprint, if its file is still the one it was worked out from. True when stored. */
    fun setAudioHash(work: FingerprintWork, hash: String): Boolean =
        writableDatabase.update(
            "songs", ContentValues().apply { put("audio_hash", hash) }, "uri = ? AND size = ? AND modified = ?",
            arrayOf(work.uri, work.size.toString(), work.modified.toString()),
        ) > 0

    // ---- Liked songs ----

    /** Every liked song's address, with when it was liked (milliseconds since 1970). */
    fun likes(): Map<String, Long> =
        readableDatabase.rawQuery("SELECT uri, liked FROM likes", null).use { c ->
            val map = HashMap<String, Long>(c.count)
            while (c.moveToNext()) map[c.getString(0)] = c.getLong(1)
            map
        }

    /** Likes the songs (at [likedAt]) or, with null, takes the like away. */
    fun setLiked(uris: Collection<String>, likedAt: Long?) = transaction { db ->
        for (uri in uris) {
            if (likedAt == null) db.delete("likes", "uri = ?", arrayOf(uri))
            else db.insertWithOnConflict("likes", null, ContentValues().apply { put("uri", uri); put("liked", likedAt) }, SQLiteDatabase.CONFLICT_IGNORE)
        }
    }

    // ---- Hidden songs and kept duplicate groups ----

    /** Every hidden song's address, with when it was hidden. */
    fun hiddenSongs(): Map<String, Long> =
        readableDatabase.rawQuery("SELECT uri, hidden FROM hidden_songs", null).use { c ->
            val map = HashMap<String, Long>(c.count)
            while (c.moveToNext()) map[c.getString(0)] = c.getLong(1)
            map
        }

    /** Hides the songs (at [hiddenAt]; one hidden already keeps its time) or, with null, brings them back. */
    fun setHidden(uris: Collection<String>, hiddenAt: Long?) = transaction { db ->
        for (uri in uris) {
            if (hiddenAt == null) db.delete("hidden_songs", "uri = ?", arrayOf(uri))
            else db.insertWithOnConflict("hidden_songs", null, ContentValues().apply { put("uri", uri); put("hidden", hiddenAt) }, SQLiteDatabase.CONFLICT_IGNORE)
        }
    }

    /** The duplicate groups kept whole: signature → when. */
    fun keptDuplicates(): Map<String, Long> =
        readableDatabase.rawQuery("SELECT signature, kept FROM kept_duplicates", null).use { c ->
            val map = HashMap<String, Long>(c.count)
            while (c.moveToNext()) map[c.getString(0)] = c.getLong(1)
            map
        }

    fun addKeptDuplicate(signature: String, keptAt: Long) {
        writableDatabase.insertWithOnConflict("kept_duplicates", null, ContentValues().apply { put("signature", signature); put("kept", keptAt) }, SQLiteDatabase.CONFLICT_IGNORE)
    }

    /** Offers every kept group again. */
    fun clearKeptDuplicates(): Int = writableDatabase.delete("kept_duplicates", null, null)

    /**
     * A copy of a song is gone (removed as a duplicate): its like, plays, short listens and playlist places move to the
     * copy that stays ([keep]), as on the PC; a playlist that has both keeps the one already there.
     */
    fun mergeSong(gone: String, keep: String) {
        if (gone == keep) return
        val db = writableDatabase
        db.beginTransaction()
        try {
            db.execSQL("UPDATE OR IGNORE likes SET uri = ? WHERE uri = ?", arrayOf(keep, gone))
            db.delete("likes", "uri = ?", arrayOf(gone))
            db.execSQL("UPDATE plays SET uri = ? WHERE uri = ?", arrayOf(keep, gone))
            // Short listens on the same day add up (no upsert: Android 8's SQLite is older than that).
            db.execSQL(
                "UPDATE short_listens SET listened = listened + (SELECT g.listened FROM short_listens g WHERE g.uri = ? AND g.day = short_listens.day) " +
                    "WHERE uri = ? AND day IN (SELECT day FROM short_listens WHERE uri = ?)",
                arrayOf(gone, keep, gone),
            )
            db.execSQL("UPDATE OR IGNORE short_listens SET uri = ? WHERE uri = ?", arrayOf(keep, gone))
            db.delete("short_listens", "uri = ?", arrayOf(gone))
            // Playlists: the copy's place goes to the kept one, unless the playlist has the kept one already.
            db.execSQL(
                "DELETE FROM playlist_songs WHERE uri = ? AND playlist IN (SELECT playlist FROM playlist_songs WHERE uri = ?)",
                arrayOf(gone, keep),
            )
            db.execSQL("UPDATE playlist_songs SET uri = ? WHERE uri = ?", arrayOf(keep, gone))
            db.delete("hidden_songs", "uri = ?", arrayOf(gone))
            // Its own sound settings go to the kept copy, unless that has its own (as on the PC).
            db.execSQL("UPDATE OR IGNORE song_sound SET uri = ? WHERE uri = ?", arrayOf(keep, gone))
            db.delete("song_sound", "uri = ?", arrayOf(gone))
            db.delete("loudness", "uri = ?", arrayOf(gone))
            db.delete("songs", "uri = ?", arrayOf(gone))
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    // ---- Playlists ----

    fun playlists(): List<Playlist> {
        val songs = HashMap<Long, MutableList<String>>()
        readableDatabase.rawQuery("SELECT playlist, uri FROM playlist_songs ORDER BY playlist, position", null).use { c ->
            while (c.moveToNext()) songs.getOrPut(c.getLong(0)) { ArrayList() } += c.getString(1)
        }
        return readableDatabase.rawQuery("SELECT id, name, cover, created, uid, modified, liked, smart FROM playlists ORDER BY position, created, id", null).use { c ->
            val list = ArrayList<Playlist>(c.count)
            while (c.moveToNext()) {
                list += Playlist(
                    c.getLong(0), c.getString(1), c.getString(2), songs[c.getLong(0)].orEmpty(), c.getLong(3), c.getString(4), c.getLong(5),
                    liked = if (c.isNull(6)) null else c.getLong(6),
                    smart = if (c.isNull(7)) null else SmartRules.fromJson(c.getString(7)) ?: SmartRules(),
                )
            }
            list
        }
    }

    /** Likes a playlist, or ([likedAt] null) takes its like away. */
    fun setPlaylistLiked(id: Long, likedAt: Long?) {
        writableDatabase.update("playlists", ContentValues().apply { if (likedAt == null) putNull("liked") else put("liked", likedAt) }, "id = ?", arrayOf(id.toString()))
    }

    /** A smart playlist's rules (null: a playlist whose songs you choose). */
    fun setPlaylistRules(id: Long, rules: SmartRules?, modified: Long = System.currentTimeMillis()) {
        writableDatabase.update(
            "playlists",
            ContentValues().apply { if (rules == null) putNull("smart") else put("smart", rules.toJson().toString()); put("modified", modified) },
            "id = ?", arrayOf(id.toString()),
        )
    }

    /** The playlists' order (the Playlists tab's): [ids] first to last. */
    fun setPlaylistOrder(ids: List<Long>) = transaction { db ->
        ids.forEachIndexed { position, id -> db.update("playlists", ContentValues().apply { put("position", position) }, "id = ?", arrayOf(id.toString())) }
    }

    /** A new, empty playlist; returns its id. [uid] is its lasting id (a new one when not given). */
    fun createPlaylist(
        name: String,
        created: Long,
        uid: String = newUid(),
        modified: Long = created,
        cover: String = "",
        liked: Long? = null,
        smart: SmartRules? = null,
    ): Long {
        // New playlists go last.
        val position = readableDatabase.rawQuery("SELECT COALESCE(MAX(position), -1) + 1 FROM playlists", null).use { if (it.moveToFirst()) it.getInt(0) else 0 }
        return writableDatabase.insertOrThrow(
            "playlists", null,
            ContentValues().apply {
                put("name", name); put("cover", cover); put("created", created); put("uid", uid); put("modified", modified); put("position", position)
                if (liked != null) put("liked", liked)
                if (smart != null) put("smart", smart.toJson().toString())
            },
        )
    }

    fun renamePlaylist(id: Long, name: String, modified: Long = System.currentTimeMillis()) {
        writableDatabase.update("playlists", ContentValues().apply { put("name", name); put("modified", modified) }, "id = ?", arrayOf(id.toString()))
    }

    /** The playlist's own picture (a name in the cover store), or "" for its first song's cover. */
    fun setPlaylistCover(id: Long, cover: String, modified: Long = System.currentTimeMillis()) {
        writableDatabase.update("playlists", ContentValues().apply { put("cover", cover); put("modified", modified) }, "id = ?", arrayOf(id.toString()))
    }

    /** Sets everything about a playlist but its songs (a restore). */
    fun setPlaylistInfo(id: Long, name: String, cover: String, created: Long, modified: Long) {
        writableDatabase.update(
            "playlists", ContentValues().apply { put("name", name); put("cover", cover); put("created", created); put("modified", modified) },
            "id = ?", arrayOf(id.toString()),
        )
    }

    fun deletePlaylist(id: Long) = transaction { db ->
        db.delete("playlist_songs", "playlist = ?", arrayOf(id.toString()))
        db.delete("playlists", "id = ?", arrayOf(id.toString()))
    }

    /** The playlist's songs, in order (written whole: adding, taking out and moving all come here). */
    fun setPlaylistSongs(id: Long, uris: List<String>, modified: Long = System.currentTimeMillis()) = transaction { db ->
        db.update("playlists", ContentValues().apply { put("modified", modified) }, "id = ?", arrayOf(id.toString()))
        db.delete("playlist_songs", "playlist = ?", arrayOf(id.toString()))
        uris.forEachIndexed { position, uri ->
            db.insert("playlist_songs", null, ContentValues().apply { put("playlist", id); put("position", position); put("uri", uri) })
        }
    }

    // ---- Plays ----

    /** Every counted play, oldest first. */
    fun plays(): List<Play> =
        readableDatabase.rawQuery("SELECT id, uri, played, listened FROM plays ORDER BY played, id", null).use { c ->
            val list = ArrayList<Play>(c.count)
            while (c.moveToNext()) list += Play(c.getLong(0), c.getString(1), c.getLong(2), c.getLong(3))
            list
        }

    /** Counts a play of the song that started at [played]; returns its id. */
    fun addPlay(uri: String, played: Long, listenedMs: Long): Long =
        writableDatabase.insertOrThrow("plays", null, ContentValues().apply { put("uri", uri); put("played", played); put("listened", listenedMs) })

    /** How long a counted play was listened to in the end. */
    fun setPlayListened(id: Long, listenedMs: Long) {
        writableDatabase.update("plays", ContentValues().apply { put("listened", listenedMs) }, "id = ?", arrayOf(id.toString()))
    }

    /** Takes the plays away (a restore that replaces the play history). */
    fun deleteAllPlays() {
        writableDatabase.delete("plays", null, null)
    }

    /** Takes every like away (a restore that replaces the likes). */
    fun deleteAllLikes() {
        writableDatabase.delete("likes", null, null)
    }

    /** A song came into the library at [added] (a restore: the earlier of the two dates wins). */
    fun setAdded(uri: String, added: Long) {
        writableDatabase.update("songs", ContentValues().apply { put("added", added) }, "uri = ? AND added > ?", arrayOf(uri, added.toString()))
    }

    /** Runs [block] in one transaction: everything it changes is kept, or (when it throws) nothing. */
    fun <T> inTransaction(block: () -> T): T {
        val db = writableDatabase
        db.beginTransaction()
        try {
            val result = block()
            db.setTransactionSuccessful()
            return result
        } finally {
            db.endTransaction()
        }
    }

    private inline fun transaction(block: (SQLiteDatabase) -> Unit) {
        val db = writableDatabase
        db.beginTransaction()
        try {
            block(db)
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    fun allSongs(): List<Song> =
        readableDatabase.query("songs", null, null, null, null, null, null).use { cursor ->
            val songs = ArrayList<Song>(cursor.count)
            while (cursor.moveToNext()) songs += cursor.toSong()
            songs
        }

    /**
     * Adds or replaces songs, and removes others, in one go. A song keeps its fingerprint unless its file changed
     * (another size or date): the fingerprint is worked out in the background, apart from the songs the screens hold.
     */
    fun update(save: Collection<Song>, remove: Collection<String>) {
        val db = writableDatabase
        db.beginTransaction()
        try {
            for (uri in remove) db.delete("songs", "uri = ?", arrayOf(uri))
            for (song in save) {
                val where = arrayOf(song.uri)
                db.execSQL("UPDATE songs SET audio_hash = '' WHERE uri = ? AND (size <> ? OR modified <> ?)", arrayOf<Any>(song.uri, song.size, song.modified))
                if (db.update("songs", song.toValues(), "uri = ?", where) == 0) {
                    db.insert("songs", null, song.toValues().apply { put("audio_hash", song.audioHash) })
                }
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    /** Empties the library (another music folder was chosen). */
    fun clear() {
        writableDatabase.delete("songs", null, null)
    }

    private fun Cursor.toSong(): Song {
        fun text(column: String) = getString(getColumnIndexOrThrow(column))
        fun int(column: String) = getInt(getColumnIndexOrThrow(column))
        fun long(column: String) = getLong(getColumnIndexOrThrow(column))
        return Song(
            uri = text("uri"),
            path = text("path"),
            title = text("title"),
            artist = text("artist"),
            album = text("album"),
            albumArtist = text("album_artist"),
            genre = text("genre"),
            year = int("year"),
            track = int("track"),
            disc = int("disc"),
            durationMs = long("duration_ms"),
            size = long("size"),
            modified = long("modified"),
            added = long("added"),
            cover = text("cover"),
            audioHash = text("audio_hash"),
            rating = int("rating"),
            tagsVersion = int("tags_version"),
        )
    }

    private fun Song.toValues() = ContentValues().apply {
        put("uri", uri)
        put("path", path)
        put("title", title)
        put("artist", artist)
        put("album", album)
        put("album_artist", albumArtist)
        put("genre", genre)
        put("year", year)
        put("track", track)
        put("disc", disc)
        put("duration_ms", durationMs)
        put("size", size)
        put("modified", modified)
        put("added", added)
        put("cover", cover)
        put("rating", rating)
        put("tags_version", tagsVersion)
    }

    /**
     * A song file got another address (renamed): its likes, plays, short listens and playlist places go with it, as
     * on the PC.
     */
    fun moveSong(from: String, to: String) {
        if (from == to) return
        val db = writableDatabase
        db.beginTransaction()
        try {
            db.delete("songs", "uri = ?", arrayOf(to))
            db.execSQL("UPDATE songs SET uri = ? WHERE uri = ?", arrayOf(to, from))
            db.execSQL("UPDATE OR REPLACE likes SET uri = ? WHERE uri = ?", arrayOf(to, from))
            db.execSQL("UPDATE plays SET uri = ? WHERE uri = ?", arrayOf(to, from))
            db.execSQL("UPDATE OR REPLACE short_listens SET uri = ? WHERE uri = ?", arrayOf(to, from))
            db.execSQL("UPDATE playlist_songs SET uri = ? WHERE uri = ?", arrayOf(to, from))
            db.execSQL("UPDATE OR REPLACE hidden_songs SET uri = ? WHERE uri = ?", arrayOf(to, from))
            db.execSQL("UPDATE OR REPLACE song_sound SET uri = ? WHERE uri = ?", arrayOf(to, from))
            db.execSQL("UPDATE OR REPLACE loudness SET uri = ? WHERE uri = ?", arrayOf(to, from))
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    companion object {
        const val FILE_NAME = "library.db"
        const val VERSION = 9

        /** How long what's kept about songs, albums and pictures that left the library waits for them: 30 days. */
        const val GONE_KEEP_MS = 30L * 24 * 60 * 60 * 1000

        fun newUid(): String = UUID.randomUUID().toString()
    }
}
