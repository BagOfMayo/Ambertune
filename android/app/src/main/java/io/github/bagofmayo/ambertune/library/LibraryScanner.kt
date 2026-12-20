package io.github.bagofmayo.ambertune.library

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import java.util.concurrent.atomic.AtomicInteger
import kotlin.coroutines.coroutineContext

/**
 * Brings the library up to date with the music folder. Like the desktop app, only new and changed files are read
 * (a file whose size and date are the same as last time is skipped), so a rescan of a big folder is quick.
 */
class LibraryScanner(
    private val source: MusicSource,
    private val tags: TagReader,
    private val covers: CoverStore,
    private val now: () -> Long = System::currentTimeMillis,
) {
    /** What changed: the songs to save (new or changed) and the addresses of songs that are gone. */
    data class Result(val songs: List<Song>, val save: List<Song>, val remove: List<String>) {
        val unchanged get() = songs.size - save.size
    }

    /**
     * Compares the folder with [known] (the songs in the library database). [onProgress] hears (read, toRead) while
     * new and changed files are read.
     */
    suspend fun scan(known: List<Song>, onProgress: (Int, Int) -> Unit = { _, _ -> }): Result =
        withContext(Dispatchers.IO) {
            val files = source.list()
            val byUri = known.associateBy { it.uri }

            val keep = ArrayList<Song>()
            val moved = ArrayList<Song>()
            val toRead = ArrayList<MusicFile>()
            for (file in files) {
                val old = byUri[file.uri]
                when {
                    old == null || old.size != file.size || old.modified != file.modified -> toRead += file
                    old.tagsVersion < Song.TAGS_VERSION -> toRead += file // read the older way: read again (keeps its fingerprint)
                    old.path != file.path -> moved += old.copy(path = file.path) // same file, its folder renamed
                    else -> keep += old
                }
            }

            onProgress(0, toRead.size)
            val read = AtomicInteger()
            val readers = Dispatchers.IO.limitedParallelism(READERS)
            val fresh = coroutineScope {
                toRead.map { file ->
                    async(readers) {
                        coroutineContext.ensureActive()
                        val song = build(file, tags.read(file), byUri[file.uri])
                        onProgress(read.incrementAndGet(), toRead.size)
                        song
                    }
                }.awaitAll()
            }

            val present = files.mapTo(HashSet()) { it.uri }
            val remove = known.map { it.uri }.filter { it !in present }
            val save = fresh + moved
            Result(songs = keep + save, save = save, remove = remove)
        }

    /** One file read again (after Ambertune changed it), keeping what the library knows of [old]. */
    suspend fun readOne(file: MusicFile, old: Song?): Song = withContext(Dispatchers.IO) { build(file, tags.read(file), old) }

    private fun build(file: MusicFile, tags: SongTags?, old: Song?): Song {
        val (guessedArtist, guessedTitle) = FileNameParser.parse(file.path)
        val tagged = tags ?: SongTags()
        // As on the PC: an artist guessed from the file name only counts for a file without tags.
        val artist = tagged.artist.ifBlank { if (tagged.title.isBlank()) guessedArtist.orEmpty() else "" }
        val cover = tagged.picture?.let { covers.save(it) }.orEmpty()
        val time = now()
        return Song(
            uri = file.uri,
            path = file.path,
            title = tagged.title.ifBlank { guessedTitle },
            artist = artist.ifBlank { Song.UNKNOWN_ARTIST },
            album = tagged.album.ifBlank { Song.UNKNOWN_ALBUM },
            albumArtist = tagged.albumArtist,
            genre = tagged.genre,
            year = tagged.year,
            track = tagged.track,
            disc = tagged.disc,
            durationMs = tagged.durationMs,
            size = file.size,
            modified = file.modified,
            // A song keeps its date added when its file changes. A new one gets the file's date (when it arrived on
            // the phone), so the first scan of a folder already sorts sensibly by "Date added".
            added = old?.added ?: file.modified.takeIf { it in 1..time } ?: time,
            cover = cover,
            rating = tagged.rating,
            // The sound is the same when only the tags were read again.
            audioHash = if (old != null && old.size == file.size && old.modified == file.modified) old.audioHash else "",
        )
    }

    companion object {
        /** Files read at the same time: faster on phones with several cores, without hogging the phone. */
        const val READERS = 4
    }
}
