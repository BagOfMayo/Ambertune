package io.github.bagofmayo.ambertune.library

import android.content.Context
import android.media.MediaMetadataRetriever
import android.net.Uri
import io.github.bagofmayo.ambertune.library.tags.FileTags
import io.github.bagofmayo.ambertune.library.tags.SongFiles
import io.github.bagofmayo.ambertune.library.tags.TagSource

/** Reads what a song file says about itself: its tags, length and embedded cover. */
fun interface TagReader {
    /** The file's tags, or null when it can't be read at all (a damaged or unfinished file). */
    fun read(file: MusicFile): SongTags?
}

/** Reads tags with Android's own media reader, which knows every format Android plays. Nothing is written. */
class AndroidTagReader(private val context: Context) : TagReader {
    private fun readOwn(file: MusicFile): FileTags? = context.readOwnTags(file.uri, file.path.substringAfterLast('/'))

    override fun read(file: MusicFile): SongTags? {
        val retriever = MediaMetadataRetriever()
        return try {
            retriever.setDataSource(context, Uri.parse(file.uri))
            fun text(key: Int) = retriever.extractMetadata(key)?.trim().orEmpty()
            val durationMs = text(MediaMetadataRetriever.METADATA_KEY_DURATION).toLongOrNull() ?: 0
            val hasAudio = text(MediaMetadataRetriever.METADATA_KEY_HAS_AUDIO)
            if (durationMs <= 0 && hasAudio != "yes") return null
            val own = readOwn(file)
            if (own != null) {
                // Read the way the desktop app reads them (TagLib#), so both show the same; Android's reader only
                // gives the length, and the cover when the file has none Ambertune can read.
                return SongTags(
                    title = own.title.orEmpty(),
                    artist = own.artist.orEmpty(),
                    album = own.album.orEmpty(),
                    albumArtist = own.albumArtist.orEmpty(),
                    genre = own.genre.orEmpty(),
                    year = own.year,
                    track = own.track,
                    disc = own.disc,
                    durationMs = durationMs,
                    picture = own.cover ?: retriever.embeddedPicture,
                    rating = own.rating,
                )
            }
            SongTags(
                title = text(MediaMetadataRetriever.METADATA_KEY_TITLE),
                artist = text(MediaMetadataRetriever.METADATA_KEY_ARTIST),
                album = text(MediaMetadataRetriever.METADATA_KEY_ALBUM),
                albumArtist = text(MediaMetadataRetriever.METADATA_KEY_ALBUMARTIST),
                genre = TagText.genre(text(MediaMetadataRetriever.METADATA_KEY_GENRE)),
                year = TagText.year(text(MediaMetadataRetriever.METADATA_KEY_YEAR))
                    .takeIf { it > 0 } ?: TagText.year(text(MediaMetadataRetriever.METADATA_KEY_DATE)),
                track = TagText.number(text(MediaMetadataRetriever.METADATA_KEY_CD_TRACK_NUMBER)),
                disc = TagText.number(text(MediaMetadataRetriever.METADATA_KEY_DISC_NUMBER)),
                durationMs = durationMs,
                picture = retriever.embeddedPicture,
            )
        } catch (_: Exception) {
            null // Android couldn't open it: not a playable song
        } finally {
            try {
                retriever.release()
            } catch (_: Exception) {
            }
        }
    }
}

/** The file's tags read by Ambertune itself (null when it can't: then Android's reader is used). */
fun Context.readOwnTags(uri: String, fileName: String): FileTags? = try {
    contentResolver.openFileDescriptor(Uri.parse(uri), "r")?.use { descriptor ->
        java.io.FileInputStream(descriptor.fileDescriptor).channel.use { SongFiles.read(TagSource(it), fileName) }
    }
} catch (_: Exception) {
    null
}

/** Tidies the text Android's media reader returns. */
internal object TagText {
    /** "3/12" → 3, "03" → 3, "" → 0. */
    fun number(text: String): Int = text.substringBefore('/').trim().toIntOrNull()?.coerceAtLeast(0) ?: 0

    /** "1975", "1975-10-31", "19751031T000000.000Z" → 1975; anything else → 0. */
    fun year(text: String): Int {
        val digits = Regex("""^\s*(\d{4})""").find(text)?.groupValues?.get(1) ?: return 0
        return digits.toInt().takeIf { it in 1000..9999 } ?: 0
    }

    /** Old MP3 files store the genre as a number, "(17)" or "17": the standard ID3 names for the common ones. */
    fun genre(text: String): String {
        val number = Regex("""^\(?(\d{1,3})\)?$""").find(text.trim())?.groupValues?.get(1)?.toInt() ?: return text
        return id3Genres.getOrNull(number) ?: text
    }

    private val id3Genres = listOf(
        "Blues", "Classic Rock", "Country", "Dance", "Disco", "Funk", "Grunge", "Hip-Hop", "Jazz", "Metal",
        "New Age", "Oldies", "Other", "Pop", "R&B", "Rap", "Reggae", "Rock", "Techno", "Industrial",
        "Alternative", "Ska", "Death Metal", "Pranks", "Soundtrack", "Euro-Techno", "Ambient", "Trip-Hop", "Vocal",
        "Jazz+Funk", "Fusion", "Trance", "Classical", "Instrumental", "Acid", "House", "Game", "Sound Clip",
        "Gospel", "Noise", "Alternative Rock", "Bass", "Soul", "Punk", "Space", "Meditative", "Instrumental Pop",
        "Instrumental Rock", "Ethnic", "Gothic", "Darkwave", "Techno-Industrial", "Electronic", "Pop-Folk",
        "Eurodance", "Dream", "Southern Rock", "Comedy", "Cult", "Gangsta", "Top 40", "Christian Rap", "Pop/Funk",
        "Jungle", "Native American", "Cabaret", "New Wave", "Psychedelic", "Rave", "Showtunes", "Trailer", "Lo-Fi",
        "Tribal", "Acid Punk", "Acid Jazz", "Polka", "Retro", "Musical", "Rock & Roll", "Hard Rock",
    )
}
