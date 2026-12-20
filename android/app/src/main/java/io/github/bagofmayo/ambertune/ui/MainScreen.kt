package io.github.bagofmayo.ambertune.ui

import android.content.Context
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import java.time.LocalDate
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Snackbar
import androidx.compose.material3.SnackbarDuration
import androidx.compose.material3.SnackbarResult
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import kotlinx.coroutines.launch
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.LibraryIndex
import io.github.bagofmayo.ambertune.library.LibraryPackage
import io.github.bagofmayo.ambertune.library.PlayStats
import io.github.bagofmayo.ambertune.library.PictureKind
import io.github.bagofmayo.ambertune.library.SmartPlaylists
import io.github.bagofmayo.ambertune.library.SmartRules
import androidx.activity.result.PickVisualMediaRequest
import io.github.bagofmayo.ambertune.library.StatsPeriod
import io.github.bagofmayo.ambertune.playback.SleepTimer
import io.github.bagofmayo.ambertune.library.RestoreOptions
import io.github.bagofmayo.ambertune.library.RestoreResult
import io.github.bagofmayo.ambertune.library.LibraryViewModel
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.SongSort
import io.github.bagofmayo.ambertune.library.lookup.MusicBrainzClient
import io.github.bagofmayo.ambertune.library.tags.SongFiles
import io.github.bagofmayo.ambertune.playback.LevelPreview
import io.github.bagofmayo.ambertune.playback.PhoneVolume
import io.github.bagofmayo.ambertune.playback.PlaybackSettingsStore
import io.github.bagofmayo.ambertune.playback.SongSounds
import io.github.bagofmayo.ambertune.playback.PlayerViewModel
import io.github.bagofmayo.ambertune.playback.SilenceLevel
import kotlinx.coroutines.delay

/** The tabs along the bottom. */
enum class Tab(val title: Int, val icon: Int) {
    Songs(R.string.songs, R.drawable.ic_music_note),
    Albums(R.string.albums, R.drawable.ic_album),
    Artists(R.string.artists, R.drawable.ic_person),
    Playlists(R.string.playlists, R.drawable.ic_library_music),
    More(R.string.more, R.drawable.ic_more_horiz),
}

/** The pages opened above the tabs, written as text so they're kept when the phone turns. */
object Pages {
    private const val SEP = "\u0000"
    const val LIKED = "liked"
    const val RECENT = "recent"
    const val MOST_PLAYED = "most played"
    const val STATS = "stats"
    const val GENRES = "genres"
    const val YEARS = "years"
    const val DUPLICATES = "duplicates"
    const val HIDDEN = "hidden"
    const val TIDY = "tidy"

    fun album(key: String) = "album$SEP$key"
    fun artist(key: String) = "artist$SEP$key"
    fun playlist(id: Long) = "playlist$SEP$id"
    fun tag(key: String) = "tag$SEP$key"
    fun song(uri: String) = "song$SEP$uri"

    fun kind(page: String) = page.substringBefore(SEP)
    fun value(page: String) = page.substringAfter(SEP, "")
}

/**
 * The library with the player: the tabs (Songs, Albums, Artists, Playlists) with the mini player above them, pages
 * opened from them (an album, an artist, a playlist…) on top, and above all the full player, the queue, Settings and
 * the equalizer when opened. Back closes the top one, then goes back a page, then back to Songs.
 */
