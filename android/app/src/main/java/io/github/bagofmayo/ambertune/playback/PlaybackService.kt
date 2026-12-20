package io.github.bagofmayo.ambertune.playback

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.os.SystemClock
import androidx.annotation.OptIn
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.ForwardingPlayer
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.audio.DefaultAudioSink
import androidx.media3.exoplayer.source.ShuffleOrder
import androidx.media3.session.DefaultMediaNotificationProvider
import androidx.media3.session.MediaSession
import androidx.media3.session.LibraryResult
import androidx.media3.session.MediaConstants
import androidx.media3.session.MediaLibraryService
import androidx.media3.session.SessionError
import com.google.common.collect.ImmutableList
import com.google.common.util.concurrent.Futures
import io.github.bagofmayo.ambertune.library.LibraryIndex
import com.google.common.util.concurrent.ListenableFuture
import com.google.common.util.concurrent.SettableFuture
import io.github.bagofmayo.ambertune.MainActivity
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.LibraryDatabase
import io.github.bagofmayo.ambertune.library.LibraryEvents
import io.github.bagofmayo.ambertune.library.Song
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.withContext
import java.io.File
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.min
import kotlin.math.sin
import kotlin.random.Random

/**
 * Plays the music, also while Ambertune is in the background or the phone is locked: the player, the notification
 * and lock-screen controls, headphone and Bluetooth buttons (Media3 does those), picking up where you left off,
 * "Skip silence between songs" and the crossfade. The screens talk to it through a MediaController.
 */
@OptIn(UnstableApi::class)
class PlaybackService : MediaLibraryService() {
    private val scope = MainScope()
    private lateinit var player: ExoPlayer
    private lateinit var session: MediaLibrarySession
    private lateinit var settingsStore: PlaybackSettingsStore
    private lateinit var queueStore: QueueStore
    private lateinit var covers: CoverStore
    private lateinit var measurer: SilenceMeasurer
    private var prefs = PlaybackPrefs()
    private var songs: Map<String, Song>? = null
    private var savedUris: List<String>? = null

    // "Skip silence": where the playing song's sound starts and ends (in the file), and whether it was jumped past.
    private var currentTrim: SilenceTrim? = null
    private var passedEnd = false
    private var phoneDb = 0.0
    private var measuredLevel = Int.MIN_VALUE

    // Counting plays (the library's Plays): the listen going on in the playing song.
    private val counter = PlayCounter()
    private val database by lazy { LibraryDatabase(this) }
    private var lastTick = 0L

    // The crossfade: a second player plays the end of the song that's fading out, while the main one goes on.
    private var fader: ExoPlayer? = null
    private var faderCut = 1f
    private var faderFor: String? = null
    private var fadeJob: Job? = null
    private var ownSeekAt = 0L

    override fun onCreate() {
        super.onCreate()
        io.github.bagofmayo.ambertune.AppLog.init(this)
        QueueItems.coverPackage = packageName
        settingsStore = PlaybackSettingsStore(this)
        queueStore = QueueStore(filesDir)
        covers = CoverStore(File(filesDir, "covers"))
        measurer = SilenceMeasurer(this)
        prefs = settingsStore.read()
        SoundControl.apply(prefs.sound)
        SongSounds.replaceAll(runCatching { database.songSounds() }.getOrDefault(emptyMap()))

        player = buildPlayer(main = true)
        player.addListener(listener)
        session = MediaLibrarySession.Builder(this, SessionPlayer(player), callback)
            .setSessionActivity(openAppIntent(this))
            .build()
        setMediaNotificationProvider(DefaultMediaNotificationProvider.Builder(this).build().apply { setSmallIcon(R.drawable.ic_notification) })

        scope.launch { settingsStore.changes().collect(::applyPrefs) }
        scope.launch { restoreQueue() }
        scope.launch { tick() }
        scope.launch { LibraryEvents.songsChanged.drop(1).collect { songsChanged() } }
        scope.launch { LibraryEvents.plays.drop(1).collect { carLibrary = null } }
        // A song's own sound settings changed (the equalizer's "Only this song"): heard at once when it's playing.
        scope.launch { SongSounds.own.drop(1).collect { applySongSound() } }
        scope.launch { measureLoudness() }
        // The sleep timer's "end of this song": the player pauses there itself.
        scope.launch { SleepTimer.plan.collect { player.pauseAtEndOfMediaItems = it == SleepTimer.Plan.EndOfSong } }
    }

    override fun onGetSession(controllerInfo: MediaSession.ControllerInfo): MediaLibrarySession = session

    /** Swiped away from the recent apps: it goes on playing; paused, it closes. */
    override fun onTaskRemoved(rootIntent: Intent?) {
        if (!player.playWhenReady || player.mediaItemCount == 0 || player.playbackState == Player.STATE_ENDED) {
            saveQueue()
            stopSelf()
        }
    }

    override fun onDestroy() {
        finishListen()
        saveQueue()
        endFade()
        scope.cancel()
        session.release()
        player.release()
        runCatching { database.close() }
        super.onDestroy()
    }

    // ---- The players ----

    // Each player's equalizer (it also plays a quiet song louder, for "Even out the volume").
    private var mainProcessor: EqualizerProcessor? = null
    private var faderProcessor: EqualizerProcessor? = null

