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
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertIsNotFocused
import androidx.compose.ui.test.swipeUp
import androidx.compose.ui.test.click
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import com.github.takahirom.roborazzi.ExperimentalRoborazziApi
import com.github.takahirom.roborazzi.captureRoboImage
import com.github.takahirom.roborazzi.captureScreenRoboImage
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.ScanStatus
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.SongOrder
import io.github.bagofmayo.ambertune.library.SongSort
import io.github.bagofmayo.ambertune.library.SongsView
import io.github.bagofmayo.ambertune.library.TextSearch
import io.github.bagofmayo.ambertune.ui.CoverCache
import io.github.bagofmayo.ambertune.ui.ScanningScreen
import io.github.bagofmayo.ambertune.ui.SongsActions
import io.github.bagofmayo.ambertune.ui.SongsScreen
import io.github.bagofmayo.ambertune.ui.theme.AmbertuneTheme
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
 * The Songs list and the screens around it, drawn off-screen with a made-up library (fictional artists, covers drawn
 * by the test). The pictures go to app/build/outputs/roborazzi.
 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
@OptIn(ExperimentalRoborazziApi::class)
class SongsScreenshotTest {
    @get:Rule
    val compose = createComposeRule()

    @get:Rule
    val temp = TemporaryFolder()

    private lateinit var covers: CoverStore
    private lateinit var library: List<Song>

    @Before
    fun makeLibrary() {
        covers = CoverStore(temp.newFolder("covers"))
        val albums = listOf(
            Album("Neon Harbor", "Night Signals", 0xFF0EA5E9, 0xFF7C3AED, "Afterglow Avenue", "Static Hearts", "Harbor Lights", "Signal Lost"),
            Album("The Quiet Ferns", "Moss & Light", 0xFF16A34A, 0xFFA3E635, "Morning Dew", "Paper Boats", "Lanterns", "Slow River"),
            Album("Ąžuolų Aidas", "Šviesa", 0xFFE8B04B, 0xFFC2410C, "Vėjas", "Žiemos Daina", "Ąžuolas", "Rytas"),
            Album(
                "Copper Coast", "Tidal", 0xFFB45309, 0xFF1E3A8A, "Low Tide", "Saltwater", "Lighthouse Keeper", "Driftwood",
                "Undertow", "Sea Glass", "Gulls", "High Water",
            ),
            Album(
                "Paper Satellites", "Orbit", 0xFF111827, 0xFFDB2777, "Launch Window", "Zero Gravity", "Apogee", "Re-entry",
                "Moonlit", "Telemetry", "Ground Control", "Splashdown",
            ),
            Album(
                "Juniper Lane", "Wildflower Roads", 0xFFF59E0B, 0xFFFDE68A, "Dust and Gold", "Fence Posts", "Honeysuckle",
                "County Line", "Barn Owl", "Summer Storm", "Gravel", "Porch Light",
            ),
            Album("Northern Echo", "Polar Night", 0xFF0F172A, 0xFF38BDF8, "Aurora", "Frost Lines", "Snowblind", "Ice Road", "Whiteout", "Thaw"),
        )
        val songs = ArrayList<Song>()
        var day = 0L
        for (album in albums) {
            val cover = covers.save(picture(album.from, album.to))
            album.titles.forEachIndexed { index, title ->
                songs += Song(
                    uri = "content://test/${songs.size}", path = "${album.artist}/${album.name}/$title.mp3", title = title,
                    artist = album.artist, album = album.name, track = index + 1,
                    durationMs = 150_000L + (title.length * 7919L % 140) * 1000, added = 1_760_000_000_000 + day++ * 86_400_000,
                    cover = cover,
                )
            }
        }
        songs += Song("content://test/a", "Velvet Static - Neon Dreams.mp3", "Neon Dreams", "Velvet Static", durationMs = 224_000,
            cover = covers.save(picture(0xFFDB2777, 0xFFF472B6)))
        songs += Song("content://test/b", "Luna Park - Summer Rain.mp3", "Summer Rain", "Luna Park", durationMs = 198_000)
        songs += Song("content://test/c", "Midnight Atlas - Paper Planets.mp3", "Paper Planets", "Midnight Atlas", durationMs = 241_000)
        songs += Song("content://test/d", "Kai Rivers - Ocean Drive (Official Video).mp3", "Ocean Drive", "Kai Rivers", durationMs = 187_000)
        library = songs
        // The list loads covers in the background on a phone; here they're loaded first so the pictures have them.
        songs.map { it.cover }.filter { it.isNotEmpty() }.distinct().forEach { CoverCache.load(covers, it) }
    }

    private class Album(val artist: String, val name: String, val from: Long, val to: Long, vararg val titles: String)

    private fun picture(from: Long, to: Long): ByteArray {
        val bitmap = Bitmap.createBitmap(600, 600, Bitmap.Config.ARGB_8888)
        val paint = Paint().apply { shader = LinearGradient(0f, 0f, 600f, 600f, from.toInt(), to.toInt(), Shader.TileMode.CLAMP) }
        Canvas(bitmap).drawRect(0f, 0f, 600f, 600f, paint)
        return ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    }

