package io.github.bagofmayo.ambertune.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import kotlin.math.roundToInt

/** One step of the tour: what it says, and the part of the screen it lights (null: a card in the middle). */
data class TourStep(val title: Int, val text: Int, val target: String? = null)

/**
 * The tour, as on the PC: the screen dims except for the part a step is about (lit, with an accent ring), and a card
 * next to it says what it is, with Back, Next and Skip. Parts of the screen say where they are with [tourTarget].
 */
class Tour {
    /** Where each marked part is, in the window. */
    val targets = mutableStateMapOf<String, Rect>()
    var steps by mutableStateOf<List<TourStep>>(emptyList())
        private set
    var index by mutableIntStateOf(0)
    val isOpen: Boolean get() = steps.isNotEmpty()

    /** Starts it (steps whose part isn't on the screen are left out). */
    fun start(all: List<TourStep>) {
        steps = all.filter { it.target == null || targets[it.target]?.let { r -> r.width > 0 && r.height > 0 } == true }
        index = 0
    }

    fun close() {
        steps = emptyList()
    }

    companion object {
        /** The phone's tour: the PC's steps, for the tabs, the song list, the player and Settings. */
        val STEPS = listOf(
            TourStep(R.string.tour_welcome, R.string.tour_welcome_text),
            TourStep(R.string.tour_library, R.string.tour_library_text, "tabs"),
            TourStep(R.string.tour_songs, R.string.tour_songs_text, "page"),
            TourStep(R.string.tour_player, R.string.tour_player_text, "player"),
            TourStep(R.string.tour_playlists, R.string.tour_playlists_text, "tab Playlists"),
            TourStep(R.string.tour_more, R.string.tour_more_text, "tab More"),
            TourStep(R.string.tour_settings, R.string.tour_settings_text, "settings"),
        )
    }
}

/** The tour of the screen showing now (a do-nothing one outside the main screen). */
val LocalTour = compositionLocalOf { Tour() }

/** Marks this part of the screen as the tour's [name] (the tour lights it in its step). */
@Composable
fun Modifier.tourTarget(name: String): Modifier {
    val tour = LocalTour.current
    return onGloballyPositioned { tour.targets[name] = it.boundsInRoot() }
}

/** The tour over the whole window, while it's open. */
@Composable
fun TourOverlay(tour: Tour, onDone: () -> Unit) {
    if (!tour.isOpen) return
    val step = tour.steps[tour.index]
    val colors = MaterialTheme.colorScheme
    val density = LocalDensity.current
    val inset = with(density) { 2.dp.toPx() }
    val hole = step.target?.let { tour.targets[it] }?.let {
        val pad = with(density) { 6.dp.toPx() }
        Rect(it.left - pad, it.top - pad, it.right + pad, it.bottom + pad)
    }
    fun finish() {
        tour.close()
        onDone()
    }
    BackHandler { if (tour.index > 0) tour.index-- else finish() }
    BoxWithConstraints(
        Modifier
            .fillMaxSize()
            .testTag("tour"),
    ) {
        val ringColor = colors.primary
        val widthPx = with(density) { maxWidth.toPx() }
        val heightPx = with(density) { maxHeight.toPx() }
        // Kept on the screen, so the ring shows whole.
        val lit = hole?.let { Rect(it.left.coerceAtLeast(inset), it.top.coerceAtLeast(inset), it.right.coerceAtMost(widthPx - inset), it.bottom.coerceAtMost(heightPx - inset)) }
        // The screen's own rounded corners (Android 12+ says how round; older phones get a safe guess).
        val view = LocalView.current
        val screenCorners = remember(view, widthPx, heightPx) { screenCornerRadii(view, with(density) { 24.dp.toPx() }) }
        val ring = lit?.let { fitRing(it, widthPx, heightPx, screenCorners, with(density) { 14.dp.toPx() }, inset) }
        // The dimmed screen: taps on it do nothing while the tour shows (the card above it takes its own).
        Canvas(
            Modifier
                .fillMaxSize()
                .pointerInput(Unit) { awaitPointerEventScope { while (true) awaitPointerEvent().changes.forEach { it.consume() } } }
                .graphicsLayer(compositingStrategy = CompositingStrategy.Offscreen),
        ) {
            drawRect(Color.Black.copy(alpha = 0.66f))
            if (ring != null) {
                val path = Path().apply { addRoundRect(ring) }
                drawPath(path, Color.Transparent, blendMode = BlendMode.Clear)
                drawPath(path, ringColor, style = Stroke(3.dp.toPx()))
            }
        }
        // The card: under the lit part when there's room, else above it; in the middle for none (or a part that fills
        // the screen). Never under the status bar or the navigation bar.
        var cardHeight by remember { mutableIntStateOf(0) }
        val margin = with(density) { 16.dp.toPx() }
        val top = WindowInsets.statusBars.getTop(density) + margin
        val bottom = heightPx - WindowInsets.navigationBars.getBottom(density) - margin
        val y = when {
            lit == null -> null
            lit.bottom + margin + cardHeight <= bottom -> lit.bottom + margin
            lit.top - margin - cardHeight >= top -> lit.top - margin - cardHeight
            else -> null
        }
        Surface(
            color = colors.surfaceBright,
            shape = RoundedCornerShape(18.dp),
            shadowElevation = 8.dp,
            modifier = Modifier
                .then(if (y == null) Modifier.align(Alignment.Center) else Modifier.offset { IntOffset(0, y.roundToInt()) })
                .padding(horizontal = 20.dp)
                .fillMaxWidth()
                .onGloballyPositioned { cardHeight = it.size.height }
                .testTag("tour card"),
        ) {
            Column(Modifier.padding(20.dp)) {
                Text(stringResource(step.title), style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold, color = colors.onSurface)
                Text(stringResource(step.text), style = MaterialTheme.typography.bodyLarge, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp))
                Row(Modifier.fillMaxWidth().padding(top = 16.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(stringResource(R.string.tour_count, tour.index + 1, tour.steps.size), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.weight(1f))
                    if (tour.index < tour.steps.size - 1) TextButton(onClick = ::finish) { Text(stringResource(R.string.tour_skip)) }
                    if (tour.index > 0) OutlinedButton(onClick = { tour.index-- }) { Text(stringResource(R.string.back)) }
                    Button(onClick = { if (tour.index < tour.steps.size - 1) tour.index++ else finish() }, modifier = Modifier.testTag("tour next")) {
                        Text(
                            stringResource(
                                when (tour.index) {
                                    0 -> R.string.tour_show_me
                                    tour.steps.size - 1 -> R.string.tour_done
                                    else -> R.string.tour_next
                                },
                            ),
                        )
                    }
                }
            }
        }
    }
}

