package io.github.bagofmayo.ambertune.ui

import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.sin

/** The tour's ring stays inside a phone's rounded screen corners. */
class TourRingTest {
    private val w = 1080f
    private val h = 2400f
    private val inset = 5f
    private val base = 40f

    /** Every point of the ring's outline is on the screen, inside its rounded corners. */
    private fun assertOnScreen(ring: RoundRect, screen: FloatArray) {
        val arcs = listOf(
            Triple(ring.left + ring.topLeftCornerRadius.x, ring.top + ring.topLeftCornerRadius.x, ring.topLeftCornerRadius.x),
            Triple(ring.right - ring.topRightCornerRadius.x, ring.top + ring.topRightCornerRadius.x, ring.topRightCornerRadius.x),
            Triple(ring.right - ring.bottomRightCornerRadius.x, ring.bottom - ring.bottomRightCornerRadius.x, ring.bottomRightCornerRadius.x),
            Triple(ring.left + ring.bottomLeftCornerRadius.x, ring.bottom - ring.bottomLeftCornerRadius.x, ring.bottomLeftCornerRadius.x),
        )
        val centres = listOf(screen[0] to screen[0], w - screen[1] to screen[1], w - screen[2] to h - screen[2], screen[3] to h - screen[3])
        val signs = listOf(-1f to -1f, 1f to -1f, 1f to 1f, -1f to 1f) // which way each corner's arc bulges
        for ((n, arc) in arcs.withIndex()) for (step in 0..90) {
            val (cx, cy, r) = arc
            val a = Math.toRadians(step.toDouble())
            val x = cx + signs[n].first * r * cos(a).toFloat()
            val y = cy + signs[n].second * r * sin(a).toFloat()
            assertTrue("($x, $y) off the screen", x >= 0 && y >= 0 && x <= w && y <= h)
            for (i in 0 until 4) {
                val (sx, sy) = centres[i]
                val inCorner = (if (i == 0 || i == 3) x < sx else x > sx) && (if (i < 2) y < sy else y > sy)
                if (inCorner) assertTrue("($x, $y) in screen corner $i", hypot(x - sx, y - sy) <= screen[i] + 0.5f)
            }
        }
    }

    @Test
    fun ringInTheBottomRightCornerFollowsTheScreen() {
        val screen = floatArrayOf(120f, 120f, 120f, 120f)
        val ring = fitRing(Rect(800f, 2200f, w - inset, h - inset), w, h, screen, base, inset)
        assertOnScreen(ring, screen)
        assertEquals(base, ring.topLeftCornerRadius.x) // corners away from the screen's stay as they were
    }

    @Test
    fun smallRingInTheCornerIsPulledIn() {
        val screen = floatArrayOf(150f, 150f, 150f, 150f)
        val ring = fitRing(Rect(w - 100f, inset, w - inset, 90f), w, h, screen, base, inset)
        assertOnScreen(ring, screen)
    }

    @Test
    fun wideBottomBarGetsBothCornersRounded() {
        val screen = floatArrayOf(0f, 0f, 110f, 110f)
        val ring = fitRing(Rect(inset, 2150f, w - inset, h - inset), w, h, screen, base, inset)
        assertOnScreen(ring, screen)
        assertTrue(ring.bottomLeftCornerRadius.x > base && ring.bottomRightCornerRadius.x > base)
    }

    @Test
    fun ringAwayFromTheCornersIsUnchanged() {
        val screen = floatArrayOf(120f, 120f, 120f, 120f)
        val lit = Rect(200f, 900f, 800f, 1100f)
        val ring = fitRing(lit, w, h, screen, base, inset)
        assertEquals(lit, Rect(ring.left, ring.top, ring.right, ring.bottom))
        assertEquals(base, ring.bottomRightCornerRadius.x)
    }

    @Test
    fun squareCornersChangeNothing() {
        val lit = Rect(inset, inset, 300f, 200f)
        val ring = fitRing(lit, w, h, FloatArray(4), base, inset)
        assertEquals(lit, Rect(ring.left, ring.top, ring.right, ring.bottom))
    }
}