@Composable
fun MainScreen(
    library: LibraryViewModel,
    player: PlayerViewModel,
    openPlayerRequests: Int,
    chooseFolder: () -> Unit,
    pairing: io.github.bagofmayo.ambertune.pairing.PairingViewModel? = null,
) {
    val context = LocalContext.current
    val state by library.state.collectAsStateWithLifecycle()
    val view by library.view.collectAsStateWithLifecycle()
    val shown by library.shownSongs.collectAsStateWithLifecycle()
    val index by library.index.collectAsStateWithLifecycle()
    val likes by library.likes.collectAsStateWithLifecycle()
    val playlists by library.playlists.collectAsStateWithLifecycle()
    val plays by library.plays.collectAsStateWithLifecycle()
    val playCounts by library.playCounts.collectAsStateWithLifecycle()
    val albumLikes by library.albumLikes.collectAsStateWithLifecycle()
    val playerState by player.state.collectAsStateWithLifecycle()
    val store = remember { PlaybackSettingsStore(context.applicationContext) }
    val prefs by remember { store.changes() }.collectAsStateWithLifecycle(store.read())
    val browsePrefs = remember { context.getSharedPreferences("browse", Context.MODE_PRIVATE) }

    var playerOpen by rememberSaveable { mutableStateOf(false) }
    var queueOpen by rememberSaveable { mutableStateOf(false) }
    var settingsOpen by rememberSaveable { mutableStateOf(false) }
    // Pairing with a PC (Settings › Your PC); the PCs are checked each time Settings opens.
    var pairOpen by rememberSaveable { mutableStateOf(false) }
    // The send window: the PC's id and which way ("to" the PC or "from" it).
    var transferPcId by rememberSaveable { mutableStateOf<String?>(null) }
    var transferToPc by rememberSaveable { mutableStateOf(true) }
    val transferState by library.transfer.collectAsStateWithLifecycle()
    val pcs by (pairing?.pcs ?: remember { kotlinx.coroutines.flow.MutableStateFlow(emptyList()) }).collectAsStateWithLifecycle()
    val pcStatus by (pairing?.status ?: remember { kotlinx.coroutines.flow.MutableStateFlow(emptyMap()) }).collectAsStateWithLifecycle()
    // Android 17 asks before an app reaches devices on the home network: asked the first time it's needed.
    var afterLocalNetwork by remember { mutableStateOf<(() -> Unit)?>(null) }
    val askLocalNetwork = androidx.activity.compose.rememberLauncherForActivityResult(androidx.activity.result.contract.ActivityResultContracts.RequestPermission()) {
        afterLocalNetwork?.invoke() // refused: it tries anyway, and says it can't reach the PC
        afterLocalNetwork = null
    }
    fun withLocalNetwork(action: () -> Unit) {
        if (android.os.Build.VERSION.SDK_INT < 37 ||
            context.checkSelfPermission("android.permission.ACCESS_LOCAL_NETWORK") == android.content.pm.PackageManager.PERMISSION_GRANTED
        ) {
            action()
        } else {
            afterLocalNetwork = action
            askLocalNetwork.launch("android.permission.ACCESS_LOCAL_NETWORK")
        }
    }
    LaunchedEffect(settingsOpen) {
        // Checked when Settings opens, once the permission is there (it isn't asked for just by opening Settings).
        if (settingsOpen && (android.os.Build.VERSION.SDK_INT < 37 ||
                context.checkSelfPermission("android.permission.ACCESS_LOCAL_NETWORK") == android.content.pm.PackageManager.PERMISSION_GRANTED)
        ) {
            pairing?.checkAll()
        }
    }
    var equalizerOpen by rememberSaveable { mutableStateOf(false) }
    var sleepOpen by rememberSaveable { mutableStateOf(false) }
    val sleepPlan by SleepTimer.plan.collectAsStateWithLifecycle()
    val shortListens by library.shortListens.collectAsStateWithLifecycle()
    var statsPeriod by rememberSaveable { mutableStateOf(StatsPeriod.Month) }
    var statsByTime by rememberSaveable { mutableStateOf(false) }
    var tab by rememberSaveable { mutableStateOf(Tab.Songs) }
    var stack by rememberSaveable { mutableStateOf(ArrayList<String>()) }
    // The page changed because another tab was picked: it shows at once (not sliding in over the tab's list).
    val pageByTab = remember { booleanArrayOf(false) }
    // Each tab keeps the pages opened on it (a playlist stays open when you come back to Playlists).
    var tabStacks by rememberSaveable { mutableStateOf(HashMap<String, ArrayList<String>>()) }
    // A playlist's + button: songs are picked in the Songs tab (ticked ones in [picked]), then added in one go.
    var pickingFor by rememberSaveable { mutableStateOf<Long?>(null) }
    var picked by remember { mutableStateOf<List<String>>(emptyList()) }
    // The tab you're on, tapped again: its start (no search, at the top, its pages closed). Counting up makes the
    // tab's own remembered things (its search, where its list was) new.
    var tabResets by remember { androidx.compose.runtime.mutableIntStateOf(0) }
    // The Songs tab's list is filtered in the background: after a reset it stays at the top until the whole list is in.
    var songsToTop by remember { mutableStateOf(false) }
    fun switchTab(to: Tab) {
        if (to != Tab.Songs) {
            pickingFor = null // (picking songs for a playlist ends when you leave the Songs tab)
            picked = emptyList()
        }
        if (to == tab) {
            pageByTab[0] = false
            stack = ArrayList() // the tab you're on, tapped again: back to its start
            if (to == Tab.Songs) {
                library.search("")
                songsToTop = true
            }
            tabResets++
            return
        }
        tabStacks = HashMap(tabStacks).apply { put(tab.name, stack) }
        tab = to
        pageByTab[0] = true
        stack = tabStacks[to.name] ?: ArrayList()
    }
    var albumSort by remember { mutableStateOf(enumOr(browsePrefs.getString("album sort", null), AlbumSort.Title)) }
    var artistSort by remember { mutableStateOf(enumOr(browsePrefs.getString("artist sort", null), ArtistSort.MostSongs)) }
    // Each order's direction, as the Songs tab's: picking the current order again turns it round; another starts its own way.
    var albumDescending by remember { mutableStateOf(browsePrefs.getBoolean("album descending", albumSort.startsDescending)) }
    var artistDescending by remember { mutableStateOf(browsePrefs.getBoolean("artist descending", artistSort.startsDescending)) }
    var adding by remember { mutableStateOf<List<Song>?>(null) } // songs going to a playlist: the picker is open
    var naming by remember { mutableStateOf<List<Song>?>(null) } // a new playlist (with these songs)
    var editing by remember { mutableStateOf<List<Song>?>(null) } // Edit song info is open for these songs
    var editingLyrics by remember { mutableStateOf(false) } // ... opened from the lyrics page (lyrics unfolded)
    var coverFor by remember { mutableStateOf<List<Song>?>(null) } // songs getting a cover: the photo picker is open
    var lyricsOpen by rememberSaveable { mutableStateOf(false) }
    val renamePattern by library.renamePattern.collectAsStateWithLifecycle()
    val lookupClient = remember {
        val version = runCatching { context.packageManager.getPackageInfo(context.packageName, 0).versionName }.getOrNull() ?: "0"
        MusicBrainzClient(version)
    }
    LaunchedEffect(openPlayerRequests) { if (openPlayerRequests > 0) playerOpen = true } // the notification was tapped
    val hasSong = playerState.current != null

    // Short messages ("Added to Road trip") in the app's own colours, above the mini player. (Android draws its
    // toasts itself, white whatever the app's theme.) A new one replaces the one showing.
    val snackbars = remember { SnackbarHostState() }
    val scope = rememberCoroutineScope()
    // [undo]: the message gets an Undo button that takes the change back (as the PC's Undo toast).
    fun say(text: String, undo: (() -> Unit)? = null) {
        scope.launch {
            snackbars.currentSnackbarData?.dismiss()
            val result = snackbars.showSnackbar(
                text,
                actionLabel = undo?.let { context.getString(R.string.undo) },
                duration = if (undo != null) SnackbarDuration.Long else SnackbarDuration.Short,
            )
            if (result == SnackbarResult.ActionPerformed) undo?.invoke()
        }
    }

    // Settings › Backup and restore: Android's file pickers, the restore window and what happened.
    val fingerprints by library.fingerprints.collectAsStateWithLifecycle()
    val backupWork by library.backupWork.collectAsStateWithLifecycle()
    val pendingRestore by library.pendingRestore.collectAsStateWithLifecycle()
    var backupMessage by rememberSaveable { mutableStateOf<String?>(null) }
    var restoreDone by remember { mutableStateOf<Pair<RestoreResult, RestoreOptions>?>(null) }
    val createBackup = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream")) { target ->
        if (target != null) {
            library.backUp(target) { result ->
                backupMessage = result.fold({ backedUpMessage(context.resources, it) }, { context.getString(R.string.backup_failed) })
            }
        }
    }
    val openBackup = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { source ->
        if (source != null) library.openBackup(source) { result -> result.onFailure { backupMessage = backupProblem(context.resources, it, restoring = false) } }
    }
    val backupActions = remember {
        object : BackupActions {
            override fun backUp() {
                backupMessage = null
                createBackup.launch(LibraryPackage.suggestedFileName(LocalDate.now()))
            }

            override fun restore() {
                backupMessage = null
                openBackup.launch(arrayOf("*/*")) // .ambertune files have no type Android knows
            }
        }
    }
    pendingRestore?.let { pending ->
        RestoreDialog(
            pending,
            onRestore = { options ->
                library.restore(options) { result ->
                    result.onSuccess { restoreDone = it to options }.onFailure { backupMessage = backupProblem(context.resources, it, restoring = true) }
                }
            },
            onDismiss = library::cancelRestore,
        )
    }
    restoreDone?.let { (result, options) -> RestoreDoneDialog(result, options, onDismiss = { restoreDone = null }) }

    val songsByUri = remember(state.songs) { state.songs.associateBy { it.uri } }
    // Smart playlists fill themselves from their rules, and keep up with songs, likes and plays, as on the PC.
    val songStats = remember(plays, shortListens) { SmartPlaylists.statsFrom(plays, shortListens) }
    fun smartSongs(rules: SmartRules): List<Song> = SmartPlaylists.select(rules, state.songs, songStats, likes, System.currentTimeMillis())
    val playlistViews = remember(playlists, songsByUri, songStats, likes) {
        playlists.map { p ->
            val songs: List<Song?> = p.smart?.let(::smartSongs) ?: p.uris.map { songsByUri[it] }
            PlaylistView(p, p.cover.ifEmpty { songs.firstOrNull { it != null && it.cover.isNotEmpty() }?.cover.orEmpty() }, songs)
        }
    }
    // Making or editing a smart playlist: (null: a new one, else the playlist's id).
    var smartEditing by rememberSaveable { mutableStateOf<Long?>(null) }
    var smartEditorOpen by rememberSaveable { mutableStateOf(false) }
    // Your own pictures: Android's photo picker, for the album, artist, genre or year waiting for it.
    var pictureFor by rememberSaveable { mutableStateOf<String?>(null) } // "Kind\u001Fkey"
    val pickPicture = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        val target = pictureFor
        pictureFor = null
        if (uri != null && target != null) {
            val kind = PictureKind.valueOf(target.substringBefore('\u001F'))
            library.setPicture(kind, target.substringAfter('\u001F'), uri)
        }
    }
    // .m3u files: export a playlist, import several.
    var exporting by remember { mutableStateOf<PlaylistView?>(null) }
    val exportM3u = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("audio/x-mpegurl")) { target ->
        val view = exporting
        exporting = null
        if (target != null && view != null) {
            library.exportM3u(view.playlist, view.songs, target) { ok ->
                say(context.getString(if (ok) R.string.exported_m3u else R.string.export_failed, view.playlist.name))
            }
        }
    }
    fun saidAbout(result: LibraryViewModel.SongEditResult?, cover: Boolean = false) {
        val res = context.resources
        say(
            when {
                result == null -> context.getString(R.string.cover_not_picture)
                result.notWritable > 0 && result.saved == 0 -> res.getQuantityString(R.plurals.info_not_saved, result.notWritable, result.notWritable)
                cover -> res.getQuantityString(R.plurals.cover_set_songs, result.saved, result.saved) +
                    if (result.notWritable > 0) " · " + res.getQuantityString(R.plurals.info_not_saved, result.notWritable, result.notWritable) else ""
                else -> res.getQuantityString(R.plurals.info_saved, result.saved, result.saved) +
                    if (result.notWritable > 0) " · " + res.getQuantityString(R.plurals.info_not_saved, result.notWritable, result.notWritable) else ""
            },
            undo = result?.undo?.takeIf { it.isNotEmpty() && !cover }?.let { steps ->
                {
                    library.undoEdits(steps) { back ->
                        val n = back.undo.size
                        say(res.getQuantityString(R.plurals.info_put_back, n, n))
                    }
                }
            },
        )
    }

    // Hide song: gone from every list and the queue at once; Undo (or Hidden songs) brings it back.
    fun hide(songs: List<Song>) {
        if (songs.isEmpty()) return
        val uris = songs.map { it.uri }
        library.setHidden(uris, true)
        player.removeSongs(uris.toSet())
        say(
            if (songs.size == 1) context.getString(R.string.hid_song, songs[0].title) else context.resources.getQuantityString(R.plurals.hid_songs, songs.size, songs.size),
            undo = { library.setHidden(uris, false) },
        )
    }
    fun unhide(uris: List<String>) {
        library.setHidden(uris, false)
        say(context.resources.getQuantityString(R.plurals.brought_back, uris.size, uris.size), undo = { library.setHidden(uris, true) })
    }
    fun like(song: Song, liked: Boolean) {
        library.setLiked(listOf(song.uri), liked)
        say(context.getString(if (liked) R.string.liked_song else R.string.unliked_song, song.title), undo = { library.setLiked(listOf(song.uri), !liked) })
    }

    // Find duplicates: the copies going away (copy → the kept one), while Android's trash asks.
    var trashing by remember { mutableStateOf<List<Pair<Song, Song>>?>(null) }
    fun saidRemoved(result: LibraryViewModel.CopiesRemoved) {
        val res = context.resources
        val parts = listOfNotNull(
            result.removed.size.takeIf { it > 0 }?.let { res.getQuantityString(R.plurals.copies_removed, it, it) },
            result.failed.size.takeIf { it > 0 }?.let { res.getQuantityString(R.plurals.copies_failed, it, it) },
        )
        if (parts.isNotEmpty()) say(parts.joinToString(" · "))
    }
    val trashRequest = rememberLauncherForActivityResult(ActivityResultContracts.StartIntentSenderForResult()) { result ->
        val removals = trashing
        trashing = null
        if (removals != null && result.resultCode == android.app.Activity.RESULT_OK) {
            player.removeSongs(removals.mapTo(HashSet()) { it.first.uri })
            library.copiesRemoved(removals, trashed = true, ::saidRemoved)
        }
    }
    // Organise files: what moved, with Undo putting every file back in its old folder.
    fun saidMoved(result: LibraryViewModel.FilesMoved) {
        val res = context.resources
        val n = result.moved.size
        val failed = result.failed.size.takeIf { it > 0 }?.let { " · " + res.getQuantityString(R.plurals.files_not_moved, it, it) }.orEmpty()
        if (n == 0) {
            if (failed.isNotEmpty()) say(failed.removePrefix(" · "))
            return
        }
        val moved = result.moved
        say(res.getQuantityString(R.plurals.moved_files, n, n) + failed, undo = {
            library.moveFiles(moved.map { (before, after) -> after to before.path.substringBeforeLast('/', "").split('/').filter { it.isNotEmpty() } }) { back ->
                val m = back.moved.size
                say(res.getQuantityString(R.plurals.put_back_files, m, m))
            }
        })
    }
    fun removeCopies(removals: List<Pair<Song, Song>>) {
        val playing = playerState.current?.uri
        removals.firstOrNull { it.first.uri == playing }?.let {
            say(context.getString(R.string.copy_is_playing, it.first.title))
            return
        }
        val request = library.trashRequest(removals.map { it.first })
        if (request != null) {
            trashing = removals
            trashRequest.launch(androidx.activity.result.IntentSenderRequest.Builder(request).build())
        } else {
            player.removeSongs(removals.mapTo(HashSet()) { it.first.uri })
            library.copiesRemoved(removals, trashed = false, ::saidRemoved)
        }
    }
    val pickCover = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        val songs = coverFor
        coverFor = null
        if (uri != null && songs != null) library.setSongCover(songs, uri) { saidAbout(it, cover = true) }
    }
    fun chooseCover(songs: List<Song>) {
        if (songs.isEmpty()) return
        coverFor = songs
        pickCover.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
    }

    val importM3u = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { files ->
        if (files.isNotEmpty()) {
            library.importM3u(files) { result ->
                val text = result.playlists.joinToString("\n") { (name, found, notFound) ->
                    context.getString(R.string.imported_m3u, name, context.resources.getQuantityString(R.plurals.song_count, found, found)) +
                        if (notFound > 0) " · " + context.resources.getQuantityString(R.plurals.not_found_count, notFound, notFound) else ""
                }
                say(if (result.failed > 0 && result.playlists.isEmpty()) context.getString(R.string.import_failed) else text)
            }
        }
    }

    fun open(page: String) {
        playerOpen = false
        queueOpen = false
        settingsOpen = false
        pageByTab[0] = false
        if (stack.lastOrNull() != page) stack = ArrayList(stack + page)
    }
    fun back() {
        pageByTab[0] = false
        stack = ArrayList(stack.dropLast(1))
    }

    val group = object : GroupActions {
        override fun play(songs: List<Song>, start: Int, shuffle: Boolean?) = player.play(songs, start, shuffle)
        override fun playNext(songs: List<Song>) {
            player.playNext(songs)
            say(context.resources.getQuantityString(R.plurals.songs_play_next, songs.size, songs.size))
        }
        override fun addToQueue(songs: List<Song>) {
            player.addToQueue(songs)
            say(context.resources.getQuantityString(R.plurals.songs_added_to_queue, songs.size, songs.size))
        }
        override fun addToPlaylist(songs: List<Song>) {
            if (songs.isNotEmpty()) adding = songs
        }
        override fun changePicture(kind: PictureKind, key: String) {
            pictureFor = kind.name + "\u001F" + key
            pickPicture.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
        }
        override fun removePicture(kind: PictureKind, key: String) = library.setPicture(kind, key, null)
        override fun setAlbumLiked(album: io.github.bagofmayo.ambertune.library.AlbumGroup, liked: Boolean) = library.setAlbumLiked(album.key, liked)
        override fun editInfo(songs: List<Song>) {
            if (songs.isNotEmpty()) editing = songs
        }
        override fun setCover(songs: List<Song>) = chooseCover(songs)
    }
    val menu = object : SongsActions {
        override fun search(query: String) = library.search(query)
        override fun sortBy(sort: SongSort) = library.sortBy(sort)
        override fun rescan() = library.rescan()
        override fun changeFolder() = chooseFolder()
        override fun play(index: Int) = player.play(library.shownSongs.value, index)
        override fun playAll(shuffle: Boolean) = player.play(library.shownSongs.value, 0, shuffle)
        override fun openSettings() {
            settingsOpen = true
        }
        override fun playNext(song: Song) {
            player.playNext(song)
            say(context.getString(R.string.plays_next, song.title))
        }
        override fun addToQueue(song: Song) {
            player.addToQueue(song)
            say(context.getString(R.string.added_to_queue, song.title))
        }
        override fun addToPlaylist(song: Song) {
            adding = listOf(song)
        }
        override fun setLiked(song: Song, liked: Boolean) = like(song, liked)
        override fun hide(song: Song) = hide(listOf(song))
        override fun goToArtist(song: Song) = open(Pages.artist(LibraryIndex.normalize(LibraryIndex.mainArtist(song))))
        override fun goToAlbum(song: Song) {
            index.albumOf(song.uri)?.let { open(Pages.album(it.key)) }
        }
        override fun setCover(song: Song) = chooseCover(listOf(song))
        override fun editInfo(song: Song) {
            editing = listOf(song)
        }
    }
    val glowing = remember(prefs.coverColours, prefs.glowOff) { io.github.bagofmayo.ambertune.playback.GlowPlace.entries.filter(prefs::glows).toSet() }
    val page = PageContext(library.covers, playerState.current?.uri, likes, menu, group, albumLikes, glowing)

    // Back: the overlays first (their handlers come later, so they're asked first), then pages, then the tabs.
    BackHandler(enabled = stack.isEmpty() && tab != Tab.Songs) { switchTab(Tab.Songs) }
    BackHandler(enabled = stack.isNotEmpty()) { back() }
    BackHandler(enabled = queueOpen) { queueOpen = false }
    BackHandler(enabled = lyricsOpen && hasSong) { lyricsOpen = false }
    BackHandler(enabled = playerOpen && hasSong && !queueOpen) { playerOpen = false }
    BackHandler(enabled = settingsOpen && !(playerOpen && hasSong)) { settingsOpen = false }

    val holder = rememberSaveableStateHolder()
    // The tour (as on the PC): once, the first time there are songs to show; again from Settings › Help.
    val tour = remember { Tour() }
    fun startTour(wait: Long = 400) {
        settingsOpen = false
        playerOpen = false
        queueOpen = false
        stack = ArrayList()
        tabStacks = HashMap()
        tab = Tab.Songs
        scope.launch {
            delay(wait) // the Songs tab (and the player, when a queue comes back) has drawn, so its parts can be found
            tour.start(Tour.STEPS)
        }
    }
    LaunchedEffect(state.loaded, state.songs.isNotEmpty(), prefs.tourSeen) {
        if (state.loaded && state.songs.isNotEmpty() && !prefs.tourSeen && !tour.isOpen) {
            store.update { it.copy(tourSeen = true) } // shown once, even when skipped
            startTour(wait = 1500)
        }
    }
    val appMenu = remember(state.folderName, menu) { AppMenuActions(state.folderName.orEmpty(), menu::rescan, menu::changeFolder, menu::openSettings) }
    val accentTitles = io.github.bagofmayo.ambertune.playback.TitlePlace.entries.filter(prefs::accentTitle).toSet()
    CompositionLocalProvider(
        LocalTour provides tour, LocalAppMenu provides appMenu, LocalAccentTitles provides accentTitles,
        LocalPlayingRowGlow provides prefs.glows(io.github.bagofmayo.ambertune.playback.GlowPlace.PlayingSong),
    ) {
    Box(Modifier.fillMaxSize().closeKeyboardOnTouchOutside()) {
        Column(Modifier.fillMaxSize()) {
            Box(Modifier.weight(1f).tourTarget("page")) {
                holder.SaveableStateProvider("tab ${tab.name}") {
                    // (Not the Songs tab: its list comes from the library, and starting it again would show the old list first.)
                    androidx.compose.runtime.key(if (tab == Tab.Songs) 0 else tabResets) {
                    when (tab) {
                        Tab.Songs -> SongsScreen(
                            songs = shown,
                            total = state.songs.size,
                            view = view,
                            scan = state.scan,
                            folderName = state.folderName.orEmpty(),
                            covers = library.covers,
                            playingUri = playerState.current?.uri,
                            actions = menu,
                            likes = likes,
                            navigationBarInset = false,
                            toTop = songsToTop,
                            onAtTop = { songsToTop = false },
                            pick = pickingFor?.let { id -> playlistViews.firstOrNull { it.playlist.id == id } }?.let { target ->
                                val id = target.playlist.id
                                fun stop() {
                                    pickingFor = null
                                    picked = emptyList()
                                    switchTab(Tab.Playlists) // back to the playlist's page
                                }
                                SongPick(
                                    playlistName = target.playlist.name,
                                    alreadyIn = target.playlist.uris.toSet(),
                                    chosen = picked.toSet(),
                                    onToggle = { uri -> picked = if (uri in picked) picked - uri else picked + uri },
                                    onConfirm = {
                                        val uris = picked
                                        val before = library.playlistUris(id)
                                        val name = target.playlist.name
                                        library.addToPlaylist(id, uris) { added ->
                                            say(
                                                context.resources.getQuantityString(R.plurals.added_songs_to_playlist, added, added, name),
                                                undo = if (added > 0 && before != null) {
                                                    {
                                                        library.setPlaylistUris(id, before)
                                                        say(context.getString(R.string.took_out_of_playlist, name))
                                                    }
                                                } else null,
                                            )
                                        }
                                        stop()
                                    },
                                    onCancel = ::stop,
                                )
                            },
                        )
                        Tab.Albums -> AlbumsTab(
                            albums = remember(index, albumSort, albumDescending, playCounts) {
                                BrowseOrder.albums(index.albums, albumSort, playCounts, albumDescending)
                            },
                            covers = library.covers,
                            sort = albumSort,
                            descending = albumDescending,
                            onSort = {
                                albumDescending = if (it == albumSort) !albumDescending else it.startsDescending
                                albumSort = it
                                browsePrefs.edit().putString("album sort", it.name).putBoolean("album descending", albumDescending).apply()
                            },
                            onOpen = { open(Pages.album(it.key)) },
                            actions = group,
                            likedAlbums = albumLikes,
                        )
                        Tab.Artists -> ArtistsTab(
                            artists = remember(index, artistSort, artistDescending, playCounts) {
                                BrowseOrder.artists(index.artists, artistSort, playCounts, artistDescending)
                            },
                            covers = library.covers,
                            sort = artistSort,
                            descending = artistDescending,
                            onSort = {
                                artistDescending = if (it == artistSort) !artistDescending else it.startsDescending
                                artistSort = it
                                browsePrefs.edit().putString("artist sort", it.name).putBoolean("artist descending", artistDescending).apply()
                            },
                            onOpen = { open(Pages.artist(it.key)) },
                            actions = group,
                        )
                        Tab.More -> MoreTab(
                            summary = remember(plays, shortListens, songsByUri, index, likes) {
                                moreSummary(PlayStats.compute(plays, shortListens, null, songsByUri, index), index).copy(
                                    liked = likes.keys.count { it in songsByUri },
                                )
                            }.let { summary ->
                                // With the listening going on now (a song the library has).
                                val live = liveExtra(summary)
                                if (live.uri != null && live.uri in songsByUri) summary.copy(listenedMs = summary.listenedMs + live.ms) else summary
                            },
                            onLiked = { open(Pages.LIKED) },
                            onStats = { open(Pages.STATS) },
                            onGenres = { open(Pages.GENRES) },
                            onYears = { open(Pages.YEARS) },
                            onDuplicates = { open(Pages.DUPLICATES) },
                            onTidy = { open(Pages.TIDY) },
                            onHidden = { open(Pages.HIDDEN) },
                            hiddenCount = state.hidden.size,
                        )
                        Tab.Playlists -> PlaylistsTab(
                            playlists = playlistViews,
                            covers = library.covers,
                            onOpen = { open(Pages.playlist(it.playlist.id)) },
                            onNew = { naming = emptyList() },
                            actions = group,
                            onNewSmart = {
                                smartEditing = null
                                smartEditorOpen = true
                            },
                            onImport = { importM3u.launch(arrayOf("audio/x-mpegurl", "audio/mpegurl", "application/vnd.apple.mpegurl", "application/x-mpegurl", "audio/*", "text/*", "application/octet-stream")) },
                            onMove = library::movePlaylist,
                            // Held in the list: the playlist's own Rename, Edit rules and Delete (with Undo, as on its page).
                            playlistActions = { view ->
                                val id = view.playlist.id
                                object : PlaylistPageActions {
                                    override fun editRules() {
                                        smartEditing = id
                                        smartEditorOpen = true
                                    }
                                    override fun rename(name: String) {
                                        val old = view.playlist.name
                                        if (name.trim() == old) return
                                        library.renamePlaylist(id, name)
                                        say(context.getString(R.string.playlist_renamed, name.trim()), undo = {
                                            library.renamePlaylist(id, old)
                                            say(context.getString(R.string.playlist_name_back, old))
                                        })
                                    }
                                    override fun delete() {
                                        val (gone, order) = library.deletePlaylist(id) ?: return
                                        say(context.getString(R.string.playlist_deleted, gone.name), undo = {
                                            library.bringBackPlaylist(gone, order)
                                            say(context.getString(R.string.playlist_back, gone.name))
                                        })
                                    }
                                }
                            },
                        )
                    }
                    }
                }

                AnimatedContent(
                    targetState = stack.lastOrNull(),
                    transitionSpec = {
                        // (with no size change either: by default the page would grow out of nothing)
                        if (pageByTab[0]) (androidx.compose.animation.EnterTransition.None togetherWith androidx.compose.animation.ExitTransition.None).using(null)
                        else (slideInHorizontally { it / 4 } + fadeIn()) togetherWith fadeOut()
                    },
                    label = "pages",
                ) { current ->
                    if (current != null) {
                        holder.SaveableStateProvider(current) {
                            if (current == Pages.STATS) {
                                val since = remember(statsPeriod, plays, shortListens) { PlayStats.periodStart(statsPeriod, System.currentTimeMillis()) }
                                val stats = remember(plays, shortListens, songsByUri, index, since, statsByTime) {
                                    PlayStats.compute(plays, shortListens, since, songsByUri, index, statsByTime)
                                }
                                // The song playing now: its time played goes up as it plays.
                                val live = liveExtra(stats, since).takeIf { it.uri != null && it.uri in songsByUri } ?: LiveExtra.NONE
                                StatsPage(
                                    stats, statsPeriod, statsByTime,
                                    onPeriod = { statsPeriod = it },
                                    onByTime = { statsByTime = it },
                                    page = page,
                                    onArtist = { artist, name -> open(Pages.artist(artist?.key ?: LibraryIndex.normalize(name))) },
                                    onAlbum = { open(Pages.album(it.key)) },
                                    onClearHistory = library::clearHistory,
                                    onBack = ::back,
                                    live = live,
                                )
                            } else if (current == Pages.HIDDEN) {
                                val rows = remember(state.hidden, state.all) {
                                    val byUri = state.all.associateBy { it.uri }
                                    state.hidden.map { (uri, at) -> HiddenRow(uri, byUri[uri], at) }
                                }
                                HiddenSongsPage(rows, library.covers, onUnhide = ::unhide, onBack = ::back)
                            } else if (current == Pages.DUPLICATES) {
                                val kept by library.keptDuplicates.collectAsStateWithLifecycle()
                                val counts = remember(playlists) {
                                    val c = HashMap<String, Int>()
                                    for (p in playlists) if (!p.isSmart) for (u in p.uris.toSet()) c[u] = (c[u] ?: 0) + 1
                                    c
                                }
                                DuplicatesPage(
                                    actions = object : DuplicateActions {
                                        override suspend fun find() = library.findDuplicates()
                                        override fun play(song: Song) = player.play(listOf(song), 0)
                                        override fun keepAll(group: io.github.bagofmayo.ambertune.library.DuplicateGroup) {
                                            library.keepAllCopies(group)
                                            say(context.getString(R.string.kept_all_copies, group.suggested.title))
                                        }
                                        override fun showKeptAgain() = library.clearKeptDuplicates()
                                        override fun remove(removals: List<Pair<Song, Song>>) = removeCopies(removals)
                                    },
                                    version = Triple(state.songs, kept, likes),
                                    keptCount = kept.size,
                                    likes = likes,
                                    playlistCounts = counts,
                                    hasTrash = android.os.Build.VERSION.SDK_INT >= 30,
                                    onBack = ::back,
                                )
                            } else if (current == Pages.TIDY) {
                                TidyUpPage(
                                    songs = state.songs,
                                    index = index,
                                    covers = library.covers,
                                    folderName = state.folderName.orEmpty(),
                                    actions = object : TidyActions {
                                        override suspend fun planMoves(flatten: Boolean) = library.planMoves(flatten)
                                        override fun fix(fixes: List<io.github.bagofmayo.ambertune.library.CaseFix>) = library.fixCapitals(fixes) { saidAbout(it) }
                                        override fun choosePicture(songs: List<Song>) = chooseCover(songs)
                                        override fun findOnline(songs: List<Song>) {
                                            editing = songs
                                        }
                                        override fun openAlbum(key: String) = open(Pages.album(key))
                                        override fun openSong(song: Song) = open(Pages.song(song.uri))
                                        override fun move(moves: List<io.github.bagofmayo.ambertune.library.FileOrganizer.Move>) {
                                            library.moveFiles(moves.map { it.song to it.folders }) { result -> saidMoved(result) }
                                        }
                                    },
                                    version = state.songs,
                                    onBack = ::back,
                                )
                            } else if (Pages.kind(current) == "song") {
                                val song = songsByUri[Pages.value(current)]
                                if (song == null) {
                                    GoneLater(current, state.loaded, ::back)
                                } else {
                                    val worked = remember(song, index, plays, playCounts, shortListens) { SongPageInfo.of(song, index, plays, playCounts, shortListens) }
                                    // Its time played goes up while it plays.
                                    val live = liveExtra(worked).of(song.uri)
                                    val info = if (live > 0) worked.copy(listenedMs = worked.listenedMs + live) else worked
                                    SongPage(
                                        info, page,
                                        isPlaying = playerState.playing,
                                        onPlayPause = { if (playerState.current?.uri == song.uri) player.playPause() else player.play(listOf(song), 0) },
                                        onBack = ::back,
                                        onAlbum = { open(Pages.album(it.key)) },
                                        onArtist = { open(Pages.artist(LibraryIndex.normalize(info.artistName))) },
                                        progress = player.progress,
                                        onSeek = { fraction ->
                                            if (playerState.current?.uri == song.uri) {
                                                val length = player.progress.value.lengthMs.takeIf { it > 0 } ?: song.durationMs
                                                player.seekTo((length * fraction).toLong())
                                            } else {
                                                // As on the PC: the song from there, then the artist's other songs.
                                                player.playFrom(listOf(song) + info.moreBy, (song.durationMs * fraction).toLong())
                                            }
                                        },
                                    )
                                }
                            } else {
                                PageFor(
                                    current, page, index, likes, plays, playCounts, songsByUri, playlistViews, library, ::back, ::open,
                                    playlistActions = { view ->
                                        object : PlaylistPageActions {
                                            val id = view.playlist.id
                                            override fun setLiked(liked: Boolean) = library.setPlaylistLiked(id, liked)
                                            override fun editRules() {
                                                smartEditing = id
                                                smartEditorOpen = true
                                            }
                                            override fun export() {
                                                exporting = view
                                                exportM3u.launch(view.playlist.name.replace(Regex("[\\\\/:*?\"<>|]"), "_") + ".m3u8")
                                            }
                                            override fun rename(name: String) {
                                                val old = view.playlist.name
                                                if (name.trim() == old) return
                                                library.renamePlaylist(id, name)
                                                say(context.getString(R.string.playlist_renamed, name.trim()), undo = {
                                                    library.renamePlaylist(id, old)
                                                    say(context.getString(R.string.playlist_name_back, old))
                                                })
                                            }
                                            override fun delete() {
                                                back()
                                                val (gone, order) = library.deletePlaylist(id) ?: return
                                                say(context.getString(R.string.playlist_deleted, gone.name), undo = {
                                                    library.bringBackPlaylist(gone, order)
                                                    say(context.getString(R.string.playlist_back, gone.name))
                                                })
                                            }
                                            override fun addSongs() {
                                                picked = emptyList()
                                                pickingFor = id
                                                switchTab(Tab.Songs)
                                            }
                                            override fun remove(position: Int) {
                                                val before = library.playlistUris(id) ?: return
                                                val song = view.songs.getOrNull(position)
                                                library.removeFromPlaylist(id, position)
                                                say(context.getString(R.string.removed_from_playlist, song?.title.orEmpty(), view.playlist.name), undo = {
                                                    library.setPlaylistUris(id, before)
                                                    say(context.getString(R.string.put_back_in_playlist, song?.title.orEmpty(), view.playlist.name))
                                                })
                                            }
                                            override fun move(from: Int, to: Int) = library.movePlaylistSong(id, from, to)
                                            override fun setPicture(picture: android.net.Uri?) = library.setPlaylistPicture(id, picture)
                                        }
                                    },
                                    likedAlbums = index.albums.filter { it.key in albumLikes }.sortedByDescending { albumLikes[it.key] },
                                )
                            }
                        }
                    }
                }

                SnackbarHost(snackbars, Modifier.align(Alignment.BottomCenter).padding(horizontal = 12.dp, vertical = 8.dp)) { data ->
                    Snackbar(
                        data,
                        shape = RoundedCornerShape(12.dp),
                        containerColor = MaterialTheme.colorScheme.surfaceContainerHighest,
                        contentColor = MaterialTheme.colorScheme.onSurface,
                    )
                }
            }
            if (hasSong) {
                val progress by player.progress.collectAsStateWithLifecycle()
                Box(Modifier.tourTarget("player")) {
                    MiniPlayer(playerState, progress, library.covers, prefs.glows(io.github.bagofmayo.ambertune.playback.GlowPlace.MiniPlayer), player, onOpen = { playerOpen = true }, insetNavigationBar = false,
                        onQueue = { queueOpen = true })
                }
            }
            NavigationBar(modifier = Modifier.testTag("tabs").tourTarget("tabs")) {
                for (t in Tab.entries) {
                    NavigationBarItem(
                        modifier = Modifier.tourTarget("tab ${t.name}"),
                        selected = tab == t,
                        onClick = { switchTab(t) },
                        icon = { Icon(painterResource(t.icon), null, Modifier.size(24.dp)) },
                        label = { Text(stringResource(t.title), style = MaterialTheme.typography.labelMedium) },
                    )
                }
            }
        }

        AnimatedVisibility(
            visible = settingsOpen,
            enter = slideInHorizontally { it } + fadeIn(),
            exit = slideOutHorizontally { it } + fadeOut(),
        ) {
            val volume by produceState(PhoneVolumeNow(PhoneVolume.turnedDownDb(context), PhoneVolume.isOff(context))) {
                while (true) {
                    delay(1000) // the volume buttons may have been pressed
                    value = PhoneVolumeNow(PhoneVolume.turnedDownDb(context), PhoneVolume.isOff(context))
                }
            }
            SettingsScreen(
                prefs = prefs,
                volume = volume,
                onChange = store::write,
                onPreview = { level ->
                    val phoneDb = PhoneVolume.turnedDownDb(context)
                    LevelPreview.play(SilenceLevel.previewPeak(level, prefs.silenceFollowsVolume, 1f, phoneDb))
                },
                onBack = { settingsOpen = false },
                backup = BackupSectionState(fingerprints, backupWork, backupMessage, hasFolder = state.folderName != null),
                backupActions = backupActions,
                renamePattern = renamePattern,
                onRenamePattern = library::setRenamePattern,
                phoneAccent = if (android.os.Build.VERSION.SDK_INT >= 31) androidx.compose.ui.graphics.Color(context.getColor(android.R.color.system_accent1_500)) else null,
                pairing = pairing?.let { model ->
                    remember(model) {
                        object : PairingActions {
                            override fun pairWith() {
                                model.resetPairing()
                                pairOpen = true
                            }

                            override fun check(pc: io.github.bagofmayo.ambertune.pairing.PairedPc) = withLocalNetwork { model.check(pc) }

                            override fun forget(pc: io.github.bagofmayo.ambertune.pairing.PairedPc) = model.forget(pc)

                            override fun transfer(pc: io.github.bagofmayo.ambertune.pairing.PairedPc, toPc: Boolean) {
                                if (transferState?.end == null && transferState != null) return // one at a time
                                library.closeTransfer()
                                transferToPc = toPc
                                transferPcId = pc.id
                            }
                        }
                    }
                },
                pcs = pcs,
                pcStatus = pcStatus,
                help = object : HelpActions {
                    override fun tour() = startTour()
                    override fun reportProblem() =
                        openPage(io.github.bagofmayo.ambertune.ReportLinks.newProblem(io.github.bagofmayo.ambertune.AppLog.details(context)))
                    override fun sendFeedback() = openPage(io.github.bagofmayo.ambertune.ReportLinks.FEEDBACK)
                    /** Opens a GitHub page in the browser. */
                    fun openPage(url: String) {
                        try {
                            context.startActivity(android.content.Intent(android.content.Intent.ACTION_VIEW, android.net.Uri.parse(url)).addFlags(android.content.Intent.FLAG_ACTIVITY_NEW_TASK))
                        } catch (e: android.content.ActivityNotFoundException) {
                            io.github.bagofmayo.ambertune.AppLog.warn("No browser to open $url", e)
                            say(context.getString(R.string.no_browser))
                        }
                    }
                    override fun copyDetails() {
                        val clipboard = context.getSystemService(android.content.ClipboardManager::class.java)
                        clipboard.setPrimaryClip(android.content.ClipData.newPlainText("Ambertune problem details", io.github.bagofmayo.ambertune.AppLog.details(context)))
                        say(context.getString(R.string.problem_details_copied))
                    }
                    override fun shareLog() {
                        val file = io.github.bagofmayo.ambertune.AppLog.logFile?.takeIf { it.isFile }
                        if (file == null) {
                            say(context.getString(R.string.log_empty))
                            return
                        }
                        val uri = androidx.core.content.FileProvider.getUriForFile(context, context.packageName + ".files", file)
                        val send = android.content.Intent(android.content.Intent.ACTION_SEND)
                            .setType("text/plain")
                            .putExtra(android.content.Intent.EXTRA_STREAM, uri)
                            .putExtra(android.content.Intent.EXTRA_SUBJECT, "Ambertune log")
                            .addFlags(android.content.Intent.FLAG_GRANT_READ_URI_PERMISSION)
                        context.startActivity(android.content.Intent.createChooser(send, context.getString(R.string.share_log)))
                    }
                },
            )
        }

        AnimatedVisibility(
            visible = playerOpen && hasSong,
            enter = slideInVertically { it } + fadeIn(),
            exit = slideOutVertically { it } + fadeOut(),
        ) {
            val progress by player.progress.collectAsStateWithLifecycle()
            val currentUri = playerState.current?.uri
            FullPlayer(
                state = playerState,
                progress = progress,
                covers = library.covers,
                glowOn = prefs.glows(io.github.bagofmayo.ambertune.playback.GlowPlace.FullPlayer),
                equalizerOn = prefs.sound.equalizerOn || prefs.sound.mono,
                actions = player,
                onClose = { playerOpen = false },
                onQueue = { queueOpen = true },
                onEqualizer = { equalizerOpen = true },
                liked = currentUri?.let { it in likes },
                onLike = { currentUri?.let { library.setLiked(listOf(it), it !in likes) } },
                onAlbum = { currentUri?.let(songsByUri::get)?.let(menu::goToAlbum) },
                onArtist = { currentUri?.let(songsByUri::get)?.let(menu::goToArtist) },
                onSong = { currentUri?.let { open(Pages.song(it)) } },
                sleepPlan = sleepPlan,
                onSleepTimer = { sleepOpen = true },
                rating = currentUri?.let(songsByUri::get)?.takeIf { SongFiles.canWrite(it.path.substringAfterLast('/')) }?.rating,
                onRate = { stars -> currentUri?.let(songsByUri::get)?.let { song -> library.setRating(song, stars) } },
                onLyrics = { lyricsOpen = true },
                onEditInfo = { currentUri?.let(songsByUri::get)?.let { editing = listOf(it) } },
            )
        }

        AnimatedVisibility(
            visible = lyricsOpen && hasSong,
            enter = slideInVertically { it } + fadeIn(),
            exit = slideOutVertically { it } + fadeOut(),
        ) {
            val progress by player.progress.collectAsStateWithLifecycle()
            val song = playerState.current?.uri?.let(songsByUri::get)
            if (song != null) {
                LyricsPage(
                    song = song,
                    library = library,
                    positionMs = progress.positionMs,
                    onSeek = player::seekTo,
                    onEdit = {
                        editingLyrics = true
                        editing = listOf(song)
                    },
                    onBack = { lyricsOpen = false },
                    version = song,
                )
            }
        }

        AnimatedVisibility(
            visible = queueOpen,
            enter = slideInHorizontally { it } + fadeIn(),
            exit = slideOutHorizontally { it } + fadeOut(),
        ) {
            Box(Modifier.fillMaxSize()) {
                QueueScreen(playerState, library.covers, player, onBack = { queueOpen = false }, onClear = {
                    player.clearQueue()?.let { undo -> say(context.getString(R.string.queue_cleared), undo) }
                })
                // Messages (Clear queue's Undo) over the queue too: the main one is under it.
                SnackbarHost(snackbars, Modifier.align(Alignment.BottomCenter).navigationBarsPadding().padding(horizontal = 12.dp, vertical = 8.dp)) { data ->
                    Snackbar(
                        data,
                        shape = RoundedCornerShape(12.dp),
                        containerColor = MaterialTheme.colorScheme.surfaceContainerHighest,
                        contentColor = MaterialTheme.colorScheme.onSurface,
                    )
                }
            }
        }

        if (pairOpen && pairing != null) {
            val pairState by pairing.pairing.collectAsStateWithLifecycle()
            PairDialog(pairState, onPair = { target -> withLocalNetwork { pairing.pair(target) } }, onDismiss = {
                pairOpen = false
                pairing.resetPairing()
            })
        }

        val transferPc = pcs.firstOrNull { it.id == transferPcId }
        if (pairing != null && (transferPc != null || transferState != null)) {
            val ongoing = transferState
            TransferDialog(
                pcName = transferPc?.name ?: ongoing?.pcName.orEmpty(),
                toPc = ongoing?.toPc ?: transferToPc,
                initial = remember { library.transferOptions },
                state = ongoing,
                onStart = { options -> transferPc?.let { pc -> withLocalNetwork { library.startTransfer(pc, pairing.client, transferToPc, options) } } },
                onStop = library::cancelTransfer,
                onClose = {
                    library.closeTransfer()
                    transferPcId = null
                },
            )
        }

        TourOverlay(tour) { store.update { it.copy(tourSeen = true) } }
    }
    } // the tour

    if (sleepOpen) SleepTimerSheet(sleepPlan, onDismiss = { sleepOpen = false })

    if (smartEditorOpen) {
        val editing = smartEditing?.let { id -> playlists.firstOrNull { it.id == id } }
        SmartPlaylistEditor(
            initialName = if (editing == null) "" else null,
            initial = editing?.smart ?: SmartRules(),
            count = { rules -> smartSongs(rules).size },
            onSave = { name, rules ->
                smartEditorOpen = false
                if (editing != null) library.setPlaylistRules(editing.id, rules)
                else library.createSmartPlaylist(name, rules) { open(Pages.playlist(it)) }
            },
            onDismiss = { smartEditorOpen = false },
        )
    }

    if (equalizerOpen) {
        // The playing song's own settings while it has them (the equalizer's "Only this song"), else the ones for every song.
        val own by SongSounds.own.collectAsStateWithLifecycle()
        val song = playerState.current
        val ownSound = song?.let { own[it.uri] }
        EqualizerSheet(
            ownSound ?: prefs.sound,
            onChange = { sound -> if (song != null && ownSound != null) library.setSongSound(song.uri, sound) else store.write(prefs.copy(sound = sound)) },
            onDismiss = { equalizerOpen = false },
            songTitle = song?.title,
            forThisSong = ownSound != null,
            onForThisSong = { thisSong ->
                if (song != null && thisSong != (ownSound != null)) {
                    if (thisSong) {
                        library.setSongSound(song.uri, prefs.sound) // starts from the settings for every song
                    } else {
                        library.setSongSound(song.uri, null)
                        say(context.getString(R.string.own_sound_removed, song.title))
                    }
                }
            },
        )
    }

    adding?.let { songs ->
        AddToPlaylistSheet(
            playlistViews.filter { !it.playlist.isSmart }, // a smart playlist's songs come from its rules
            library.covers,
            onNew = {
                adding = null
                naming = songs
            },
            onPick = { target ->
                adding = null
                val id = target.playlist.id
                val before = library.playlistUris(id)
                library.addToPlaylist(id, songs.map { it.uri }) { added ->
                    val name = target.playlist.name
                    say(
                        when {
                            added == songs.size -> context.getString(R.string.added_to_playlist, name)
                            added == 0 -> context.getString(R.string.already_in_playlist, name)
                            else -> context.getString(R.string.added_some_to_playlist, added, songs.size, name)
                        },
                        undo = if (added > 0 && before != null) {
                            {
                                library.setPlaylistUris(id, before)
                                say(context.getString(R.string.took_out_of_playlist, name))
                            }
                        } else null,
                    )
                }
            },
            onDismiss = { adding = null },
        )
    }
    editing?.let { songs ->
        // The songs as the library has them now (a song renamed meanwhile is looked up again by its new uri).
        SongInfoHost(
            songs = songs,
            library = library,
            client = lookupClient,
            onSaved = { saidAbout(it) },
            onDismiss = {
                editing = null
                editingLyrics = false
            },
            lyricsOpen = editingLyrics,
        )
    }
    naming?.let { songs ->
        NameDialog(
            R.string.new_playlist,
            "",
            R.string.create,
            onDone = { name ->
                naming = null
                library.createPlaylist(name, songs.map { it.uri }) { id ->
                    if (songs.isEmpty()) open(Pages.playlist(id)) else say(context.getString(R.string.added_to_playlist, name))
                }
            },
            onDismiss = { naming = null },
        )
    }
}