    /** The Songs screen with working search and sort, like the app (without the music folder). */
    private fun show(dark: Boolean, scan: ScanStatus = ScanStatus.Idle, start: SongsView = SongsView(), all: List<Song> = library) {
        compose.setContent {
            var view by remember { mutableStateOf(start) }
            val terms = TextSearch.terms(view.query)
            val shown = SongOrder.sorted(all.filter { TextSearch.matches(it, terms) }, view.sort, view.descending)
            AmbertuneTheme(darkTheme = dark) {
                SongsScreen(
                    songs = shown, total = all.size, view = view, scan = scan, folderName = "Music", covers = covers,
                    actions = object : SongsActions {
                        override fun search(query: String) {
                            view = view.copy(query = query)
                        }

                        override fun sortBy(sort: SongSort) {
                            view = if (view.sort == sort) view.copy(descending = !view.descending)
                            else view.copy(sort = sort, descending = sort.startsDescending)
                        }

                        override fun rescan() {}
                        override fun changeFolder() {}
                    },
                )
            }
        }
    }

    @Test
    fun songsDark() {
        show(dark = true)
        compose.onNodeWithText("46 songs").assertIsDisplayed()
        compose.onNodeWithText("Afterglow Avenue").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/songs-dark.png")
    }

    @Test
    fun songsLight() {
        show(dark = false)
        compose.onRoot().captureRoboImage("$SHOTS/songs-light.png")
    }

    @Test
    fun aTapOutsideTheSearchBoxLetsGoOfIt() {
        show(dark = true)
        compose.onNodeWithTag("search").performClick()
        compose.onNodeWithTag("search").assertIsFocused() // the keyboard is up
        compose.onNodeWithTag("songs").performTouchInput { click(Offset(width / 2f, 10f)) }
        compose.onNodeWithTag("search").assertIsNotFocused() // and closed again
        compose.onNodeWithTag("search").performClick()
        compose.onNodeWithTag("songs").performTouchInput { swipeUp() }
        compose.onNodeWithTag("search").assertIsNotFocused() // scrolling the list closes it too
    }

    @Test
    fun searchIgnoresAccents() {
        show(dark = true)
        compose.onNodeWithTag("search").performTextInput("zuolu")
        compose.onNodeWithText("4 songs").assertIsDisplayed()
        compose.onNodeWithText("Žiemos Daina").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/songs-search-dark.png")
    }

    @Test
    fun searchWithNoMatches() {
        show(dark = false)
        compose.onNodeWithTag("search").performTextInput("beatles")
        compose.onNodeWithText("No songs match “beatles”").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/songs-search-none-light.png")
    }

    @Test
    fun sortMenu() {
        show(dark = true)
        compose.onNodeWithText("Title").performClick()
        compose.onNodeWithText("Date added").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/songs-sort-menu-dark.png")
        // (Robolectric doesn't pass touches into pop-up menus, so the item's click action is used.)
        compose.onNodeWithText("Artist").performSemanticsAction(SemanticsActions.OnClick)
        compose.onNodeWithText("Sort by").assertDoesNotExist() // the menu closed
        compose.onRoot().captureRoboImage("$SHOTS/songs-by-artist-dark.png")
        compose.onNodeWithText("Vėjas").assertIsDisplayed() // "Ąžuolų Aidas" sorts with the A's
    }

    @Test
    fun moreMenu() {
        show(dark = false)
        compose.onNodeWithContentDescription("More options").performClick()
        compose.onNodeWithText("Change music folder").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/songs-more-menu-light.png")
    }

    @Test
    fun scrollbarBubble() {
        show(dark = true, start = SongsView(sort = SongSort.Artist))
        compose.onNodeWithTag("scrollbar").performTouchInput {
            down(Offset(centerX, 40f))
            moveTo(Offset(centerX, height * 0.55f))
            moveTo(Offset(centerX, height * 0.6f))
        }
        compose.onRoot().captureRoboImage("$SHOTS/songs-scrollbar-dark.png")
    }

    @Test
    fun rescanning() {
        show(dark = true, scan = ScanStatus.Reading(12, 40))
        compose.onRoot().captureRoboImage("$SHOTS/songs-rescanning-dark.png")
    }

    @Test
    fun folderMissing() {
        show(dark = false, scan = ScanStatus.FolderMissing)
        compose.onNodeWithText("Choose music folder").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/songs-folder-missing-light.png")
    }

    @Test
    fun firstScan() {
        compose.setContent { AmbertuneTheme(darkTheme = true) { ScanningScreen(ScanStatus.Reading(37, 214)) } }
        compose.onNodeWithText("Reading songs: 37 of 214").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/scanning-dark.png")
    }

    @Test
    fun lookingLight() {
        compose.setContent { AmbertuneTheme(darkTheme = false) { ScanningScreen(ScanStatus.Looking) } }
        compose.onRoot().captureRoboImage("$SHOTS/looking-light.png")
    }

    @Test
    fun noSongs() {
        // An empty folder is fine: the tabs stay, with a note on how to add songs (and a way to choose another folder).
        show(dark = true, all = emptyList())
        compose.onNodeWithTag("no songs").assertIsDisplayed()
        compose.onNodeWithText("No songs in Music").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/no-songs-dark.png")
    }
}