    private fun buildPlayer(main: Boolean): ExoPlayer {
        // Each player gets its own equalizer (they share the settings).
        val processor = EqualizerProcessor()
        if (main) mainProcessor = processor else faderProcessor = processor
        val renderers = object : DefaultRenderersFactory(this) {
            override fun buildAudioSink(context: Context, enableFloatOutput: Boolean, enableAudioTrackPlaybackParams: Boolean): AudioSink =
                DefaultAudioSink.Builder(context)
                    .setAudioProcessors(arrayOf(processor))
                    .setEnableFloatOutput(enableFloatOutput)
                    .setEnableAudioTrackPlaybackParams(enableAudioTrackPlaybackParams)
                    .build()
        }
        val attributes = AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_MUSIC).build()
        return ExoPlayer.Builder(this, renderers)
            .setAudioAttributes(attributes, main) // only the main player asks for the sound (a call pauses it)
            .setHandleAudioBecomingNoisy(main) // headphones pulled out: pause
            .setWakeMode(C.WAKE_MODE_LOCAL)
            .build()
    }

    private val listener = object : Player.Listener {
        override fun onMediaItemTransition(mediaItem: MediaItem?, reason: Int) {
            applySongSound()
            measureWake.trySend(Unit)
            beginListen(mediaItem)
            currentTrim = mediaItem?.let(QueueItems::trimOf)
            passedEnd = false
            if (fader != null && fadeJob == null) dropFader() // the fade was being made ready for the old song
            refreshTrims()
            saveQueue()
        }

        override fun onTimelineChanged(timeline: androidx.media3.common.Timeline, reason: Int) {
            if (reason == Player.TIMELINE_CHANGE_REASON_PLAYLIST_CHANGED) {
                refreshTrims()
                saveQueue()
            }
        }

        override fun onPositionDiscontinuity(oldPosition: Player.PositionInfo, newPosition: Player.PositionInfo, reason: Int) {
            if (reason == Player.DISCONTINUITY_REASON_SEEK && SystemClock.elapsedRealtime() - ownSeekAt > 500) {
                endFade() // a jump during a crossfade cuts the old song off
                val end = currentTrim?.endMs
                if (end != null && absolutePosition() >= end) passedEnd = true // into the cut silence: it plays after all
            }
        }

        override fun onPlayerError(error: androidx.media3.common.PlaybackException) {
            io.github.bagofmayo.ambertune.AppLog.warn("Couldn't play ${player.currentMediaItem?.mediaId?.let(android.net.Uri::decode)?.substringAfterLast('/') ?: "a song"}", error)
        }

        override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
            // Paused at the end of the song by the sleep timer: it's done.
            if (!playWhenReady && reason == Player.PLAY_WHEN_READY_CHANGE_REASON_END_OF_MEDIA_ITEM && SleepTimer.plan.value == SleepTimer.Plan.EndOfSong) {
                SleepTimer.turnOff()
            }
        }

        override fun onIsPlayingChanged(isPlaying: Boolean) {
            if (!isPlaying && !player.playWhenReady) endFade() // paused during a crossfade: the old song stops
            saveQueue()
        }

        override fun onShuffleModeEnabledChanged(shuffleModeEnabled: Boolean) {
            refreshTrims() // another song comes next
            saveQueue()
        }

        override fun onRepeatModeChanged(repeatMode: Int) {
            refreshTrims()
            saveQueue()
        }
    }

    // ---- The screens' songs: they send only addresses; the player fills in each song ----

    private val callback = object : MediaLibrarySession.Callback {
        override fun onAddMediaItems(
            mediaSession: MediaSession,
            controller: MediaSession.ControllerInfo,
            mediaItems: MutableList<MediaItem>,
        ): ListenableFuture<MutableList<MediaItem>> {
            val result = SettableFuture.create<MutableList<MediaItem>>()
            scope.launch {
                // The car's pick: its list from the song picked on.
                val queue = carQueue(mediaItems)
                result.set(queue?.let { q -> q.songs.drop(q.start).map { QueueItems.of(it, covers) }.toMutableList() } ?: resolve(mediaItems).first.toMutableList())
            }
            return result
        }

        // ---- The car (Android Auto): its lists, search and voice ----

        override fun onGetLibraryRoot(
            session: MediaLibrarySession,
            browser: MediaSession.ControllerInfo,
            params: LibraryParams?,
        ): ListenableFuture<LibraryResult<MediaItem>> {
            val extras = android.os.Bundle().apply {
                putBoolean("android.media.browse.SEARCH_SUPPORTED", true)
                putInt(MediaConstants.EXTRAS_KEY_CONTENT_STYLE_BROWSABLE, MediaConstants.EXTRAS_VALUE_CONTENT_STYLE_LIST_ITEM)
                putInt(MediaConstants.EXTRAS_KEY_CONTENT_STYLE_PLAYABLE, MediaConstants.EXTRAS_VALUE_CONTENT_STYLE_LIST_ITEM)
            }
            val root = CarLibrary(emptyList(), LibraryIndex.build(emptyList()), emptyList(), emptyMap(), emptyList()).root
            return Futures.immediateFuture(LibraryResult.ofItem(carItem(root), LibraryParams.Builder().setExtras(extras).build()))
        }

        override fun onGetChildren(
            session: MediaLibrarySession,
            browser: MediaSession.ControllerInfo,
            parentId: String,
            page: Int,
            pageSize: Int,
            params: LibraryParams?,
        ): ListenableFuture<LibraryResult<ImmutableList<MediaItem>>> = carFuture {
            val nodes = car().children(parentId)
            if (nodes == null) LibraryResult.ofError(SessionError.ERROR_BAD_VALUE)
            else LibraryResult.ofItemList(pageOf(nodes, page, pageSize).map(::carItem), params)
        }

        override fun onGetItem(
            session: MediaLibrarySession,
            browser: MediaSession.ControllerInfo,
            mediaId: String,
        ): ListenableFuture<LibraryResult<MediaItem>> = carFuture {
            val node = car().item(mediaId)
            if (node == null) LibraryResult.ofError(SessionError.ERROR_BAD_VALUE) else LibraryResult.ofItem(carItem(node), null)
        }

        override fun onSearch(
            session: MediaLibrarySession,
            browser: MediaSession.ControllerInfo,
            query: String,
            params: LibraryParams?,
        ): ListenableFuture<LibraryResult<Void>> = carFuture {
            session.notifySearchResultChanged(browser, query, car().search(query).size, params)
            LibraryResult.ofVoid()
        }

        override fun onGetSearchResult(
            session: MediaLibrarySession,
            browser: MediaSession.ControllerInfo,
            query: String,
            page: Int,
            pageSize: Int,
            params: LibraryParams?,
        ): ListenableFuture<LibraryResult<ImmutableList<MediaItem>>> = carFuture {
            LibraryResult.ofItemList(pageOf(car().search(query), page, pageSize).map(::carItem), params)
        }

        override fun onSetMediaItems(
            mediaSession: MediaSession,
            controller: MediaSession.ControllerInfo,
            mediaItems: MutableList<MediaItem>,
            startIndex: Int,
            startPositionMs: Long,
        ): ListenableFuture<MediaSession.MediaItemsWithStartPosition> {
            val result = SettableFuture.create<MediaSession.MediaItemsWithStartPosition>()
            scope.launch {
                carQueue(mediaItems)?.let { q ->
                    player.shuffleModeEnabled = q.shuffle
                    result.set(MediaSession.MediaItemsWithStartPosition(q.songs.map { QueueItems.of(it, covers) }, q.start, 0L))
                    return@launch
                }
                val (items, kept) = resolve(mediaItems)
                // A song gone from the library is left out: the one tapped is still the one that plays.
                val start = if (startIndex == C.INDEX_UNSET || items.isEmpty()) startIndex
                else kept.indexOfFirst { it >= startIndex }.let { if (it < 0) items.size - 1 else it }
                val position = if (startIndex == C.INDEX_UNSET || kept.getOrNull(start) == startIndex) startPositionMs else 0L
                result.set(MediaSession.MediaItemsWithStartPosition(items, start, position))
            }
            return result
        }

        override fun onPlaybackResumption(
            mediaSession: MediaSession,
            controller: MediaSession.ControllerInfo,
            isForPlayback: Boolean,
        ): ListenableFuture<MediaSession.MediaItemsWithStartPosition> {
            val result = SettableFuture.create<MediaSession.MediaItemsWithStartPosition>()
            scope.launch {
                val saved = withContext(Dispatchers.IO) { queueStore.read() }
                val restored = savedItems()
                if (restored == null) {
                    result.setException(IllegalStateException("Nothing to pick up"))
                    return@launch
                }
                player.shuffleModeEnabled = saved?.shuffle == true
                player.repeatMode = saved?.repeatMode ?: Player.REPEAT_MODE_OFF
                result.set(MediaSession.MediaItemsWithStartPosition(restored.first, restored.second, restored.third))
            }
            return result
        }
    }

    // ---- The car's library ----

    private var carLibrary: CarLibrary? = null
    private var carBuilt = 0L

    /** The library as the car sees it (hidden songs left out), read again after changes or every half minute. */
    private suspend fun car(): CarLibrary {
        carLibrary?.takeIf { SystemClock.elapsedRealtime() - carBuilt < 30_000 }?.let { return it }
        val all = loadSongs(refresh = true) // songs the app found since (a scan, a new folder) are in the car too
        val built = withContext(Dispatchers.IO) {
            val hidden = database.hiddenSongs()
            val visible = all.values.filter { it.uri !in hidden }
            CarLibrary(
                visible,
                LibraryIndex.build(visible).applyPictures(database.pictures()),
                database.playlists(),
                database.likes().filterKeys { it !in hidden },
                database.plays(),
                database.shortListens(),
            )
        }
        // An empty library isn't kept: the songs may be on their way (the first scan).
        carLibrary = built.takeIf { all.isNotEmpty() }
        carBuilt = SystemClock.elapsedRealtime()
        return built
    }

    /** What the car asked to play (a song in one of its lists, Shuffle all, or something said), or null: not the car's. */
    private suspend fun carQueue(items: List<MediaItem>): CarLibrary.Queue? {
        val item = items.singleOrNull() ?: return null
        val said = item.requestMetadata.searchQuery
        return when {
            CarLibrary.isCarId(item.mediaId) -> car().queueFor(item.mediaId)
            item.mediaId.isEmpty() && said != null -> car().voice(said)
            else -> null
        }
    }

    private fun <T : Any> carFuture(block: suspend () -> LibraryResult<T>): ListenableFuture<LibraryResult<T>> {
        val result = SettableFuture.create<LibraryResult<T>>()
        scope.launch {
            result.set(
                runCatching { block() }.getOrElse {
                    io.github.bagofmayo.ambertune.AppLog.warn("The car's list failed", it)
                    LibraryResult.ofError(SessionError.ERROR_UNKNOWN)
                },
            )
        }
        return result
    }

    private fun <T> pageOf(all: List<T>, page: Int, pageSize: Int): List<T> {
        if (pageSize <= 0 || pageSize == Int.MAX_VALUE) return all
        val from = page.toLong() * pageSize
        return if (from >= all.size) emptyList() else all.subList(from.toInt(), minOf(all.size, (from + pageSize).toInt()))
    }

    private fun carItem(node: CarLibrary.Node): MediaItem {
        val extras = android.os.Bundle()
        if (node.grid) extras.putInt(MediaConstants.EXTRAS_KEY_CONTENT_STYLE_BROWSABLE, MediaConstants.EXTRAS_VALUE_CONTENT_STYLE_GRID_ITEM)
        val art = CoverProvider.uriOf(packageName, node.cover)
            ?: node.icon.takeIf { it.isNotEmpty() }?.let { android.net.Uri.parse("android.resource://$packageName/drawable/$it") }
        val song = node.song
        val metadata = androidx.media3.common.MediaMetadata.Builder()
            .setTitle(node.title)
            .setSubtitle(node.subtitle.ifEmpty { null })
            .setArtist(song?.artist ?: node.subtitle.ifEmpty { null })
            .setAlbumTitle(song?.album)
            .setArtworkUri(art)
            .setIsBrowsable(node.browsable)
            .setIsPlayable(node.playable)
            .setMediaType(
                when {
                    song != null -> androidx.media3.common.MediaMetadata.MEDIA_TYPE_MUSIC
                    node.id.startsWith("album/") -> androidx.media3.common.MediaMetadata.MEDIA_TYPE_ALBUM
                    node.id.startsWith("artist/") -> androidx.media3.common.MediaMetadata.MEDIA_TYPE_ARTIST
                    node.id.startsWith("playlist/") || node.id == CarLibrary.LIKED -> androidx.media3.common.MediaMetadata.MEDIA_TYPE_PLAYLIST
                    node.browsable -> androidx.media3.common.MediaMetadata.MEDIA_TYPE_FOLDER_MIXED
                    else -> androidx.media3.common.MediaMetadata.MEDIA_TYPE_MUSIC
                },
            )
            .setExtras(extras)
            .build()
        return MediaItem.Builder().setMediaId(node.id).setMediaMetadata(metadata).build()
    }

    /** The screens' songs (addresses only) as full items, and where each kept one was in the list sent. */
    private suspend fun resolve(requests: List<MediaItem>): Pair<List<MediaItem>, List<Int>> {
        val known = loadSongs(refresh = requests.any { songs?.containsKey(it.mediaId) != true })
        val items = ArrayList<MediaItem>(requests.size)
        val kept = ArrayList<Int>(requests.size)
        requests.forEachIndexed { i, request ->
            val item = known[request.mediaId]?.let { QueueItems.of(it, covers) } ?: request.takeIf { it.localConfiguration != null }
            if (item != null) {
                items += item
                kept += i
            }
        }
        return items to kept
    }

    // Songs changed in their files: the queue shows their new info; renamed ones get their new address (but the one
    // playing, which plays on from the file it opened).
    private suspend fun songsChanged() {
        if (!::player.isInitialized) return
        val known = loadSongs(refresh = true)
        carLibrary = null
        // Renamed songs keep their loudness under their new address; new songs get measured.
        loudness = withContext(Dispatchers.IO) { runCatching { database.loudness() }.getOrDefault(loudness) }
        measureWake.trySend(Unit)
        for (i in 0 until player.mediaItemCount) {
            val item = player.getMediaItemAt(i)
            val now = LibraryEvents.current(item.mediaId)
            val song = known[now] ?: continue
            if (now != item.mediaId && i == player.currentMediaItemIndex) continue
            runCatching { player.replaceMediaItem(i, QueueItems.of(song, covers)) }
        }
    }

    private suspend fun loadSongs(refresh: Boolean = false): Map<String, Song> {
        songs?.takeIf { !refresh }?.let { return it }
        val loaded = withContext(Dispatchers.IO) { LibraryDatabase(this@PlaybackService).use { db -> db.allSongs().associateBy { it.uri } } }
        songs = loaded
        return loaded
    }

    // ---- Picking up where you left off ----

    private suspend fun savedItems(): Triple<List<MediaItem>, Int, Long>? {
        val saved = withContext(Dispatchers.IO) { queueStore.read() } ?: return null
        val known = loadSongs()
        var index = saved.index
        val items = ArrayList<MediaItem>()
        saved.uris.forEachIndexed { i, uri ->
            val song = known[uri]
            if (song == null) {
                if (i < saved.index) index-- // a song gone from the library: the rest move up
            } else {
                items += QueueItems.of(song, covers)
            }
        }
        if (items.isEmpty()) return null
        val start = index.coerceIn(0, items.size - 1)
        val position = if (known[saved.uris.getOrNull(saved.index)]?.uri == items[start].mediaId) saved.positionMs else 0L
        return Triple(items, start, position)
    }

    private suspend fun restoreQueue() {
        val saved = withContext(Dispatchers.IO) { queueStore.read() }
        val restored = savedItems() ?: return
        if (player.mediaItemCount > 0) return // something was played meanwhile
        player.repeatMode = saved?.repeatMode ?: Player.REPEAT_MODE_OFF
        player.setMediaItems(restored.first, restored.second, restored.third)
        if (saved?.shuffle == true) {
            shuffleFrom(player.currentMediaItemIndex)
            player.shuffleModeEnabled = true
        }
        // The listen goes on where it was left: it isn't counted again.
        val current = player.currentMediaItem
        if (saved != null && current != null && current.mediaId == saved.uris.getOrNull(saved.index)) {
            counter.resume(current.mediaId, lengthOf(current), saved.listenStarted, saved.listenedMs, saved.playId, saved.shortSavedMs)
        }
        player.prepare() // paused at the same spot
    }

    private fun saveQueue() {
        if (!::player.isInitialized) return
        val count = player.mediaItemCount
        if (count == 0) {
            if (savedUris?.isEmpty() != true) runCatching { queueStore.clear() }
            savedUris = emptyList()
            return
        }
        val uris = List(count) { LibraryEvents.current(player.getMediaItemAt(it).mediaId) }
        val queue = SavedQueue(
            uris = uris,
            index = player.currentMediaItemIndex,
            positionMs = player.currentPosition.coerceAtLeast(0) + currentClipStart(),
            shuffle = player.shuffleModeEnabled,
            repeatMode = player.repeatMode,
            listenStarted = counter.startedAt,
            listenedMs = counter.listenedMs,
            playId = counter.playId,
            shortSavedMs = counter.shortSaved,
        )
        runCatching { queueStore.save(queue, songsChanged = uris != savedUris) }.onSuccess { savedUris = uris }
    }

    // ---- What the screens, the notification and the headset buttons do (the same everywhere) ----

    private inner class SessionPlayer(exo: ExoPlayer) : ForwardingPlayer(exo) {
        // The phone's controls (lock screen, notification, car) get the cover from Ambertune: the exact square made for
        // them (CoverProvider). The player also reads the picture inside the song's file, and that one would win (the
        // system takes picture data before an address), with its uneven edges; so it's left out when there's ours.
        override fun getMediaMetadata(): androidx.media3.common.MediaMetadata {
            val metadata = super.getMediaMetadata()
            if (metadata.artworkData == null || metadata.artworkUri == null) return metadata
            return metadata.buildUpon().setArtworkData(null, null).build()
        }

        /** Previous: back to the start after 3 seconds into a song; else the song before; at the first, the last one. */
        override fun seekToPrevious() {
            if (player.mediaItemCount == 0) return
            when {
                player.currentPosition > 3000 -> {
                    val start = currentTrim?.startMs?.takeIf { prefs.skipSilence } ?: 0L
                    seekOwn(maxOf(start, currentClipStart()))
                }
                player.hasPreviousMediaItem() -> player.seekToPreviousMediaItem()
                else -> player.seekTo(player.currentTimeline.getLastWindowIndex(player.shuffleModeEnabled), 0)
            }
        }

        // Shuffle turned on: the playing song stays, and every other one comes after it in a new order.
        override fun setShuffleModeEnabled(shuffleModeEnabled: Boolean) {
            if (shuffleModeEnabled && !player.shuffleModeEnabled) shuffleFrom(player.currentMediaItemIndex)
            super.setShuffleModeEnabled(shuffleModeEnabled)
        }

        // A song tapped with shuffle on: it plays first, then the rest in a new order.
        override fun setMediaItems(mediaItems: MutableList<MediaItem>, startIndex: Int, startPositionMs: Long) {
            super.setMediaItems(mediaItems, startIndex, startPositionMs)
            if (player.shuffleModeEnabled) shuffleFrom(player.currentMediaItemIndex)
        }

        override fun addMediaItems(mediaItems: MutableList<MediaItem>) = addMediaItems(player.mediaItemCount, mediaItems)

        // A song moved in the queue with shuffle on: the queue shows the shuffled order, so the song moves in that
        // order (to where [newIndex]'s song is in it); the list underneath stays as it is.
        override fun moveMediaItem(currentIndex: Int, newIndex: Int) {
            if (!moveShuffled(currentIndex, newIndex)) super.moveMediaItem(currentIndex, newIndex)
        }

        override fun moveMediaItems(fromIndex: Int, toIndex: Int, newIndex: Int) {
            if (toIndex - fromIndex != 1 || !moveShuffled(fromIndex, newIndex)) super.moveMediaItems(fromIndex, toIndex, newIndex)
        }

        private fun moveShuffled(from: Int, to: Int): Boolean {
            val count = player.mediaItemCount
            if (!player.shuffleModeEnabled || from !in 0 until count || to !in 0 until count) return false
            val order = playOrder(player.shuffleOrder).toMutableList()
            if (order.size != count) return false
            val at = order.indexOf(to)
            order.remove(from)
            order.add(at.coerceIn(0, order.size), from)
            player.setShuffleOrder(ShuffleOrder.DefaultShuffleOrder(order.toIntArray(), Random.nextLong()))
            return true
        }

        // "Play next" and "Add to queue" with shuffle on: next after the playing song, or last.
        override fun addMediaItems(index: Int, mediaItems: MutableList<MediaItem>) {
            val shuffled = player.shuffleModeEnabled && player.mediaItemCount > 0
            val before = if (shuffled) playOrder(player.shuffleOrder) else emptyList()
            val current = player.currentMediaItemIndex
            super.addMediaItems(index, mediaItems)
            if (!shuffled || mediaItems.isEmpty()) return
            val added = List(mediaItems.size) { index + it }
            val order = before.map { if (it >= index) it + mediaItems.size else it }.toMutableList()
            val currentNow = if (current >= index) current + mediaItems.size else current
            val at = if (index == current + 1) order.indexOf(currentNow) + 1 else order.size
            order.addAll(at.coerceIn(0, order.size), added)
            player.setShuffleOrder(ShuffleOrder.DefaultShuffleOrder(order.toIntArray(), Random.nextLong()))
        }
    }

    private fun playOrder(order: ShuffleOrder): List<Int> {
        val result = ArrayList<Int>(order.length)
        var i = order.firstIndex
        while (i != C.INDEX_UNSET && result.size < order.length) {
            result += i
            i = order.getNextIndex(i)
        }
        return result
    }

    /** A new shuffle order with [first] at its start. */
    private fun shuffleFrom(first: Int) {
        val count = player.mediaItemCount
        if (count == 0) return
        val rest = (0 until count).filter { it != first }.shuffled()
        val order = if (first in 0 until count) listOf(first) + rest else rest
        player.setShuffleOrder(ShuffleOrder.DefaultShuffleOrder(order.toIntArray(), Random.nextLong()))
    }

    // ---- Settings ----

    private fun applyPrefs(new: PlaybackPrefs) {
        val old = prefs
        prefs = new
        applySongSound()
        if (new.evenVolume) measureWake.trySend(Unit)
        if (old.skipSilence != new.skipSilence || old.silenceLevel != new.silenceLevel || old.silenceFollowsVolume != new.silenceFollowsVolume) {
            if (!new.skipSilence) unclipNext()
            refreshTrims()
        }
        if (new.crossfadeSeconds == 0) dropFader()
    }

    // ---- "Skip silence between songs" ----

    private fun level(): Int =
        if (prefs.silenceFollowsVolume) SilenceLevel.heard(prefs.silenceLevel, 1f, 1f, phoneDb) else prefs.silenceLevel

    /**
     * Measures the playing song and the next one. The next one is played from its sound to its end (so it follows
     * with no gap); the playing one jumps over its silence at the start and goes on to the next at its sound's end.
     */
    /**
     * Puts [item] in place of the song at [index]. (replaceMediaItem would keep the song's old source when only where
     * it starts and ends changed, so the song would still play whole.) The shuffle order stays as it was.
     */
    private fun replaceItem(index: Int, item: MediaItem) {
        val order = playOrder(player.shuffleOrder)
        replacing = true
        try {
            player.removeMediaItem(index)
            player.addMediaItem(index, item)
            if (order.size == player.mediaItemCount) player.setShuffleOrder(ShuffleOrder.DefaultShuffleOrder(order.toIntArray(), Random.nextLong()))
        } finally {
            replacing = false
        }
        refreshTrims()
    }

    private var replacing = false

    private fun refreshTrims() {
        if (replacing) return
        if (!prefs.skipSilence) {
            currentTrim = player.currentMediaItem?.let(QueueItems::trimOf)
            return
        }
        val level = level()
        measuredLevel = level
        val index = player.currentMediaItemIndex
        val current = player.currentMediaItem ?: return
        scope.launch {
            val trim = withContext(Dispatchers.IO) { measurer.measure(current.mediaId, level) }
            if (player.currentMediaItemIndex != index || player.currentMediaItem?.mediaId != current.mediaId || !prefs.skipSilence) return@launch
            currentTrim = trim
            if (trim.startMs > 0 && absolutePosition() < trim.startMs - 200 && QueueItems.trimOf(player.currentMediaItem!!) == null) {
                seekOwn(trim.startMs) // jumping over silence while it plays isn't heard
            }
        }
        val nextIndex = player.nextMediaItemIndex
        if (nextIndex == C.INDEX_UNSET || nextIndex == index) return
        val next = player.getMediaItemAt(nextIndex)
        scope.launch {
            val trim = withContext(Dispatchers.IO) { measurer.measure(next.mediaId, level) }
            if (nextIndex >= player.mediaItemCount || player.getMediaItemAt(nextIndex).mediaId != next.mediaId || !prefs.skipSilence) return@launch
            val wanted = trim.takeIf { it != SilenceTrim.NONE }
            if (QueueItems.trimOf(player.getMediaItemAt(nextIndex)) != wanted) {
                replaceItem(nextIndex, QueueItems.withTrim(player.getMediaItemAt(nextIndex), wanted))
            }
        }
    }

    // Skip silence turned off: the next song plays whole again.
    private fun unclipNext() {
        val nextIndex = player.nextMediaItemIndex
        if (nextIndex == C.INDEX_UNSET || nextIndex == player.currentMediaItemIndex) return
        val next = player.getMediaItemAt(nextIndex)
        if (QueueItems.trimOf(next) != null) replaceItem(nextIndex, QueueItems.withTrim(next, null))
    }

    private fun currentClipStart(): Long = player.currentMediaItem?.let(QueueItems::trimOf)?.startMs ?: 0L

    /** Where the playing song is, in the file (a song played from its sound has its positions counted from there). */
    private fun absolutePosition(): Long = currentClipStart() + player.currentPosition

    /** Where the playing song's sound ends, in the file. */
    private fun soundEnd(): Long {
        val clipStart = currentClipStart()
        val fileEnd = if (player.duration == C.TIME_UNSET) Long.MAX_VALUE else clipStart + player.duration
        val trimEnd = currentTrim?.endMs?.takeIf { prefs.skipSilence && !passedEnd } ?: Long.MAX_VALUE
        return min(fileEnd, trimEnd)
    }

    private fun seekOwn(positionInFile: Long) {
        ownSeekAt = SystemClock.elapsedRealtime()
        player.seekTo(positionInFile - currentClipStart())
    }

    // ---- The clock: crossfades, the end of a song's sound, the phone's volume, saving where it stands ----

    private suspend fun tick() {
        var ticks = 0
        while (scope.isActive) {
            delay(TICK_MS)
            ticks++
            val now = SystemClock.elapsedRealtime()
            val step = now - lastTick
            lastTick = now
            checkSleep()
            if (!player.isPlaying) continue
            if (step in 1..1000) listen(step) // a longer gap (the phone was asleep) isn't counted as listening
            checkCrossfade()
            checkSoundEnd()
            if (ticks % (2000 / TICK_MS).toInt() == 0) followVolume()
            if (ticks % (10_000 / TICK_MS).toInt() == 0) saveQueue()
        }
    }

    // ---- The sleep timer ----

    // The main player's own level (the crossfade's), and the sleep timer's fade on top of it.
    private var mainVolume = 1f
    private var sleepVolume = 1f

    // "Even out the volume": a loud song is turned down with the player's volume (it changes exactly as the song
    // starts); a quiet one is played louder by the equalizer (the player's volume can't go above 1).
    private var mainCut = 1f

    private fun setMainVolume(volume: Float) {
        mainVolume = volume
        player.volume = volume * sleepVolume * mainCut
    }

    private fun setSleepVolume(volume: Float) {
        if (volume == sleepVolume) return
        sleepVolume = volume
        player.volume = mainVolume * volume * mainCut
        fader?.let { if (fadeJob == null) it.volume = volume * faderCut }
    }

    // ---- The playing song's own sound: its equalizer settings, and its loudness evened out ----

    private var loudness: Map<String, Double> = emptyMap()
    private val measureWake = kotlinx.coroutines.channels.Channel<Unit>(kotlinx.coroutines.channels.Channel.CONFLATED)

    private fun gainOf(uri: String?): Float =
        if (!prefs.evenVolume || uri == null) 1f else Loudness.gainFor(loudness[LibraryEvents.current(uri)])

    private fun applySongSound() {
        if (!::player.isInitialized) return
        val uri = player.currentMediaItem?.mediaId?.let(LibraryEvents::current)
        SoundControl.apply(uri?.let { SongSounds.own.value[it] } ?: prefs.sound)
        val gain = gainOf(uri)
        mainCut = minOf(1f, gain)
        mainProcessor?.boost = maxOf(1f, gain)
        player.volume = mainVolume * sleepVolume * mainCut
    }

    /**
     * Measures how loud each song is, once, in the background (as on the PC): the playing song and the next first,
     * then the rest of the library, one at a time. Only while "Even out the volume" is on.
     */
    private suspend fun measureLoudness() {
        loudness = withContext(Dispatchers.IO) { runCatching { database.loudness() }.getOrDefault(emptyMap()) }
        applySongSound()
        val failed = HashSet<String>()
        while (scope.isActive) {
            val uri = if (prefs.evenVolume) nextToMeasure(failed) else null
            if (uri == null) {
                kotlinx.coroutines.withTimeoutOrNull(60_000) { measureWake.receive() }
                continue
            }
            val result = withContext(Dispatchers.IO) {
                runCatching { DecodedSong(this@PlaybackService, android.net.Uri.parse(uri)).use { Loudness.measure(it) { !scope.isActive } } }
            }
            if (result.isFailure) {
                io.github.bagofmayo.ambertune.AppLog.warn("Couldn't measure the loudness of ${android.net.Uri.decode(uri).substringAfterLast('/')}", result.exceptionOrNull())
                failed += uri // it may be away or in use: tried again next time
                continue
            }
            val info = result.getOrNull()
            val lufs = info?.lufs ?: Loudness.NOT_MEASURABLE
            withContext(Dispatchers.IO) { runCatching { database.setLoudness(uri, lufs, info?.peak ?: 0.0) } }
            loudness = loudness + (uri to lufs)
            if (player.currentMediaItem?.mediaId?.let(LibraryEvents::current) == uri) applySongSound()
            delay(150) // stays in the background
        }
    }

    private suspend fun nextToMeasure(failed: Set<String>): String? {
        val first = listOfNotNull(
            player.currentMediaItem?.mediaId,
            player.nextMediaItemIndex.takeIf { it != C.INDEX_UNSET }?.let { player.getMediaItemAt(it).mediaId },
        ).map(LibraryEvents::current)
        first.firstOrNull { it !in loudness && it !in failed }?.let { return it }
        return loadSongs().keys.firstOrNull { it !in loudness && it !in failed }
    }

    // The last 10 seconds fade out (by the clock, so a sleeping phone can't make it late); then pause. Next Play is at
    // the usual volume again.
    private fun checkSleep() {
        val plan = SleepTimer.plan.value as? SleepTimer.Plan.At
        if (plan == null) return setSleepVolume(1f)
        val left = plan.endAt - System.currentTimeMillis()
        if (left <= 0) {
            SleepTimer.turnOff()
            player.pause()
            endFade()
            setSleepVolume(1f)
        } else {
            setSleepVolume(SleepTimer.volumeFor(left))
        }
    }

    // ---- Counting plays ----

    private fun lengthOf(item: MediaItem): Long = item.mediaMetadata.extras?.getLong(QueueItems.EXTRA_LENGTH) ?: 0L

    // A song starts: the listen before it ends (a counted play keeps how long it was listened to in the end).
    private fun beginListen(item: MediaItem?) {
        finishListen()
        counter.begin(item?.mediaId, item?.let(::lengthOf) ?: 0L, System.currentTimeMillis())
    }

    private fun finishListen() {
        val id = counter.playId
        val listened = counter.listenedMs
        // (then read again: the Stats page and the song's page show its whole time played)
        if (id >= 0 && listened > counter.savedMs) {
            scope.launch(Dispatchers.IO) { // (straight on the IO thread: it's also the last write when the player closes)
                runCatching { database.setPlayListened(id, listened) }
                LibraryEvents.playCounted()
            }
        }
        saveShort(ending = true)
        LibraryEvents.listening(null)
    }

    // The listen going on now, for the Stats page and the song's page (once a second, or when a part of it was saved).
    private fun publishListen(force: Boolean = false) {
        val uri = counter.uri?.let(LibraryEvents::current) ?: return LibraryEvents.listening(null)
        val shown = LibraryEvents.live.value
        val now = io.github.bagofmayo.ambertune.library.LiveListen(uri, counter.startedAt, counter.day(), counter.listenedMs, counter.savedMs)
        if (force || !now.sameListen(shown) || shown!!.savedMs != now.savedMs || shown.listenedMs / 1000 != now.listenedMs / 1000) {
            LibraryEvents.listening(now)
        }
    }

    // Short listening (a listen that isn't a play, from 10 seconds up) is saved as it goes, for the Stats page.
    private fun saveShort(ending: Boolean) {
        val delta = counter.shortToSave(ending)
        val uri = counter.uri?.let(LibraryEvents::current)
        if (delta <= 0 || uri == null) return
        counter.savedShort(delta)
        val day = counter.day()
        val started = counter.startedAt
        scope.launch {
            val saved = withContext(Dispatchers.IO) { runCatching { database.addShortListen(uri, day, delta) }.isSuccess }
            // In the database now (before the Stats page reads it again, so it isn't shown twice meanwhile).
            if (saved && counter.startedAt == started && counter.uri?.let(LibraryEvents::current) == uri) {
                counter.savedMs += delta
                publishListen(force = true)
            }
            LibraryEvents.playCounted()
        }
    }

    private fun listen(ms: Long) {
        if (!counter.listen(ms)) {
            saveShort(ending = false)
            publishListen()
            return
        }
        val uri = counter.uri?.let(LibraryEvents::current) ?: return
        val started = counter.startedAt
        val listened = counter.listenedMs
        // What was saved of this listen as short listening is part of the play now.
        val short = counter.shortSaved
        val day = counter.day()
        counter.shortSaved = 0
        scope.launch {
            val id = withContext(Dispatchers.IO) {
                if (short > 0) runCatching { database.addShortListen(uri, day, -short) }
                runCatching { database.addPlay(uri, started, listened) }.getOrDefault(-1L)
            }
            if (counter.uri?.let(LibraryEvents::current) == uri && counter.startedAt == started) {
                counter.playId = id
                if (id >= 0) counter.savedMs = listened // the play, with what was short listening of it
                publishListen(force = true)
            }
            LibraryEvents.playCounted()
            saveQueue()
        }
    }

    // The playing song's sound has ended ("Skip silence"): on to the next one (its silence isn't heard anyway).
    private fun checkSoundEnd() {
        if (!prefs.skipSilence || fadeJob != null || passedEnd) return
        val end = currentTrim?.endMs ?: return
        val clip = player.currentMediaItem?.let(QueueItems::trimOf)
        if (clip?.endMs != null && clip.endMs <= end) return // the player ends it there itself
        if (absolutePosition() < end) return
        ownSeekAt = SystemClock.elapsedRealtime()
        if (SleepTimer.plan.value == SleepTimer.Plan.EndOfSong) {
            // The sleep timer pauses at the end of this song: there, with the next one ready for Play.
            SleepTimer.turnOff()
            player.pause()
            if (player.hasNextMediaItem()) player.seekToNextMediaItem()
            return
        }
        if (player.hasNextMediaItem()) player.seekToNextMediaItem() else player.seekTo(player.duration)
    }

    // "Count the phone's volume": the songs are measured again when the volume has moved 2 dB or more.
    private fun followVolume() {
        if (!prefs.skipSilence || !prefs.silenceFollowsVolume) return
        phoneDb = PhoneVolume.turnedDownDb(this)
        if (abs(level() - measuredLevel) >= 2) refreshTrims()
    }

    // ---- The crossfade ----

    private fun checkCrossfade() {
        val fadeMs = prefs.crossfadeSeconds * 1000L
        if (fadeMs == 0L || fadeJob != null || player.playbackState != Player.STATE_READY) return
        if (SleepTimer.plan.value == SleepTimer.Plan.EndOfSong) return dropFader() // it pauses at the song's end: no fade into the next
        val current = player.currentMediaItem ?: return
        val nextIndex = player.nextMediaItemIndex
        if (nextIndex == C.INDEX_UNSET || nextIndex == player.currentMediaItemIndex) return dropFader()
        val next = player.getMediaItemAt(nextIndex)
        if (prefs.crossfadeKeepAlbums && QueueItems.sameAlbum(current, next)) return dropFader()
        val end = soundEnd()
        if (end == Long.MAX_VALUE) return
        val nextLength = QueueItems.trimOf(next)?.let { trim -> trim.endMs?.minus(trim.startMs) }
            ?: next.mediaMetadata.extras?.getLong(QueueItems.EXTRA_LENGTH)?.takeIf { it > 0 }
        val fade = min(fadeMs, nextLength?.div(2) ?: fadeMs) // a short next song fades in over at most half its length
        val remaining = end - absolutePosition()
        if (remaining <= fade + 3000 && faderFor != current.mediaId + "@" + player.currentMediaItemIndex) prepareFader(current, end - fade, end)
        if (remaining <= fade + TICK_MS) {
            val wait = (remaining - fade).coerceAtLeast(0)
            fadeJob = scope.launch {
                delay(wait)
                startFade(fade)
            }
        }
    }

    private fun prepareFader(item: MediaItem, from: Long, to: Long) {
        dropFader()
        val helper = buildPlayer(main = false)
        val gain = gainOf(item.mediaId)
        faderCut = minOf(1f, gain)
        faderProcessor?.boost = maxOf(1f, gain)
        helper.volume = 0f
        helper.setMediaItem(QueueItems.withTrim(item, SilenceTrim(from.coerceAtLeast(0), to)))
        helper.prepare()
        fader = helper
        faderFor = item.mediaId + "@" + player.currentMediaItemIndex
    }

    private suspend fun startFade(fadeMs: Long) {
        val helper = fader
        if (helper == null || helper.playbackState != Player.STATE_READY || !player.isPlaying || !player.hasNextMediaItem()) {
            fadeJob = null
            return
        }
        // The old song's end goes on in the second player; the main one moves on to the next song, fading in.
        helper.volume = sleepVolume * faderCut
        helper.play()
        setMainVolume(0f)
        ownSeekAt = SystemClock.elapsedRealtime()
        player.seekToNextMediaItem()
        val started = SystemClock.elapsedRealtime()
        while (true) {
            val t = ((SystemClock.elapsedRealtime() - started).toFloat() / fadeMs).coerceIn(0f, 1f)
            setMainVolume(sin(t * PI / 2).toFloat()) // equal power: the sound stays as loud through the fade
            helper.volume = cos(t * PI / 2).toFloat() * sleepVolume * faderCut
            if (t >= 1f) break
            delay(30)
        }
        fadeJob = null
        endFade()
    }

    private fun endFade() {
        // (the fade's own coroutine clears fadeJob before it calls this, so it never cancels itself)
        fadeJob?.cancel()
        fadeJob = null
        dropFader()
        if (::player.isInitialized) setMainVolume(1f)
    }

    private fun dropFader() {
        fader?.release()
        fader = null
        faderFor = null
    }

    companion object {
        private const val TICK_MS = 100L

        /** Opens Ambertune with the full player showing (the notification's and lock screen's tap). */
        const val EXTRA_OPEN_PLAYER = "open_player"

        fun openAppIntent(context: Context): PendingIntent = PendingIntent.getActivity(
            context,
            0,
            Intent(context, MainActivity::class.java).putExtra(EXTRA_OPEN_PLAYER, true).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
    }
}
