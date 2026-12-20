package io.github.bagofmayo.ambertune.ui

import android.graphics.BitmapFactory
import android.util.LruCache
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import io.github.bagofmayo.ambertune.library.CoverStore
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

/**
 * A cover's main colour, for the glow behind the player: the colour most of the picture has, with colourful parts
 * counting more than gray, black or white ones (a red sleeve on a black background glows red); a picture that's all
 * gray gives its gray. The desktop app's CoverColor, so both apps glow alike.
 */
object CoverColor {
    /** The picture's main colour from its ARGB pixels, or null with no visible pixels. */
    fun prominent(pixels: IntArray): Color? {
        val count = IntArray(512)
        val sumR = LongArray(512)
        val sumG = LongArray(512)
        val sumB = LongArray(512)
        var allR = 0L
        var allG = 0L
        var allB = 0L
        var all = 0L
        for (pixel in pixels) {
            if ((pixel ushr 24) < 128) continue // see-through
            val r = (pixel shr 16) and 0xFF
            val g = (pixel shr 8) and 0xFF
            val b = pixel and 0xFF
            val group = ((r shr 5) shl 6) or ((g shr 5) shl 3) or (b shr 5)
            count[group]++
            sumR[group] += r.toLong()
            sumG[group] += g.toLong()
            sumB[group] += b.toLong()
            allR += r
            allG += g
            allB += b
            all++
        }
        if (all == 0L) return null

        var best = -1
        var bestScore = 0.0
        for (group in 0 until 512) {
            val n = count[group]
            if (n == 0) continue
            val (_, saturation, value) = hsv((sumR[group] / n).toInt(), (sumG[group] / n).toInt(), (sumB[group] / n).toInt())
            // Colourful counts more; near-black and near-white count little (backgrounds, text).
            val score = n * (0.1 + saturation) * (if (value < 0.12) 0.15 else if (value > 0.95 && saturation < 0.08) 0.3 else 1.0)
            if (score > bestScore) {
                bestScore = score
                best = group
            }
        }
        // A small colourful spot doesn't win over a picture that's nearly all one gray: it needs a fair share.
        if (best >= 0 && count[best] >= all / 50) {
            val n = count[best]
            return Color((sumR[best] / n).toInt(), (sumG[best] / n).toInt(), (sumB[best] / n).toInt())
        }
        return Color((allR / all).toInt(), (allG / all).toInt(), (allB / all).toInt())
    }

    /** The picture the colour is read from: 48 pixels wide, as on the PC. */
    const val SAMPLE_WIDTH = 48

    /**
     * [pixels] ([width] × [height], ARGB) made [SAMPLE_WIDTH] wide, each new pixel the average of the area it covers, as
     * the PC's picture decoder shrinks a cover before reading its colour. (Read at another size, a cover of many colours
     * can come out another colour than on the PC.)
     */
    fun shrink(pixels: IntArray, width: Int, height: Int, newWidth: Int = SAMPLE_WIDTH): Triple<IntArray, Int, Int> {
        if (width <= newWidth) return Triple(pixels, width, height)
        val newHeight = max(1, (height.toLong() * newWidth / width).toInt())
        val out = IntArray(newWidth * newHeight)
        val sx = width.toDouble() / newWidth
        val sy = height.toDouble() / newHeight
        for (y in 0 until newHeight) {
            val y0 = y * sy
            val y1 = y0 + sy
            for (x in 0 until newWidth) {
                val x0 = x * sx
                val x1 = x0 + sx
                var a = 0.0
                var r = 0.0
                var g = 0.0
                var b = 0.0
                var area = 0.0
                var yy = y0.toInt()
                while (yy < min(height.toDouble(), y1)) {
                    val fy = min(y1, yy + 1.0) - max(y0, yy.toDouble())
                    var xx = x0.toInt()
                    while (xx < min(width.toDouble(), x1)) {
                        val f = fy * (min(x1, xx + 1.0) - max(x0, xx.toDouble()))
                        if (f > 0) {
                            val p = pixels[yy * width + xx]
                            a += (p ushr 24) * f
                            r += ((p shr 16) and 0xFF) * f
                            g += ((p shr 8) and 0xFF) * f
                            b += (p and 0xFF) * f
                            area += f
                        }
                        xx++
                    }
                    yy++
                }
                fun channel(v: Double) = (v / area).roundToInt().coerceIn(0, 255)
                out[y * newWidth + x] = (channel(a) shl 24) or (channel(r) shl 16) or (channel(g) shl 8) or channel(b)
            }
        }
        return Triple(out, newWidth, newHeight)
    }

