package io.github.bagofmayo.ambertune.library.tags

import java.io.IOException
import java.util.Locale

/**
 * What a song file's own tags say, read the way the desktop app's TagReader reads them (TagLib#): names with several
 * values joined by "/", several genres by "; ", numbers 0 when missing, text null when missing.
 */
data class FileTags(
    val title: String? = null,
    val artist: String? = null,
    val album: String? = null,
    val albumArtist: String? = null,
    val track: Int = 0,
    val disc: Int = 0,
    val year: Int = 0,
    val genre: String? = null,
    /** 0 (none) to 5 stars. */
    val rating: Int = 0,
    val lyrics: String? = null,
    /** The front cover (else the first picture), as stored. */
    val cover: ByteArray? = null,
) {
    override fun equals(other: Any?): Boolean = other is FileTags && copy(cover = null).toString() == other.copy(cover = null).toString() &&
        (cover?.contentEquals(other.cover) ?: (other.cover == null))

    override fun hashCode(): Int = copy(cover = null).toString().hashCode()
}

/**
 * Changes to a song's tags, as the desktop app's TagChanges: a null field is left as it is; an empty text (or 0 for a
 * number) removes the field.
 */
data class TagChanges(
    val title: String? = null,
    val artist: String? = null,
    val album: String? = null,
    val albumArtist: String? = null,
    val track: Int? = null,
    val disc: Int? = null,
    val year: Int? = null,
    /** One genre, or several apart by ";" ("Rock; Pop"): each is written as a genre of its own. */
    val genre: String? = null,
    /** 1 to 5 stars; 0 removes the rating. */
    val rating: Int? = null,
    /** Plain or time-stamped (LRC) lyrics; empty removes them, along with ID3 SYLT time-stamped lyrics. */
    val lyrics: String? = null,
) {
    val hasFieldChanges: Boolean
        get() = title != null || artist != null || album != null || albumArtist != null || track != null || disc != null ||
            year != null || genre != null || rating != null || lyrics != null

    /** The changes that take these back on a file whose tags were [before]. */
    fun undoing(before: FileTags) = TagChanges(
        title = title?.let { before.title.orEmpty() },
        artist = artist?.let { before.artist.orEmpty() },
        album = album?.let { before.album.orEmpty() },
        albumArtist = albumArtist?.let { before.albumArtist.orEmpty() },
        track = track?.let { before.track },
        disc = disc?.let { before.disc },
        year = year?.let { before.year },
        genre = genre?.let { before.genre.orEmpty() },
        rating = rating?.let { before.rating },
        lyrics = lyrics?.let { before.lyrics.orEmpty() },
    )

    /** What [tags] look like with these changes made. */
    fun applyTo(tags: FileTags) = tags.copy(
        title = if (title == null) tags.title else clean(title),
        artist = if (artist == null) tags.artist else clean(artist),
        album = if (album == null) tags.album else clean(album),
        albumArtist = if (albumArtist == null) tags.albumArtist else clean(albumArtist),
        track = track ?: tags.track,
        disc = disc ?: tags.disc,
        year = year ?: tags.year,
        genre = if (genre == null) tags.genre else SongGenres.join(SongGenres.split(genre)),
        rating = rating ?: tags.rating,
        lyrics = if (lyrics == null) tags.lyrics else SongLyrics.normalize(lyrics),
    )

    companion object {
        /** Blank → null, else trimmed (and without NUL characters). */
        fun clean(value: String?): String? = value?.replace("\u0000", "")?.trim()?.takeIf { it.isNotEmpty() }
    }
}

/** Why a song file's tags couldn't be read or written. */
class TagException(message: String, cause: Throwable? = null) : IOException(message, cause)

/** Several genres in one text, as on the PC: "Rock; Pop" in the library, each a genre of its own in the file. */
object SongGenres {
    const val SEPARATOR = "; "

    /** "Rock; Pop " → ["Rock", "Pop"]: trimmed, blanks and repeats (any case) left out. */
    fun split(genres: String?): List<String> {
        if (genres.isNullOrBlank()) return emptyList()
        val seen = HashSet<String>()
        return genres.split(';').map { it.trim() }.filter { it.isNotEmpty() && seen.add(it.lowercase(Locale.ROOT)) }
    }

    /** ["Rock", "Pop"] → "Rock; Pop" (null when there are none); a genre holding ";" is split too. */
    fun join(genres: Iterable<String?>): String? {
        val seen = HashSet<String>()
        val all = genres.flatMap { split(it) }.filter { seen.add(it.lowercase(Locale.ROOT)) }
        return if (all.isEmpty()) null else all.joinToString(SEPARATOR)
    }

