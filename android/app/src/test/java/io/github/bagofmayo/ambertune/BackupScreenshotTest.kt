package io.github.bagofmayo.ambertune

import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipeUp
import com.github.takahirom.roborazzi.ExperimentalRoborazziApi
import com.github.takahirom.roborazzi.captureRoboImage
import com.github.takahirom.roborazzi.captureScreenRoboImage
import io.github.bagofmayo.ambertune.library.BackupWork
import io.github.bagofmayo.ambertune.library.LibraryPackage
import io.github.bagofmayo.ambertune.library.PackageCounts
import io.github.bagofmayo.ambertune.library.PackageManifest
import io.github.bagofmayo.ambertune.library.PendingRestore
import io.github.bagofmayo.ambertune.library.RestoreOptions
import io.github.bagofmayo.ambertune.library.RestoreResult
import io.github.bagofmayo.ambertune.playback.PlaybackPrefs
import io.github.bagofmayo.ambertune.ui.BackupActions
import io.github.bagofmayo.ambertune.ui.BackupSectionState
import io.github.bagofmayo.ambertune.ui.PhoneVolumeNow
import io.github.bagofmayo.ambertune.ui.RestoreDialog
import io.github.bagofmayo.ambertune.ui.RestoreDoneDialog
import io.github.bagofmayo.ambertune.ui.SettingsScreen
import io.github.bagofmayo.ambertune.ui.backedUpMessage
import io.github.bagofmayo.ambertune.ui.theme.AmbertuneTheme
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** Settings › Backup and restore, the restore window and what a restore did, drawn off-screen. */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
@OptIn(ExperimentalRoborazziApi::class)
class BackupScreenshotTest {
    @get:Rule
    val compose = createComposeRule()

    private var backUps = 0
    private var restores = 0
    private val actions = object : BackupActions {
        override fun backUp() {
            backUps++
        }

        override fun restore() {
            restores++
        }
    }

    private fun showSettings(dark: Boolean, state: BackupSectionState) {
        compose.setContent {
            AmbertuneTheme(darkTheme = dark) {
                SettingsScreen(PlaybackPrefs(), PhoneVolumeNow(), {}, {}, {}, backup = state, backupActions = actions, allOpen = true)
            }
        }
        compose.onNodeWithTag("settings").performTouchInput { swipeUp(durationMillis = 200) } // to the bottom: the section is last
    }

    @Test
    fun backupSectionDark() {
        val message = backedUpMessage(RuntimeEnvironment.getApplication().resources, PackageCounts(songs = 313, playlists = 2, likedSongs = 5, plays = 40))
        assertEquals("Backed up: 313 songs, 2 playlists, 5 liked songs and 40 plays.", message)
        showSettings(dark = true, BackupSectionState(fingerprints = 120 to 313, message = message))
        compose.onNodeWithText("Song fingerprints: 120 of 313 ready").assertIsDisplayed()
        compose.onNodeWithTag("back up").performClick()
        compose.onNodeWithTag("restore").performClick()
        assertEquals(1 to 1, backUps to restores)
        compose.onRoot().captureRoboImage("$SHOTS/settings-backup-dark.png")
    }

    @Test
    fun backupSectionBusyLight() {
        showSettings(dark = false, BackupSectionState(fingerprints = 313 to 313, work = BackupWork.Fingerprinting(200, 313)))
        compose.onNodeWithText("Getting your songs ready: 200 of 313").assertIsDisplayed()
        compose.onNodeWithText("Song fingerprints: all ready").assertIsDisplayed()
        compose.onNodeWithTag("back up").assertIsNotEnabled()
        compose.onRoot().captureRoboImage("$SHOTS/settings-backup-busy-light.png")
    }

    @Test
    fun restoreNeedsAMusicFolder() {
        showSettings(dark = true, BackupSectionState(hasFolder = false))
        compose.onNodeWithTag("restore").assertIsNotEnabled()
        compose.onNodeWithTag("back up").assertIsEnabled()
    }

    @Test
    fun restoreWindowDark() {
        var chosen: RestoreOptions? = null
        val pending = PendingRestore(
            "Ambertune backup 2026-12-01.ambertune",
            PackageManifest(
                created = LibraryPackage.parseTime("2026-12-01T12:00:00Z")!!,
                createdBy = "Ambertune 0.1.0",
                counts = PackageCounts(songs = 1204, songFiles = 3, playlists = 12, likedSongs = 340, likedAlbums = 5, pictures = 14, plays = 0, songSounds = 2),
            ),
        )
        compose.setContent { AmbertuneTheme(darkTheme = true) { RestoreDialog(pending, onRestore = { chosen = it }, onDismiss = {}) } }
        compose.onNodeWithText("The song files in this backup aren't copied to the phone. To get songs from your PC, use Settings › Your PC › Get from PC.").assertIsDisplayed()
        compose.onNodeWithText("Replace what's here").performClick()
        compose.onNodeWithText("Liked songs and albums").performClick() // not this time
        compose.onNodeWithText("Restore").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/restore-window-dark.png")
        compose.onNodeWithText("Restore").performClick()
        // No plays in the backup: Play history starts unticked (as on the PC)...
        assertEquals(RestoreOptions(playlists = true, likes = false, plays = false, replace = true, songSounds = true), chosen)
        // ...but can be ticked, to replace the play history with none.
        compose.onNodeWithText("Play history").performClick()
        compose.onNodeWithText("Restore").performClick()
        assertEquals(RestoreOptions(playlists = true, likes = false, plays = true, replace = true, songSounds = true), chosen)
    }

    @Test
    fun restoreDoneLight() {
        compose.setContent {
            AmbertuneTheme(darkTheme = false) {
                RestoreDoneDialog(RestoreResult(playlists = 12, likes = 338, plays = 1203, missingSongs = 25, likedAlbums = 3, pictures = 4), RestoreOptions(), onDismiss = {})
            }
        }
        compose.onNodeWithText("12 playlists, 338 liked songs, 3 liked albums, 4 pictures, 1203 plays.").assertIsDisplayed()
        compose.onNodeWithText("25 songs in the backup aren't on this phone. Their places in playlists, likes and plays come back when the files are in your music folder.").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/restore-done-light.png")
    }
}
