package io.github.bagofmayo.ambertune

import android.content.Intent
import android.graphics.Color
import android.os.Build
import android.os.Bundle
import androidx.activity.SystemBarStyle
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.bagofmayo.ambertune.playback.PlaybackSettingsStore
import io.github.bagofmayo.ambertune.ui.theme.AppTheme
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.setValue
import androidx.core.splashscreen.SplashScreen.Companion.installSplashScreen
import io.github.bagofmayo.ambertune.library.LibraryViewModel
import io.github.bagofmayo.ambertune.playback.PlaybackService
import io.github.bagofmayo.ambertune.playback.PlayerViewModel
import io.github.bagofmayo.ambertune.ui.AmbertuneApp
import io.github.bagofmayo.ambertune.ui.theme.AmbertuneTheme

/** The app's one window. Everything in it is drawn with Compose. */
class MainActivity : ComponentActivity() {
    private val library: LibraryViewModel by viewModels()
    private val player: PlayerViewModel by viewModels()
    private val pairing: io.github.bagofmayo.ambertune.pairing.PairingViewModel by viewModels()

    /** Goes up each time the notification or lock screen is tapped: the full player opens. */
    private var openPlayerRequests by mutableIntStateOf(0)

    override fun onCreate(savedInstanceState: Bundle?) {
        // The logo on the app's background while it starts, until the library database has been read.
        installSplashScreen().setKeepOnScreenCondition { !library.state.value.loaded }
        super.onCreate(savedInstanceState)
        AppLog.init(this)
        enableEdgeToEdge() // the app draws behind the status and navigation bars, as Android 15+ expects
        if (savedInstanceState == null && intent.opensPlayer()) openPlayerRequests++
        if (savedInstanceState == null) intent.said()?.let(player::playSaid)
        val store = PlaybackSettingsStore(applicationContext)
        setContent {
            // Settings › Appearance: the theme and the accent colour, applied at once.
            val prefs by remember { store.changes() }.collectAsStateWithLifecycle(store.read())
            val dark = when (prefs.theme) {
                AppTheme.Dark -> true
                AppTheme.Light -> false
                AppTheme.System -> isSystemInDarkTheme()
            }
            // The status and navigation bars' icons follow the app's theme, not the phone's.
            LaunchedEffect(dark) {
                val style = if (dark) SystemBarStyle.dark(Color.TRANSPARENT) else SystemBarStyle.light(Color.TRANSPARENT, Color.TRANSPARENT)
                enableEdgeToEdge(statusBarStyle = style, navigationBarStyle = style)
            }
            AmbertuneTheme(darkTheme = dark, accent = prefs.accent, phoneAccent = phoneAccent()) {
                AmbertuneApp(library, player, openPlayerRequests, pairing)
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.opensPlayer()) openPlayerRequests++
        intent.said()?.let(player::playSaid)
    }

    /** The phone's own accent colour (Android 12 and later: from the wallpaper or the user's pick), for "Phone's colour". */
    private fun phoneAccent(): androidx.compose.ui.graphics.Color? =
        if (Build.VERSION.SDK_INT >= 31) androidx.compose.ui.graphics.Color(getColor(android.R.color.system_accent1_500)) else null

    private fun Intent?.opensPlayer() = this?.getBooleanExtra(PlaybackService.EXTRA_OPEN_PLAYER, false) == true

    // What was said in "Hey Google, play … on Ambertune" ("" for just "play music"), or null: not a voice request (or
    // an old one, replayed because the app was opened again from the recent apps).
    private fun Intent?.said(): String? =
        if (this?.action == android.provider.MediaStore.INTENT_ACTION_MEDIA_PLAY_FROM_SEARCH && flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0) {
            getStringExtra(android.app.SearchManager.QUERY).orEmpty()
        } else {
            null
        }
}
