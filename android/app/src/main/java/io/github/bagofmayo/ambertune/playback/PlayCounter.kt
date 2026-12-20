package io.github.bagofmayo.ambertune.playback

/**
 * Counts plays, as on the PC: a song counts as played once it has really been listened to (playing, not paused;
 * jumping ahead doesn't count) for half its length or 4 minutes, whichever comes first (30 seconds when its length
 * isn't known). A song played again (repeat) is a new play. The player tells it what plays and how long it listened.
 * Listening that doesn't become a play (a skip after 10 seconds) is kept too, per song and day, as short listening:
 * it counts in the song's time played, not in its plays (see [shortToSave]).
 */
class PlayCounter {
    /** The song being listened to now, or null. */
    var uri: String? = null
        private set

    /** When this listen started (milliseconds since 1970). */
    var startedAt = 0L
        private set

    var listenedMs = 0L
        private set

    private var lengthMs = 0L

    /** This listen became a play: its id in the library database (-1 until it's stored, or not counted yet). */
    var playId = -1L

    /** How much of this listen was saved as short listening so far (taken back off when it becomes a play). */
    var shortSaved = 0L

    /** Whether this listen was counted as a play. */
    var counted = false
        private set

    /** How much of this listen is in the library database (as its play's time, or as short listening): the player sets it once a write is done. */
    var savedMs = 0L

    /** A new song starts (or the same one again). */
    fun begin(uri: String?, lengthMs: Long, now: Long) {
        this.uri = uri
        this.lengthMs = lengthMs
        startedAt = now
        listenedMs = 0
        playId = -1
        shortSaved = 0
        counted = false
        savedMs = 0
    }

    /** Picks up a listen from before Ambertune closed (the same song at the same place): it isn't counted twice. */
    fun resume(uri: String, lengthMs: Long, startedAt: Long, listenedMs: Long, playId: Long, shortSaved: Long = 0) {
        this.shortSaved = shortSaved
        this.uri = uri
        this.lengthMs = lengthMs
        this.startedAt = startedAt
        this.listenedMs = listenedMs
        this.playId = playId
        counted = playId >= 0 || listenedMs >= neededFor(lengthMs)
        savedMs = if (playId >= 0) listenedMs else shortSaved
    }

    /** [ms] more of the song was heard; true when that made it a play (store it then). */
    fun listen(ms: Long): Boolean {
        if (uri == null || ms <= 0) return false
        listenedMs += ms
        if (counted || listenedMs < neededFor(lengthMs)) return false
        counted = true
        return true
    }

    /**
     * How much short listening to save now (0: nothing): from 10 seconds up, while this listen isn't a play, every
     * 30 seconds while it goes on ([ending]: all of it, the listen ends). Call [savedShort] once it's saved.
     */
    fun shortToSave(ending: Boolean): Long {
        if (uri == null || counted || listenedMs < SHORT_MIN_MS) return 0
        val delta = listenedMs - shortSaved
        return if (delta > 0 && (ending || delta >= SHORT_SAVE_EVERY_MS)) delta else 0
    }

    fun savedShort(delta: Long) {
        shortSaved += delta
    }

    /** The day this listen started: its local midnight (milliseconds since 1970), as the PC keys short listening. */
    fun day(): Long = java.util.Calendar.getInstance().apply {
        timeInMillis = startedAt
        set(java.util.Calendar.HOUR_OF_DAY, 0)
        set(java.util.Calendar.MINUTE, 0)
        set(java.util.Calendar.SECOND, 0)
        set(java.util.Calendar.MILLISECOND, 0)
    }.timeInMillis

    companion object {
        const val SHORT_MIN_MS = 10_000L
        const val SHORT_SAVE_EVERY_MS = 30_000L

        /** The longest a song has to be listened to before it counts. */
        const val MAX_NEEDED_MS = 4 * 60_000L

        fun neededFor(lengthMs: Long): Long = if (lengthMs <= 0) 30_000 else minOf(lengthMs / 2, MAX_NEEDED_MS)
    }
}