private inline fun <reified T : Enum<T>> enumOr(name: String?, fallback: T): T =
    enumValues<T>().firstOrNull { it.name == name } ?: fallback

/** The page a stack entry stands for; one that's gone (a deleted playlist, an album no longer there) closes itself. */
@Composable
private fun PageFor(
    current: String,
    page: PageContext,
    index: LibraryIndex,
    likes: Map<String, Long>,
    plays: List<io.github.bagofmayo.ambertune.library.Play>,
    playCounts: Map<String, Int>,
    songsByUri: Map<String, Song>,
    playlists: List<PlaylistView>,
    library: LibraryViewModel,
    back: () -> Unit,
    open: (String) -> Unit,
    playlistActions: (PlaylistView) -> PlaylistPageActions,
    likedAlbums: List<io.github.bagofmayo.ambertune.library.AlbumGroup>,
) {
    val value = Pages.value(current)
    when (Pages.kind(current)) {
        Pages.GENRES -> TagListPage(stringResource(R.string.genres), index.genres, page.covers, page.actions, onOpen = { open(Pages.tag(it.key)) }, onBack = back)
        Pages.YEARS -> TagListPage(stringResource(R.string.years), index.years, page.covers, page.actions, onOpen = { open(Pages.tag(it.key)) }, onBack = back)
        "tag" -> {
            val tag = index.tag(value)
            if (tag == null) GoneLater(index, index !== LibraryIndex.EMPTY, back) else TagPage(tag, page, back, onAlbum = { open(Pages.album(it.key)) })
        }
        "album" -> {
            val album = index.album(value)
            if (album == null) GoneLater(index, index !== LibraryIndex.EMPTY, back) else AlbumPage(album, page, back, onArtist = { open(Pages.artist(LibraryIndex.normalize(it))) })
        }
        "artist" -> {
            val artist = index.artist(value)
            if (artist == null) GoneLater(index, index !== LibraryIndex.EMPTY, back) else ArtistPage(artist, page, back, onAlbum = { open(Pages.album(it.key)) })
        }
        "playlist" -> {
            val view = playlists.firstOrNull { it.playlist.id.toString() == value }
            if (view == null) {
                val read by library.playlistsRead.collectAsStateWithLifecycle()
                GoneLater(playlists, read, back)
            } else {
                PlaylistPage(view, page, playlistActions(view), back)
            }
        }
        Pages.LIKED -> {
            val rows = remember(likes, songsByUri) {
                likes.entries.sortedByDescending { it.value }.mapNotNull { songsByUri[it.key] }
            }
            // As the PC's Liked tab: liked playlists and albums as one row of tiles, then the liked songs.
            val likedPlaylists = playlists.filter { it.playlist.liked != null }.sortedByDescending { it.playlist.liked }
            SongListPage(
                stringResource(R.string.liked),
                R.drawable.ic_favorite,
                pluralStringResource(R.plurals.song_count, rows.size, rows.size) + if (rows.isEmpty()) "" else " · " + formatTotal(rows.sumOf { it.durationMs }),
                rows.map { ListedSong(it, io.github.bagofmayo.ambertune.library.formatLength(it.durationMs)) },
                stringResource(R.string.liked_empty),
                page,
                back,
                extra = if (likedPlaylists.isEmpty() && likedAlbums.isEmpty()) null else ({ search ->
                    likedRow(
                        likedPlaylists.filter { search.matches(it.playlist.name) }, likedAlbums.filter { search.matches(it.title, it.artist) }, page,
                        onPlaylist = { open(Pages.playlist(it.playlist.id)) }, onAlbum = { open(Pages.album(it.key)) },
                    )
                    if (rows.any { search.matches(it.title, it.artist, it.album) }) item(key = "liked songs title") { SectionTitle(stringResource(R.string.liked_songs)) }
                }),
                searchLabel = R.string.search_liked,
                extraMatches = { search -> likedPlaylists.any { search.matches(it.playlist.name) } || likedAlbums.any { search.matches(it.title, it.artist) } },
            )
        }
        Pages.RECENT -> {
            val recent = remember(plays, songsByUri) {
                plays.asReversed().asSequence().mapNotNull { p -> songsByUri[p.uri]?.let { it to p.played } }.take(300).toList()
            }
            SongListPage(
                stringResource(R.string.recently_played),
                R.drawable.ic_history,
                pluralStringResource(R.plurals.play_count, recent.size, recent.size),
                recent.map { (song, played) -> ListedSong(song, playedLabel(played)) },
                stringResource(R.string.recent_empty),
                page,
                back,
            )
        }
        Pages.MOST_PLAYED -> {
            val lastPlayed = remember(plays) { plays.associate { it.uri to it.played } }
            val top = remember(playCounts, songsByUri) {
                playCounts.entries.filter { it.key in songsByUri }
                    .sortedWith(compareByDescending<Map.Entry<String, Int>> { it.value }.thenByDescending { lastPlayed[it.key] ?: 0 })
                    .take(100)
                    .map { songsByUri.getValue(it.key) to it.value }
            }
            SongListPage(
                stringResource(R.string.most_played),
                R.drawable.ic_trending_up,
                pluralStringResource(R.plurals.song_count, top.size, top.size),
                top.map { (song, count) -> ListedSong(song, pluralStringResource(R.plurals.play_count, count, count)) },
                stringResource(R.string.recent_empty),
                page,
                back,
            )
        }
        else -> GoneLater(current, true, back)
    }
}

// A page whose album, artist or playlist isn't there (after the library changed): back to the one under it. Not
// before the library is [ready] (the app was reopened on this page and is still reading it).
@Composable
private fun GoneLater(key: Any, ready: Boolean, back: () -> Unit) {
    LaunchedEffect(key, ready) { if (ready) back() }
}
