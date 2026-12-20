package io.github.bagofmayo.ambertune.playback

import android.content.Context
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.Song
import java.io.File
import kotlin.math.log10

/** What "pick up where you left off" brings back: the queue, the song in it, where in the song, shuffle and repeat. */
data class SavedQueue(
    val uris: List<String>,
    val index: Int,
    val positionMs: Long,
    val shuffle: Boolean,
    val repeatMode: Int,
    /** The listen going on in the playing song (see PlayCounter): when it started, how long so far, its play's id. */
    val listenStarted: Long = 0,
    val listenedMs: Long = 0,
    val playId: Long = -1,
    /** How much of it was saved as short listening already (see PlayCounter.shortSaved). */
    val shortSavedMs: Long = 0,
)

/**
 * Keeps the queue in the app's own storage: queue.txt holds the songs (a line each), written only when they change;
 * queue-state.txt where it stood (the song, where in it, shuffle, repeat), written often. A queue of thousands of
 * songs isn't written again every few seconds.
 */
class QueueStore(private val folder: File) {
    private val songsFile get() = File(folder, "queue.txt")
    private val stateFile get() = File(folder, "queue-state.txt")

    fun save(queue: SavedQueue, songsChanged: Boolean = true) {
        folder.mkdirs()
        if (songsChanged || !songsFile.exists()) {
            write(songsFile, buildString {
                appendLine(HEADER)
                for (uri in queue.uris) appendLine(uri)
            })
        }
        write(stateFile, listOf(queue.index, queue.positionMs, if (queue.shuffle) 1 else 0, queue.repeatMode, queue.listenStarted, queue.listenedMs, queue.playId, queue.shortSavedMs).joinToString("\n", postfix = "\n"))
    }

    fun read(): SavedQueue? = runCatching {
        val lines = songsFile.readLines()
        if (lines.firstOrNull() != HEADER) return null
        val uris = lines.drop(1).filter { it.isNotBlank() }
        if (uris.isEmpty()) return null
        val state = runCatching { stateFile.readLines() }.getOrDefault(emptyList())
        SavedQueue(
            uris = uris,
            index = (state.getOrNull(0)?.toIntOrNull() ?: 0).coerceIn(0, uris.size - 1),
            positionMs = (state.getOrNull(1)?.toLongOrNull() ?: 0L).coerceAtLeast(0),
            shuffle = state.getOrNull(2) == "1",
            repeatMode = (state.getOrNull(3)?.toIntOrNull() ?: 0).coerceIn(0, 2),
            listenStarted = state.getOrNull(4)?.toLongOrNull() ?: 0,
            listenedMs = (state.getOrNull(5)?.toLongOrNull() ?: 0).coerceAtLeast(0),
            playId = state.getOrNull(6)?.toLongOrNull() ?: -1,
            shortSavedMs = (state.getOrNull(7)?.toLongOrNull() ?: 0).coerceAtLeast(0),
        )
    }.getOrNull()

    fun clear() {
        songsFile.delete()
        stateFile.delete()
    }

    private fun write(file: File, text: String) {
        val temp = File(file.path + ".tmp")
        temp.writeText(text)
        if (!temp.renameTo(file)) {
            file.delete()
            temp.renameTo(file)
        }
    }

    private companion object {
        const val HEADER = "ambertune-queue 1"
    }
}

/** Songs as the player's items: the file, what the notification and lock screen show, and where to play from and to. */
object QueueItems {
    const val EXTRA_COVER = "cover"
    const val EXTRA_LENGTH = "length"

    /**
     * The app's package name, once the player has started: covers are then given as content://APP.covers/NAME
     * ([CoverProvider]), which a car can read too; before that (in tests) as the file itself.
     */
    @Volatile
    var coverPackage: String? = null

    /** What the screens send the player: only the song's address (the player fills in the rest). */
    fun request(song: Song): MediaItem = MediaItem.Builder().setMediaId(song.uri).build()

