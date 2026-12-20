package io.github.bagofmayo.ambertune.library

import android.app.Application
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.MediaStore
import io.github.bagofmayo.ambertune.AppLog
import io.github.bagofmayo.ambertune.playback.SongSounds
import io.github.bagofmayo.ambertune.playback.SoundSettings
import androidx.core.content.edit
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import io.github.bagofmayo.ambertune.library.tags.FileTags
import io.github.bagofmayo.ambertune.library.tags.SongLyrics
import io.github.bagofmayo.ambertune.library.tags.TagChanges
import kotlinx.coroutines.sync.withLock
import java.io.File
import java.io.IOException
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter

/** Where a look through the music folder stands. */
sealed interface ScanStatus {
    data object Idle : ScanStatus

    /** Listing the folder's files. */
    data object Looking : ScanStatus

    /** Reading the tags of new and changed files. */
    data class Reading(val done: Int, val total: Int) : ScanStatus

    /** The folder can't be opened: moved, deleted, on a removed memory card, or its access was taken back. */
    data object FolderMissing : ScanStatus
}

/** Everything the library screens show. */
data class LibraryState(
    /** False until the library database has been read. */
    val loaded: Boolean = false,
    /** The music folder's name, e.g. "Music", or null before one is chosen. */
    val folderName: String? = null,
    /** The songs the screens show: every song in the folder but the hidden ones. */
    val songs: List<Song> = emptyList(),
    val scan: ScanStatus = ScanStatus.Idle,
    /** Every song in the folder, hidden ones too. */
    val all: List<Song> = songs,
    /** The hidden songs' addresses, with when each was hidden (Hide song, as on the PC). */
    val hidden: Map<String, Long> = emptyMap(),
) {
    /** The same with other songs or hidden marks ([songs] worked out once here, so a progress update keeps the list). */
    fun withSongs(all: List<Song>, hidden: Map<String, Long> = this.hidden) =
        copy(all = all, hidden = hidden, songs = if (hidden.isEmpty()) all else all.filter { it.uri !in hidden })

    /** The hidden songs whose files are in the folder. */
    val hiddenSongs: List<Song> get() = if (hidden.isEmpty()) emptyList() else all.filter { it.uri in hidden }
}

/** What Settings' Backup and restore is busy with, if anything. */
sealed interface BackupWork {
    data object BackingUp : BackupWork

    data object Reading : BackupWork

    /** Working out the fingerprints still missing, to find moved songs by their sound. */
    data class Fingerprinting(val done: Int, val total: Int) : BackupWork

    data object Restoring : BackupWork
}

/** A send with a paired PC (Settings › Your PC): which way, how it's going, and how it ended. */
data class TransferState(
    val pcName: String,
    val toPc: Boolean,
    val progress: io.github.bagofmayo.ambertune.pairing.TransferProgress? = io.github.bagofmayo.ambertune.pairing.TransferProgress.Connecting,
    val end: TransferEnd? = null,
)

/** How a send ended. */
sealed interface TransferEnd {
    /** What came over (for a send to the PC: what the PC added). */
    data class Done(
        val songs: Int,
        val playlists: Int,
        val likedSongs: Int,
        val likedAlbums: Int,
        val plays: Int,
        val pictures: Int,
        /** The library as it was was kept first (a "make it the same" send). */
        val keptBefore: Boolean,
    ) : TransferEnd

    data class Stopped(val outcome: io.github.bagofmayo.ambertune.pairing.TransferOutcome) : TransferEnd

    /** The songs or the library couldn't be added here. */
    data object Failed : TransferEnd

    data object NoFolder : TransferEnd
}

/** A backup file the user picked, read up to its manifest, waiting for the user to choose what to restore. */
data class PendingRestore(val name: String, val manifest: PackageManifest)

/** How the Songs list is shown. */
data class SongsView(val query: String = "", val sort: SongSort = SongSort.Title, val descending: Boolean = false)

/** The library: the chosen music folder, its songs, and keeping them up to date. Lives as long as the app's window. */
class LibraryViewModel(application: Application) : AndroidViewModel(application) {
    private val context: Context get() = getApplication()
    private val prefs = application.getSharedPreferences("library", Context.MODE_PRIVATE)
    private val database = LibraryDatabase(application)
    val covers = CoverStore(File(application.filesDir, "covers"))

    private val _state = MutableStateFlow(LibraryState())
    val state: StateFlow<LibraryState> = _state.asStateFlow()

    private val _view = MutableStateFlow(
        SongsView(
            sort = prefs.getString(KEY_SORT, null)?.let { runCatching { SongSort.valueOf(it) }.getOrNull() } ?: SongSort.Title,
            descending = prefs.getBoolean(KEY_DESCENDING, false),
        ),
    )
    val view: StateFlow<SongsView> = _view.asStateFlow()

    /** The songs as the list shows them: searched and sorted (worked out away from the screen's thread). */
    val shownSongs: StateFlow<List<Song>> = combine(
        _state.map { it.songs }.distinctUntilChanged { a, b -> a === b }, // not again for every progress step
        _view,
    ) { songs, view ->
        val terms = TextSearch.terms(view.query)
        SongOrder.sorted(songs.filter { TextSearch.matches(it, terms) }, view.sort, view.descending)
    }
        .flowOn(Dispatchers.Default)
        .stateIn(viewModelScope, SharingStarted.Eagerly, emptyList())

    private val _pictures = MutableStateFlow<List<OwnPicture>>(emptyList())

    /** The pictures you gave albums, artists, genres and years (on the phone, or from the PC in a backup). */
    val pictures: StateFlow<List<OwnPicture>> = _pictures.asStateFlow()

    /** The songs as albums and artists (with their own pictures), worked out again when the songs or pictures change. */
    val index: StateFlow<LibraryIndex> = combine(_state.map { it.songs }.distinctUntilChanged { a, b -> a === b }, _pictures) { songs, pictures ->
        LibraryIndex.build(songs).applyPictures(pictures)
    }
        .flowOn(Dispatchers.Default)
        .stateIn(viewModelScope, SharingStarted.Eagerly, LibraryIndex.EMPTY)

    private val _likes = MutableStateFlow<Map<String, Long>>(emptyMap())

    /** The liked songs' addresses, with when each was liked. */
    val likes: StateFlow<Map<String, Long>> = _likes.asStateFlow()

    private val _albumLikes = MutableStateFlow<Map<String, Long>>(emptyMap())

    /** The liked albums' keys, with when each was liked. */
    val albumLikes: StateFlow<Map<String, Long>> = _albumLikes.asStateFlow()

    private val _playlists = MutableStateFlow<List<Playlist>>(emptyList())

    /** The playlists as the screens show them: hidden songs left out (their places wait for them, as on the PC). */
    val playlists: StateFlow<List<Playlist>> = combine(_playlists, _state.map { it.hidden }.distinctUntilChanged()) { list, hidden ->
        if (hidden.isEmpty()) list else list.map { p -> if (p.uris.any { it in hidden }) p.copy(uris = p.uris.filter { it !in hidden }) else p }
    }.stateIn(viewModelScope, SharingStarted.Eagerly, emptyList())

