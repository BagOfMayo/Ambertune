package io.github.bagofmayo.ambertune.ui

import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Dp
import kotlinx.coroutines.flow.collectLatest
import kotlin.math.roundToInt

/**
 * Moving rows of a list by their drag handles (a playlist's songs), as the queue does: the row follows the finger,
 * the others make room, and the list scrolls near its top and bottom. The rows all have the same height; [first] is
 * how many list items come before them (a page header).
 */
@Stable
class ReorderState(val listState: LazyListState, val rowPx: Float, val first: Int) {
    /** The row being moved (its place among the rows), or -1. */
    var from by mutableIntStateOf(-1)
        internal set
    internal var grabY by mutableFloatStateOf(0f)
    internal var fingerY by mutableFloatStateOf(0f)
    internal var rowTop by mutableFloatStateOf(0f)
    internal var scrolled by mutableFloatStateOf(0f)
    internal var height by mutableFloatStateOf(0f)

    private val moved get() = fingerY - grabY + scrolled

    /** Where the moving row would land among [count] rows. */
    fun target(count: Int): Int = if (from < 0) -1 else (from + (moved / rowPx).roundToInt()).coerceIn(0, count - 1)

    /** How far the row at [position] steps aside for the moving one. */
    fun shiftOf(position: Int, count: Int): Float {
        val target = target(count)
        return when {
            from < 0 || position == from -> 0f
            from < target && position in from + 1..target -> -rowPx
            target < from && position in target until from -> rowPx
            else -> 0f
        }
    }

    /** Where the lifted row is drawn, from the top of the list. */
    val liftedTop: Float get() = rowTop + fingerY - grabY
}

@Composable
fun rememberReorderState(listState: LazyListState, rowHeight: Dp, first: Int = 0): ReorderState {
    val rowPx = with(LocalDensity.current) { rowHeight.toPx() }
    val state = remember(listState, rowPx, first) { ReorderState(listState, rowPx, first) }
    LaunchedEffect(state, state.from >= 0) {
        if (state.from < 0) return@LaunchedEffect
        snapshotFlow {
            when {
                state.fingerY < rowPx -> -(rowPx - state.fingerY) / rowPx * 18f
                state.fingerY > state.height - rowPx -> (state.fingerY - (state.height - rowPx)) / rowPx * 18f
                else -> 0f
            }
        }.collectLatest { speed ->
            while (speed != 0f && state.from >= 0) {
                val moved = listState.scrollBy(speed)
                if (moved == 0f) break
                state.scrolled += moved
                withFrameNanos { }
            }
        }
    }
    return state
}

/**
 * Put on the box around the list: a finger that goes down on a row's handle (the right [handleWidth] of the row)
 * picks it up; letting go calls [onMove] with the row's old and new places among the [count] rows.
 */
@Composable
fun Modifier.reorderable(state: ReorderState, count: Int, handleWidth: Dp, enabled: Boolean = true, onMove: (Int, Int) -> Unit): Modifier {
    val handlePx = with(LocalDensity.current) { handleWidth.toPx() }
    val latestCount by rememberUpdatedState(count)
    val latestMove by rememberUpdatedState(onMove)
    return this
        .onSizeChanged { state.height = it.height.toFloat() }
        .pointerInput(state, enabled, handlePx) {
            if (!enabled) return@pointerInput
            awaitEachGesture {
                // Taken before the rows see it, so a drag on the handle never plays the song.
                val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                if (down.position.x < size.width - handlePx) return@awaitEachGesture
                val row = state.listState.layoutInfo.visibleItemsInfo
                    .firstOrNull { down.position.y >= it.offset && down.position.y < it.offset + it.size }
                    ?: return@awaitEachGesture
                val position = row.index - state.first
                if (position !in 0 until latestCount) return@awaitEachGesture
                down.consume()
                state.grabY = down.position.y
                state.fingerY = down.position.y
                state.rowTop = row.offset.toFloat()
                state.scrolled = 0f
                state.from = position
                while (true) {
                    val event = awaitPointerEvent(PointerEventPass.Initial)
                    val change = event.changes.firstOrNull { it.id == down.id } ?: break
                    change.consume()
                    if (!change.pressed) break
                    state.fingerY = change.position.y
                }
                val end = state.target(latestCount)
                val start = state.from
                state.from = -1
                if (start != end && start >= 0 && end >= 0) latestMove(start, end)
            }
        }
}
