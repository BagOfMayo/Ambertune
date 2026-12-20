package io.github.bagofmayo.ambertune

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.unit.dp
import com.github.takahirom.roborazzi.ExperimentalRoborazziApi
import com.github.takahirom.roborazzi.captureScreenRoboImage
import io.github.bagofmayo.ambertune.playback.PlaybackPrefs
import io.github.bagofmayo.ambertune.ui.HelpActions
import io.github.bagofmayo.ambertune.ui.LocalTour
import io.github.bagofmayo.ambertune.ui.PhoneVolumeNow
import io.github.bagofmayo.ambertune.ui.SettingsScreen
import io.github.bagofmayo.ambertune.ui.Tour
import io.github.bagofmayo.ambertune.ui.TourOverlay
import io.github.bagofmayo.ambertune.ui.theme.AccentPalette
import io.github.bagofmayo.ambertune.ui.theme.AmbertuneTheme
import io.github.bagofmayo.ambertune.ui.theme.AppTheme
import io.github.bagofmayo.ambertune.ui.tourTarget
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** The theme and accent colour, the tour, and Report a problem. */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
@OptIn(ExperimentalRoborazziApi::class)
class LookAndHelpTest {
    @get:Rule
    val compose = createComposeRule()

    @Test
    fun accentColoursAreReadableInBothThemes() {
        assertNull(AccentPalette.colorsFor("", dark = true)) // gold: the themes' own colours
        assertEquals("blue", AccentPalette.normalize(" Blue "))
        assertEquals("#3E74B8", AccentPalette.normalize("3e74b8"))
        assertEquals("#AABBCC", AccentPalette.normalize("#abc"))
        assertEquals("", AccentPalette.normalize("not a colour"))
        assertEquals(Color(0xFF8BBEFF), AccentPalette.colorsFor("blue", dark = true)!!.accent) // presets: the PC's shades
        assertEquals(Color(0xFF3E74B8), AccentPalette.colorsFor("blue", dark = false)!!.accent)
        // Any colour gets a shade that reads on the dark background and one that reads on white.
        for (pick in listOf("#000080", "#FFFF00", "#FFFFFF", "#101010", "#7F3FBF")) {
            val dark = AccentPalette.colorsFor(pick, dark = true)!!
            val light = AccentPalette.colorsFor(pick, dark = false)!!
            assertTrue(pick, AccentPalette.contrast(dark.accent, Color(0xFF121214)) >= 5.9)
            assertTrue(pick, AccentPalette.contrast(light.accent, Color.White) >= 4.4)
            assertTrue(pick, AccentPalette.contrast(dark.accent, dark.onAccent) >= 4.5)
        }
        // The phone's colour: null when the phone has none (gold then).
        assertNull(AccentPalette.colorsFor(AccentPalette.PHONE, dark = true, phone = null))
        assertEquals(AccentPalette.colorsFor("#3366CC", dark = true), AccentPalette.colorsFor(AccentPalette.PHONE, dark = true, phone = Color(0xFF3366CC)))
    }

    @Test
    fun problemDetailsHaveTheVersionsAndTheLatestProblems() {
        val context = RuntimeEnvironment.getApplication()
        AppLog.init(context)
        AppLog.logFile!!.delete()
        AppLog.info("Started")
        assertTrue(AppLog.details(context).contains("No warnings or errors in the log."))
        AppLog.warn("Couldn't change Band/Song.mp3", java.io.IOException("read-only"))
        AppLog.error("Something broke", IllegalStateException("oops"))
        val details = AppLog.details(context)
        assertTrue(details, details.startsWith("Ambertune problem details\nAmbertune for Android: "))
        assertTrue(details.contains("Android: "))
        assertTrue(details.contains("Latest warnings and errors (2):"))
        assertTrue(details.contains("WARN Couldn't change Band/Song.mp3: IOException: read-only"))
        assertTrue(details.contains("ERROR Something broke: IllegalStateException: oops"))
        assertTrue(!details.contains("Started")) // only problems
        assertTrue(AppLog.logFile!!.readText().contains("    at ")) // an error keeps where it happened
    }

    @Test
    fun theTourLightsEachPartAndCanBeSkipped() {
        val tour = Tour()
        var done = 0
        compose.setContent {
            AmbertuneTheme(darkTheme = true, accent = "teal") {
                CompositionLocalProvider(LocalTour provides tour) {
                    Box(Modifier.fillMaxSize()) {
                        Text("Tabs here", Modifier.align(Alignment.BottomCenter).padding(16.dp).size(300.dp, 60.dp).tourTarget("tabs"))
                        TourOverlay(tour) { done++ }
                    }
                }
            }
        }
        compose.runOnIdle { tour.start(Tour.STEPS) }
        assertEquals(2, tour.steps.size) // the welcome and the one part there is
        compose.onNodeWithText("Welcome to Ambertune").assertIsDisplayed()
        compose.onNodeWithText("Show me").performClick()
        compose.onNodeWithText("Your library").assertIsDisplayed()
        compose.onNodeWithText("2 of 2").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/tour-step.png")
        compose.onNodeWithTag("tour next").performClick() // Done
        compose.runOnIdle {
            assertEquals(1, done)
            assertTrue(!tour.isOpen)
        }
    }

    @Test
    fun appearanceSettingsLight() {
        var prefs = PlaybackPrefs(theme = AppTheme.Light, accent = "green")
        var tours = 0
        val asked = mutableListOf<String>()
        compose.setContent {
            AmbertuneTheme(darkTheme = false, accent = "green") {
                SettingsScreen(
                    allOpen = true, prefs = prefs, volume = PhoneVolumeNow(), onChange = { prefs = it }, onPreview = {}, onBack = {},
                    help = remember {
                        object : HelpActions {
                            override fun tour() {
                                tours++
                            }
                            override fun copyDetails() {}
                            override fun shareLog() {}
                            override fun reportProblem() {
                                asked += "report"
                            }
                            override fun sendFeedback() {
                                asked += "feedback"
                            }
                        }
                    },
                )
            }
        }
        compose.onNodeWithTag("theme dark").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(AppTheme.Dark, prefs.theme) }
        compose.onNodeWithTag("accent Purple").performScrollTo().performClick()
        compose.runOnIdle { assertEquals("purple", prefs.accent) }
        compose.onNodeWithTag("accent Custom colour").performScrollTo().performClick()
        compose.runOnIdle { assertTrue(prefs.accent, AccentPalette.isCustom(prefs.accent)) }
        compose.onNodeWithTag("hue strip").performScrollTo().assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/appearance-light.png")
        // Song titles in the accent colour: each place can be turned off on its own.
        compose.onNodeWithTag("accent title SongPage").performScrollTo().performClick()
        compose.runOnIdle {
            assertTrue(prefs.accentTitle(io.github.bagofmayo.ambertune.playback.TitlePlace.SongLists))
            assertTrue(!prefs.accentTitle(io.github.bagofmayo.ambertune.playback.TitlePlace.SongPage))
        }
        captureScreenRoboImage("$SHOTS/appearance-titles-light.png")
        // Help: Report a problem and Send feedback open their GitHub pages.
        compose.onNodeWithTag("report on github").performScrollTo().performClick()
        compose.onNodeWithTag("send feedback").performScrollTo().performClick()
        compose.runOnIdle { assertEquals(listOf("report", "feedback"), asked) }
        captureScreenRoboImage("$SHOTS/help-light.png")
        // Open-source licences opens its page.
        compose.onNodeWithTag("open source licences").performScrollTo().performClick()
        compose.onNodeWithTag("licences").assertIsDisplayed()
    }
}
