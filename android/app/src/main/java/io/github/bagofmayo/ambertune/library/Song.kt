package io.github.bagofmayo.ambertune.library

/** One song in the library, as stored in the library database. */
data class Song(
    /** The file's address on the phone (a content:// address inside the music folder). It never changes for a file. */
    val uri: String,
    /** Where the file is inside the music folder, e.g. "Queen/A Night at the Opera/11 Bohemian Rhapsody.mp3". */
    val path: String,
    val title: String,
    val artist: String = UNKNOWN_ARTIST,
    val album: String = UNKNOWN_ALBUM,
    val albumArtist: String = "",
    val genre: String = "",
    val year: Int = 0,
    val track: Int = 0,
    val disc: Int = 0,
    val durationMs: Long = 0,
    val size: Long = 0,
    val modified: Long = 0,
    /** When the song came into the library (milliseconds since 1970). */
    val added: Long = 0,
    /** The cover's name in the cover store, or "" for no cover. */
    val cover: String = "",
    /** The sound's fingerprint, as on the PC (see [AudioHash]), or "" until it's worked out. */
    val audioHash: String = "",
    /** The star rating in the file's tags, 0 (none) to 5. */
    val rating: Int = 0,
    /** How the file's tags were read ([TAGS_VERSION]); older readings are read again at the next scan. */
    val tagsVersion: Int = TAGS_VERSION,
) {
    companion object {
        /** 2: the desktop app's way (TagLib#'s), with star ratings. */
        const val TAGS_VERSION = 2
        const val UNKNOWN_ARTIST = "Unknown Artist"
        const val UNKNOWN_ALBUM = "Unknown Album"
    }
}

/** A song file found in the music folder, before its tags are read. */
data class MusicFile(
    val uri: String,
    val path: String,
    val size: Long,
    val modified: Long,
)

/** What the song file says about itself. Blank or 0 when the file doesn't say. */
data class SongTags(
    val title: String = "",
    val artist: String = "",
    val album: String = "",
    val albumArtist: String = "",
    val genre: String = "",
    val year: Int = 0,
    val track: Int = 0,
    val disc: Int = 0,
    val durationMs: Long = 0,
    val picture: ByteArray? = null,
    val rating: Int = 0,
)

/** A playlist: its songs' addresses in order (each song once), and its own picture ("" for its first song's cover). */
data class Playlist(
    val id: Long,
    val name: String,
    val cover: String,
    val uris: List<String>,
    val created: Long,
    /** Its id on every device (as on the PC): made once, never changed, so a backup or a later copy finds it again. */
    val uid: String = "",
    /** When it was last changed (milliseconds since 1970). */
    val modified: Long = created,
    /** When you liked it, or null. */
    val liked: Long? = null,
    /** A smart playlist's rules (its songs are picked by them); null for one whose songs you choose. */
    val smart: SmartRules? = null,
) {
    val isSmart: Boolean get() = smart != null
}

/** What a picture of your own is for: as on the PC (ArtworkKind). Decades are under Year. */
enum class PictureKind { Album, Artist, Genre, Year }

/** A picture you gave an album, artist, genre, year or decade ([key]: its key), kept in the cover store as [cover]. */
data class OwnPicture(val kind: PictureKind, val key: String, val cover: String) {
    companion object {
        /** The kind a genre's, year's or decade's key has. */
        fun kindOf(tagKey: String): PictureKind = if (tagKey.startsWith("genre\u001F")) PictureKind.Genre else PictureKind.Year
    }
}

/** One counted play of a song: when it started and how long it was listened to. */
data class Play(val id: Long, val uri: String, val played: Long, val listenedMs: Long)

/** Listening to a song that didn't become a play, on one day (its local midnight): counted in time played only. */
data class ShortListen(val uri: String, val day: Long, val listenedMs: Long)