    fun of(song: Song, covers: CoverStore, trim: SilenceTrim? = null): MediaItem {
        val extras = Bundle().apply {
            putString(EXTRA_COVER, song.cover)
            putLong(EXTRA_LENGTH, song.durationMs)
        }
        val metadata = MediaMetadata.Builder()
            .setTitle(song.title)
            .setArtist(song.artist)
            .setAlbumTitle(song.album)
            .setAlbumArtist(song.albumArtist.ifEmpty { null })
            .setArtworkUri(
                if (song.cover.isEmpty()) null
                else coverPackage?.let { CoverProvider.uriOf(it, song.cover) } ?: Uri.fromFile(covers.bigFile(song.cover)),
            )
            .setIsPlayable(true)
            .setIsBrowsable(false)
            .setExtras(extras)
            .build()
        return MediaItem.Builder()
            .setMediaId(song.uri)
            .setUri(song.uri)
            .setMediaMetadata(metadata)
            .apply { if (trim != null) setClippingConfiguration(clipping(trim)) }
            .build()
    }

    /** The same item, played from where its sound starts to where it ends ("Skip silence"), or whole (null). */
    fun withTrim(item: MediaItem, trim: SilenceTrim?): MediaItem =
        item.buildUpon().setClippingConfiguration(if (trim == null) MediaItem.ClippingConfiguration.UNSET else clipping(trim)).build()

    fun trimOf(item: MediaItem): SilenceTrim? {
        val clip = item.clippingConfiguration
        if (clip == MediaItem.ClippingConfiguration.UNSET) return null
        return SilenceTrim(clip.startPositionMs, clip.endPositionMs.takeIf { it != C.TIME_END_OF_SOURCE })
    }

    private fun clipping(trim: SilenceTrim) = MediaItem.ClippingConfiguration.Builder()
        .setStartPositionMs(trim.startMs)
        .setEndPositionMs(trim.endMs ?: C.TIME_END_OF_SOURCE)
        .build()

    /** Whether two items are songs of the same album (same album name and album artist; not "Unknown Album"). */
    fun sameAlbum(a: MediaItem?, b: MediaItem?): Boolean {
        val one = a?.mediaMetadata ?: return false
        val two = b?.mediaMetadata ?: return false
        val album = one.albumTitle?.toString().orEmpty()
        if (album.isEmpty() || album == Song.UNKNOWN_ALBUM || album != two.albumTitle?.toString()) return false
        val artistOne = (one.albumArtist ?: one.artist)?.toString().orEmpty()
        val artistTwo = (two.albumArtist ?: two.artist)?.toString().orEmpty()
        return artistOne.equals(artistTwo, ignoreCase = true)
    }
}

/** How far the phone's media volume turns the sound down, in dB (0 at full volume; 0 when it can't be told or is off). */
object PhoneVolume {
    fun turnedDownDb(context: Context): Double = runCatching {
        val audio = context.getSystemService(AudioManager::class.java) ?: return 0.0
        val index = audio.getStreamVolume(AudioManager.STREAM_MUSIC)
        val most = audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC).coerceAtLeast(1)
        if (index <= 0) return 0.0 // off: nothing to go by
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            val db = audio.getStreamVolumeDb(AudioManager.STREAM_MUSIC, index, outputType(audio)).toDouble()
            if (db.isFinite()) return db.coerceAtMost(0.0)
        }
        // Older phones don't say: a usual volume curve (about 60 dB from the lowest step to the top).
        if (index >= most) 0.0 else 60 * log10(index.toDouble() / most) / 2
    }.getOrDefault(0.0)

    /** Whether the phone's media volume is all the way down (or muted). */
    fun isOff(context: Context): Boolean = runCatching {
        val audio = context.getSystemService(AudioManager::class.java) ?: return false
        audio.getStreamVolume(AudioManager.STREAM_MUSIC) <= 0 || audio.isStreamMute(AudioManager.STREAM_MUSIC)
    }.getOrDefault(false)

    private fun outputType(audio: AudioManager): Int {
        val types = audio.getDevices(AudioManager.GET_DEVICES_OUTPUTS).map { it.type }.toSet()
        return listOf(
            AudioDeviceInfo.TYPE_BLUETOOTH_A2DP,
            AudioDeviceInfo.TYPE_WIRED_HEADPHONES,
            AudioDeviceInfo.TYPE_WIRED_HEADSET,
            AudioDeviceInfo.TYPE_USB_HEADSET,
        ).firstOrNull { it in types } ?: AudioDeviceInfo.TYPE_BUILTIN_SPEAKER
    }
}
