package io.github.bagofmayo.ambertune.ui.theme

import androidx.compose.ui.graphics.Color
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt

/** The colours one accent gives in one theme. */
data class AccentColors(val accent: Color, val pressed: Color, val onAccent: Color, val rowSelected: Color)

/** An accent to choose in Settings: a preset with its shade for each theme. */
data class AccentPreset(val key: String, val name: String, val dark: Color, val light: Color)

/**
 * The accent colour (Settings › Appearance), as the PC's AccentPalette: gold (the default), a preset, the phone's own
 * colour (Android 12 and later), or any colour. The setting is "" (gold), a preset's key ("blue"), "phone", or
 * "#RRGGBB". From one colour come a shade for each theme (light enough to read on the dark theme, dark enough on
 * white), its pressed shade, black or white for text on it, and the selected-row tint.
 */
object AccentPalette {
    const val GOLD = ""
    const val PHONE = "phone"

    private val darkBackground = Color(0xFF121214)
    private val darkText = Color(0xFF16130C)

    /** The presets, gold first (the PC's, whose shades already suit both themes). */
    val presets = listOf(
        AccentPreset(GOLD, "Gold", Color(0xFFE8B04B), Color(0xFFA16207)),
        AccentPreset("blue", "Blue", Color(0xFF8BBEFF), Color(0xFF3E74B8)),
        AccentPreset("red", "Red", Color(0xFFFF9B93), Color(0xFFAE534E)),
        AccentPreset("green", "Green", Color(0xFF77D38C), Color(0xFF33864B)),
        AccentPreset("purple", "Purple", Color(0xFFCFA4FF), Color(0xFF835EAB)),
        AccentPreset("orange", "Orange", Color(0xFFFFA069), Color(0xFFA95A29)),
        AccentPreset("teal", "Teal", Color(0xFF49D1D8), Color(0xFF018388)),
        AccentPreset("pink", "Pink", Color(0xFFFA96C7), Color(0xFFA6527D)),
    )

    fun isCustom(setting: String?) = parse(setting) != null

    /** The setting tidied: a known preset key, "phone", "#RRGGBB", or "" (gold) for anything else. */
    fun normalize(setting: String?): String {
        val value = setting.orEmpty().trim().lowercase()
        if (value == PHONE || presets.any { it.key == value }) return value
        return parse(value)?.let(::toHex) ?: GOLD
    }

    /** The colours for [setting] in the dark or light theme; null for gold (the themes' own). [phone]: the phone's colour. */
    fun colorsFor(setting: String?, dark: Boolean, phone: Color? = null): AccentColors? {
        val value = normalize(setting)
        if (value == GOLD) return null
        val preset = presets.firstOrNull { it.key == value }
        val (darkShade, lightShade) = if (preset != null) {
            preset.dark to preset.light
        } else {
            val picked = if (value == PHONE) phone else parse(value)
            shades(picked ?: return null)
        }
        return build(if (dark) darkShade else lightShade, darkShade, dark)
    }

    /** The accent as shown in the theme (for swatches). */
    fun shown(setting: String?, dark: Boolean, phone: Color? = null): Color =
        colorsFor(setting, dark, phone)?.accent ?: if (dark) presets[0].dark else presets[0].light

    /** The colour behind a setting, before it's fitted to a theme. */
    fun base(setting: String?, phone: Color? = null): Color {
        val value = normalize(setting)
        presets.firstOrNull { it.key == value }?.let { return it.dark }
        if (value == PHONE) return phone ?: presets[0].dark
        return parse(value) ?: presets[0].dark
    }

    /** "#RRGGBB" (or "RRGGBB", "#RGB") → the colour. */
    fun parse(text: String?): Color? {
        var hex = text.orEmpty().trim().trimStart('#')
        if (hex.length == 3) hex = hex.map { "$it$it" }.joinToString("")
        if (hex.length != 6) return null
        val rgb = hex.toIntOrNull(16) ?: return null
        return Color(0xFF000000.toInt() or rgb)
    }

    fun toHex(color: Color): String = "#%02X%02X%02X".format(channel(color.red), channel(color.green), channel(color.blue))

    /** A colour of the given hue (0–360), as colourful and as light as the presets. */
    fun fromHue(hue: Double): Color = fromHsl(hue, 0.85, 0.62)

    fun hueOf(color: Color): Double = toHsl(color).first

