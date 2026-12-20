package io.github.bagofmayo.ambertune

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Shader
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onFirst
import androidx.compose.ui.test.onAllNodesWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.click
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipeUp
import androidx.compose.ui.test.hasText
import androidx.compose.foundation.layout.padding
import androidx.compose.ui.unit.dp
import androidx.media3.common.Player
import com.github.takahirom.roborazzi.ExperimentalRoborazziApi
import com.github.takahirom.roborazzi.captureRoboImage
import com.github.takahirom.roborazzi.captureScreenRoboImage
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.ScanStatus
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.SongsView
import io.github.bagofmayo.ambertune.playback.PlaybackPrefs
import io.github.bagofmayo.ambertune.playback.PlayerActions
import io.github.bagofmayo.ambertune.playback.PlayerState
import io.github.bagofmayo.ambertune.playback.Progress
import io.github.bagofmayo.ambertune.playback.QueueEntry
import io.github.bagofmayo.ambertune.playback.SoundSettings
import io.github.bagofmayo.ambertune.ui.BigCovers
import io.github.bagofmayo.ambertune.ui.CoverCache
import io.github.bagofmayo.ambertune.ui.EqualizerPanel
import io.github.bagofmayo.ambertune.ui.FullPlayer
import io.github.bagofmayo.ambertune.ui.MiniPlayer
import io.github.bagofmayo.ambertune.ui.PhoneVolumeNow
import io.github.bagofmayo.ambertune.ui.QueueScreen
import io.github.bagofmayo.ambertune.ui.SettingsScreen
import io.github.bagofmayo.ambertune.ui.SleepTimerSheet
import io.github.bagofmayo.ambertune.playback.SleepTimer
import androidx.compose.runtime.collectAsState
import io.github.bagofmayo.ambertune.ui.SongsActions
import io.github.bagofmayo.ambertune.ui.SongsScreen
import io.github.bagofmayo.ambertune.ui.theme.AmbertuneTheme
import org.junit.Assert.assertEquals
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.ByteArrayOutputStream

