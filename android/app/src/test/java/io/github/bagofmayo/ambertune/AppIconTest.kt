package io.github.bagofmayo.ambertune

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Path
import android.graphics.PorterDuff
import android.graphics.PorterDuffColorFilter
import android.graphics.RectF
import android.graphics.drawable.AdaptiveIconDrawable
import android.graphics.drawable.Drawable
import com.github.takahirom.roborazzi.captureRoboImage
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/**
 * The launcher icon as phones show it: cut to a circle (Pixel and most launchers) and to a rounded square (Samsung
 * and others), at a large and a small size, plus the one-colour version Android 13+ uses for themed icons.
 * The pictures go to app/build/outputs/roborazzi/icon-*.png.
 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
class AppIconTest {
    private val context = RuntimeEnvironment.getApplication()

    private fun icon(): AdaptiveIconDrawable =
        context.getDrawable(R.mipmap.ic_launcher) as AdaptiveIconDrawable

    @Test
    fun theIconIsAdaptive_WithAGoldBackground_AndAMonochromeLayer() {
        val icon = icon()
        assertNotNull(icon.foreground)
        assertNotNull(icon.monochrome)
        val background = icon.background
        val bitmap = render(background, 64, 64)
        assertEquals(0xFFE8B04B.toInt(), bitmap.getPixel(32, 32))
    }

    @Test
    fun theAmberStaysInsideTheSafeZone() {
        // Everything the foreground draws must sit inside the circle of 66 of the 108 units (no mask may cut it).
        val size = 432 // 108 units × 4
        val bitmap = render(icon().foreground, size, size)
        val centre = size / 2f
        val safeRadius = 33f * 4
        var outside = 0
        for (y in 0 until size) for (x in 0 until size) {
            if (Color.alpha(bitmap.getPixel(x, y)) > 8) {
                val dx = x + 0.5f - centre
                val dy = y + 0.5f - centre
                if (dx * dx + dy * dy > safeRadius * safeRadius) outside++
            }
        }
        assertTrue("$outside pixels of the amber are outside the safe zone", outside == 0)
    }

    @Test
    fun theAmberHasItsDarkerRim() {
        // A gradient fill and a plain stroke on one path lose the stroke (make_icons.py draws the rim on its own).
        // The amber's left edge is at (19.84, 73.8) in the 120-unit logo; scaled by 0.52 around (60, 60), then
        // moved to (54, 54): (33.1, 61.2) of 108 units, (132, 245) at 4 pixels a unit.
        val bitmap = render(icon().foreground, 432, 432)
        val rim = bitmap.getPixel(132, 245)
        val distance = Math.abs(Color.red(rim) - 0xC9) + Math.abs(Color.green(rim) - 0x50) + Math.abs(Color.blue(rim) - 0x0E)
        assertTrue("the rim's colour is #%06X".format(rim and 0xFFFFFF), distance < 40)
    }

    @Test
    fun picturesOfTheIcon() {
        for (size in listOf(432, 96)) {
            masked(size, circle = true).captureRoboImage("$SHOTS/icon-circle-$size.png")
            masked(size, circle = false).captureRoboImage("$SHOTS/icon-rounded-$size.png")
        }
        themed(432).captureRoboImage("$SHOTS/icon-themed-432.png")
    }

    // The icon cut to a mask as a launcher does: the layers are 108 units, of which the middle 72 show.
    private fun masked(size: Int, circle: Boolean): Bitmap {
        val icon = icon()
        val bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        canvas.clipPath(mask(size, circle))
        val inset = size / 4 // (108 - 72) / 2 / 72 of the size, on each side
        for (layer in listOf(icon.background, icon.foreground)) {
            layer.setBounds(-inset, -inset, size + inset, size + inset)
            layer.draw(canvas)
        }
        return bitmap
    }

    // Android 13+ themed icon: the one-colour layer in the wallpaper's dark tone on its light tone (here: gold ones).
    private fun themed(size: Int): Bitmap {
        val monochrome = icon().monochrome!!
        val bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        canvas.clipPath(mask(size, circle = true))
        canvas.drawColor(0xFFF7E9CC.toInt())
        val inset = size / 4
        monochrome.setBounds(-inset, -inset, size + inset, size + inset)
        monochrome.colorFilter = PorterDuffColorFilter(0xFF5C3A04.toInt(), PorterDuff.Mode.SRC_IN)
        monochrome.draw(canvas)
        return bitmap
    }

    private fun mask(size: Int, circle: Boolean): Path = Path().apply {
        val r = if (circle) size / 2f else size * 0.22f
        addRoundRect(RectF(0f, 0f, size.toFloat(), size.toFloat()), r, r, Path.Direction.CW)
    }

    private fun render(drawable: Drawable, width: Int, height: Int): Bitmap {
        val bitmap = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888)
        drawable.setBounds(0, 0, width, height)
        drawable.draw(Canvas(bitmap))
        return bitmap
    }
}