    // Where a song shown at [position] (hidden songs left out) is in the playlist's whole list.
    private fun Playlist.wholeIndex(position: Int): Int {
        val hidden = _state.value.hidden
        if (hidden.isEmpty()) return position
        var seen = -1
        uris.forEachIndexed { i, uri -> if (uri !in hidden && ++seen == position) return i }
        return -1
    }

    private val _playlistsRead = MutableStateFlow(false)

    /** Whether the playlists were read from the database (until then, a playlist page waits instead of closing). */
    val playlistsRead: StateFlow<Boolean> = _playlistsRead.asStateFlow()

    private val _plays = MutableStateFlow<List<Play>>(emptyList())

    /** Every counted play, oldest first (the player counts them; see PlaybackService). */
    val plays: StateFlow<List<Play>> = _plays.asStateFlow()

    private val _shortListens = MutableStateFlow<List<ShortListen>>(emptyList())

    /** Listening that didn't become plays, per song and day (counted in time played on the Stats page). */
    val shortListens: StateFlow<List<ShortListen>> = _shortListens.asStateFlow()

    /** How often each song was played, by address. */
    val playCounts: StateFlow<Map<String, Int>> = _plays.map { list -> list.groupingBy { it.uri }.eachCount() }
        .flowOn(Dispatchers.Default)
        .stateIn(viewModelScope, SharingStarted.Eagerly, emptyMap())

    private var scanJob: Job? = null

    private val fingerprinter = Fingerprinter(database, Fingerprinter.contentOpener(application.contentResolver))
    private var fingerprintJob: Job? = null

    /** (songs with a sound fingerprint, all songs): worked out in the background after each look through the folder. */
    val fingerprints: StateFlow<Pair<Int, Int>> = fingerprinter.progress

    private val _backupWork = MutableStateFlow<BackupWork?>(null)
    val backupWork: StateFlow<BackupWork?> = _backupWork.asStateFlow()

    private val _pendingRestore = MutableStateFlow<PendingRestore?>(null)
    val pendingRestore: StateFlow<PendingRestore?> = _pendingRestore.asStateFlow()
    private var pendingReader: OpenedPackage? = null

    init {
        viewModelScope.launch {
            withContext(Dispatchers.IO) {
                _likes.value = database.likes()
                _albumLikes.value = database.albumLikes()
                _pictures.value = database.pictures()
                _playlists.value = database.playlists()
                _keptDuplicates.value = database.keptDuplicates()
                SongSounds.replaceAll(database.songSounds())
            }
            _playlistsRead.value = true
        }
        // A play counted by the player: read them again.
        viewModelScope.launch {
            LibraryEvents.plays.collect {
                withContext(Dispatchers.IO) {
                    _plays.value = database.plays()
                    _shortListens.value = database.shortListens()
                }
            }
        }
        viewModelScope.launch {
            val songs = withContext(Dispatchers.IO) { database.allSongs() }
            val hidden = withContext(Dispatchers.IO) { database.hiddenSongs() }
            _state.update { it.withSongs(songs, hidden).copy(loaded = true, folderName = folderUri()?.let(::folderName)) }
            rescan() // quietly picks up songs added or changed since last time
        }
    }

