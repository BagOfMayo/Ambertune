package io.github.bagofmayo.ambertune.ui

import androidx.compose.ui.graphics.Color
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The cover's colour for the glow, as on the desktop app. */
class CoverColorTest {
    private fun argb(r: Int, g: Int, b: Int, a: Int = 255) = (a shl 24) or (r shl 16) or (g shl 8) or b

    @Test
    fun aRedSleeveOnBlackGlowsRed() {
        val pixels = IntArray(10_000) { if (it < 1500) argb(200, 30, 30) else argb(5, 5, 5) }
        val colour = CoverColor.prominent(pixels)!!
        assertTrue(colour.red > 0.6f && colour.green < 0.2f && colour.blue < 0.2f)
    }

    @Test
    fun aSmallColourfulSpotDoesNotWinOverGray() {
        val pixels = IntArray(10_000) { if (it < 100) argb(0, 200, 0) else argb(120, 120, 120) }
        val colour = CoverColor.prominent(pixels)!!
        assertEquals(colour.red, colour.blue, 0.01f) // gray
    }

    @Test
    fun aSeeThroughPictureHasNoColour() {
        assertNull(CoverColor.prominent(IntArray(100) { argb(255, 0, 0, a = 0) }))
    }

    @Test
    fun theGlowIsNeverTooDarkOrTooPale() {
        val (_, _, darkValue) = CoverColor.hsv(10, 10, 60)
        assertTrue(darkValue < 0.45)
        val glow = CoverColor.forGlow(Color(10, 10, 60), darkTheme = true)
        val (_, s, v) = CoverColor.hsv((glow.red * 255).toInt(), (glow.green * 255).toInt(), (glow.blue * 255).toInt())
        assertEquals(0.45, v, 0.01)
        assertTrue(s >= 0.35)
        val pale = CoverColor.forGlow(Color(250, 245, 240), darkTheme = false)
        val (_, _, paleValue) = CoverColor.hsv((pale.red * 255).toInt(), (pale.green * 255).toInt(), (pale.blue * 255).toInt())
        assertEquals(0.85, paleValue, 0.01)
    }

    @Test
    fun aCoverIsReadAt48PixelsWide_EachPixelTheAverageOfItsArea_AsOnThePc() {
        // 96 × 2: pairs of a red and a blue pixel; shrunk to 48 × 1, each pixel is their average.
        val pixels = IntArray(96 * 2) { if (it % 2 == 0) argb(200, 0, 0) else argb(0, 0, 100) }
        val (small, width, height) = CoverColor.shrink(pixels, 96, 2)
        assertEquals(48 to 1, width to height)
        assertTrue(small.all { it == argb(100, 0, 50) })
        // Not a whole number of pixels each (100 → 48): the shares are weighed; a flat picture stays flat.
        val (flat, w2, h2) = CoverColor.shrink(IntArray(100 * 100) { argb(10, 120, 230) }, 100, 100)
        assertEquals(48 to 48, w2 to h2)
        assertTrue(flat.all { it == argb(10, 120, 230) })
        // A small picture is read as it is.
        assertEquals(30, CoverColor.shrink(IntArray(30 * 30), 30, 30).second)
    }

}
