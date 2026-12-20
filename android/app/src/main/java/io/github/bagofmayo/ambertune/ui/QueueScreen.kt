package io.github.bagofmayo.ambertune.ui

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.zIndex
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.formatLength
import io.github.bagofmayo.ambertune.playback.PlayerActions
import io.github.bagofmayo.ambertune.playback.PlayerState
import io.github.bagofmayo.ambertune.playback.QueueEntry
import kotlinx.coroutines.flow.collectLatest
import kotlin.math.roundToInt

private val ROW_HEIGHT = 64.dp
private val HANDLE_WIDTH = 52.dp

/**
 * The queue, in the order it plays: the songs already played (dimmed), the playing one, and what comes next. Tap a
 * song to play it, × to take it out, and drag the handle to move it (shuffled, it moves in the shuffled order).
 * Clear queue at the top takes out every song but the playing one.
 */
@Composable
fun QueueScreen(
    state: PlayerState,
    covers: CoverStore?,
    actions: PlayerActions,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    /** Clear queue (every song but the playing one); the main screen offers Undo. */
    onClear: () -> Unit = { actions.clearQueue() },
) {
    val colors = MaterialTheme.colorScheme
    val listState = rememberLazyListState(initialFirstVisibleItemIndex = (state.currentInQueue - 1).coerceAtLeast(0))
    val density = LocalDensity.current
    val rowPx = with(density) { ROW_HEIGHT.toPx() }
    val handlePx = with(density) { HANDLE_WIDTH.toPx() }
    val canMove = true // shuffled too: the song moves in the shuffled order
    val queue = state.queue
    val latestQueue by rememberUpdatedState(queue)

    // Moving a song: the row follows the finger; the others make room. The list scrolls near its top and bottom.
    var from by remember { mutableStateOf(-1) }
    var grabY by remember { mutableFloatStateOf(0f) } // where the finger went down, in the list
    var fingerY by remember { mutableFloatStateOf(0f) }
    var rowTop by remember { mutableFloatStateOf(0f) } // the row's top when it was picked up, in the list
    var scrolled by remember { mutableFloatStateOf(0f) } // how far the list scrolled since
    var height by remember { mutableFloatStateOf(0f) }
    val moved = fingerY - grabY + scrolled
    val target = if (from < 0) -1 else (from + (moved / rowPx).roundToInt()).coerceIn(0, queue.size - 1)

    LaunchedEffect(from >= 0) {
        if (from < 0) return@LaunchedEffect
        // Only while the finger is near an edge (and the list can still go that way) does it scroll, frame by frame.
        snapshotFlow {
            when {
                fingerY < rowPx -> -(rowPx - fingerY) / rowPx * 18f
                fingerY > height - rowPx -> (fingerY - (height - rowPx)) / rowPx * 18f
                else -> 0f
            }
        }.collectLatest { speed ->
            while (speed != 0f && from >= 0) {
                val moved = listState.scrollBy(speed)
                if (moved == 0f) break
                scrolled += moved
                withFrameNanos { }
            }
        }
    }

    Surface(modifier.fillMaxSize().testTag("queue"), color = colors.background) {
        Column(Modifier.fillMaxSize().statusBarsPadding()) {
            Row(Modifier.fillMaxWidth().height(64.dp).padding(start = 4.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = onBack) { Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back)) }
                Spacer(Modifier.width(4.dp))
                Column(Modifier.weight(1f)) {
                    Text(
                        stringResource(R.string.queue),
                        style = MaterialTheme.typography.titleLarge,
                        color = colors.onBackground,
                    )
                    Text(
                        if (state.currentInQueue >= 0) stringResource(R.string.song_position, state.currentInQueue + 1, queue.size)
                        else pluralStringResource(R.plurals.song_count, queue.size, queue.size),
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.onSurfaceVariant,
                    )
                }
                androidx.compose.material3.TextButton(onClick = onClear, enabled = queue.size > 1, modifier = Modifier.testTag("clear queue")) {
                    Icon(painterResource(R.drawable.ic_delete), null, Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                    Text(stringResource(R.string.clear_queue))
                }
            }
            HorizontalDivider(color = colors.outlineVariant)
            if (queue.isEmpty()) {
                EmptyNote(stringResource(R.string.queue_empty))
                return@Column
            }
            Box(
                Modifier
                    .weight(1f)
                    .onSizeChanged { height = it.height.toFloat() }
                    .pointerInput(canMove, queue.size) {
                        if (!canMove) return@pointerInput
                        awaitEachGesture {
                            // Taken before the rows see it, so a drag on the handle never plays or removes a song.
                            val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                            if (down.position.x < size.width - handlePx) return@awaitEachGesture
                            val row = listState.layoutInfo.visibleItemsInfo.firstOrNull { down.position.y >= it.offset && down.position.y < it.offset + it.size }
                                ?: return@awaitEachGesture
                            down.consume()
                            grabY = down.position.y
                            fingerY = down.position.y
                            rowTop = row.offset.toFloat()
                            scrolled = 0f
                            from = row.index
                            while (true) {
                                val event = awaitPointerEvent(PointerEventPass.Initial)
                                val change = event.changes.firstOrNull { it.id == down.id } ?: break
                                change.consume()
                                if (!change.pressed) break
                                fingerY = change.position.y
                            }
                            val start = from
                            val list = latestQueue
                            val end = (start + ((fingerY - grabY + scrolled) / rowPx).roundToInt()).coerceIn(0, list.size - 1)
                            from = -1
                            if (start in list.indices && end in list.indices && start != end) actions.moveQueued(list[start].index, list[end].index)
                        }
                    },
            ) {
                LazyColumn(
                    state = listState,
                    contentPadding = WindowInsets.navigationBars.asPaddingValues(),
                    modifier = Modifier.fillMaxSize().testTag("queue list"),
                ) {
                    itemsIndexed(queue) { position, entry ->
                        // Rows between the moving one and where it's going step aside.
                        val shift = when {
                            from < 0 || position == from -> 0f
                            from < target && position in from + 1..target -> -rowPx
                            target < from && position in target until from -> rowPx
                            else -> 0f
                        }
                        val offset by animateFloatAsState(shift, label = "make room")
                        QueueRow(
                            entry = entry,
                            playing = position == state.currentInQueue,
                            played = position < state.currentInQueue,
                            canMove = canMove,
                            covers = covers,
                            onPlay = { actions.playQueued(entry.index) },
                            onRemove = { actions.removeQueued(entry.index) },
                            modifier = Modifier
                                .graphicsLayer { translationY = offset }
                                .alpha(if (position == from) 0f else 1f),
                        )
                    }
                }
                if (from in queue.indices) {
                    // The row being moved, lifted above the list under the finger.
                    QueueRow(
                        entry = queue[from],
                        playing = from == state.currentInQueue,
                        played = false,
                        canMove = true,
                        covers = covers,
                        onPlay = {},
                        onRemove = {},
                        lifted = true,
                        modifier = Modifier
                            .zIndex(1f)
                            .offset { IntOffset(0, (rowTop + fingerY - grabY).roundToInt()) },
                    )
                }
            }
        }
    }
}