    /** The first genre (for a file name, say), or null. */
    fun first(genres: String?): String? = split(genres).firstOrNull()

    /** The old ID3 genre list (TagLib#'s, 148 names): files may name a genre by its number. */
    val ID3: List<String> = listOf(
        "Blues", "Classic Rock", "Country", "Dance", "Disco", "Funk", "Grunge", "Hip-Hop", "Jazz", "Metal",
        "New Age", "Oldies", "Other", "Pop", "R&B", "Rap", "Reggae", "Rock", "Techno", "Industrial", "Alternative",
        "Ska", "Death Metal", "Pranks", "Soundtrack", "Euro-Techno", "Ambient", "Trip-Hop", "Vocal", "Jazz+Funk",
        "Fusion", "Trance", "Classical", "Instrumental", "Acid", "House", "Game", "Sound Clip", "Gospel", "Noise",
        "Alternative Rock", "Bass", "Soul", "Punk", "Space", "Meditative", "Instrumental Pop", "Instrumental Rock",
        "Ethnic", "Gothic", "Darkwave", "Techno-Industrial", "Electronic", "Pop-Folk", "Eurodance", "Dream",
        "Southern Rock", "Comedy", "Cult", "Gangsta", "Top 40", "Christian Rap", "Pop/Funk", "Jungle",
        "Native American", "Cabaret", "New Wave", "Psychedelic", "Rave", "Showtunes", "Trailer", "Lo-Fi", "Tribal",
        "Acid Punk", "Acid Jazz", "Polka", "Retro", "Musical", "Rock & Roll", "Hard Rock", "Folk", "Folk/Rock",
        "National Folk", "Swing", "Fusion", "Bebob", "Latin", "Revival", "Celtic", "Bluegrass", "Avantgarde",
        "Gothic Rock", "Progressive Rock", "Psychedelic Rock", "Symphonic Rock", "Slow Rock", "Big Band", "Chorus",
        "Easy Listening", "Acoustic", "Humour", "Speech", "Chanson", "Opera", "Chamber Music", "Sonata", "Symphony",
        "Booty Bass", "Primus", "Porn Groove", "Satire", "Slow Jam", "Club", "Tango", "Samba", "Folklore", "Ballad",
        "Power Ballad", "Rhythmic Soul", "Freestyle", "Duet", "Punk Rock", "Drum Solo", "A Cappella", "Euro-House",
        "Dance Hall", "Goa", "Drum & Bass", "Club-House", "Hardcore", "Terror", "Indie", "BritPop", "Negerpunk",
        "Polsk Punk", "Beat", "Christian Gangsta Rap", "Heavy Metal", "Black Metal", "Crossover",
        "Contemporary Christian", "Christian Rock", "Merengue", "Salsa", "Thrash Metal", "Anime", "Jpop", "Synthpop"
    )

    /** The number TagLib# writes for a genre: its place in [ID3] (exact spelling only), else -1. */
    fun id3Number(genre: String): Int = ID3.indexOf(genre)

    /** "17" → "Rock"; other text as it is. */
    fun fromId3Number(text: String): String {
        val number = text.toIntOrNull() ?: return text
        return if (text.all { it.isDigit() } && number in ID3.indices) ID3[number] else text
    }
}

/**
 * Star ratings in files, as the desktop app's SongRating: ID3 POPM (as Windows writes it: 1, 64, 128, 196, 255),
 * Vorbis RATING = 1–5, MP4 ----:com.apple.iTunes:RATING = 1–5. Reading also understands a 0–100 scale.
 */
object SongRating {
    const val WINDOWS_POPM_USER = "Windows Media Player 9 Series"
    val POPM_VALUES = intArrayOf(0, 1, 64, 128, 196, 255)

    /** Stars for a POPM rating byte (as Windows reads them). */
    fun fromPopm(rating: Int): Int = when {
        rating == 0 -> 0
        rating < 32 -> 1
        rating < 96 -> 2
        rating < 160 -> 3
        rating < 224 -> 4
        else -> 5
    }

    /** "4" is 4 stars; "80" (a 0–100 scale) is 4 stars too. Halves round to even, as .NET does. */
    fun scale(text: String?): Int {
        val value = text?.trim()?.toDoubleOrNull() ?: return 0
        if (value <= 0 || value.isNaN()) return 0
        return if (value <= 5) Math.rint(value).toInt() else Math.rint(value / 20).toInt().coerceIn(1, 5)
    }
}
