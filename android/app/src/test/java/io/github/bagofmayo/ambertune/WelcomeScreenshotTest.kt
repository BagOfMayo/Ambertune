package io.github.bagofmayo.ambertune

import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.assertIsDisplayed
import com.github.takahirom.roborazzi.captureRoboImage
import io.github.bagofmayo.ambertune.ui.WelcomeScreen
import io.github.bagofmayo.ambertune.ui.theme.AmbertuneTheme
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/**
 * The welcome screen, drawn off-screen on a phone-sized screen in both themes. The pictures go to
 * app/build/outputs/roborazzi (gradlew recordRoborazziDebug).
 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
class WelcomeScreenshotTest {
    @get:Rule
    val compose = createComposeRule()

    @Test
    fun darkTheme() {
        compose.setContent { AmbertuneTheme(darkTheme = true) { WelcomeScreen(onChooseFolder = {}) } }
        compose.onNodeWithText("Welcome to Ambertune").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/welcome-dark.png")
    }

    @Test
    fun lightTheme() {
        compose.setContent { AmbertuneTheme(darkTheme = false) { WelcomeScreen(onChooseFolder = {}) } }
        compose.onNodeWithText("Your music library, on your phone.").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/welcome-light.png")
    }
}

/** A typical phone: 412 × 915 dp at 2.625× (a Pixel 7's screen). */
const val PHONE = "w412dp-h915dp-420dpi"

/** Where the tests put their pictures. */
const val SHOTS = "build/outputs/roborazzi"
