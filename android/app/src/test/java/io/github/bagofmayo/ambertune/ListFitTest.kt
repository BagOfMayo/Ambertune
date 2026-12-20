package io.github.bagofmayo.ambertune

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onChildren
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import com.github.takahirom.roborazzi.captureRoboImage
import io.github.bagofmayo.ambertune.library.ScanStatus
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.SongsView
import io.github.bagofmayo.ambertune.ui.theme.AmbertuneTheme
import io.github.bagofmayo.ambertune.ui.ListedSong
import io.github.bagofmayo.ambertune.ui.GroupActions
import io.github.bagofmayo.ambertune.ui.SongMenuActions
import io.github.bagofmayo.ambertune.ui.PageContext
import io.github.bagofmayo.ambertune.ui.SongListPage
import io.github.bagofmayo.ambertune.ui.SongPick
import io.github.bagofmayo.ambertune.ui.SongsActions
import io.github.bagofmayo.ambertune.ui.SongsScreen
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertIsNotFocused
import io.github.bagofmayo.ambertune.ui.closeKeyboardOnTouchOutside
import io.github.bagofmayo.ambertune.ui.orFrom
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.click
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/**
 * At the top of a long list, the last row you can see ends at the bottom of the list (above the player bar): no sliver
 * of the next row. And picking songs for a playlist in the Songs tab (its + button).
 */
