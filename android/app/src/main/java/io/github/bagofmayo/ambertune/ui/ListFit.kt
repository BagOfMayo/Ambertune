package io.github.bagofmayo.ambertune.ui

import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import kotlinx.coroutines.delay
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/** A song row's height ([SongRow]). */
val SONG_ROW_HEIGHT: Dp = 64.dp

/**
 * The most a list's rows are moved down to hide the bit of a row showing at the bottom. More than that is most of a
 * row, not a sliver: it's left as it is (a band of empty space would look worse).
 */
val MOST_FIT_GAP: Dp = 24.dp

/**
 * A page whose header (cover, name, Play) comes first and its songs right under it (an album, a playlist, Liked): how
 * many pixels the header's three equal spaces (above the cover, between it and Play, under Play) grow or shrink
 * together, so that at the top the last row you can see ends at the player bar and the first song still sits right
 * under the header's line (as on the Songs tab). Shrinks up to [maxTrim] in all; otherwise grows up to [MOST_FIT_GAP].
 * Measured from where the rows would be without the change (no going round and round).
 */
class HeaderFit {
    /** Pixels the header's spaces grow (or shrink, below 0) by in all. */
    var px by mutableIntStateOf(0)
    /** False until the first layout has been measured: the list isn't shown for that one frame (no jump). */
    var settled by mutableStateOf(false)
}

/** The list stays hidden for the one frame before its fit is known, so it opens already in place (no stutter). */
fun Modifier.whenFitted(fit: HeaderFit): Modifier = graphicsLayer { alpha = if (fit.settled) 1f else 0f }

private const val NOT_LAID_OUT = Int.MIN_VALUE

@Composable
fun rememberHeaderFit(state: LazyListState, rows: Int, maxTrim: Dp = 12.dp): HeaderFit {
    val density = LocalDensity.current
    val most = with(density) { MOST_FIT_GAP.roundToPx() }
    val trim = with(density) { maxTrim.roundToPx() }
    // Kept with the page: coming back to it (another tab, then this one again) it shows fitted at once.
    var saved by rememberSaveable { mutableStateOf<Int?>(null) }
    val fit = remember { HeaderFit().apply { saved?.let { px = it; settled = true } } }
    // The header's height as it is with no change: how much it really grew is measured from it (the spaces are laid
    // out in dp, so a pixel may round either way).
    val natural = remember { intArrayOf(-1) }
    LaunchedEffect(Unit) {
        delay(400) // (should it ever not settle, the list still shows)
        fit.settled = true
    }
    LaunchedEffect(state, rows) {
        snapshotFlow {
            val info = state.layoutInfo
            val items = info.visibleItemsInfo
            if (items.isEmpty()) return@snapshotFlow NOT_LAID_OUT
            if (state.firstVisibleItemIndex != 0 || state.firstVisibleItemScrollOffset != 0) return@snapshotFlow null
            val header = items.firstOrNull { it.index == 0 } ?: return@snapshotFlow null
            val bottom = info.viewportEndOffset
            if (fit.px == 0) natural[0] = header.size
            if (natural[0] < 0) natural[0] = header.size - fit.px // (brought back fitted)
            val now = header.size - natural[0]
            val after = items.filter { it.index > header.index }
            val cut = after.firstOrNull { it.offset - now + it.size > bottom }
            when {
                cut != null -> {
                    val shown = bottom - (cut.offset - now) // the part of the cut row that shows
                    val up = cut.size - shown
                    when {
                        shown <= 0 -> 0
                        up <= trim -> -up // a little less space: the whole row shows
                        shown <= most -> shown // a little more space: the bit of it goes below
                        else -> 0 // most of a row shows: left as it is
                    }
                }
                after.isEmpty() || after.last().index == info.totalItemsCount - 1 -> 0 // every row fits
                else -> (bottom - (after.last().offset - now + after.last().size)).takeIf { it in 1..most } ?: 0
            }
        }.collect {
            when {
                it == NOT_LAID_OUT -> {}
                it != null && kotlin.math.abs(it - fit.px) > 2 -> {
                    fit.px = it // (a pixel or two either way: left as it is)
                    saved = it
                    // Shown once the change is laid out (the flow says nothing more when the result stays the same).
                    repeat(2) { withFrameNanos { } }
                    fit.settled = true
                }
                else -> {
                    fit.settled = true
                    if (saved == null) saved = fit.px
                }
            }
        }
    }
    return fit
}

/**
 * A tab's top under the status bar: its title bar (64 dp), search box (48 dp) and the sort row (48 dp), then a 1 dp
 * line. Songs, Albums and Artists have the same; the Stats page's tab row ends where the sort row does.
 */
val TAB_HEADER_HEIGHT: Dp = 160.dp

/**
 * How much a tab's sort row gives up ([trim]), or the gap at its list's top ([gap]), so that at the top of the Songs
 * tab the last row you can see ends at the player bar. Taking up to [maxTrim] from the sort row keeps the list starting
 * higher; when that isn't enough the rows start lower. The same on Songs, Albums, Artists and Stats, so their tops are
 * alike.
 */
class TabFit(val trim: Dp, val gap: Dp) {
    val sortRowHeight: Dp get() = 48.dp - trim
}

/** [heightPx]: the tab's height under the status bar (which the fit doesn't change: no going round and round). */
@Composable
fun tabFit(heightPx: Int, maxTrim: Dp = 12.dp): TabFit = with(LocalDensity.current) {
    if (heightPx <= 0) return TabFit(0.dp, 0.dp)
    val row = SONG_ROW_HEIGHT.roundToPx()
    val list = heightPx - TAB_HEADER_HEIGHT.roundToPx() - 1.dp.roundToPx()
    val over = Math.floorMod(list, row) // the part of a row cut off at the bottom
    val up = (row - over) % row
    when {
        over == 0 -> TabFit(0.dp, 0.dp)
        up <= maxTrim.roundToPx() -> TabFit(trim = up.toDp(), gap = 0.dp)
        over <= MOST_FIT_GAP.roundToPx() -> TabFit(trim = 0.dp, gap = over.toDp())
        else -> TabFit(0.dp, 0.dp) // most of a row shows: left as it is
    }
}
