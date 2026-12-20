package io.github.bagofmayo.ambertune.ui.theme

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable

/**
 * Ambertune's look: the desktop app's colours in Material 3's roles, dark or light, with the accent colour chosen in
 * Settings › Appearance (gold unless another is chosen; [phoneAccent] is the phone's own colour, Android 12 and later).
 */
@Composable
fun AmbertuneTheme(
    darkTheme: Boolean = isSystemInDarkTheme(),
    accent: String = AccentPalette.GOLD,
    phoneAccent: androidx.compose.ui.graphics.Color? = null,
    content: @Composable () -> Unit,
) {
    val base = if (darkTheme) DarkColors else LightColors
    val colors = androidx.compose.runtime.remember(darkTheme, accent, phoneAccent) {
        val picked = AccentPalette.colorsFor(accent, darkTheme, phoneAccent) ?: return@remember base
        val other = AccentPalette.colorsFor(accent, !darkTheme, phoneAccent)?.accent ?: base.inversePrimary
        base.copy(
            primary = picked.accent,
            onPrimary = picked.onAccent,
            primaryContainer = picked.rowSelected,
            inversePrimary = other,
            secondary = picked.accent,
            onSecondary = picked.onAccent,
            secondaryContainer = picked.rowSelected,
            tertiary = picked.pressed,
            onTertiary = picked.onAccent,
            surfaceTint = picked.accent,
        )
    }
    MaterialTheme(
        colorScheme = colors,
        typography = Typography(),
        content = content,
    )
}

/** The app's colours: dark, light, or as the phone is set (the PC's "Same as Windows"). */
enum class AppTheme { System, Dark, Light }

internal val DarkColors: ColorScheme = darkColorScheme(
    primary = DarkPalette.Accent,
    onPrimary = DarkPalette.OnAccent,
    primaryContainer = DarkPalette.RowSelected,
    onPrimaryContainer = DarkPalette.TextPrimary,
    inversePrimary = LightPalette.Accent,
    secondary = DarkPalette.Accent,
    onSecondary = DarkPalette.OnAccent,
    secondaryContainer = DarkPalette.RowSelected,
    onSecondaryContainer = DarkPalette.TextPrimary,
    tertiary = DarkPalette.AccentPressed,
    onTertiary = DarkPalette.OnAccent,
    background = DarkPalette.Background,
    onBackground = DarkPalette.TextPrimary,
    surface = DarkPalette.Background,
    onSurface = DarkPalette.TextPrimary,
    surfaceVariant = DarkPalette.Surface,
    onSurfaceVariant = DarkPalette.TextSecondary,
    surfaceTint = DarkPalette.Accent,
    surfaceContainerLowest = DarkPalette.Sidebar,
    surfaceContainerLow = DarkPalette.PlayerBar,
    surfaceContainer = DarkPalette.Surface,
    surfaceContainerHigh = DarkPalette.SurfaceHover,
    surfaceContainerHighest = DarkPalette.SurfaceSelected,
    surfaceBright = DarkPalette.Popup,
    surfaceDim = DarkPalette.Sidebar,
    outline = DarkPalette.PopupBorder,
    outlineVariant = DarkPalette.Divider,
    error = DarkPalette.Error,
    errorContainer = DarkPalette.ErrorBackground,
    onErrorContainer = DarkPalette.Error,
    scrim = DarkPalette.Sidebar,
)

internal val LightColors: ColorScheme = lightColorScheme(
    primary = LightPalette.Accent,
    onPrimary = LightPalette.OnAccent,
    primaryContainer = LightPalette.RowSelected,
    onPrimaryContainer = LightPalette.TextPrimary,
    inversePrimary = DarkPalette.Accent,
    secondary = LightPalette.Accent,
    onSecondary = LightPalette.OnAccent,
    secondaryContainer = LightPalette.RowSelected,
    onSecondaryContainer = LightPalette.TextPrimary,
    tertiary = LightPalette.AccentPressed,
    onTertiary = LightPalette.OnAccent,
    background = LightPalette.Background,
    onBackground = LightPalette.TextPrimary,
    surface = LightPalette.Background,
    onSurface = LightPalette.TextPrimary,
    surfaceVariant = LightPalette.Surface,
    onSurfaceVariant = LightPalette.TextSecondary,
    surfaceTint = LightPalette.Accent,
    surfaceContainerLowest = LightPalette.Background,
    surfaceContainerLow = LightPalette.PlayerBar,
    surfaceContainer = LightPalette.Surface,
    surfaceContainerHigh = LightPalette.SurfaceHover,
    surfaceContainerHighest = LightPalette.SurfaceSelected,
    surfaceBright = LightPalette.Popup,
    surfaceDim = LightPalette.Sidebar,
    outline = LightPalette.PopupBorder,
    outlineVariant = LightPalette.Divider,
    error = LightPalette.Error,
    errorContainer = LightPalette.ErrorBackground,
    onErrorContainer = LightPalette.Error,
)

/**
 * Switches: when off, the knob and edge are the secondary text colour instead of Material's dim outline grey, so an
 * off switch still looks like something to press.
 */
@androidx.compose.runtime.Composable
fun ambertuneSwitchColors(): androidx.compose.material3.SwitchColors {
    val colors = MaterialTheme.colorScheme
    return androidx.compose.material3.SwitchDefaults.colors(
        uncheckedThumbColor = colors.onSurfaceVariant,
        uncheckedBorderColor = colors.onSurfaceVariant,
        uncheckedTrackColor = colors.surfaceContainerHighest,
    )
}