    /** The colour made right for a glow: not too dark on the dark theme, not too pale on the light one. */
    fun forGlow(color: Color, darkTheme: Boolean): Color {
        val (hue, s, v) = hsv((color.red * 255).roundToInt(), (color.green * 255).roundToInt(), (color.blue * 255).roundToInt())
        val value = if (darkTheme) v.coerceIn(0.45, 0.8) else v.coerceIn(0.55, 0.85)
        val saturation = if (s > 0.1) max(s, 0.35) else s // a faint tint reads as gray once see-through
        return fromHsv(hue, saturation, value)
    }

    /** Hue 0-360, saturation and value 0-1. */
    fun hsv(r255: Int, g255: Int, b255: Int): Triple<Double, Double, Double> {
        val r = r255 / 255.0
        val g = g255 / 255.0
        val b = b255 / 255.0
        val most = max(r, max(g, b))
        val least = min(r, min(g, b))
        val delta = most - least
        val hue = when {
            delta == 0.0 -> 0.0
            most == r -> 60 * ((((g - b) / delta) % 6 + 6) % 6)
            most == g -> 60 * ((b - r) / delta + 2)
            else -> 60 * ((r - g) / delta + 4)
        }
        return Triple(hue, if (most == 0.0) 0.0 else delta / most, most)
    }

    fun fromHsv(hue: Double, saturation: Double, value: Double): Color {
        val c = value * saturation
        val x = c * (1 - abs(hue / 60 % 2 - 1))
        val m = value - c
        val (r, g, b) = when ((hue % 360)) {
            in 0.0..<60.0 -> Triple(c, x, 0.0)
            in 60.0..<120.0 -> Triple(x, c, 0.0)
            in 120.0..<180.0 -> Triple(0.0, c, x)
            in 180.0..<240.0 -> Triple(0.0, x, c)
            in 240.0..<300.0 -> Triple(x, 0.0, c)
            else -> Triple(c, 0.0, x)
        }
        fun channel(v: Double) = ((v + m).coerceIn(0.0, 1.0) * 255).roundToInt()
        return Color(channel(r), channel(g), channel(b))
    }
}

/** The big covers and their colours, kept in memory for the few songs around the playing one. */
object BigCovers {
    private val pictures = LruCache<String, ImageBitmap>(6)
    private val colours = LruCache<String, Color>(200)

    fun cached(name: String): ImageBitmap? = pictures.get(name)

    fun cachedColour(name: String): Color? = colours.get(name)

    /** Loads a big cover (call it away from the screen's thread). */
    fun load(store: CoverStore, name: String): ImageBitmap? {
        pictures.get(name)?.let { return it }
        val bytes = runCatching { store.bigFile(name).readBytes() }.getOrNull() ?: return null
        val bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.asImageBitmap() ?: return null
        pictures.put(name, bitmap)
        return bitmap
    }

    /**
     * The cover's main colour, read as the PC reads it: the big picture shrunk to 48 pixels wide (call it away from the
     * screen's thread).
     */
    fun colour(store: CoverStore, name: String): Color? {
        colours.get(name)?.let { return it }
        val file = store.bigFile(name).takeIf { it.exists() } ?: store.smallFile(name)
        val bytes = runCatching { file.readBytes() }.getOrNull() ?: return null
        val bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.size) ?: return null
        val pixels = IntArray(bitmap.width * bitmap.height)
        bitmap.getPixels(pixels, 0, bitmap.width, 0, 0, bitmap.width, bitmap.height)
        val (small, _, _) = CoverColor.shrink(pixels, bitmap.width, bitmap.height)
        val colour = CoverColor.prominent(small) ?: return null
        colours.put(name, colour)
        return colour
    }
}
