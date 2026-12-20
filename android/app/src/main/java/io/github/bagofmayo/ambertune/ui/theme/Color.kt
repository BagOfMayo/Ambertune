package io.github.bagofmayo.ambertune.ui.theme

import androidx.compose.ui.graphics.Color

// The desktop app's colours (desktop/src/Ambertune.App/Themes/Dark.xaml and Light.xaml), so both apps look alike.

/** The dark theme: near-black surfaces and the warm gold accent. */
internal object DarkPalette {
    val Accent = Color(0xFFE8B04B)
    val AccentPressed = Color(0xFFCC9533)
    val OnAccent = Color(0xFF16130C)
    val Background = Color(0xFF121214)
    val Sidebar = Color(0xFF0B0B0D)
    val PlayerBar = Color(0xFF0E0E10)
    val Surface = Color(0xFF1A1A1D)
    val SurfaceHover = Color(0xFF222226)
    val SurfaceSelected = Color(0xFF2C2C31)
    val RowSelected = Color(0xFF3D3526)
    val Popup = Color(0xFF242428)
    val PopupBorder = Color(0xFF38383F)
    val Divider = Color(0xFF242428)
    val TextPrimary = Color(0xFFF4F4F5)
    val TextSecondary = Color(0xFFA1A1AA)
    val TextMuted = Color(0xFF71717A)
    val Error = Color(0xFFF87171)
    val ErrorBackground = Color(0xFF3A1E21)
}

/** The light theme: white surfaces and a deeper gold, so text and icons in it stay readable. */
internal object LightPalette {
    val Accent = Color(0xFFA16207)
    val AccentPressed = Color(0xFF7C4E08)
    val OnAccent = Color(0xFFFFFFFF)
    val Background = Color(0xFFFFFFFF)
    val Sidebar = Color(0xFFF4F4F5)
    val PlayerBar = Color(0xFFFAFAFA)
    val Surface = Color(0xFFF4F4F5)
    val SurfaceHover = Color(0xFFEAEAEC)
    val SurfaceSelected = Color(0xFFDFDFE3)
    val RowSelected = Color(0xFFF7E9CC)
    val Popup = Color(0xFFFFFFFF)
    val PopupBorder = Color(0xFFD9D9DE)
    val Divider = Color(0xFFE4E4E7)
    val TextPrimary = Color(0xFF18181B)
    val TextSecondary = Color(0xFF52525B)
    val TextMuted = Color(0xFF67676F)
    val Error = Color(0xFFB91C1C)
    val ErrorBackground = Color(0xFFFDECEC)
}