    /** WCAG contrast ratio (1–21). */
    fun contrast(a: Color, b: Color): Double {
        val la = luminance(a)
        val lb = luminance(b)
        return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)
    }

    // A picked colour → a shade for the dark theme (lightened until it reads well on the dark background) and one for
    // the light theme (darkened until it reads on white). Hue and colourfulness stay.
    private fun shades(picked: Color): Pair<Color, Color> {
        val (h, s, l) = toHsl(picked)
        var dark = picked
        var light = l
        while (contrast(dark, darkBackground) < 6.0 && light < 0.95) {
            dark = fromHsl(h, s, light)
            light += 0.01
        }
        var onWhite = picked
        light = l
        while (contrast(onWhite, Color.White) < 4.5 && light > 0.05) {
            onWhite = fromHsl(h, s, light)
            light -= 0.01
        }
        return dark to onWhite
    }

    private fun build(accent: Color, darkShade: Color, dark: Boolean): AccentColors {
        val (h, s, l) = toHsl(accent)
        val pressed = if (dark && l + 0.08 <= 0.92) fromHsl(h, s, max(0.05, l - 0.08)) else fromHsl(h, s, max(0.03, l - 0.10))
        val onAccent = if (contrast(accent, darkText) >= contrast(accent, Color.White)) darkText else Color.White
        // Selected rows: the accent's bright shade over the background, faint (as the gold ones).
        val background = if (dark) darkBackground else Color.White
        val source = if (dark || contrast(darkShade, Color.White) >= 1.4) darkShade else accent
        return AccentColors(accent, pressed, onAccent, tint(background, source, if (dark) 0.21 else 0.28, 1.15))
    }

    private fun tint(background: Color, color: Color, start: Double, minContrast: Double): Color {
        var amount = start
        var tint = mix(background, color, amount)
        while (contrast(tint, background) < minContrast && amount < 0.6) {
            amount += 0.02
            tint = mix(background, color, amount)
        }
        return tint
    }

    private fun channel(v: Float) = (v * 255).roundToInt().coerceIn(0, 255)

    private fun mix(from: Color, to: Color, amount: Double) = Color(
        red = ((channel(from.red) + (channel(to.red) - channel(from.red)) * amount).roundToInt()) / 255f,
        green = ((channel(from.green) + (channel(to.green) - channel(from.green)) * amount).roundToInt()) / 255f,
        blue = ((channel(from.blue) + (channel(to.blue) - channel(from.blue)) * amount).roundToInt()) / 255f,
    )

    private fun luminance(c: Color): Double {
        fun ch(v: Float): Double {
            val x = channel(v) / 255.0
            return if (x <= 0.03928) x / 12.92 else ((x + 0.055) / 1.055).pow(2.4)
        }
        return 0.2126 * ch(c.red) + 0.7152 * ch(c.green) + 0.0722 * ch(c.blue)
    }

    private fun toHsl(c: Color): Triple<Double, Double, Double> {
        val r = channel(c.red) / 255.0
        val g = channel(c.green) / 255.0
        val b = channel(c.blue) / 255.0
        val mx = max(r, max(g, b))
        val mn = min(r, min(g, b))
        val l = (mx + mn) / 2
        if (mx - mn < 1e-9) return Triple(0.0, 0.0, l)
        val d = mx - mn
        val s = if (l > 0.5) d / (2 - mx - mn) else d / (mx + mn)
        val h = when (mx) {
            r -> (g - b) / d + (if (g < b) 6 else 0)
            g -> (b - r) / d + 2
            else -> (r - g) / d + 4
        }
        return Triple(h * 60, s, l)
    }

    private fun fromHsl(hue: Double, s: Double, l: Double): Color {
        val h = ((hue % 360) + 360) % 360 / 360
        if (s <= 0) {
            val grey = (l * 255).roundToInt() / 255f
            return Color(grey, grey, grey)
        }
        val q = if (l < 0.5) l * (1 + s) else l + s - l * s
        val p = 2 * l - q
        fun hue2(t0: Double): Double {
            val t = if (t0 < 0) t0 + 1 else if (t0 > 1) t0 - 1 else t0
            return when {
                t < 1.0 / 6 -> p + (q - p) * 6 * t
                t < 0.5 -> q
                t < 2.0 / 3 -> p + (q - p) * (2.0 / 3 - t) * 6
                else -> p
            }
        }
        fun c(v: Double) = (v * 255).roundToInt().coerceIn(0, 255) / 255f
        return Color(c(hue2(h + 1.0 / 3)), c(hue2(h)), c(hue2(h - 1.0 / 3)))
    }
}
