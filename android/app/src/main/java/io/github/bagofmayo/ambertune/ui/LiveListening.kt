package io.github.bagofmayo.ambertune.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.bagofmayo.ambertune.library.LibraryEvents

/**
 * What the listen going on now adds to numbers worked out from the saved plays (the Stats page, a song's page, the
 * More tab): [ms] more of the song [uri]. It goes up about once a second while the song plays.
 */
data class LiveExtra(val uri: String?, val ms: Long) {
    /** What it adds to [uri]'s time played (0 for any other song). */
    fun of(uri: String): Long = if (uri == this.uri) ms else 0

    companion object {
        val NONE = LiveExtra(null, 0)
    }
}

/**
 * The listening going on now on top of numbers worked out from the saved plays: [workedOut] is those numbers (when
 * they're worked out again, what they hold of the listen is taken into account). From [since] on only (null: all
 * time), as the Stats page's period. Only this composable's caller is drawn again each second, and only while the app
 * is in front.
 */
@Composable
fun liveExtra(workedOut: Any?, since: Long? = null): LiveExtra {
    val live by LibraryEvents.live.collectAsStateWithLifecycle()
    val then = remember(workedOut) { LibraryEvents.live.value } // the listen as it stood when they were worked out
    val now = live ?: return LiveExtra.NONE
    if (since != null && now.day < since) return LiveExtra.NONE
    return LiveExtra(now.uri, now.since(then))
}
