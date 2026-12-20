package io.github.bagofmayo.ambertune.library

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update

/**
 * News between the player and the screens (they run in the same app): a play was counted; songs were changed in their
 * files (and maybe renamed, so they have new addresses).
 */
object LibraryEvents {
    private val moves = java.util.concurrent.ConcurrentHashMap<String, String>()
    private val _songsChanged = MutableStateFlow(0)

    /** Goes up each time Ambertune changes song files (their info, cover or name). */
    val songsChanged: StateFlow<Int> = _songsChanged.asStateFlow()

    /** A song's file was renamed: its old address leads to the new one. */
    fun moved(from: String, to: String) {
        if (from != to) moves[from] = to
    }

    fun changed() = _songsChanged.update { it + 1 }

    /** A song's address now (after any renames). */
    fun current(uri: String): String {
        var at = uri
        repeat(16) { at = moves[at] ?: return at }
        return at
    }

    private val _plays = MutableStateFlow(0)

    /** Goes up each time the player counts a play (and starts at 0, so the plays are read at the start too). */
    val plays: StateFlow<Int> = _plays.asStateFlow()

    fun playCounted() = _plays.update { it + 1 }

    private val _live = MutableStateFlow<LiveListen?>(null)

    /**
     * The listen going on now (null: none), about once a second while it plays: the Stats page and a song's page add
     * what isn't saved yet of it, so its time played goes up as it plays (see [LiveListen.since]).
     */
    val live: StateFlow<LiveListen?> = _live.asStateFlow()

    fun listening(listen: LiveListen?) {
        _live.value = listen
    }
}

/**
 * A listen going on: its song, when it started and its day (as short listening keeps it), how much of it was heard
 * and how much of that is in the library database already.
 */
data class LiveListen(val uri: String, val startedAt: Long, val day: Long, val listenedMs: Long, val savedMs: Long) {
    fun sameListen(other: LiveListen?): Boolean = other != null && other.uri == uri && other.startedAt == startedAt

    /**
     * How much more of this listen was heard than numbers read with [then] (the listen as it stood when they were
     * worked out) hold: what was heard since, and what wasn't saved then.
     */
    fun since(then: LiveListen?): Long = maxOf(0, listenedMs - if (sameListen(then)) then!!.savedMs else 0)
}
