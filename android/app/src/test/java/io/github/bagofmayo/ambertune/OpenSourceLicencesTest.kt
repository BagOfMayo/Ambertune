package io.github.bagofmayo.ambertune

import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.assertIsDisplayed
import com.github.takahirom.roborazzi.ExperimentalRoborazziApi
import com.github.takahirom.roborazzi.captureScreenRoboImage
import io.github.bagofmayo.ambertune.ui.OpenSourceLicencesPage
import io.github.bagofmayo.ambertune.ui.theme.AmbertuneTheme
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** Settings › Help › Open-source licences, read from the notices file shared with the PC. */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
@OptIn(ExperimentalRoborazziApi::class)
class OpenSourceLicencesTest {
    @get:Rule
    val compose = createComposeRule()

    private fun notices() = RuntimeEnvironment.getApplication().assets.open(ThirdPartyNotices.ASSET)
        .bufferedReader().use { ThirdPartyNotices.parse(it.readText()) }

    @Test
    fun everyLibraryInTheAppHasItsLicence() {
        val notices = notices()
        val works = notices.forAndroid
        val names = works.joinToString("\n") { it.name }
        // The groups of libraries packed into the app (gradlew :app:dependencies, releaseRuntimeClasspath).
        for (group in listOf("Jetpack Compose", "Media3", "CameraX", "Other AndroidX", "Material Design icons", "ZXing", "Guava",
            "AutoValue", "Kotlin standard library", "kotlinx.coroutines", "kotlinx.serialization", "JetBrains Java Annotations", "JSpecify")) {
            assertTrue("$group isn't listed", group in names)
        }
        assertFalse(works.any { it.name == "NAudio" }) // the PC's
        for (work in works) {
            assertTrue("${work.name}: no licence text", notices.licences.containsKey(work.licence))
            assertTrue(notices.licenceFor(work).startsWith(work.copyright))
        }
        assertTrue("Version 2.0, January 2004" in notices.licences.getValue("Apache License 2.0"))
        // Shown on the phone with each paragraph's lines joined: the same words, only the line breaks change.
        val apache = notices.licences.getValue("Apache License 2.0")
        val words = { s: String -> s.split(Regex("\\s+")).filter { it.isNotEmpty() } }
        assertTrue(words(ThirdPartyNotices.reflow(apache)) == words(apache))
    }

    @Test
    fun thePageListsTheWorksAndOpensALicence() {
        compose.setContent { AmbertuneTheme { OpenSourceLicencesPage(onBack = {}) } }
        compose.onNodeWithText("Jetpack Compose", substring = true).assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/licences-light.png")
        compose.onNodeWithTag("licence ZXing").performClick()
        compose.onNodeWithText("https://github.com/zxing/zxing").assertIsDisplayed()
        compose.onNodeWithText("Apache License Version 2.0, January 2004", substring = true).assertExists()
        captureScreenRoboImage("$SHOTS/licences-open-light.png")
    }
}
