package io.github.bagofmayo.ambertune.playback

import android.app.Application
import android.content.ComponentName
import androidx.core.content.ContextCompat
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import io.github.bagofmayo.ambertune.library.Song
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.flow.stateIn

/** A song in the queue, as the screens show it. [index] is its place in the queue's list (not the play order). */
data class QueueEntry(
    val index: Int,
    val uri: String,
    val title: String,
    val artist: String,
    val album: String,
    val cover: String,
    val lengthMs: Long,
)

/** What the player screens show. */
data class PlayerState(
    val current: QueueEntry? = null,
    /** Playing, or about to (the button shows Pause). */
    val playing: Boolean = false,
    val shuffle: Boolean = false,
    val repeatMode: Int = Player.REPEAT_MODE_OFF,
    /** The queue in the order it plays (with shuffle on, the shuffled order). */
    val queue: List<QueueEntry> = emptyList(),
    /** Where the playing song is in [queue]. */
    val currentInQueue: Int = -1,
)

/** Where in the playing song it is, in the song's file (a song played from its sound still counts from 0:00). */
data class Progress(val positionMs: Long = 0, val lengthMs: Long = 0)

/** What the player screens can ask for. */
interface PlayerActions {
    fun playPause()
    fun next()
    fun previous()
    fun seekTo(positionMs: Long)
    fun toggleShuffle()
    fun cycleRepeat()
    /** Plays the song at [index] in the queue's list. */
    fun playQueued(index: Int)
    fun removeQueued(index: Int)
    fun moveQueued(from: Int, to: Int)

    /** Clear queue: every song but the playing one leaves it (as on the PC); gives back how to put them back. */
    fun clearQueue(): (() -> Unit)? = null
}

/** What the library screens can ask the player for. */
interface SongPlayer {
    /** Plays [songs] as the new queue, from [start]. */
    fun play(songs: List<Song>, start: Int)
    fun playNext(song: Song)
    fun addToQueue(song: Song)
}

/** The screens' side of the player: talks to [PlaybackService] through a MediaController. */
class PlayerViewModel(application: Application) : AndroidViewModel(application), PlayerActions, SongPlayer {
    private val token = SessionToken(application, ComponentName(application, PlaybackService::class.java))
    private val future = MediaController.Builder(application, token).buildAsync()
    private var controller: MediaController? = null

    private val _state = MutableStateFlow(PlayerState())
    val state: StateFlow<PlayerState> = _state.asStateFlow()

    /** Where in the song it is, read a few times a second while a screen shows it. */
    val progress: StateFlow<Progress> = flow {
        while (true) {
            emit(readProgress())
            delay(if (controller?.isPlaying == true) 200 else 500)
        }
    }.stateIn(viewModelScope, SharingStarted.WhileSubscribed(1000), Progress())

    private val listener = object : Player.Listener {
        override fun onEvents(player: Player, events: Player.Events) {
            if (events.containsAny(
                    Player.EVENT_TIMELINE_CHANGED,
                    Player.EVENT_MEDIA_ITEM_TRANSITION,
                    Player.EVENT_PLAY_WHEN_READY_CHANGED,
                    Player.EVENT_PLAYBACK_STATE_CHANGED,
                    Player.EVENT_SHUFFLE_MODE_ENABLED_CHANGED,
                    Player.EVENT_REPEAT_MODE_CHANGED,
                    Player.EVENT_MEDIA_METADATA_CHANGED,
                )
            ) {
                refresh()
            }
        }
    }

    init {
        future.addListener({
            val connected = runCatching { future.get() }.getOrNull() ?: return@addListener
            controller = connected
            connected.addListener(listener)
            refresh()
        }, ContextCompat.getMainExecutor(application))
    }

    override fun onCleared() {
        controller?.removeListener(listener)
        MediaController.releaseFuture(future)
    }