@Composable
private fun QueueRow(
    entry: QueueEntry,
    playing: Boolean,
    played: Boolean,
    canMove: Boolean,
    covers: CoverStore?,
    onPlay: () -> Unit,
    onRemove: () -> Unit,
    modifier: Modifier = Modifier,
    lifted: Boolean = false,
) {
    val colors = MaterialTheme.colorScheme
    Surface(
        color = when {
            lifted -> colors.surfaceContainerHighest
            playing -> colors.primaryContainer
            else -> colors.background
        },
        shadowElevation = if (lifted) 8.dp else 0.dp,
        shape = if (lifted) RoundedCornerShape(8.dp) else RoundedCornerShape(0.dp),
        modifier = modifier.fillMaxWidth().height(ROW_HEIGHT),
    ) {
        Row(
            Modifier
                .fillMaxSize()
                .clickable(onClick = onPlay)
                .padding(start = 16.dp, end = if (canMove) 0.dp else 8.dp)
                .alpha(if (played) 0.55f else 1f),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            SmallCover(entry.cover, covers, size = 44.dp)
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.Center) {
                Text(
                    entry.title,
                    style = MaterialTheme.typography.bodyLarge,
                    fontWeight = if (playing) FontWeight.SemiBold else FontWeight.Normal,
                    color = if (playing) colors.primary else colors.onSurface,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    entry.artist,
                    style = MaterialTheme.typography.bodyMedium,
                    color = colors.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            Text(formatLength(entry.lengthMs), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
            IconButton(onClick = onRemove) {
                Icon(painterResource(R.drawable.ic_close), stringResource(R.string.remove_from_queue), tint = colors.onSurfaceVariant, modifier = Modifier.size(20.dp))
            }
            if (canMove) {
                Box(Modifier.width(HANDLE_WIDTH).fillMaxSize(), contentAlignment = Alignment.Center) {
                    Icon(painterResource(R.drawable.ic_drag_handle), stringResource(R.string.drag_to_move), tint = colors.onSurfaceVariant)
                }
            }
        }
    }
}