/** How round the screen's corners are, in px: top-left, top-right, bottom-right, bottom-left. */
private fun screenCornerRadii(view: android.view.View, guess: Float): FloatArray {
    if (android.os.Build.VERSION.SDK_INT >= 31) {
        val insets = view.rootWindowInsets
        if (insets != null) {
            val positions = intArrayOf(
                android.view.RoundedCorner.POSITION_TOP_LEFT, android.view.RoundedCorner.POSITION_TOP_RIGHT,
                android.view.RoundedCorner.POSITION_BOTTOM_RIGHT, android.view.RoundedCorner.POSITION_BOTTOM_LEFT,
            )
            return FloatArray(4) { (insets.getRoundedCorner(positions[it])?.radius ?: 0).toFloat() }
        }
    }
    return FloatArray(4) { guess }
}

/**
 * The tour's ring around [lit] (already kept [inset] inside the [width] x [height] screen) so it isn't cut by the
 * screen's rounded corners ([screen]: top-left, top-right, bottom-right, bottom-left radii). Where the ring reaches
 * into a screen corner, its own corner is rounded along with the screen's; when the ring is too small for that, it's
 * pulled in from that corner instead. Elsewhere its corners are [base].
 */
internal fun fitRing(lit: Rect, width: Float, height: Float, screen: FloatArray, base: Float, inset: Float): RoundRect {
    var l = lit.left; var t = lit.top; var r = lit.right; var b = lit.bottom
    val radii = FloatArray(4) { base }
    for (i in 0 until 4) {
        val sr = screen[i]
        if (sr <= base + inset) continue
        // The screen corner's circle centre, and the ring's corner nearest to it (as distances from that screen corner).
        val dx = if (i == 0 || i == 3) l else width - r
        val dy = if (i < 2) t else height - b
        if (dx >= sr || dy >= sr) continue // the ring's corner isn't in the round part
        // Rounded with the screen; pulled in a pixel at a time while the arc would still poke out (a small ring).
        var c = base
        for (step in 0..sr.toInt()) {
            val ex = if (i == 0 || i == 3) l else width - r
            val ey = if (i < 2) t else height - b
            c = minOf(sr - minOf(ex, ey), minOf(r - l, b - t) / 2).coerceAtLeast(minOf(base, minOf(r - l, b - t) / 2))
            if (arcFits(ex, ey, c, sr, inset)) break
            when (i) {
                0 -> { l += 1f; t += 1f }
                1 -> { r -= 1f; t += 1f }
                2 -> { r -= 1f; b -= 1f }
                else -> { l += 1f; b -= 1f }
            }
        }
        radii[i] = c
    }
    return RoundRect(
        Rect(l, t, r, b),
        topLeft = CornerRadius(radii[0]), topRight = CornerRadius(radii[1]),
        bottomRight = CornerRadius(radii[2]), bottomLeft = CornerRadius(radii[3]),
    )
}

/** A ring corner [dx], [dy] from a screen corner of radius [sr], rounded by [c], stays [inset] inside the screen. */
private fun arcFits(dx: Float, dy: Float, c: Float, sr: Float, inset: Float): Boolean {
    for (k in 0..32) {
        val a = Math.PI / 2 * k / 32
        val px = dx + c - c * kotlin.math.cos(a).toFloat()
        val py = dy + c - c * kotlin.math.sin(a).toFloat()
        if (px < sr && py < sr && kotlin.math.hypot(sr - px, sr - py) > sr - inset + 0.01f) return false
    }
    return true
}