    /** The user picked a music folder in Android's folder picker. */
    fun chooseFolder(tree: Uri) {
        val resolver = context.contentResolver
        val flags = Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
        try {
            resolver.takePersistableUriPermission(tree, flags) // keeps the access after the phone restarts
        } catch (_: SecurityException) {
            resolver.takePersistableUriPermission(tree, Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        val old = folderUri()
        if (old != null && old != tree) {
            runCatching { resolver.releasePersistableUriPermission(old, flags) }
        }
        val sameFolder = old == tree
        prefs.edit { putString(KEY_FOLDER, tree.toString()) }
        scanJob?.cancel()
        fingerprintJob?.cancel()
        viewModelScope.launch {
            if (!sameFolder) {
                withContext(Dispatchers.IO) { database.clear() }
                _state.update { it.withSongs(emptyList(), emptyMap()) }
            }
            _state.update { it.copy(folderName = folderName(tree)) }
            rescan()
        }
    }

    /** Looks through the music folder again (also done at every start). */
    fun rescan() {
        val tree = folderUri() ?: return
        if (scanJob?.isActive == true) return
        scanJob = viewModelScope.launch {
            _state.update { it.copy(scan = ScanStatus.Looking) }
            val source = SafMusicSource(context.contentResolver, tree)
            val scanner = LibraryScanner(source, AndroidTagReader(context), covers)
            try {
                val result = scanner.scan(_state.value.all) { done, total ->
                    if (total > 0) _state.update { it.copy(scan = ScanStatus.Reading(done, total)) }
                }
                withContext(Dispatchers.IO) {
                    database.update(result.save, result.remove)
                    // (playlists' own pictures stay too)
                    covers.keepOnly(result.songs.mapTo(HashSet()) { it.cover } + _playlists.value.map { it.cover } + _pictures.value.map { it.cover })
                }
                _state.update { it.withSongs(result.songs).copy(scan = ScanStatus.Idle) }
                forgetGone()
                fingerprint()
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                AppLog.warn("Couldn't look through the music folder", e)
                _state.update { it.copy(scan = ScanStatus.FolderMissing) }
            }
        }
    }

    /**
     * After a look through the music folder: what's kept about songs, albums and pictures that left the library is
     * forgotten 30 days after they left (as on the PC), then the app's lists are read again.
     */
    private suspend fun forgetGone() {
        val all = _state.value.all
        val report = withContext(Dispatchers.IO) {
            runCatching { database.forgetGone(LibraryIndex.build(all).keysInUse(), System.currentTimeMillis()) }
                .onFailure { AppLog.warn("Couldn't forget songs that left the library", it) }.getOrNull()
        } ?: return
        if (!report.any) return
        AppLog.info("Forgot ${report.songs.size} songs that left the library, ${report.albumLikes} album likes, ${report.pictures} pictures")
        withContext(Dispatchers.IO) {
            reloadSongData()
            _albumLikes.value = database.albumLikes()
            _pictures.value = database.pictures()
            _keptDuplicates.value = database.keptDuplicates()
            val hidden = database.hiddenSongs()
            _state.update { it.withSongs(it.all, hidden) }
        }
    }

    // Fingerprints the songs that have none yet, in the background (see Fingerprinter).
    private fun fingerprint() {
        if (fingerprintJob?.isActive == true) return
        fingerprintJob = viewModelScope.launch { runCatching { fingerprinter.run() } }
    }

    fun search(query: String) = _view.update { it.copy(query = query) }

    /** Picks how the list is sorted. Picking the same order again turns it round. */
    fun sortBy(sort: SongSort) {
        _view.update {
            if (it.sort == sort) it.copy(descending = !it.descending) else it.copy(sort = sort, descending = sort.startsDescending)
        }
        prefs.edit {
            putString(KEY_SORT, _view.value.sort.name)
            putBoolean(KEY_DESCENDING, _view.value.descending)
        }
    }

    // ---- Liked songs ----

    /** Likes the songs, or takes their likes away. */
    fun setLiked(uris: List<String>, liked: Boolean) {
        val now = System.currentTimeMillis()
        _likes.update { old -> if (liked) old + uris.filter { it !in old }.associateWith { now } else old - uris.toSet() }
        viewModelScope.launch(Dispatchers.IO) { database.setLiked(uris, if (liked) now else null) }
    }

    /** Likes an album (by its key), or takes its like away. */
    fun setAlbumLiked(key: String, liked: Boolean) {
        val now = System.currentTimeMillis()
        _albumLikes.update { if (liked) it + (key to now) else it - key }
        viewModelScope.launch(Dispatchers.IO) { database.setAlbumLiked(key, if (liked) now else null) }
    }

    // ---- Your own pictures ----

    /**
     * Gives an album, artist, genre or year a picture of its own from one the user picked, or (null) takes it away
     * (its songs' covers show again). The songs keep their covers, as on the PC.
     */
    fun setPicture(kind: PictureKind, key: String, picture: Uri?) {
        viewModelScope.launch {
            withContext(Dispatchers.IO) {
                val old = _pictures.value.firstOrNull { it.kind == kind && it.key == key }?.cover
                val name = if (picture == null) null else runCatching { context.contentResolver.openInputStream(picture)?.use { covers.save(it.readBytes()) } }.getOrNull()
                if (picture != null && name.isNullOrEmpty()) return@withContext // not a picture
                database.setPicture(kind, key, name)
                _pictures.value = database.pictures()
                if (old != null && old != name) dropCoverIfUnused(old, -1)
            }
        }
    }

    // ---- Song files: info, covers, star ratings, lyrics ----

    private val editLock = kotlinx.coroutines.sync.Mutex()
    private val _renamePattern = MutableStateFlow(prefs.getString(KEY_RENAME_PATTERN, null) ?: FileNamePattern.DEFAULT)

    /** How "Save and rename file" names files (Settings › Renaming song files). */
    val renamePattern: StateFlow<String> = _renamePattern.asStateFlow()

    fun setRenamePattern(pattern: String) {
        _renamePattern.value = pattern
        prefs.edit { putString(KEY_RENAME_PATTERN, pattern) }
    }

    /** How to take a song's change back: its file now, the changes that undo it, and its old name (when renamed). */
    data class SongUndo(val uri: String, val changes: TagChanges?, val oldName: String?)

    /**
     * What happened when songs were changed: files saved, files that couldn't be changed, files renamed, and how to
     * undo it.
     */
    data class SongEditResult(val saved: Int, val notWritable: Int, val renamed: Int, val undo: List<SongUndo> = emptyList())

    /** The song file's own tags (for the editor), or null when it can't be read. */
    suspend fun fileTags(song: Song): FileTags? = withContext(Dispatchers.IO) { context.readOwnTags(song.uri, song.path.substringAfterLast('/')) }

    /** A song's lyrics: in its file, else in the .lrc file next to it (as on the PC). */
    suspend fun lyrics(song: Song): SongLyrics? = withContext(Dispatchers.IO) {
        fileTags(song)?.lyrics?.let { SongLyrics.parse(it) }?.let { return@withContext it }
        val tree = folderUri() ?: return@withContext null
        val lrc = runCatching { SongFileEditor(context.contentResolver, tree).lrcFileFor(song) }.getOrNull() ?: return@withContext null
        val bytes = runCatching { context.contentResolver.openInputStream(lrc)?.use { it.readBytes() } }.getOrNull() ?: return@withContext null
        val text = try {
            Charsets.UTF_8.newDecoder().decode(java.nio.ByteBuffer.wrap(bytes)).toString().removePrefix("\uFEFF")
        } catch (_: java.nio.charset.CharacterCodingException) {
            String(bytes, charset("windows-1252"))
        }
        SongLyrics.parse(text, song.path.substringBeforeLast('.') + ".lrc")
    }

    /**
     * Writes each song's changes (and [cover], when given) into its file and renames it by the file name pattern when
     * [rename] is on; then reads the files again, so the library shows what they now hold.
     */
    fun editSongs(edits: List<Pair<Song, TagChanges?>>, rename: Boolean = false, cover: ByteArray? = null, done: (SongEditResult) -> Unit = {}) =
        writeSongs(edits.map { (song, changes) -> Triple(song, changes, if (rename) RENAME_BY_PATTERN else null) }, cover, done)

    /** Takes back what [editSongs] did (its [SongEditResult.undo]): the old info, and the old names. */
    fun undoEdits(undo: List<SongUndo>, done: (SongEditResult) -> Unit = {}) {
        val byUri = _state.value.all.associateBy { it.uri }
        writeSongs(undo.mapNotNull { u -> byUri[u.uri]?.let { Triple(it, u.changes, u.oldName) } }, null, done)
    }

    // [name]: null keeps the file's name, RENAME_BY_PATTERN names it by the pattern, else the name (without extension).
    private fun writeSongs(edits: List<Triple<Song, TagChanges?, String?>>, cover: ByteArray?, done: (SongEditResult) -> Unit) {
        val tree = folderUri() ?: return
        viewModelScope.launch {
            val result = editLock.withLock {
                withContext(Dispatchers.IO) {
                    val editor = SongFileEditor(context.contentResolver, tree)
                    val scanner = LibraryScanner(SafMusicSource(context.contentResolver, tree), AndroidTagReader(context), covers)
                    var saved = 0
                    var failed = 0
                    var renamed = 0
                    var moved = false
                    val undo = ArrayList<SongUndo>()
                    for ((song, changes, name) in edits) {
                        try {
                            val before = fileTags(song)
                            val newName = when (name) {
                                null -> null
                                RENAME_BY_PATTERN -> {
                                    val now = before ?: FileTags(song.title, song.artist.takeUnless { it == Song.UNKNOWN_ARTIST }, song.album.takeUnless { it == Song.UNKNOWN_ALBUM }, song.albumArtist.ifBlank { null }, song.track, song.disc, song.year, song.genre.ifBlank { null })
                                    FileNamePattern.apply(_renamePattern.value, changes?.applyTo(now) ?: now)
                                }
                                else -> name
                            }
                            val written = editor.change(song, changes, cover, newName)
                            if (written.uri != song.uri) {
                                database.moveSong(song.uri, written.uri)
                                LibraryEvents.moved(song.uri, written.uri)
                                moved = true
                            }
                            if (written.path != song.path) renamed++
                            val fresh = scanner.readOne(MusicFile(written.uri, written.path, written.size, written.modified), song.copy(uri = written.uri))
                            database.update(listOf(fresh), emptyList())
                            // The sound is the same: its fingerprint stays.
                            if (song.audioHash.isNotEmpty()) database.setAudioHash(LibraryDatabase.FingerprintWork(fresh.uri, fresh.size, fresh.modified), song.audioHash)
                            val stored = fresh.copy(audioHash = song.audioHash)
                            _state.update { state ->
                                val hidden = state.hidden[song.uri]?.let { t -> state.hidden - song.uri + (stored.uri to t) } ?: state.hidden
                                state.withSongs(state.all.map { if (it.uri == song.uri) stored else it }, hidden)
                            }
                            if (changes != null && changes.hasFieldChanges || cover != null) saved++
                            val undoChanges = if (changes != null && changes.hasFieldChanges && before != null) changes.undoing(before) else null
                            val oldName = song.path.substringAfterLast('/').substringBeforeLast('.').takeIf { written.path != song.path }
                            if (undoChanges != null || oldName != null) undo += SongUndo(stored.uri, undoChanges, oldName)
                        } catch (e: kotlinx.coroutines.CancellationException) {
                            throw e
                        } catch (e: Exception) {
                            AppLog.warn("Couldn't change ${song.path}", e)
                            failed++
                        }
                    }
                    if (moved) reloadSongData()
                    SongEditResult(saved, failed, renamed, undo)
                }
            }
            LibraryEvents.changed()
            done(result)
        }
    }

    // Songs got other addresses: what's kept by address is read again.
    private fun reloadSongData() {
        _likes.value = database.likes()
        _plays.value = database.plays()
        _shortListens.value = database.shortListens()
        _playlists.value = database.playlists()
        SongSounds.replaceAll(database.songSounds())
    }

    // ---- Songs' own sound settings (the equalizer's "Only this song") ----

    /** Gives [uri]'s song its own sound settings (null: it plays with the settings for every song again). */
    fun setSongSound(uri: String, sound: SoundSettings?) {
        SongSounds.set(uri, sound)
        viewModelScope.launch(Dispatchers.IO) { database.setSongSound(uri, sound) }
    }

    // ---- Find duplicates (as on the PC) ----

    private val _keptDuplicates = MutableStateFlow<Map<String, Long>>(emptyMap())

    /** The duplicate groups kept whole (they aren't offered again while they stay the same). */
    val keptDuplicates: StateFlow<Map<String, Long>> = _keptDuplicates.asStateFlow()

    /** The songs that are in the library more than once (hidden songs left out), the suggested copy to keep first. */
    suspend fun findDuplicates(): List<DuplicateGroup> {
        val songs = _state.value.songs
        val kept = _keptDuplicates.value.keys
        val likes = _likes.value.keys
        val counts = HashMap<String, Int>()
        for (playlist in _playlists.value) if (!playlist.isSmart) for (uri in playlist.uris.toSet()) counts[uri] = (counts[uri] ?: 0) + 1
        return withContext(Dispatchers.Default) { DuplicateFinder.find(songs, kept, likes, counts) }
    }

    /** "They aren't duplicates, or you want every copy": the group isn't offered again. */
    fun keepAllCopies(group: DuplicateGroup) {
        val now = System.currentTimeMillis()
        _keptDuplicates.update { it + (group.signature to now) }
        viewModelScope.launch(Dispatchers.IO) { database.addKeptDuplicate(group.signature, now) }
    }

    /** Offers every kept group again. */
    fun clearKeptDuplicates() {
        _keptDuplicates.value = emptyMap()
        viewModelScope.launch(Dispatchers.IO) { database.clearKeptDuplicates() }
    }

    /**
     * Android's own trash (Android 11 and later) for these song files: a request to show, so the user can confirm and
     * get the files back from the Files app for 30 days. Null when the phone has no trash for them (then they're deleted).
     */
    fun trashRequest(songs: List<Song>): android.content.IntentSender? {
        if (android.os.Build.VERSION.SDK_INT < 30 || songs.isEmpty()) return null
        val media = songs.map { song ->
            runCatching {
                // Android gives a "file" address; the trash wants the audio one (the same id).
                val file = MediaStore.getMediaUri(context, Uri.parse(song.uri))!!
                android.content.ContentUris.withAppendedId(MediaStore.Audio.Media.getContentUri(file.pathSegments[0]), android.content.ContentUris.parseId(file))
            }
                .onFailure { AppLog.warn("No media address for ${song.path}", it) }.getOrNull()
                ?: return null
        }
        return runCatching { MediaStore.createTrashRequest(context.contentResolver, media, true).intentSender }
            .onFailure { AppLog.warn("No trash request", it) }.getOrNull()
    }

    /** What removing copies did: the copies that went, and the ones that couldn't. */
    data class CopiesRemoved(val removed: List<Song>, val failed: List<Song>)

    /**
     * The extra copies are gone ([trashed]: Android's trash took them; else they're deleted here): what belonged to each
     * (its like, plays, places in playlists) moves to the copy that stays, as on the PC. [removals]: copy → the kept one.
     */
    fun copiesRemoved(removals: List<Pair<Song, Song>>, trashed: Boolean, done: (CopiesRemoved) -> Unit) {
        val tree = folderUri() ?: return
        viewModelScope.launch {
            val result = withContext(Dispatchers.IO) {
                val editor = SongFileEditor(context.contentResolver, tree)
                val removed = ArrayList<Song>()
                val failed = ArrayList<Song>()
                for ((copy, keep) in removals) {
                    if (!trashed) {
                        try {
                            editor.delete(copy)
                        } catch (e: Exception) {
                            AppLog.warn("Couldn't delete ${copy.path}", e)
                            failed += copy
                            continue
                        }
                    }
                    database.mergeSong(copy.uri, keep.uri)
                    removed += copy
                }
                if (removed.isNotEmpty()) reloadSongData()
                CopiesRemoved(removed, failed)
            }
            val gone = result.removed.mapTo(HashSet()) { it.uri }
            _state.update { it.withSongs(it.all.filter { song -> song.uri !in gone }, it.hidden - gone) }
            LibraryEvents.changed()
            done(result)
        }
    }

    // ---- Tidy up (as on the PC) ----

    /** Writes the capitalisation fixes into the files (one set of changes per song), with undo. */
    fun fixCapitals(fixes: List<CaseFix>, done: (SongEditResult) -> Unit) {
        val byUri = _state.value.all.associateBy { it.uri }
        val changes = LinkedHashMap<String, TagChanges>()
        for (fix in fixes) {
            val to = Capitalization.spaced(fix.to)
            for (song in fix.songs) {
                if (byUri[song.uri] !== song) continue // changed since
                val current = changes[song.uri] ?: TagChanges()
                changes[song.uri] = when (fix.field) {
                    CaseField.Artist -> current.copy(artist = to)
                    CaseField.AlbumArtist -> current.copy(albumArtist = to)
                    CaseField.Album -> current.copy(album = to)
                    CaseField.Title -> current.copy(title = to)
                }
            }
        }
        editSongs(changes.map { (uri, c) -> byUri.getValue(uri) to c }, done = done)
    }

    /**
     * Where Organise files would move each song (songs already in place aren't in it). [flatten]: the other way, every
     * song out of its folders, right into the music folder.
     */
    suspend fun planMoves(flatten: Boolean = false): List<FileOrganizer.Move> {
        val songs = _state.value.songs
        val all = _state.value.all
        val index = index.value
        return withContext(Dispatchers.Default) {
            if (flatten) return@withContext FileOrganizer.planFlat(songs, all.map { it.path })
            FileOrganizer.plan(
                songs.map { song ->
                    val album = index.albumOf(song.uri)?.takeIf { !it.isUnknown }
                    Triple(song, album?.artist ?: LibraryIndex.mainArtist(song), album?.title)
                },
                all.map { it.path },
            )
        }
    }

    /** What moving files did: (song before, song after) for each moved one, and the ones that stayed. */
    data class FilesMoved(val moved: List<Pair<Song, Song>>, val failed: List<Song>)

    /**
     * Moves song files to other folders in the music folder ([moves]: song → its new folder's names). Each keeps its
     * likes, plays and places in playlists; its .lrc file goes along; folders left empty are removed (their pictures
     * go with their songs, except into the music folder itself), as on the PC.
     */
    fun moveFiles(moves: List<Pair<Song, List<String>>>, done: (FilesMoved) -> Unit) {
        val tree = folderUri() ?: return
        viewModelScope.launch {
            val result = editLock.withLock {
                withContext(Dispatchers.IO) {
                    val editor = SongFileEditor(context.contentResolver, tree)
                    val scanner = LibraryScanner(SafMusicSource(context.contentResolver, tree), AndroidTagReader(context), covers)
                    val moved = ArrayList<Pair<Song, Song>>()
                    val failed = ArrayList<Song>()
                    for ((song, folders) in moves) {
                        val current = _state.value.all.firstOrNull { it.uri == song.uri } ?: continue
                        try {
                            val written = editor.move(current, folders)
                            database.moveSong(current.uri, written.uri)
                            LibraryEvents.moved(current.uri, written.uri)
                            val fresh = scanner.readOne(MusicFile(written.uri, written.path, written.size, written.modified), current.copy(uri = written.uri))
                                .copy(audioHash = current.audioHash)
                            database.update(listOf(fresh), emptyList())
                            if (current.audioHash.isNotEmpty()) database.setAudioHash(LibraryDatabase.FingerprintWork(fresh.uri, fresh.size, fresh.modified), current.audioHash)
                            _state.update { state ->
                                val hidden = state.hidden[current.uri]?.let { t -> state.hidden - current.uri + (fresh.uri to t) } ?: state.hidden
                                state.withSongs(state.all.map { if (it.uri == current.uri) fresh else it }, hidden)
                            }
                            moved += current to fresh
                        } catch (e: kotlinx.coroutines.CancellationException) {
                            throw e
                        } catch (e: Exception) {
                            AppLog.warn("Couldn't move ${current.path}", e)
                            failed += current
                        }
                    }
                    // Pictures go along when all of a folder's songs went to one new folder; empty folders go.
                    val left = moved.groupBy { it.first.path.substringBeforeLast('/', "") }
                    val picturesTo = left.mapNotNull { (from, pairs) ->
                        val targets = pairs.map { it.second.path.substringBeforeLast('/', "") }.distinct()
                        if (targets.size == 1 && targets[0].isNotEmpty()) from to targets[0].split('/') else null
                    }.toMap()
                    runCatching { editor.tidyFolders(left.keys, picturesTo) }
                    if (moved.isNotEmpty()) reloadSongData()
                    FilesMoved(moved, failed)
                }
            }
            LibraryEvents.changed()
            done(result)
        }
    }

    /** Writes a picture (from the phone's photos) into the songs' files as their cover, prepared as on the PC. */
    fun setSongCover(songs: List<Song>, picture: Uri, done: (SongEditResult?) -> Unit = {}) {
        viewModelScope.launch {
            val prepared = withContext(Dispatchers.IO) {
                runCatching { context.contentResolver.openInputStream(picture)?.use { it.readBytes() }?.let(CoverImages::prepare) }.getOrNull()
            }
            if (prepared == null) {
                done(null) // not a picture
                return@launch
            }
            editSongs(songs.map { it to null }, cover = prepared, done = done)
        }
    }

    /** Gives a song stars (0 takes them away), saved in its file as on the PC. */
    fun setRating(song: Song, stars: Int, done: (SongEditResult) -> Unit = {}) = editSongs(listOf(song to TagChanges(rating = stars.coerceIn(0, 5))), done = done)

    // ---- Hidden songs (as on the PC: the files stay, Ambertune leaves them out everywhere) ----

    /** Hides the songs, or brings them back. */
    fun setHidden(uris: Collection<String>, hidden: Boolean) {
        if (uris.isEmpty()) return
        val now = System.currentTimeMillis()
        val set = uris.toSet()
        _state.update { st ->
            st.withSongs(st.all, if (hidden) st.hidden + (set - st.hidden.keys).associateWith { now } else st.hidden - set)
        }
        viewModelScope.launch {
            withContext(Dispatchers.IO) { database.setHidden(set, if (hidden) now else null) }
            LibraryEvents.changed()
        }
    }

    // ---- Playlists ----

    /** Likes a playlist, or takes its like away. */
    fun setPlaylistLiked(id: Long, liked: Boolean) = changePlaylist { database.setPlaylistLiked(id, if (liked) System.currentTimeMillis() else null) }

    /** Moves a playlist in the Playlists tab's order (your own order, kept in backups as on the PC). */
    fun movePlaylist(from: Int, to: Int) {
        val list = _playlists.value
        if (from == to || from !in list.indices || to !in list.indices) return
        val moved = list.toMutableList().apply { add(to, removeAt(from)) }
        _playlists.value = moved // shown at once
        changePlaylist { database.setPlaylistOrder(moved.map { it.id }) }
    }

    /** Makes a smart playlist; [done] gets its id. */
    fun createSmartPlaylist(name: String, rules: SmartRules, done: (Long) -> Unit = {}) {
        viewModelScope.launch {
            val now = System.currentTimeMillis()
            val id = withContext(Dispatchers.IO) { database.createPlaylist(name.trim(), now, smart = rules) }
            reloadPlaylists()
            done(id)
        }
    }

    fun setPlaylistRules(id: Long, rules: SmartRules) = changePlaylist { database.setPlaylistRules(id, rules) }

    /** Writes a playlist as an .m3u file ([songs]: the songs as the page shows them); [done] gets whether it worked. */
    fun exportM3u(playlist: Playlist, songs: List<Song?>, target: Uri, done: (Boolean) -> Unit) {
        val addresses = addresses()
        viewModelScope.launch {
            val ok = withContext(Dispatchers.IO) {
                runCatching {
                    val uris = if (playlist.isSmart) songs.mapNotNull { it?.uri } else playlist.uris
                    val byUri = _state.value.songs.associateBy { it.uri }
                    val lines = uris.mapNotNull { uri -> val song = byUri[uri]; (song?.path ?: addresses?.pathOf(uri))?.let { it to song } }
                    context.contentResolver.openOutputStream(target, "wt")!!.use { it.write(M3uPlaylist.write(playlist.name, lines).toByteArray(Charsets.UTF_8)) }
                }.isSuccess
            }
            done(ok)
        }
    }

    /** What an .m3u import did: the playlists made (with their songs found and not found), and files that couldn't be read. */
    data class M3uImport(val playlists: List<Triple<String, Int, Int>>, val failed: Int)

    /** Makes a playlist of each .m3u file ("Name (2)" when the name is taken), with the songs found in the library. */
    fun importM3u(files: List<Uri>, done: (M3uImport) -> Unit) {
        viewModelScope.launch {
            val result = withContext(Dispatchers.IO) {
                val songs = _state.value.songs
                val names = database.playlists().mapTo(HashSet()) { it.name.lowercase() }
                val made = ArrayList<Triple<String, Int, Int>>()
                var failed = 0
                for (file in files) {
                    val read = runCatching {
                        val bytes = context.contentResolver.openInputStream(file)!!.use { it.readBytes() }
                        M3uPlaylist.read(bytes, displayName(file))
                    }.getOrNull()
                    if (read == null) {
                        failed++
                        continue
                    }
                    val found = read.entries.mapNotNull { M3uPlaylist.match(it, songs)?.uri }.distinct()
                    var name = read.name.ifBlank { "Playlist" }
                    var n = 2
                    while (name.lowercase() in names) name = "${read.name} (${n++})"
                    names += name.lowercase()
                    val id = database.createPlaylist(name, System.currentTimeMillis())
                    database.setPlaylistSongs(id, found)
                    made += Triple(name, found.size, read.entries.size - found.size + read.skipped)
                }
                M3uImport(made, failed)
            }
            reloadPlaylists()
            done(result)
        }
    }

    /** Makes a playlist named [name] holding [uris]; [done] gets its id. */
    fun createPlaylist(name: String, uris: List<String> = emptyList(), done: (Long) -> Unit = {}) {
        viewModelScope.launch {
            val id = withContext(Dispatchers.IO) {
                val id = database.createPlaylist(name.trim(), System.currentTimeMillis())
                if (uris.isNotEmpty()) database.setPlaylistSongs(id, uris.distinct())
                id
            }
            reloadPlaylists()
            done(id)
        }
    }

    fun renamePlaylist(id: Long, name: String) = changePlaylist { database.renamePlaylist(id, name.trim()) }

    /**
     * Deletes a playlist; returns it as it was (and the playlists' order), for Undo. Its own picture stays until the
     * next look through the folder, so Undo brings it back too.
     */
    fun deletePlaylist(id: Long): Pair<Playlist, List<Long>>? {
        val before = _playlists.value
        val playlist = before.firstOrNull { it.id == id } ?: return null
        _playlists.value = before.filter { it.id != id } // gone at once
        changePlaylist { database.deletePlaylist(id) }
        return playlist to before.map { it.id }
    }

    /** Undo for [deletePlaylist]: the playlist again, with its lasting id, picture, like, rules, songs and place. */
    fun bringBackPlaylist(playlist: Playlist, order: List<Long>) = changePlaylist {
        val id = database.createPlaylist(playlist.name, playlist.created, playlist.uid.ifEmpty { LibraryDatabase.newUid() }, playlist.modified, playlist.cover, playlist.liked, playlist.smart)
        if (!playlist.isSmart) database.setPlaylistSongs(id, playlist.uris, playlist.modified)
        val now = database.playlists().map { it.id }
        database.setPlaylistOrder(order.map { if (it == playlist.id) id else it }.filter { it in now } + now.filter { it != id && it !in order })
    }

    /** A playlist's whole song list as it was before (Undo for adding or taking songs out). */
    fun setPlaylistUris(id: Long, uris: List<String>) {
        _playlists.update { list -> list.map { if (it.id == id) it.copy(uris = uris) else it } }
        changePlaylist { database.setPlaylistSongs(id, uris) }
    }

    /** The playlist's whole song list now (hidden songs too), to put back with [setPlaylistUris]. */
    fun playlistUris(id: Long): List<String>? = _playlists.value.firstOrNull { it.id == id }?.uris

    /**
     * Adds songs to the end of a playlist; a song already in it isn't added again (a playlist holds each song once,
     * as on the PC). [done] gets how many were added.
     */
    fun addToPlaylist(id: Long, uris: List<String>, done: (Int) -> Unit = {}) {
        val playlist = _playlists.value.firstOrNull { it.id == id } ?: return
        val new = uris.distinct().filter { it !in playlist.uris }
        changePlaylist({ done(new.size) }) { if (new.isNotEmpty()) database.setPlaylistSongs(id, playlist.uris + new) }
    }

    fun removeFromPlaylist(id: Long, shownPosition: Int) {
        val playlist = _playlists.value.firstOrNull { it.id == id } ?: return
        val position = playlist.wholeIndex(shownPosition)
        if (position !in playlist.uris.indices) return
        val uris = playlist.uris.toMutableList().apply { removeAt(position) }
        _playlists.update { list -> list.map { if (it.id == id) it.copy(uris = uris) else it } }
        changePlaylist { database.setPlaylistSongs(id, uris) }
    }

    fun movePlaylistSong(id: Long, shownFrom: Int, shownTo: Int) {
        val playlist = _playlists.value.firstOrNull { it.id == id } ?: return
        val from = playlist.wholeIndex(shownFrom)
        val to = playlist.wholeIndex(shownTo)
        if (from == to || from !in playlist.uris.indices || to !in playlist.uris.indices) return
        val uris = playlist.uris.toMutableList().apply { add(to, removeAt(from)) }
        _playlists.update { list -> list.map { if (it.id == id) it.copy(uris = uris) else it } } // shown at once
        changePlaylist { database.setPlaylistSongs(id, uris) }
    }

    /** The playlist's own picture from a picture the user picked, or (null) its first song's cover again. */
    fun setPlaylistPicture(id: Long, picture: Uri?) = changePlaylist {
        val old = _playlists.value.firstOrNull { it.id == id }?.cover.orEmpty()
        val name = if (picture == null) "" else context.contentResolver.openInputStream(picture)?.use { covers.save(it.readBytes()) }.orEmpty()
        if (picture != null && name.isEmpty()) return@changePlaylist // not a picture
        database.setPlaylistCover(id, name)
        if (old != name) dropCoverIfUnused(old, id)
    }

    // A playlist's old picture, unless a song or another playlist shows it.
    private fun dropCoverIfUnused(cover: String, playlistId: Long) {
        if (cover.isEmpty()) return
        val used = _state.value.all.any { it.cover == cover } || _playlists.value.any { it.id != playlistId && it.cover == cover } ||
            _pictures.value.any { it.cover == cover }
        if (!used) {
            covers.bigFile(cover).delete()
            covers.smallFile(cover).delete()
        }
    }

    private fun changePlaylist(after: () -> Unit = {}, change: () -> Unit) {
        viewModelScope.launch {
            runCatching { withContext(Dispatchers.IO) { change() } }
            reloadPlaylists()
            after()
        }
    }

    private suspend fun reloadPlaylists() {
        _playlists.value = withContext(Dispatchers.IO) { database.playlists() }
    }

    private fun folderUri(): Uri? = prefs.getString(KEY_FOLDER, null)?.let(Uri::parse)

    // ---- Plays ----

    /** Stats › Clear history: forgets every play and all short listening. */
    fun clearHistory() {
        _plays.value = emptyList()
        _shortListens.value = emptyList()
        viewModelScope.launch(Dispatchers.IO) {
            database.inTransaction {
                database.deleteAllPlays()
                database.deleteAllShortListens()
            }
        }
    }

    // ---- Backup and restore (.ambertune library files, as on the PC) ----

    private val createdBy: String
        get() = "Ambertune for Android " + runCatching { context.packageManager.getPackageInfo(context.packageName, 0).versionName }.getOrNull().orEmpty()

    private fun addresses(): SongAddresses? = folderUri()?.let(::TreeAddresses)

    private fun snapshot() = BackupSnapshot(
        database.allSongs(), database.playlists(), database.likes(), database.plays(), database.shortListens(),
        database.albumLikes(), database.pictures(), database.hiddenSongs().keys, database.keptDuplicates(),
        database.songSounds(),
    )

    private fun writeBackup(output: java.io.OutputStream): PackageCounts {
        val addresses = addresses()
        return LibraryPackageWriter.write(
            output, snapshot(), pathOf = { addresses?.pathOf(it) }, pictureFile = { covers.bigFile(it) },
            createdBy = createdBy, libraryId = database.libraryId,
        )
    }

    /** Backs up the playlists, likes and plays into [target] (a file the user made in Android's file picker). */
    fun backUp(target: Uri, done: (Result<PackageCounts>) -> Unit) {
        if (_backupWork.value != null) return
        _backupWork.value = BackupWork.BackingUp
        viewModelScope.launch {
            val result = withContext(Dispatchers.IO) {
                runCatching {
                    context.contentResolver.openOutputStream(target, "wt")?.use(::writeBackup) ?: throw IOException("Can't write the file")
                }.onFailure {
                    AppLog.warn("Backing up failed", it)
                    runCatching { DocumentsContract.deleteDocument(context.contentResolver, target) }
                } // nothing half-written left
            }
            _backupWork.value = null
            done(result)
        }
    }

    /** Reads a backup file's manifest, to show what's in it before restoring. [done] gets the failure, if any. */
    fun openBackup(source: Uri, done: (Result<PendingRestore>) -> Unit) {
        if (_backupWork.value != null) return
        _backupWork.value = BackupWork.Reading
        closePendingRestore()
        viewModelScope.launch {
            val result = withContext(Dispatchers.IO) {
                runCatching {
                    val opened = OpenedPackage.open(context, source)
                    pendingReader = opened
                    PendingRestore(displayName(source), opened.reader.manifest)
                }
            }
            _backupWork.value = null
            result.onFailure { AppLog.warn("Couldn't open the backup", it) }
            result.onSuccess { _pendingRestore.value = it }
            done(result)
        }
    }

    /** The user closed the restore window without restoring. */
    fun cancelRestore() = closePendingRestore()

    private fun closePendingRestore() {
        _pendingRestore.value = null
        val opened = pendingReader
        pendingReader = null
        if (opened != null) viewModelScope.launch(Dispatchers.IO) { opened.close() }
    }

    /** Restores the chosen parts of the backup the user opened (see [LibraryRestore]). */
    fun restore(options: RestoreOptions, done: (Result<RestoreResult>) -> Unit) {
        val opened = pendingReader ?: return
        val addresses = addresses() ?: return
        if (_backupWork.value != null) return
        _pendingRestore.value = null
        pendingReader = null
        _backupWork.value = BackupWork.Restoring
        viewModelScope.launch {
            scanJob?.join() // the songs as they are now
            val result = withContext(Dispatchers.IO) { runCatching { opened.use { restoreFrom(it.reader, options, addresses) } } }
            result.onFailure { AppLog.warn("Restoring failed", it) }
            if (result.isSuccess) reloadAfterRestore()
            _backupWork.value = null
            done(result)
        }
    }

    // ---- Sending with a paired PC (Settings › Your PC) ----

    private val _transfer = MutableStateFlow<TransferState?>(null)
    val transfer: StateFlow<TransferState?> = _transfer.asStateFlow()
    private var transferHandle: io.github.bagofmayo.ambertune.pairing.TransferHandle? = null

    /** What was chosen for the last send (the same next time). */
    var transferOptions: io.github.bagofmayo.ambertune.pairing.TransferOptions
        get() = io.github.bagofmayo.ambertune.pairing.TransferOptions.from(
            prefs.getString(KEY_TRANSFER_OPTIONS, null)?.let { runCatching { org.json.JSONObject(it) }.getOrNull() },
        )
        set(value) = prefs.edit { putString(KEY_TRANSFER_OPTIONS, value.toJson().toString()) }

    /**
     * Sends to the PC [pc] ([toPc]) or gets from it, with [options]: songs the other side doesn't have, then the
     * library, restored there with the options. A send that's cut off picks up where it got to next time.
     */
    fun startTransfer(pc: io.github.bagofmayo.ambertune.pairing.PairedPc, client: io.github.bagofmayo.ambertune.pairing.PcClient, toPc: Boolean,
        options: io.github.bagofmayo.ambertune.pairing.TransferOptions) {
        if (_transfer.value.let { it != null && it.end == null } || _backupWork.value != null) return
        transferOptions = options
        val tree = folderUri()
        val addresses = addresses()
        if (tree == null || addresses == null) {
            _transfer.value = TransferState(pc.name, toPc, null, TransferEnd.NoFolder)
            return
        }
        val handle = io.github.bagofmayo.ambertune.pairing.TransferHandle()
        transferHandle = handle
        _transfer.value = TransferState(pc.name, toPc)
        var lastReport = 0L
        val report = { progress: io.github.bagofmayo.ambertune.pairing.TransferProgress ->
            val now = android.os.SystemClock.uptimeMillis()
            if (progress !is io.github.bagofmayo.ambertune.pairing.TransferProgress.Moving || now - lastReport > 100 || progress.current == null) {
                lastReport = now
                _transfer.update { it?.copy(progress = progress) }
            }
        }
        val transfer = io.github.bagofmayo.ambertune.pairing.PcTransfer(client)
        viewModelScope.launch {
            scanJob?.join()
            val end: TransferEnd = try {
                if (toPc) sendToPc(transfer, pc, options, handle, report) else getFromPc(transfer, pc, options, handle, tree, addresses, report)
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (e: Exception) {
                AppLog.warn("A send with a PC failed", e)
                TransferEnd.Failed
            }
            if (end is TransferEnd.Stopped) AppLog.info("A send with a PC stopped: ${end.outcome}")
            transferHandle = null
            _transfer.update { it?.copy(progress = null, end = end) }
        }
    }

    /** Stops the send going on (what came so far is kept for next time). */
    fun cancelTransfer() = transferHandle?.cancel()

    /** The send's window closed. */
    fun closeTransfer() {
        if (_transfer.value?.end != null) _transfer.value = null
    }

    private suspend fun sendToPc(
        transfer: io.github.bagofmayo.ambertune.pairing.PcTransfer, pc: io.github.bagofmayo.ambertune.pairing.PairedPc,
        options: io.github.bagofmayo.ambertune.pairing.TransferOptions, handle: io.github.bagofmayo.ambertune.pairing.TransferHandle,
        report: (io.github.bagofmayo.ambertune.pairing.TransferProgress) -> Unit,
    ): TransferEnd {
        val songs = _state.value.songs.map { io.github.bagofmayo.ambertune.pairing.TransferSong(it.path, it.audioHash, it.size, it.uri) }
        val resolver = context.contentResolver
        val outcome = withContext(Dispatchers.IO) {
            transfer.send(
                pc, options, songs,
                open = { song ->
                    resolver.openAssetFileDescriptor(Uri.parse(song.uri), "r")?.let { fd ->
                        val length = fd.length.takeIf { it >= 0 } ?: fd.parcelFileDescriptor.statSize
                        fd.createInputStream() to length
                    }
                },
                writeLibrary = { writeBackup(it) },
                scratch = context.cacheDir,
                handle = handle,
                progress = report,
            )
        }
        if (outcome !is io.github.bagofmayo.ambertune.pairing.TransferOutcome.Sent) return TransferEnd.Stopped(outcome)
        val r = outcome.result
        return TransferEnd.Done(
            songs = r.optInt("songsCopied"), playlists = r.optInt("playlists") + r.optInt("playlistsMerged"),
            likedSongs = r.optInt("likedSongs"), likedAlbums = r.optInt("likedAlbums"), plays = r.optInt("plays"), pictures = r.optInt("pictures"),
            keptBefore = !r.isNull("safetyBackup") && r.optString("safetyBackup").isNotEmpty(),
        )
    }

    private suspend fun getFromPc(
        transfer: io.github.bagofmayo.ambertune.pairing.PcTransfer, pc: io.github.bagofmayo.ambertune.pairing.PairedPc,
        options: io.github.bagofmayo.ambertune.pairing.TransferOptions, handle: io.github.bagofmayo.ambertune.pairing.TransferHandle,
        tree: Uri, addresses: SongAddresses, report: (io.github.bagofmayo.ambertune.pairing.TransferProgress) -> Unit,
    ): TransferEnd {
        // Hidden songs count as had (they aren't sent again).
        val songs = _state.value.all.map { io.github.bagofmayo.ambertune.pairing.TransferSong(it.path, it.audioHash, it.size, it.uri) }
        val staging = File(context.filesDir, "incoming/" + io.github.bagofmayo.ambertune.pairing.PairingProtocol.tokenHash(pc.id).take(16))
        val outcome = withContext(Dispatchers.IO) { transfer.get(pc, options, songs, staging, handle, report) }
        if (outcome !is io.github.bagofmayo.ambertune.pairing.TransferOutcome.Got) return TransferEnd.Stopped(outcome)

        // The songs into the music folder, where they are on the PC; then the library.
        val total = outcome.songs.size.toLong()
        report(io.github.bagofmayo.ambertune.pairing.TransferProgress.Finishing(false, io.github.bagofmayo.ambertune.pairing.FinishStage.Copying, 0, total))
        _backupWork.value = BackupWork.Restoring
        // How far it got, from the scan and the fingerprinting.
        val watch = viewModelScope.launch {
            combine(_state.map { it.scan }, _backupWork) { scan, work -> scan to work }.collect { (scan, work) ->
                when {
                    scan is ScanStatus.Reading && scan.total > 0 -> report(io.github.bagofmayo.ambertune.pairing.TransferProgress.Finishing(
                        false, io.github.bagofmayo.ambertune.pairing.FinishStage.Reading, scan.done.toLong(), scan.total.toLong()))
                    work is BackupWork.Fingerprinting && work.total > 0 -> report(io.github.bagofmayo.ambertune.pairing.TransferProgress.Finishing(
                        false, io.github.bagofmayo.ambertune.pairing.FinishStage.Matching, work.done.toLong(), work.total.toLong()))
                }
            }
        }
        try {
            val placed = withContext(Dispatchers.IO) {
                val editor = SongFileEditor(context.contentResolver, tree)
                var count = 0
                for ((path, file) in outcome.songs) {
                    editor.place(path, file)
                    file.delete()
                    count++
                    report(io.github.bagofmayo.ambertune.pairing.TransferProgress.Finishing(false, io.github.bagofmayo.ambertune.pairing.FinishStage.Copying, count.toLong(), total))
                }
                count
            }
            if (placed > 0) {
                rescan()
                scanJob?.join()
            }
            report(io.github.bagofmayo.ambertune.pairing.TransferProgress.Finishing(onPc = false))
            val result = withContext(Dispatchers.IO) {
                io.github.bagofmayo.ambertune.library.OpenedFile(outcome.library).use { restoreFrom(it.reader, options.toRestore(), addresses) }
            }
            reloadAfterRestore()
            withContext(Dispatchers.IO) { staging.deleteRecursively() }
            watch.cancel()
            return TransferEnd.Done(
                songs = placed, playlists = result.playlists, likedSongs = result.likes, likedAlbums = result.likedAlbums,
                plays = result.plays, pictures = result.pictures, keptBefore = options.replace,
            )
        } finally {
            watch.cancel()
            _backupWork.value = null
        }
    }

    // A library file into the library (the library as it was is kept first when replacing). On a background thread.
    private suspend fun restoreFrom(reader: LibraryPackageReader, options: RestoreOptions, addresses: SongAddresses): RestoreResult = coroutineScope {
        if (options.replace) keepBeforeRestore()
        LibraryRestore(database, covers, addresses).restore(reader, options, database.allSongs()) {
            // Some songs are only found by their sound: the fingerprints still missing first, at full speed.
            fingerprintJob?.cancelAndJoin()
            val watch = launch {
                fingerprinter.progress.collect { (ready, all) -> _backupWork.value = BackupWork.Fingerprinting(ready, all) }
            }
            try {
                fingerprinter.run(pauseMs = 0)
            } catch (e: IOException) {
                // the songs that could be fingerprinted are
            } finally {
                watch.cancel()
                _backupWork.value = BackupWork.Restoring
            }
            database.allSongs()
        }
    }

    // After a restore: everything shown is read again.
    private suspend fun reloadAfterRestore() {
        val songs = withContext(Dispatchers.IO) { database.allSongs() }
        val hidden = withContext(Dispatchers.IO) { database.hiddenSongs() }
        _state.update { it.withSongs(songs, hidden) }
        _likes.value = withContext(Dispatchers.IO) { database.likes() }
        _albumLikes.value = withContext(Dispatchers.IO) { database.albumLikes() }
        _pictures.value = withContext(Dispatchers.IO) { database.pictures() }
        reloadPlaylists()
        _plays.value = withContext(Dispatchers.IO) { database.plays() }
        SongSounds.replaceAll(withContext(Dispatchers.IO) { database.songSounds() })
        _shortListens.value = withContext(Dispatchers.IO) { database.shortListens() }
        fingerprint()
    }

    // Before replacing, the library as it was goes into the app's own Backups folder (the newest five are kept), as on
    // the PC.
    private fun keepBeforeRestore() {
        val folder = File(context.filesDir, "backups").apply { mkdirs() }
        val name = "Before restore " + LocalDateTime.now().format(DateTimeFormatter.ofPattern("yyyy-MM-dd HH-mm-ss")) + LibraryPackage.EXTENSION
        val file = File(folder, name)
        val partial = File(folder, "$name.partial")
        partial.outputStream().use(::writeBackup)
        if (!partial.renameTo(file)) {
            partial.delete()
            throw IOException("Couldn't keep the library as it was")
        }
        folder.listFiles { f -> f.name.startsWith("Before restore ") && f.name.endsWith(LibraryPackage.EXTENSION) }
            ?.sortedByDescending { it.name }?.drop(5)?.forEach { it.delete() }
    }

    private fun displayName(uri: Uri): String =
        runCatching {
            context.contentResolver.query(uri, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst()) c.getString(0) else null
            }
        }.getOrNull() ?: uri.lastPathSegment.orEmpty()

    override fun onCleared() {
        pendingReader?.close()
        pendingReader = null
    }

    companion object {
        private const val KEY_TRANSFER_OPTIONS = "transfer_options"
        private const val KEY_FOLDER = "folder"
        private const val KEY_RENAME_PATTERN = "rename_pattern"

        // A file name no song can have: "rename by the pattern".
        private const val RENAME_BY_PATTERN = "\u0000pattern"
        private const val KEY_SORT = "sort"
        private const val KEY_DESCENDING = "descending"

        /** "primary:Music" → "Music"; "primary:Music/Rock" → "Rock"; the top of a memory card → its name. */
        fun folderName(tree: Uri): String {
            val id = runCatching { DocumentsContract.getTreeDocumentId(tree) }.getOrNull() ?: return tree.lastPathSegment.orEmpty()
            val path = id.substringAfter(':', "")
            return path.trimEnd('/').substringAfterLast('/').ifEmpty { id.substringBefore(':') }
        }
    }
}