    private fun refresh() {
        val c = controller ?: return
        val count = c.mediaItemCount
        val timeline = c.currentTimeline
        val order = ArrayList<Int>(count)
        if (!timeline.isEmpty) {
            var i = timeline.getFirstWindowIndex(c.shuffleModeEnabled)
            while (i != C.INDEX_UNSET && order.size < count) {
                order += i
                i = timeline.getNextWindowIndex(i, Player.REPEAT_MODE_OFF, c.shuffleModeEnabled)
            }
        }
        val queue = order.filter { it < count }.map { entry(it, c.getMediaItemAt(it)) }
        val currentIndex = c.currentMediaItemIndex
        val current = c.currentMediaItem?.takeIf { count > 0 }?.let { entry(currentIndex, it) }
        _state.value = PlayerState(
            current = current,
            playing = c.playWhenReady && c.playbackState != Player.STATE_ENDED && c.playbackState != Player.STATE_IDLE,
            shuffle = c.shuffleModeEnabled,
            repeatMode = c.repeatMode,
            queue = queue,
            currentInQueue = queue.indexOfFirst { it.index == currentIndex },
        )
    }

    private fun entry(index: Int, item: MediaItem): QueueEntry {
        val metadata = item.mediaMetadata
        val extras = metadata.extras
        return QueueEntry(
            index = index,
            uri = item.mediaId,
            title = metadata.title?.toString().orEmpty(),
            artist = metadata.artist?.toString() ?: Song.UNKNOWN_ARTIST,
            album = metadata.albumTitle?.toString() ?: Song.UNKNOWN_ALBUM,
            cover = extras?.getString(QueueItems.EXTRA_COVER).orEmpty(),
            lengthMs = extras?.getLong(QueueItems.EXTRA_LENGTH) ?: 0L,
        )
    }

    private fun readProgress(): Progress {
        val c = controller ?: return Progress()
        val item = c.currentMediaItem ?: return Progress()
        val clipStart = QueueItems.trimOf(item)?.startMs ?: 0L
        val length = item.mediaMetadata.extras?.getLong(QueueItems.EXTRA_LENGTH)?.takeIf { it > 0 }
            ?: c.duration.takeIf { it != C.TIME_UNSET }?.plus(clipStart) ?: 0L
        return Progress((clipStart + c.currentPosition).coerceIn(0, length.coerceAtLeast(0)), length)
    }

    // ---- The player screens ----

    override fun playPause() {
        val c = controller ?: return
        if (c.playWhenReady && c.playbackState != Player.STATE_ENDED) {
            c.pause()
        } else {
            if (c.playbackState == Player.STATE_IDLE) c.prepare()
            if (c.playbackState == Player.STATE_ENDED) c.seekToDefaultPosition()
            c.play()
        }
    }

    override fun next() {
        val c = controller ?: return
        if (c.hasNextMediaItem()) c.seekToNextMediaItem()
    }

    override fun previous() {
        controller?.seekToPrevious()
    }

    override fun seekTo(positionMs: Long) {
        val c = controller ?: return
        val item = c.currentMediaItem ?: return
        val clip = QueueItems.trimOf(item)
        val start = clip?.startMs ?: 0L
        val inItem = (positionMs - start).coerceAtLeast(0)
        val end = c.duration.takeIf { it != C.TIME_UNSET }
        c.seekTo(if (end != null) inItem.coerceAtMost(end) else inItem)
    }

    override fun toggleShuffle() {
        val c = controller ?: return
        c.shuffleModeEnabled = !c.shuffleModeEnabled
    }

    /** Repeat: off → the whole queue → this song → off. */
    override fun cycleRepeat() {
        val c = controller ?: return
        c.repeatMode = when (c.repeatMode) {
            Player.REPEAT_MODE_OFF -> Player.REPEAT_MODE_ALL
            Player.REPEAT_MODE_ALL -> Player.REPEAT_MODE_ONE
            else -> Player.REPEAT_MODE_OFF
        }
    }

    override fun playQueued(index: Int) {
        val c = controller ?: return
        if (index !in 0 until c.mediaItemCount) return
        c.seekTo(index, 0)
        if (c.playbackState == Player.STATE_IDLE) c.prepare()
        c.play()
    }

    override fun removeQueued(index: Int) {
        val c = controller ?: return
        if (index in 0 until c.mediaItemCount) c.removeMediaItem(index)
    }

    /** Takes these songs out of the queue (hidden or removed ones), wherever they are in it. */
    fun removeSongs(uris: Set<String>) {
        val c = controller ?: return
        for (i in c.mediaItemCount - 1 downTo 0) if (c.getMediaItemAt(i).mediaId in uris) c.removeMediaItem(i)
    }