/**
 * The player's screens (mini player, full player, queue), Settings and the equalizer, drawn off-screen with made-up
 * songs and covers. The pictures go to app/build/outputs/roborazzi.
 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
@OptIn(ExperimentalRoborazziApi::class)
class PlayerScreenshotTest {
    @get:Rule
    val compose = createComposeRule()

    @get:Rule
    val temp = TemporaryFolder()

    private lateinit var covers: CoverStore
    private lateinit var songs: List<Song>

    @Before
    fun makeSongs() {
        covers = CoverStore(temp.newFolder("covers"))
        val tidal = covers.save(picture(0xFFB45309, 0xFF1E3A8A))
        val orbit = covers.save(picture(0xFF111827, 0xFFDB2777))
        val moss = covers.save(picture(0xFF16A34A, 0xFFA3E635))
        val list = ArrayList<Song>()
        listOf("Low Tide", "Saltwater", "Lighthouse Keeper", "Driftwood", "Undertow", "Sea Glass").forEachIndexed { i, title ->
            list += Song("content://test/t$i", "Copper Coast/Tidal/$title.mp3", title, "Copper Coast", "Tidal", track = i + 1, durationMs = 180_000L + i * 13_000, cover = tidal)
        }
        listOf("Launch Window", "Zero Gravity", "Apogee", "Re-entry").forEachIndexed { i, title ->
            list += Song("content://test/o$i", "Paper Satellites/Orbit/$title.mp3", title, "Paper Satellites", "Orbit", track = i + 1, durationMs = 200_000L + i * 9_000, cover = orbit)
        }
        listOf("Morning Dew", "Paper Boats", "Lanterns").forEachIndexed { i, title ->
            list += Song("content://test/m$i", "The Quiet Ferns/Moss & Light/$title.mp3", title, "The Quiet Ferns", "Moss & Light", track = i + 1, durationMs = 170_000L + i * 21_000, cover = moss)
        }
        songs = list
        // On a phone the covers load in the background; here they're loaded first so the pictures have them.
        for (name in listOf(tidal, orbit, moss)) {
            CoverCache.load(covers, name)
            BigCovers.load(covers, name)
            BigCovers.colour(covers, name)
        }
    }

    private fun picture(from: Long, to: Long): ByteArray {
        val bitmap = Bitmap.createBitmap(600, 600, Bitmap.Config.ARGB_8888)
        val paint = Paint().apply { shader = LinearGradient(0f, 0f, 600f, 600f, from.toInt(), to.toInt(), Shader.TileMode.CLAMP) }
        Canvas(bitmap).drawRect(0f, 0f, 600f, 600f, paint)
        return ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    }

    private fun entry(index: Int) = songs[index].let { QueueEntry(index, it.uri, it.title, it.artist, it.album, it.cover, it.durationMs) }

    private fun state(current: Int = 2, playing: Boolean = true, shuffle: Boolean = false, repeat: Int = Player.REPEAT_MODE_OFF) =
        PlayerState(entry(current), playing, shuffle, repeat, songs.indices.map(::entry), current)

    /** A player that does what the buttons ask, for the screens to show it. */
    private class FakePlayer(start: PlayerState) : PlayerActions {
        var state by mutableStateOf(start)
        val moves = ArrayList<Pair<Int, Int>>()
        var seekedTo = -1L

        override fun playPause() {
            state = state.copy(playing = !state.playing)
        }

        override fun next() {}
        override fun previous() {}
        override fun seekTo(positionMs: Long) {
            seekedTo = positionMs
        }

        override fun toggleShuffle() {
            state = state.copy(shuffle = !state.shuffle)
        }

        override fun cycleRepeat() {
            state = state.copy(
                repeatMode = when (state.repeatMode) {
                    Player.REPEAT_MODE_OFF -> Player.REPEAT_MODE_ALL
                    Player.REPEAT_MODE_ALL -> Player.REPEAT_MODE_ONE
                    else -> Player.REPEAT_MODE_OFF
                },
            )
        }

        override fun playQueued(index: Int) {}
        override fun removeQueued(index: Int) {}
        override fun moveQueued(from: Int, to: Int) {
            moves += from to to
        }
    }

    @Test
    fun miniPlayerUnderTheSongs() {
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                SongsScreen(
                    songs = songs, total = songs.size, view = SongsView(), scan = ScanStatus.Idle, folderName = "Music", covers = covers,
                    playingUri = songs[2].uri,
                    actions = object : SongsActions {
                        override fun search(query: String) {}
                        override fun sortBy(sort: io.github.bagofmayo.ambertune.library.SongSort) {}
                        override fun rescan() {}
                        override fun changeFolder() {}
                    },
                    bottomBar = { MiniPlayer(state(), Progress(64_000, 206_000), covers, true, FakePlayer(state()), onOpen = {}) },
                )
            }
        }
        compose.onNodeWithTag("mini player").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/player-mini-dark.png")
    }

    @Test
    fun miniPlayerLight() {
        var opened = false
        compose.setContent {
            AmbertuneTheme(darkTheme = false) {
                MiniPlayer(state(current = 7, playing = false), Progress(30_000, 209_000), covers, true, FakePlayer(state()), onOpen = { opened = true })
            }
        }
        compose.onNodeWithTag("mini player").captureRoboImage("$SHOTS/player-mini-light.png")
        compose.onNodeWithText("Zero Gravity").performClick()
        assertEquals(true, opened)
    }

    private fun showFull(dark: Boolean, player: FakePlayer, glow: Boolean = true) {
        compose.setContent {
            AmbertuneTheme(darkTheme = dark) {
                FullPlayer(
                    state = player.state, progress = Progress(64_000, 206_000), covers = covers, glowOn = glow, equalizerOn = true,
                    actions = player, onClose = {}, onQueue = {}, onEqualizer = {},
                )
            }
        }
    }

    @Test
    fun fullPlayerDark() {
        showFull(dark = true, FakePlayer(state()))
        compose.onNodeWithText("Lighthouse Keeper").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/player-full-dark.png")
    }

    @Test
    fun fullPlayerLight() {
        showFull(dark = false, FakePlayer(state(current = 11)))
        compose.onRoot().captureRoboImage("$SHOTS/player-full-light.png")
    }

    @Test
    fun fullPlayerWithoutTheCoverColour() {
        showFull(dark = true, FakePlayer(state(current = 7)), glow = false)
        compose.onRoot().captureRoboImage("$SHOTS/player-full-no-glow-dark.png")
    }

    @Test
    fun shuffleRepeatAndPause() {
        val player = FakePlayer(state())
        showFull(dark = true, player)
        compose.onNodeWithContentDescription("Shuffle: off").performClick()
        compose.onNodeWithContentDescription("Repeat: off").performClick()
        compose.onNodeWithContentDescription("Repeat: all songs").performClick()
        compose.onNodeWithTag("play").performClick()
        assertEquals(true, player.state.shuffle)
        assertEquals(Player.REPEAT_MODE_ONE, player.state.repeatMode)
        compose.onNodeWithContentDescription("Shuffle: on").assertIsDisplayed()
        compose.onNodeWithContentDescription("Repeat: this song").assertIsDisplayed()
        compose.onNodeWithContentDescription("Play").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/player-full-shuffle-repeat-one-dark.png")
        // A tap on the seek bar jumps there (half way: half of 3:26).
        compose.onNodeWithTag("seek bar").performTouchInput { click(Offset(width / 2f, height / 2f)) }
        assertEquals(103_000.0, player.seekedTo.toDouble(), 1_000.0)
    }

    @Test
    fun queue() {
        val player = FakePlayer(state())
        compose.setContent { AmbertuneTheme(darkTheme = true) { QueueScreen(player.state, covers, player, onBack = {}) } }
        compose.onNodeWithText("Song 3 of 13").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/queue-dark.png")
    }

    @Test
    fun movingASongInTheQueue() {
        val player = FakePlayer(state(current = 0))
        compose.setContent { AmbertuneTheme(darkTheme = false) { QueueScreen(player.state, covers, player, onBack = {}) } }
        // The handle of the second song, dragged down three rows (64 dp each).
        compose.onNodeWithTag("queue list").performTouchInput {
            val row = 64.dp.toPx()
            val x = width - 20.dp.toPx()
            down(Offset(x, row * 1.5f))
            moveTo(Offset(x, row * 2.5f))
            moveTo(Offset(x, row * 4.5f))
        }
        compose.onRoot().captureRoboImage("$SHOTS/queue-moving-light.png")
        compose.onNodeWithTag("queue list").performTouchInput { up() }
        assertEquals(listOf(1 to 4), player.moves)
    }

    @Test
    fun shuffledQueueCanBeMovedAndCleared() {
        // Shuffled, songs still move (in the shuffled order); Clear queue is at the top.
        val player = FakePlayer(state(shuffle = true))
        var cleared = 0
        compose.setContent { AmbertuneTheme(darkTheme = true) { QueueScreen(player.state, covers, player, onBack = {}, onClear = { cleared++ }) } }
        compose.onAllNodesWithContentDescription("Drag to move").onFirst().assertExists()
        compose.onNodeWithTag("clear queue").performClick()
        assertEquals(1, cleared)
    }

    private fun showSettings(dark: Boolean, start: PlaybackPrefs, volume: PhoneVolumeNow = PhoneVolumeNow(-6.0)): () -> PlaybackPrefs {
        var latest = start
        compose.setContent {
            var prefs by remember { mutableStateOf(start) }
            AmbertuneTheme(darkTheme = dark) {
                SettingsScreen(
                    allOpen = true, prefs = prefs, volume = volume,
                    onChange = {
                        prefs = it
                        latest = it
                    },
                    onPreview = {}, onBack = {},
                )
            }
        }
        // Appearance comes first now (the PC's order): folded, Playback's options are where these tests look.
        compose.onNodeWithTag("section Appearance").performClick()
        return { latest }
    }

    @Test
    fun settingsDark() {
        showSettings(dark = true, PlaybackPrefs(skipSilence = true))
        compose.onNodeWithText("The speaker button plays it at exactly -60 dB, however the phone's volume is set.").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/settings-dark.png")
        compose.onNodeWithTag("settings").performTouchInput { swipeUp() }
        compose.onRoot().captureRoboImage("$SHOTS/settings-bottom-dark.png")
    }

    @Test
    fun settingsLightWithTheVolumeCounted() {
        showSettings(dark = false, PlaybackPrefs(skipSilence = true, silenceFollowsVolume = true, crossfadeSeconds = 5), PhoneVolumeNow(-20.0))
        compose.onNodeWithText("At your volume now (the phone at -20 dB): what's quieter than -40 dB in the file is skipped.").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/settings-volume-light.png")
    }

    @Test
    fun settingsOff() {
        showSettings(dark = true, PlaybackPrefs())
        compose.onRoot().captureRoboImage("$SHOTS/settings-off-dark.png")
    }

    @Test
    fun theSilenceLevelTakesDigitsOnly() {
        val prefs = showSettings(dark = true, PlaybackPrefs(skipSilence = true))
        compose.onNodeWithTag("silence level").performTextReplacement("7")
        compose.onNodeWithText("Enter how quiet counts as silence: a number from 20 to 90 (it means -20 to -90 dB; 60 at first).").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/settings-level-error-dark.png")
        compose.onNodeWithTag("silence level").performTextReplacement("-75")
        assertEquals(-75, prefs().silenceLevel) // the minus is outside the box: "-75" is read as 75, meaning -75
        compose.onNodeWithText("The speaker button plays it at exactly -75 dB, however the phone's volume is set.").assertIsDisplayed()
    }

    @Test
    fun theCountVolumeOptionIsInsideSkipSilence() {
        val prefs = showSettings(dark = true, PlaybackPrefs(skipSilence = false))
        compose.onNodeWithTag("count volume").performClick() // off while Skip silence is off
        assertEquals(false, prefs().silenceFollowsVolume)
        compose.onNodeWithTag("skip silence").performClick()
        compose.onNodeWithTag("count volume").performClick()
        assertEquals(true, prefs().silenceFollowsVolume)
    }

    @Test
    fun resetToDefaultsPerSection() {
        val prefs = showSettings(dark = true, PlaybackPrefs(skipSilence = true, crossfadeSeconds = 6, sound = SoundSettings(equalizerOn = true, mono = true)))
        compose.onNodeWithTag("settings").performTouchInput { swipeUp() }
        compose.onAllNodes(hasText("Reset to defaults"))[0].performSemanticsAction(SemanticsActions.OnClick) // Playback
        assertEquals(false, prefs().skipSilence)
        assertEquals(0, prefs().crossfadeSeconds)
        assertEquals(true, prefs().sound.mono) // Sound is reset by its own button
    }

    @Test
    fun equalizerDark() {
        var sound by mutableStateOf(SoundSettings(equalizerOn = true, gains = SoundSettings.PRESETS.first { it.first == "Rock" }.second))
        compose.setContent { AmbertuneTheme(darkTheme = true) { OnSheet { EqualizerPanel(sound, onChange = { sound = it }) } } }
        compose.onNodeWithText("Rock").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/equalizer-dark.png")
        // Dragging the 1 kHz band to the top: +12 dB, and the preset is Custom.
        compose.onNodeWithTag("band 1000").performTouchInput {
            down(Offset(centerX, centerY))
            moveTo(Offset(centerX, centerY - 40f))
            moveTo(Offset(centerX, -50f))
            up()
        }
        assertEquals(12.0, sound.gain(5), 0.0)
        compose.onNodeWithText("Custom").assertIsDisplayed()
    }

    @Test
    fun equalizerPresetsLight() {
        var sound by mutableStateOf(SoundSettings())
        compose.setContent { AmbertuneTheme(darkTheme = false) { OnSheet { EqualizerPanel(sound, onChange = { sound = it }) } } }
        compose.onNodeWithText("Flat").performClick()
        captureScreenRoboImage("$SHOTS/equalizer-presets-light.png")
        compose.onNodeWithText("Bass boost").performSemanticsAction(SemanticsActions.OnClick)
        assertEquals(true, sound.equalizerOn)
        assertEquals(6.0, sound.gain(0), 0.0)
    }

    // ---- The player's ⋮ menu and the sleep timer ----

    @Test
    fun playerMenuAndSleepTimer() {
        val player = FakePlayer(state())
        var sleepOpen = false
        compose.setContent {
            val plan by SleepTimer.plan.collectAsState()
            AmbertuneTheme(darkTheme = true) {
                FullPlayer(
                    state = player.state, progress = Progress(64_000, 206_000), covers = covers, glowOn = true, equalizerOn = true,
                    actions = player, onClose = {}, onQueue = {}, onEqualizer = {}, sleepPlan = plan, onSleepTimer = { sleepOpen = true },
                )
            }
        }
        compose.onNodeWithTag("player menu").performClick()
        compose.onNodeWithText("Sleep timer").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/player-menu-dark.png")
        compose.onNodeWithText("Sleep timer").performSemanticsAction(SemanticsActions.OnClick)
        assertEquals(true, sleepOpen)

        // On: the time left shows at the bottom left, where the equalizer button was.
        SleepTimer.pauseIn(25)
        compose.waitForIdle()
        compose.onNodeWithTag("sleep left").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/player-sleep-on-dark.png")
        SleepTimer.turnOff()
    }

    @Test
    fun sleepTimerSheet() {
        SleepTimer.pauseIn(45)
        compose.setContent {
            val plan by SleepTimer.plan.collectAsState()
            AmbertuneTheme(darkTheme = true) { SleepTimerSheet(plan, onDismiss = {}) }
        }
        compose.onNodeWithTag("sleep status").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/sleep-timer-on-dark.png")
        compose.onNodeWithText("At the end of this song").performClick()
        assertEquals(SleepTimer.Plan.EndOfSong, SleepTimer.plan.value)
        SleepTimer.turnOff()
    }
}

/** The equalizer's panel on the sliding sheet's colour, as in the app. */
@androidx.compose.runtime.Composable
private fun OnSheet(content: @androidx.compose.runtime.Composable () -> Unit) {
    androidx.compose.material3.Surface(color = androidx.compose.material3.MaterialTheme.colorScheme.surfaceBright) {
        androidx.compose.foundation.layout.Box(androidx.compose.ui.Modifier.padding(top = 16.dp)) { content() }
    }
}
