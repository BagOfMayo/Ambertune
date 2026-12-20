package io.github.bagofmayo.ambertune.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.setProgress
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.playback.Progress
import io.github.bagofmayo.ambertune.playback.Waveform
import kotlinx.coroutines.flow.StateFlow
import kotlin.math.max
import kotlin.math.roundToInt

/**
 * A song's waveform on its page, as a position bar (the PC's WaveformBar): a bar for each slice of the song, as high
 * as that slice is loud, the part already played in gold while the song plays. Touching shows where it goes; letting
 * go jumps there ([onSeek] gets 0-1).
 */
@Composable
fun WaveformBar(levels: FloatArray?, progress: StateFlow<Progress>, isCurrent: Boolean, onSeek: (Float) -> Unit, modifier: Modifier = Modifier, lengthMs: Long = 0) {
    val colors = MaterialTheme.colorScheme
    val now by progress.collectAsStateWithLifecycle()
    val played = if (isCurrent && now.lengthMs > 0) (now.positionMs.toFloat() / now.lengthMs).coerceIn(0f, 1f) else 0f
    var touch by remember { mutableStateOf<Float?>(null) } // where the finger is (0-1), while it's down
    val seek by rememberUpdatedState(onSeek)
    val label = stringResource(R.string.song_waveform)
    val length = if (isCurrent && now.lengthMs > 0) now.lengthMs else lengthMs
    androidx.compose.foundation.layout.Column(modifier) {
    Canvas(
        Modifier
            .fillMaxWidth()
            .height(36.dp)
            .testTag("waveform")
            .semantics {
                contentDescription = label
                progressBarRangeInfo = ProgressBarRangeInfo(played, 0f..1f)
                setProgress { target ->
                    seek(target.coerceIn(0f, 1f))
                    true
                }
            }
            .pointerInput(Unit) {
                detectTapGestures { offset -> seek((offset.x / size.width).coerceIn(0f, 1f)) }
            }
            .pointerInput(Unit) {
                detectHorizontalDragGestures(
                    onDragStart = { touch = (it.x / size.width).coerceIn(0f, 1f) },
                    onDragEnd = {
                        touch?.let(seek)
                        touch = null
                    },
                    onDragCancel = { touch = null },
                ) { change, _ ->
                    change.consume()
                    touch = (change.position.x / size.width).coerceIn(0f, 1f)
                }
            },
    ) {
        val bar = 3.dp.toPx().roundToInt().toFloat()
        val gap = 2.dp.toPx().roundToInt().toFloat()
        val pitch = bar + gap
        val count = max(1, ((size.width + gap) / pitch).toInt())
        val heights = Waveform.resample(levels, count)
        val baseline = (size.height * 0.72f).roundToInt().toFloat()
        val below = size.height - baseline - 1
        val width = count * pitch - gap
        val playedEdge = played * width
        val touchEdge = touch?.let { it * width } ?: -1f
        for (i in 0 until count) {
            val x = i * pitch
            val middle = x + bar / 2
            val level = heights[i]
            val up = max(2f, level * (baseline - 2))
            val down = max(1f, level * below * 0.85f)
            // Played: gold. Between the played part and the finger: fainter gold (where it goes). Else: gray.
            val color = when {
                touchEdge >= 0 && touchEdge < playedEdge && middle > touchEdge && middle <= playedEdge -> colors.primary.copy(alpha = 0.55f)
                middle <= playedEdge -> colors.primary
                touchEdge >= 0 && middle <= touchEdge -> colors.primary.copy(alpha = 0.55f)
                else -> colors.onSurfaceVariant.copy(alpha = if (levels == null) 0.27f else 0.6f)
            }
            drawRoundRect(color, Offset(x, baseline - up), Size(bar, up), CornerRadius(bar / 2))
            drawRoundRect(color.copy(alpha = color.alpha * 0.3f), Offset(x, baseline + 1), Size(bar, down), CornerRadius(bar / 2))
        }
    }
    // Where it is in the song (where the finger is, while it drags), and how long the song is.
    androidx.compose.foundation.layout.Row(Modifier.fillMaxWidth().padding(top = 4.dp)) {
        val at = touch?.let { (it * length).toLong() } ?: if (isCurrent) now.positionMs else 0L
        androidx.compose.material3.Text(
            io.github.bagofmayo.ambertune.library.formatLength(at),
            style = MaterialTheme.typography.labelMedium,
            color = if (touch != null || isCurrent) colors.primary else colors.onSurfaceVariant,
            modifier = Modifier.testTag("waveform time"),
        )
        androidx.compose.foundation.layout.Spacer(Modifier.weight(1f))
        if (length > 0) {
            androidx.compose.material3.Text(io.github.bagofmayo.ambertune.library.formatLength(length), style = MaterialTheme.typography.labelMedium, color = colors.onSurfaceVariant)
        }
    }
    }
}