    override fun moveQueued(from: Int, to: Int) {
        val c = controller ?: return
        if (from == to || from !in 0 until c.mediaItemCount || to !in 0 until c.mediaItemCount) return
        c.moveMediaItem(from, to)
    }

    override fun clearQueue(): (() -> Unit)? {
        val c = controller ?: return null
        val count = c.mediaItemCount
        val current = c.currentMediaItemIndex
        if (count <= 1 || current !in 0 until count) return null
        val request = { i: Int -> MediaItem.Builder().setMediaId(c.getMediaItemAt(i).mediaId).build() }
        val before = (0 until current).map(request)
        val after = (current + 1 until count).map(request)
        if (after.isNotEmpty()) c.removeMediaItems(current + 1, count)
        if (before.isNotEmpty()) c.removeMediaItems(0, current)
        return {
            controller?.let { again ->
                if (before.isNotEmpty()) again.addMediaItems(0, before)
                if (after.isNotEmpty()) again.addMediaItems(after)
            }
        }
    }

    /**
     * "Hey Google, play … on Ambertune" on the phone: the words go to the player, which finds an artist, album,
     * playlist or song by them as it does for the car ("" shuffles everything).
     */
    fun playSaid(query: String) {
        val request = MediaItem.Builder()
            .setRequestMetadata(MediaItem.RequestMetadata.Builder().setSearchQuery(query).build())
            .build()
        val run = { c: MediaController ->
            c.setMediaItem(request)
            c.prepare()
            c.play()
        }
        controller?.let(run)
            ?: future.addListener({ runCatching { future.get() }.getOrNull()?.let(run) }, ContextCompat.getMainExecutor(getApplication()))
    }

    // ---- The library screens ----

    override fun play(songs: List<Song>, start: Int) {
        val c = controller ?: return
        if (songs.isEmpty()) return
        c.setMediaItems(songs.map(QueueItems::request), start.coerceIn(0, songs.size - 1), 0)
        c.prepare()
        c.play()
    }

    /** Plays [songs] from the first, [positionMs] into it (the song page's waveform). */
    fun playFrom(songs: List<Song>, positionMs: Long) {
        val c = controller ?: return
        if (songs.isEmpty()) return
        c.shuffleModeEnabled = false
        c.setMediaItems(songs.map(QueueItems::request), 0, positionMs.coerceAtLeast(0))
        c.prepare()
        c.play()
    }

    /** Plays [songs] from [start] (a random one when shuffling); [shuffle] turns shuffle on or off, null leaves it. */
    fun play(songs: List<Song>, start: Int, shuffle: Boolean?) {
        val c = controller ?: return
        if (songs.isEmpty()) return
        val first = if (shuffle == true) songs.indices.random() else start
        c.setMediaItems(songs.map(QueueItems::request), first.coerceIn(0, songs.size - 1), 0)
        when (shuffle) {
            true -> {
                c.shuffleModeEnabled = false // turned on again: the order starts from the first song
                c.shuffleModeEnabled = true
            }
            false -> c.shuffleModeEnabled = false
            null -> {}
        }
        c.prepare()
        c.play()
    }

    /** Puts the songs right after the playing one, in their order. */
    fun playNext(songs: List<Song>) {
        val c = controller ?: return
        if (songs.isEmpty()) return
        if (c.mediaItemCount == 0) return play(songs, 0)
        c.addMediaItems(c.currentMediaItemIndex + 1, songs.map(QueueItems::request))
    }

    /** Puts the songs at the end of the queue. */
    fun addToQueue(songs: List<Song>) {
        val c = controller ?: return
        if (songs.isEmpty()) return
        if (c.mediaItemCount == 0) return play(songs, 0)
        c.addMediaItems(songs.map(QueueItems::request))
    }

    override fun playNext(song: Song) {
        val c = controller ?: return
        if (c.mediaItemCount == 0) return play(listOf(song), 0)
        c.addMediaItem(c.currentMediaItemIndex + 1, QueueItems.request(song))
    }

    override fun addToQueue(song: Song) {
        val c = controller ?: return
        if (c.mediaItemCount == 0) return play(listOf(song), 0)
        c.addMediaItem(QueueItems.request(song))
    }
}