@RunWith(org.robolectric.RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
class ListFitTest {
    @get:Rule
    val compose = createComposeRule()

    private val songs = (1..40).map { i ->
        Song("content://test/s$i", "s$i.mp3", "Song $i", "Artist ${i % 5}", "Album ${i % 4}", durationMs = 180_000L + i * 1000)
    }

    private val noActions = object : SongsActions {
        override fun search(query: String) {}
        override fun sortBy(sort: io.github.bagofmayo.ambertune.library.SongSort) {}
        override fun rescan() {}
        override fun changeFolder() {}
    }

    // No sliver of a row at the list's bottom edge (a row may end exactly on it).
    private fun assertNoSliver(listTag: String) {
        compose.waitForIdle()
        compose.mainClock.advanceTimeBy(500)
        compose.waitForIdle()
        val list = compose.onNodeWithTag(listTag).fetchSemanticsNode().boundsInRoot
        val rows = compose.onNodeWithTag(listTag).onChildren().fetchSemanticsNodes().map { it.boundsInRoot }
        assertTrue("rows below the list's top", rows.isNotEmpty())
        // A row cut by the bottom shows more than the most a gap would hide (most of a row, not a sliver).
        val most = 24 * compose.density.density
        val cut = rows.filter { it.top < list.bottom - 1 && it.bottom > list.bottom + 1 && list.bottom - it.top <= most + 1 }
        assertTrue("a sliver of a row shows at the list's bottom ${list.bottom}: $cut", cut.isEmpty())
    }

    @Test
    fun songsTabRowsEndAtTheBottom() {
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                SongsScreen(songs = songs, total = songs.size, view = SongsView(), scan = ScanStatus.Idle, folderName = "Music", covers = null, actions = noActions)
            }
        }
        assertNoSliver("songs")
        compose.onRoot().captureRoboImage("$SHOTS/songs-fit-dark.png")
    }

    @Test
    fun pageRowsEndAtTheBottom() {
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                Column(Modifier.fillMaxSize()) {
                    Box(Modifier.weight(1f)) {
                        SongListPage(
                            "Liked", R.drawable.ic_favorite, "40 songs", songs.map { ListedSong(it, "3:00") }, "",
                            PageContext(null, null, emptyMap(), object : SongMenuActions {}, object : GroupActions {}), {},
                        )
                    }
                }
            }
        }
        assertNoSliver("song list page")
        // The first song right under the header's line, as on the Songs tab (the header's spaces take the difference).
        val line = compose.onNodeWithTag("page header line", useUnmergedTree = true).fetchSemanticsNode().boundsInRoot
        val first = compose.onNodeWithText("Song 1").fetchSemanticsNode().boundsInRoot
        assertEquals(line.bottom, first.top, 1f)
        compose.onRoot().captureRoboImage("$SHOTS/page-fit-dark.png")
    }

    @Test
    fun albumWithTwoDiscsEndsOnARow() {
        // Disc titles between the rows aren't as tall as a row: the real rows are measured.
        val album = (1..30).map { i ->
            Song("content://test/d$i", "d$i.mp3", "Track $i", "Band", "Big Album", track = (i - 1) % 15 + 1, disc = if (i <= 15) 1 else 2, durationMs = 200_000L)
        }
        val group = io.github.bagofmayo.ambertune.library.LibraryIndex.build(album).albums.single()
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                Column(Modifier.fillMaxSize()) {
                    Box(Modifier.weight(1f)) {
                        io.github.bagofmayo.ambertune.ui.AlbumPage(group, PageContext(null, null, emptyMap(), object : SongMenuActions {}, object : GroupActions {}), {}, {})
                    }
                    Box(Modifier.fillMaxWidth().height(20.dp)) // the rest of the screen under it
                }
            }
        }
        assertNoSliver("album page list")
        compose.onRoot().captureRoboImage("$SHOTS/album-discs-fit-dark.png")
    }

    @Test
    fun pageMenusEndWithSettings() {
        val group = io.github.bagofmayo.ambertune.library.LibraryIndex.build(songs).albums.first()
        var opened = false
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                androidx.compose.runtime.CompositionLocalProvider(
                    io.github.bagofmayo.ambertune.ui.LocalAppMenu provides io.github.bagofmayo.ambertune.ui.AppMenuActions("Music", {}, {}, { opened = true }),
                ) {
                    io.github.bagofmayo.ambertune.ui.AlbumPage(group, PageContext(null, null, emptyMap(), object : SongMenuActions {}, object : GroupActions {}), {}, {})
                }
            }
        }
        compose.onNodeWithTag("page menu").performClick()
        val settings = compose.onNodeWithTag("menu settings").fetchSemanticsNode().boundsInRoot
        val above = compose.onNodeWithText("Edit info for all songs…").fetchSemanticsNode().boundsInRoot
        assertTrue("Settings is under the album's own items", settings.top >= above.bottom)
        compose.onNodeWithTag("menu settings").performClick()
        assertTrue(opened)
    }

    @Test
    fun aNewOrderKeepsThePlace() {
        // A lazy list follows the row in view when the order changes; a sort keeps the place from the top instead.
        val state = androidx.compose.foundation.lazy.LazyListState()
        var items by mutableStateOf((0 until 200).toList())
        var keep: () -> Unit = {}
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                keep = io.github.bagofmayo.ambertune.ui.keepPlaceOnReorder(state, items)
                androidx.compose.foundation.lazy.LazyColumn(state = state, modifier = Modifier.fillMaxSize()) {
                    items(items.size, key = { items[it] }) { androidx.compose.material3.Text("Row ${items[it]}", Modifier.height(64.dp)) }
                }
            }
        }
        compose.runOnIdle { kotlinx.coroutines.runBlocking { state.scrollToItem(40, 20) } }
        compose.waitForIdle()
        compose.runOnIdle {
            keep()
            items = items.reversed()
        }
        compose.waitForIdle()
        assertEquals(40, state.firstVisibleItemIndex)
        assertEquals(20, state.firstVisibleItemScrollOffset)
        compose.onNodeWithText("Row 159").assertIsDisplayed() // the new order's row 40
    }

    @Test
    fun aTouchOutsideTheSearchClosesTheKeyboard() {
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                Box(Modifier.fillMaxSize().closeKeyboardOnTouchOutside()) {
                    SongsScreen(songs = songs, total = songs.size, view = SongsView(), scan = ScanStatus.Idle, folderName = "Music", covers = null, actions = noActions)
                }
            }
        }
        compose.onNodeWithTag("search").performClick()
        compose.onNodeWithTag("search").assertIsFocused()
        compose.onNodeWithText("Song 4").performClick() // a song in the list
        compose.onNodeWithTag("search").assertIsNotFocused()
        compose.onNodeWithTag("search").performClick()
        compose.onNodeWithTag("search").assertIsFocused() // the box tapped again opens it
    }

    @Test
    fun aTapRightOfTheTextClosesTheKeyboard() {
        var query by mutableStateOf("")
        val typing = object : SongsActions by noActions {
            override fun search(query: String) = setQuery(query)
            fun setQuery(q: String) { query = q }
        }
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                Box(Modifier.fillMaxSize().closeKeyboardOnTouchOutside()) {
                    SongsScreen(
                        songs = songs, total = songs.size, view = SongsView(query = query), scan = ScanStatus.Idle, folderName = "Music", covers = null,
                        actions = typing,
                    )
                }
            }
        }
        compose.onNodeWithTag("search").performClick()
        compose.onNodeWithTag("search").performTextInput("Moon")
        compose.onNodeWithTag("search").assertIsFocused()
        // Just after the text: still typing (the cursor goes to the end).
        compose.onNodeWithTag("search").performTouchInput { click(androidx.compose.ui.geometry.Offset(60f * density, centerY)) }
        compose.onNodeWithTag("search").assertIsFocused()
        // Far right in the box: the keyboard closes.
        compose.onNodeWithTag("search").performTouchInput { click(androidx.compose.ui.geometry.Offset(width * 0.85f, centerY)) }
        compose.onNodeWithTag("search").assertIsNotFocused()
    }

    @Test
    fun theTabTappedAgainGoesToTheTop() {
        val state = androidx.compose.foundation.lazy.LazyListState(10, 0)
        var query by mutableStateOf("Song 1")
        var shown by mutableStateOf(songs.filter { it.title.startsWith("Song 1") }) // what the search left, scrolled down it
        var toTop by mutableStateOf(false)
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                SongsScreen(
                    songs = shown, total = songs.size, view = SongsView(query = query), scan = ScanStatus.Idle, folderName = "Music", covers = null,
                    actions = noActions, listState = state, toTop = toTop, onAtTop = { toTop = false },
                )
            }
        }
        compose.waitForIdle()
        val before = state.firstVisibleItemIndex
        compose.runOnIdle {
            toTop = true
            query = "" // the tab tapped again: the search clears...
        }
        compose.waitForIdle()
        assertEquals("no jump on the old list", before, state.firstVisibleItemIndex)
        compose.runOnIdle { shown = songs } // ...and the whole list comes in a moment later
        compose.waitForIdle()
        assertEquals(0, state.firstVisibleItemIndex)
        assertEquals(0, state.firstVisibleItemScrollOffset)
        compose.onNodeWithText("Song 1").assertIsDisplayed()
        assertTrue(!toTop)
    }

    @Test
    fun editorFieldsTheFileLacksShowTheLibrarys() {
        val file = io.github.bagofmayo.ambertune.library.tags.FileTags(title = null, artist = "", album = "Bad", year = 0)
        val known = io.github.bagofmayo.ambertune.library.tags.FileTags(title = "Smooth Criminal", artist = "Michael Jackson", album = "Thriller", year = 1987)
        val shown = file.orFrom(known)
        assertEquals("Smooth Criminal", shown.title)
        assertEquals("Michael Jackson", shown.artist)
        assertEquals("Bad", shown.album) // what the file has wins
        assertEquals(1987, shown.year)
    }

    @Test
    fun pickingSongsForAPlaylist() {
        var chosen by mutableStateOf(emptyList<String>())
        var added: List<String>? = null
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                SongsScreen(
                    songs = songs, total = songs.size, view = SongsView(), scan = ScanStatus.Idle, folderName = "Music", covers = null, actions = noActions,
                    pick = SongPick(
                        playlistName = "Chill",
                        alreadyIn = setOf(songs[0].uri),
                        chosen = chosen.toSet(),
                        onToggle = { uri -> chosen = if (uri in chosen) chosen - uri else chosen + uri },
                        onConfirm = { added = chosen },
                        onCancel = {},
                    ),
                )
            }
        }
        compose.onNodeWithText("Add to Chill").assertIsDisplayed()
        compose.onNodeWithTag("pick add").assertIsNotEnabled()
        val marks = compose.onAllNodesWithTag("pick mark")
        marks[0].performClick() // in the playlist already: stays as it is
        marks[1].performClick()
        compose.onNodeWithText("Song 3").performClick() // a tap on the row marks it too
        compose.onNodeWithText("Add 2 songs").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/songs-pick-dark.png")
        marks[1].performClick() // unmarked again
        compose.onNodeWithText("Add 1 song").performClick()
        assertEquals(listOf(songs[2].uri), added)
    }
}
