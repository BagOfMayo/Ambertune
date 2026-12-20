package io.github.bagofmayo.ambertune

import androidx.compose.runtime.setValue
import androidx.compose.runtime.getValue
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.LinearGradient
import android.graphics.Paint
import android.graphics.Shader
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.Icon
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.Text
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onFirst
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.onLast
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.unit.dp
import com.github.takahirom.roborazzi.ExperimentalRoborazziApi
import com.github.takahirom.roborazzi.captureRoboImage
import com.github.takahirom.roborazzi.captureScreenRoboImage
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.AlbumGroup
import io.github.bagofmayo.ambertune.library.PictureKind
import io.github.bagofmayo.ambertune.library.SmartField
import io.github.bagofmayo.ambertune.library.SmartOperator
import io.github.bagofmayo.ambertune.library.SmartOrder
import io.github.bagofmayo.ambertune.library.SmartPlaylists
import io.github.bagofmayo.ambertune.library.SmartRule
import io.github.bagofmayo.ambertune.library.SmartRules
import io.github.bagofmayo.ambertune.ui.SmartPlaylistEditor
import io.github.bagofmayo.ambertune.ui.SongPage
import io.github.bagofmayo.ambertune.ui.SongPageInfo
import io.github.bagofmayo.ambertune.ui.SectionTitle
import io.github.bagofmayo.ambertune.ui.likedRow
import androidx.compose.ui.test.performScrollToIndex
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.performTextInput
import org.junit.Assert.assertTrue
import io.github.bagofmayo.ambertune.library.LibraryIndex
import io.github.bagofmayo.ambertune.library.Play
import io.github.bagofmayo.ambertune.library.PlayStats
import io.github.bagofmayo.ambertune.library.Playlist
import io.github.bagofmayo.ambertune.library.ShortListen
import io.github.bagofmayo.ambertune.library.StatsPeriod
import io.github.bagofmayo.ambertune.ui.MoreTab
import io.github.bagofmayo.ambertune.ui.StatsPage
import io.github.bagofmayo.ambertune.ui.TagListPage
import io.github.bagofmayo.ambertune.ui.TagPage
import io.github.bagofmayo.ambertune.ui.moreSummary
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.ui.AlbumPage
import io.github.bagofmayo.ambertune.ui.AlbumSort
import io.github.bagofmayo.ambertune.ui.AlbumsTab
import io.github.bagofmayo.ambertune.ui.ArtistPage
import io.github.bagofmayo.ambertune.ui.ArtistSort
import io.github.bagofmayo.ambertune.ui.ArtistsTab
import io.github.bagofmayo.ambertune.ui.BrowseOrder
import io.github.bagofmayo.ambertune.ui.CoverCache
import io.github.bagofmayo.ambertune.ui.GroupActions
import io.github.bagofmayo.ambertune.ui.ListedSong
import io.github.bagofmayo.ambertune.ui.PageContext
import io.github.bagofmayo.ambertune.ui.PlaylistPage
import io.github.bagofmayo.ambertune.ui.PlaylistPageActions
import io.github.bagofmayo.ambertune.ui.PlaylistView
import io.github.bagofmayo.ambertune.ui.PlaylistsTab
import io.github.bagofmayo.ambertune.ui.SongListPage
import io.github.bagofmayo.ambertune.ui.SongMenuActions
import io.github.bagofmayo.ambertune.ui.Tab
import io.github.bagofmayo.ambertune.ui.TileCovers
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
 * The browsing screens (Albums, Artists, Playlists, and the album, artist and playlist pages), drawn off-screen with a
 * made-up library (fictional artists, covers drawn by the test). The pictures go to app/build/outputs/roborazzi.
 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = PHONE)
@OptIn(ExperimentalRoborazziApi::class)
class BrowseScreenshotTest {
    @get:Rule
    val compose = createComposeRule()

    @get:Rule
    val temp = TemporaryFolder()

    private lateinit var covers: CoverStore
    private lateinit var songs: List<Song>
    private lateinit var index: LibraryIndex

    @Before
    fun makeLibrary() {
        covers = CoverStore(temp.newFolder("covers"))
        val albums = listOf(
            Album("Neon Harbor", "Night Signals", 2021, 0xFF0EA5E9, 0xFF7C3AED, "Afterglow Avenue", "Static Hearts", "Harbor Lights (feat. Luna Park)", "Signal Lost"),
            Album("Neon Harbor", "First Light", 2017, 0xFF22D3EE, 0xFF0F766E, "Dawn Patrol", "Glass City", "Tides"),
            Album("The Quiet Ferns", "Moss & Light", 2019, 0xFF16A34A, 0xFFA3E635, "Morning Dew", "Paper Boats", "Lanterns", "Slow River"),
            Album("Copper Coast", "Tidal", 2015, 0xFFB45309, 0xFF1E3A8A, "Low Tide", "Saltwater", "Lighthouse Keeper", "Driftwood"),
            Album("Paper Satellites", "Orbit", 2023, 0xFF111827, 0xFFDB2777, "Launch Window", "Zero Gravity", "Apogee", "Re-entry"),
            Album("Juniper Lane", "Wildflower Roads", 2012, 0xFFF59E0B, 0xFFFDE68A, "Dust and Gold", "Fence Posts", "Honeysuckle"),
            Album("Northern Echo", "Polar Night", 2020, 0xFF0F172A, 0xFF38BDF8, "Aurora", "Frost Lines", "Snowblind"),
        )
        val list = ArrayList<Song>()
        val genres = mapOf(
            "Neon Harbor" to "Synthwave", "The Quiet Ferns" to "Folk; Indie", "Copper Coast" to "Indie Rock", "Paper Satellites" to "Electronic",
            "Juniper Lane" to "Folk", "Northern Echo" to "Ambient",
        )
        for (album in albums) {
            val cover = covers.save(picture(album.from, album.to))
            album.titles.forEachIndexed { i, title ->
                list += Song(
                    uri = "content://test/${list.size}", path = "${album.artist}/${album.name}/$title.mp3", title = title,
                    artist = album.artist, album = album.name, track = i + 1, year = album.year, genre = genres[album.artist].orEmpty(),
                    durationMs = 150_000L + (title.length * 7919L % 140) * 1000, added = 1_760_000_000_000 + list.size * 86_400_000L, cover = cover,
                )
            }
        }
        list += Song("content://test/a", "Luna Park - Summer Rain.mp3", "Summer Rain", "Luna Park", durationMs = 198_000)
        list += Song("content://test/b", "Neon Harbor - Demo.mp3", "Demo Tape", "Neon Harbor", durationMs = 121_000)
        songs = list
        index = LibraryIndex.build(songs)
        // The screens load covers in the background on a phone; here they're loaded first so the pictures have them.
        songs.map { it.cover }.filter { it.isNotEmpty() }.distinct().forEach {
            CoverCache.load(covers, it)
            TileCovers.load(covers, it)
        }
    }

    private class Album(val artist: String, val name: String, val year: Int, val from: Long, val to: Long, vararg val titles: String)

    private fun picture(from: Long, to: Long): ByteArray {
        val bitmap = Bitmap.createBitmap(600, 600, Bitmap.Config.ARGB_8888)
        val paint = Paint().apply { shader = LinearGradient(0f, 0f, 600f, 600f, from.toInt(), to.toInt(), Shader.TileMode.CLAMP) }
        Canvas(bitmap).drawRect(0f, 0f, 600f, 600f, paint)
        return ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    }

    private val played = HashMap<String, Int>()
    private val liked = mutableSetOf<String>()

    private val group = object : GroupActions {
        var last: List<Song> = emptyList()
        override fun play(songs: List<Song>, start: Int, shuffle: Boolean?) {
            last = songs
        }
    }
    private val menu = object : SongMenuActions {
        override fun setLiked(song: Song, liked: Boolean) {
            if (liked) this@BrowseScreenshotTest.liked += song.uri else this@BrowseScreenshotTest.liked -= song.uri
        }
    }

    private fun page(playing: String? = null) = PageContext(covers, playing, liked.associateWith { 0L }, menu, group)

    /** A tab with the tab bar under it, as the app shows it. */
    private fun withTabs(dark: Boolean, tab: Tab, content: @androidx.compose.runtime.Composable () -> Unit) {
        compose.setContent {
            AmbertuneTheme(darkTheme = dark) {
                Column(Modifier.fillMaxSize()) {
                    Box(Modifier.weight(1f)) { content() }
                    NavigationBar {
                        for (t in Tab.entries) {
                            NavigationBarItem(
                                selected = t == tab,
                                onClick = {},
                                icon = { Icon(painterResource(t.icon), null) },
                                label = { Text(stringResource(t.title)) },
                            )
                        }
                    }
                }
            }
        }
    }

    @Test
    fun albums() {
        withTabs(dark = true, Tab.Albums) {
            AlbumsTab(BrowseOrder.albums(index.albums, AlbumSort.Title, emptyMap()), covers, AlbumSort.Title, {}, {}, group)
        }
        compose.onNodeWithText("Moss & Light").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/albums-dark.png")
    }

    @Test
    fun albumsLight() {
        withTabs(dark = false, Tab.Albums) {
            AlbumsTab(BrowseOrder.albums(index.albums, AlbumSort.Year, emptyMap()), covers, AlbumSort.Year, {}, {}, group)
        }
        compose.onRoot().captureRoboImage("$SHOTS/albums-by-year-light.png")
        compose.onNodeWithText("Orbit").performTouchInput { longClick() }
        compose.onNodeWithText("Add to playlist").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/albums-menu-light.png")
    }

    @Test
    fun artists() {
        withTabs(dark = true, Tab.Artists) {
            ArtistsTab(BrowseOrder.artists(index.artists, ArtistSort.MostSongs, emptyMap()), covers, ArtistSort.MostSongs, {}, {}, group)
        }
        compose.onNodeWithText("Neon Harbor").assertIsDisplayed()
        compose.onNodeWithText("2 albums · 8 songs").assertIsDisplayed() // its Demo Tape isn't on an album
        compose.onNodeWithText("Luna Park").assertIsDisplayed() // featured on a song, and one of their own
        compose.onRoot().captureRoboImage("$SHOTS/artists-dark.png")
    }

    @Test
    fun playlists() {
        val views = listOf(
            PlaylistView(Playlist(1, "Road trip", "", songs.take(5).map { it.uri }, 1), songs[0].cover, songs.take(5)),
            PlaylistView(Playlist(2, "Rainy days", "", songs.drop(10).take(3).map { it.uri }, 2), songs[10].cover, songs.drop(10).take(3)),
        )
        var newSmart = 0
        val deleted = ArrayList<Long>()
        val renamed = ArrayList<String>()
        withTabs(dark = false, Tab.Playlists) {
            PlaylistsTab(
                views, covers, {}, {}, group, onNewSmart = { newSmart++ },
                playlistActions = { view ->
                    object : io.github.bagofmayo.ambertune.ui.PlaylistPageActions {
                        override fun delete() { deleted += view.playlist.id }
                        override fun rename(name: String) { renamed += name }
                    }
                },
            )
        }
        compose.onNodeWithText("Road trip").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/playlists-light.png")
        // A smart playlist is made from the button next to New playlist.
        compose.onNodeWithTag("new smart playlist").performClick()
        assertEquals(1, newSmart)
        // Held: the playlist's own Rename and Delete; the song edits are on its page's ⋮ menu instead.
        compose.onNodeWithText("Rainy days").performTouchInput { longClick() }
        compose.onNodeWithText("Rename").assertIsDisplayed()
        compose.onAllNodesWithText("Edit info for all songs…").assertCountEquals(0)
        captureScreenRoboImage("$SHOTS/playlists-hold-light.png")
        compose.onNodeWithText("Delete").performClick()
        compose.onAllNodesWithText("Delete").onLast().performClick() // the question's button
        assertEquals(listOf(2L), deleted)
    }

    @Test
    fun albumPage() {
        val album = index.albums.first { it.title == "Night Signals" }
        liked += album.songs[1].uri
        var artist = ""
        compose.setContent { AmbertuneTheme(darkTheme = true) { AlbumPage(album, page(playing = album.songs[2].uri), {}, onArtist = { artist = it }) } }
        compose.onRoot().captureRoboImage("$SHOTS/album-page-dark.png")
        compose.onNodeWithText("2021 · 4 songs", substring = true).assertIsDisplayed()
        compose.onAllNodesWithText("Neon Harbor").onFirst().performClick() // the header's artist line
        assertEquals("Neon Harbor", artist)
        compose.onNodeWithTag("page play").performClick()
        assertEquals(album.songs, group.last)
    }

    @Test
    fun songMenuLikes() {
        val album = index.albums.first { it.title == "Orbit" }
        compose.setContent { AmbertuneTheme(darkTheme = false) { AlbumPage(album, page(), {}, onArtist = {}) } }
        compose.onNodeWithText("Apogee").performTouchInput { longClick() }
        compose.onNodeWithText("Go to album").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/song-menu-light.png")
        // (Robolectric doesn't pass touches into pop-up menus, so the item's click action is used.)
        compose.onNodeWithText("Like").performSemanticsAction(SemanticsActions.OnClick)
        assertEquals(setOf(album.songs[2].uri), liked)
    }

    @Test
    fun artistPage() {
        val artist = index.artistNamed("Neon Harbor")!!
        compose.setContent { AmbertuneTheme(darkTheme = true) { ArtistPage(artist, page(), {}, onAlbum = {}) } }
        compose.onAllNodesWithText("First Light").onFirst().assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/artist-page-dark.png")
        // The search button in the heart's place: only what matches stays.
        compose.onNodeWithTag("page search").performClick()
        compose.onNodeWithTag("search").performTextInput("light")
        compose.waitForIdle()
        compose.onRoot().captureRoboImage("$SHOTS/artist-page-search-dark.png")
        compose.onNodeWithTag("search").performTextInput("zzzz")
        compose.onNodeWithText("No songs match", substring = true).assertIsDisplayed()
    }

    @Test
    fun featuredArtistPage() {
        val artist = index.artistNamed("Luna Park")!!
        compose.setContent { AmbertuneTheme(darkTheme = false) { ArtistPage(artist, page(), {}, onAlbum = {}) } }
        compose.onNodeWithText("Featured on").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/artist-page-featured-light.png")
    }

    @Test
    fun playlistPageMovesSongs() {
        val chosen = songs.take(6) + listOf<Song?>(null)
        val uris = songs.take(6).map { it.uri } + "content://gone/Old%20Song.mp3"
        val view = PlaylistView(Playlist(1, "Road trip", "", uris, 1), songs[0].cover, chosen)
        val moves = ArrayList<Pair<Int, Int>>()
        val actions = object : PlaylistPageActions {
            override fun move(from: Int, to: Int) {
                moves += from to to
            }
        }
        compose.setContent { AmbertuneTheme(darkTheme = true) { PlaylistPage(view, page(playing = songs[1].uri), actions, {}) } }
        compose.onNodeWithText("Not in your music folder now").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/playlist-page-dark.png")

        // Drag the first song's handle down three rows.
        val listTop = compose.onNodeWithTag("playlist songs").fetchSemanticsNode().boundsInRoot.top
        val title = compose.onNodeWithText(songs[0].title).fetchSemanticsNode().boundsInRoot
        val y = title.center.y - listTop
        compose.onNodeWithTag("playlist songs").performTouchInput {
            val row = 64.dp.toPx()
            val x = width - 20.dp.toPx()
            down(Offset(x, y))
            moveTo(Offset(x, y + row))
            moveTo(Offset(x, y + row * 3))
        }
        compose.onRoot().captureRoboImage("$SHOTS/playlist-moving-dark.png")
        compose.onNodeWithTag("playlist songs").performTouchInput { up() }
        assertEquals(listOf(0 to 3), moves)
    }

    @Test
    fun recentlyPlayed() {
        val rows = songs.take(6).mapIndexed { i, s -> ListedSong(s, if (i < 3) "Today 14:0$i" else "3 Dec") }
        compose.setContent {
            AmbertuneTheme(darkTheme = false) {
                SongListPage("Recently played", R.drawable.ic_history, "6 plays", rows, "", page(), {})
            }
        }
        compose.onRoot().captureRoboImage("$SHOTS/recently-played-light.png")
    }

    // ---- The More tab (Stats, Genres, Years) ----

    private fun plays(): Pair<List<Play>, List<ShortListen>> {
        val now = System.currentTimeMillis()
        val list = ArrayList<Play>()
        songs.filter { it.cover.isNotEmpty() }.forEachIndexed { i, song ->
            repeat((i * 7) % 9 + 1) { n -> list += Play(list.size.toLong(), song.uri, now - (i * 5 + n) * 3_600_000L, song.durationMs * 3 / 4) }
        }
        return list to listOf(ShortListen(songs[0].uri, now - 86_400_000, 40_000))
    }

    @Test
    fun moreTab() {
        val (plays, short) = plays()
        withTabs(dark = true, Tab.More) {
            MoreTab(moreSummary(PlayStats.compute(plays, short, null, songs.associateBy { it.uri }, index), index).copy(liked = 12), {}, {}, {})
        }
        compose.onNodeWithText("Liked").assertIsDisplayed()
        compose.onNodeWithText("Stats").assertIsDisplayed()
        compose.onNodeWithText("6 genres").assertIsDisplayed()
        compose.onNodeWithText("From 2012 to 2023").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/more-tab-dark.png")
    }

    @Test
    fun tabTopsAreAlike() {
        // Songs, Albums and Artists: the same sort row, ending at the same line; the Stats page's tab row ends there
        // too. At three screen heights.
        val (plays, short) = plays()
        val byUri = songs.associateBy { it.uri }
        var shown by androidx.compose.runtime.mutableIntStateOf(0)
        var under by androidx.compose.runtime.mutableIntStateOf(0)
        val noSongActions = object : io.github.bagofmayo.ambertune.ui.SongsActions {
            override fun search(query: String) {}
            override fun sortBy(sort: io.github.bagofmayo.ambertune.library.SongSort) {}
            override fun rescan() {}
            override fun changeFolder() {}
        }
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                Column(Modifier.fillMaxSize()) {
                    Box(Modifier.weight(1f)) {
                        when (shown) {
                            0 -> io.github.bagofmayo.ambertune.ui.SongsScreen(
                                songs = songs, total = songs.size, view = io.github.bagofmayo.ambertune.library.SongsView(),
                                scan = io.github.bagofmayo.ambertune.library.ScanStatus.Idle, folderName = "Music", covers = covers, actions = noSongActions,
                            )
                            1 -> AlbumsTab(BrowseOrder.albums(index.albums, AlbumSort.Title, emptyMap()), covers, AlbumSort.Title, {}, {}, group)
                            2 -> ArtistsTab(BrowseOrder.artists(index.artists, ArtistSort.MostSongs, emptyMap()), covers, ArtistSort.MostSongs, {}, {}, group)
                            else -> StatsPage(
                                PlayStats.compute(plays, short, null, byUri, index, false), StatsPeriod.AllTime, false, {}, {}, page(),
                                onArtist = { _, _ -> }, onAlbum = {}, onClearHistory = {}, onBack = {},
                            )
                        }
                    }
                    Box(Modifier.fillMaxWidth().height(under.dp)) // the player bar and tabs
                }
            }
        }
        fun bounds(tag: String) = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot
        val trims = mutableSetOf<Float>()
        for (height in listOf(104, 120, 144)) { // the rows below start lower; the sort row gives up 6 dp; neither
            under = height
            shown = 0
            compose.waitForIdle()
            val songsRow = bounds("songs row")
            trims += 48 * compose.density.density - songsRow.height
            for ((screen, tag) in listOf(1 to "albums row", 2 to "artists row")) {
                shown = screen
                compose.waitForIdle()
                assertEquals("$tag top at $height", songsRow.top, bounds(tag).top, 0.5f)
                assertEquals("$tag bottom at $height", songsRow.bottom, bounds(tag).bottom, 0.5f)
            }
            shown = 3
            compose.waitForIdle()
            assertEquals("stats tabs bottom at $height", songsRow.bottom, bounds("stats tabs").bottom, 0.5f)
            if (height == 120) compose.onRoot().captureRoboImage("$SHOTS/stats-top-dark.png")
        }
        assertEquals("one height trims the sort row, the others don't: $trims", 2, trims.size)
    }

    @Test
    @Config(qualifiers = PHONE, fontScale = 1.3f)
    fun statsPageLargeText() {
        val (plays, short) = plays()
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                StatsPage(
                    PlayStats.compute(plays, short, null, songs.associateBy { it.uri }, index, false), StatsPeriod.AllTime, false, {}, {}, page(),
                    onArtist = { _, _ -> }, onAlbum = {}, onClearHistory = {}, onBack = {},
                )
            }
        }
        val choice = compose.onNodeWithTag("by plays").fetchSemanticsNode().boundsInRoot
        val play = compose.onNodeWithTag("stats play").fetchSemanticsNode().boundsInRoot
        assertEquals((play.top + play.bottom) / 2, (choice.top + choice.bottom) / 2, 1f) // centred with larger text too
        compose.onRoot().captureRoboImage("$SHOTS/stats-large-text-dark.png")
    }

    @Test
    fun statsPage() {
        val (plays, short) = plays()
        val byUri = songs.associateBy { it.uri }
        var opened: String? = null
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                val byTime = androidx.compose.runtime.remember { androidx.compose.runtime.mutableStateOf(false) }
                StatsPage(
                    PlayStats.compute(plays, short, null, byUri, index, byTime.value), StatsPeriod.AllTime, byTime.value, {}, { byTime.value = it }, page(),
                    onArtist = { _, name -> opened = name }, onAlbum = { opened = it.title }, onClearHistory = {}, onBack = {},
                )
            }
        }
        compose.onNodeWithTag("stats total").assertIsDisplayed()
        // Plays / Time sits centred on the Play and Shuffle buttons (the same space above and below it).
        val choice = compose.onNodeWithTag("by plays").fetchSemanticsNode().boundsInRoot
        val play = compose.onNodeWithTag("stats play").fetchSemanticsNode().boundsInRoot
        assertEquals((play.top + play.bottom) / 2, (choice.top + choice.bottom) / 2, 1f)
        val tabs = compose.onNodeWithTag("stats tabs").fetchSemanticsNode().boundsInRoot
        val first = compose.onNodeWithTag("stats list").fetchSemanticsNode().children.first().boundsInRoot
        // The same space above it (to the tab row's line) and below it (to the first row).
        assertEquals(choice.top - tabs.bottom, first.top - choice.bottom, 1f)
        compose.onRoot().captureRoboImage("$SHOTS/stats-songs-dark.png")
        compose.onNodeWithText("Artists").performClick()
        compose.onRoot().captureRoboImage("$SHOTS/stats-artists-dark.png")
        compose.onNodeWithTag("by time").performClick()
        compose.onNodeWithText("Albums").performClick()
        compose.onRoot().captureRoboImage("$SHOTS/stats-albums-by-time-dark.png")
        compose.onAllNodesWithText("Orbit").onFirst().performClick()
        assertEquals("Orbit", opened)
        compose.onNodeWithText("History").performClick()
        compose.onRoot().captureRoboImage("$SHOTS/stats-history-dark.png")
    }

    @Test
    fun genresAndAGenre() {
        compose.setContent { AmbertuneTheme(darkTheme = false) { TagListPage("Genres", index.genres, covers, group, {}, {}) } }
        compose.onNodeWithText("No genre").assertIsDisplayed() // the songs without one, last
        compose.onNodeWithText("Folk").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/genres-light.png")
        // "Folk; Indie": The Quiet Ferns are under Folk and under Indie.
        val folk = index.genres.first { it.name == "Folk" }
        assertEquals(listOf("Moss & Light", "Wildflower Roads"), folk.albums.map { it.title }) // newest first
        assertEquals(listOf("Moss & Light"), index.genres.first { it.name == "Indie" }.albums.map { it.title })
    }

    @Test
    fun aGenre() {
        val folk = index.genres.first { it.name == "Folk" }
        compose.setContent { AmbertuneTheme(darkTheme = true) { TagPage(folk, page(), {}, {}) } }
        compose.onNodeWithTag("tag page").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/genre-page-dark.png")
        // Search, as on an artist's page.
        compose.onNodeWithTag("page search").performClick()
        compose.onNodeWithTag("search").performTextInput("moss")
        compose.waitForIdle()
        compose.onRoot().captureRoboImage("$SHOTS/genre-page-search-dark.png")
    }

    @Test
    fun years() {
        compose.setContent { AmbertuneTheme(darkTheme = true) { TagListPage("Years", index.years, covers, group, {}, {}) } }
        compose.onNodeWithText("2020s").assertIsDisplayed()
        compose.onNodeWithText("2023").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/years-dark.png")
        assertEquals(listOf("2020s", "2023", "2021", "2020", "2010s", "2019", "2017", "2015", "2012", "No year"), index.years.map { it.name })
    }

    // ---- Song page, liked albums and playlists, pictures, smart playlists ----

    @Test
    fun songPage() {
        val song = songs.first { it.title == "Static Hearts" }
        val plays = listOf(Play(1, song.uri, System.currentTimeMillis() - 3_600_000, 200_000), Play(2, songs[5].uri, 1, 200_000))
        val info = SongPageInfo.of(song, index, plays, plays.groupingBy { it.uri }.eachCount(), emptyList())
        assertEquals(listOf("Night Signals", "First Light"), (listOfNotNull(info.album) + info.likeIt).map { it.title })
        var album = ""
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                SongPage(
                    info, page(playing = song.uri), isPlaying = true, onPlayPause = {}, onBack = {}, onAlbum = { album = it.title }, onArtist = {},
                    progress = kotlinx.coroutines.flow.MutableStateFlow(io.github.bagofmayo.ambertune.playback.Progress(65_000, song.durationMs)),
                )
            }
        }
        compose.onNodeWithText("More like it").assertIsDisplayed()
        compose.onNodeWithTag("waveform time").assertTextEquals("1:05") // where it's playing, under the waveform
        // Each title over its own album, in the row that scrolls sideways (they scroll together).
        val from = compose.onNodeWithText("From the album").fetchSemanticsNode().boundsInRoot
        val like = compose.onNodeWithText("More like it").fetchSemanticsNode().boundsInRoot
        assertTrue("More like it starts a tile later", like.left - from.left > 140 * compose.density.density)
        compose.onNodeWithTag("song page album").performClick() // the album, under the artist
        assertEquals("Night Signals", album)
        album = ""
        compose.onRoot().captureRoboImage("$SHOTS/song-page-dark.png")
        compose.onNodeWithTag("song page list").performScrollToNode(hasTestTag("song details"))
        compose.onRoot().captureRoboImage("$SHOTS/song-page-details-dark.png")
        compose.onNodeWithText("Night Signals", useUnmergedTree = true).performClick()
        assertEquals("Night Signals", album)
    }

    @Test
    fun moreLikeItTitleStaysAtTheLeftEdge() {
        val song = songs.first { it.title == "Static Hearts" }
        val base = SongPageInfo.of(song, index, emptyList(), emptyMap(), emptyList())
        val others = index.albums.filter { it.key != base.album?.key }.take(5)
        val info = SongPageInfo(song, base.album, base.artistName, others, emptyList(), emptyList(), 0)
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                SongPage(info, page(), isPlaying = false, onPlayPause = {}, onBack = {}, onAlbum = {}, onArtist = {})
            }
        }
        val edge = 20 * compose.density.density
        // Scrolled along: From the album went off with its album; More like it stopped at the left edge and stays.
        compose.onNodeWithTag("song page albums").performScrollToIndex(4)
        compose.waitForIdle()
        assertEquals(edge, compose.onNodeWithText("More like it").fetchSemanticsNode().boundsInRoot.left, 1f)
        assertTrue(compose.onNodeWithText("From the album").fetchSemanticsNode().boundsInRoot.right <= 0f)
        compose.onRoot().captureRoboImage("$SHOTS/song-page-albums-scrolled-dark.png")
        // Back at the start: each title over its own album again.
        compose.onNodeWithTag("song page albums").performScrollToIndex(0)
        compose.waitForIdle()
        assertEquals(edge, compose.onNodeWithText("From the album").fetchSemanticsNode().boundsInRoot.left, 1f)
        assertTrue(compose.onNodeWithText("More like it").fetchSemanticsNode().boundsInRoot.left > edge + 140 * compose.density.density)
    }

    @Test
    fun likedAlbumAndItsPicture() {
        val album = index.albums.first { it.title == "Tidal" }
        var likedAlbum: Pair<String, Boolean>? = null
        var picture: Pair<PictureKind, String>? = null
        val actions = object : GroupActions {
            override fun setAlbumLiked(album: AlbumGroup, liked: Boolean) {
                likedAlbum = album.title to liked
            }
            override fun changePicture(kind: PictureKind, key: String) {
                picture = kind to key
            }
        }
        compose.setContent {
            AmbertuneTheme(darkTheme = false) {
                AlbumPage(album, PageContext(covers, null, emptyMap(), menu, actions, mapOf(album.key to 1L)), {}, onArtist = {})
            }
        }
        compose.onNodeWithTag("page like").performClick()
        assertEquals("Tidal" to false, likedAlbum) // it was liked
        compose.onNodeWithTag("page menu").performClick()
        compose.onNodeWithText("Change picture…").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/album-page-menu-light.png")
        compose.onNodeWithText("Change picture…").performSemanticsAction(SemanticsActions.OnClick)
        assertEquals(PictureKind.Album to album.key, picture)
    }

    @Test
    fun albumsTabHearts() {
        val albumLikes = index.albums.filter { it.title in setOf("Orbit", "Tidal") }.associate { it.key to 1L }
        withTabs(dark = true, Tab.Albums) {
            AlbumsTab(BrowseOrder.albums(index.albums, AlbumSort.Title, emptyMap()), covers, AlbumSort.Title, {}, {}, group, likedAlbums = albumLikes)
        }
        compose.onRoot().captureRoboImage("$SHOTS/albums-liked-dark.png")
    }

    @Test
    fun likedPage() {
        val albumLikes = index.albums.filter { it.title in setOf("Orbit", "Tidal") }.associate { it.key to 1L }
        val playlist = PlaylistView(Playlist(1, "Road trip", "", songs.take(5).map { it.uri }, 1, liked = 2), songs[0].cover, songs.take(5))
        val liked = songs.take(4)
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                SongListPage(
                    "Liked", io.github.bagofmayo.ambertune.R.drawable.ic_favorite, "4 songs", liked.map { ListedSong(it, "3:00") }, "", page(), {},
                    extra = { search ->
                        likedRow(
                            listOf(playlist).filter { search.matches(it.playlist.name) },
                            index.albums.filter { it.key in albumLikes && search.matches(it.title, it.artist) }, page().copy(albumLikes = albumLikes), {}, {},
                        )
                        if (liked.any { search.matches(it.title, it.artist, it.album) }) item { SectionTitle("Liked songs") }
                    },
                    searchLabel = io.github.bagofmayo.ambertune.R.string.search_liked,
                    extraMatches = { search -> search.matches("Road trip") },
                )
            }
        }
        compose.onNodeWithText("Playlists and albums").assertIsDisplayed()
        compose.onRoot().captureRoboImage("$SHOTS/liked-page-dark.png")
        compose.onNodeWithTag("page search").performClick()
        compose.onNodeWithTag("search").performTextInput("road")
        compose.waitForIdle()
        compose.onNodeWithText("Road trip").assertIsDisplayed() // the playlist matches, so no "No songs match"
        compose.onAllNodesWithText("No songs match", substring = true).assertCountEquals(0)
        compose.onRoot().captureRoboImage("$SHOTS/liked-page-search-dark.png")
    }

    @Test
    fun smartPlaylists() {
        val rules = SmartRules(rules = listOf(SmartRule(SmartField.Genre, SmartOperator.Is, "Folk"), SmartRule(SmartField.Year, SmartOperator.AtLeast, "2015")), order = SmartOrder.Newest, limit = 25)
        val picked = SmartPlaylists.select(rules, songs, emptyMap(), emptyMap(), System.currentTimeMillis())
        assertEquals(listOf("Moss & Light"), picked.map { it.album }.distinct())
        val smart = PlaylistView(Playlist(3, "New folk", "", emptyList(), 3, smart = rules), picked.first().cover, picked)
        val views = listOf(
            PlaylistView(Playlist(1, "Road trip", "", songs.take(5).map { it.uri }, 1, liked = 2), songs[0].cover, songs.take(5)),
            PlaylistView(Playlist(2, "Rainy days", "", songs.drop(10).take(3).map { it.uri }, 2), songs[10].cover, songs.drop(10).take(3)),
            smart,
            PlaylistView(Playlist(4, "Top 25", "", emptyList(), 4, smart = SmartRules(order = SmartOrder.MostPlayed, limit = 25)), "", emptyList()),
        )
        val moves = ArrayList<Pair<Int, Int>>()
        withTabs(dark = false, Tab.Playlists) {
            PlaylistsTab(views, covers, {}, {}, group, onMove = { a, b -> moves += a to b })
        }
        compose.onRoot().captureRoboImage("$SHOTS/playlists-smart-light.png")
        compose.onNodeWithTag("tab menu").performClick()
        compose.onNodeWithText("New smart playlist").assertIsDisplayed()
        captureScreenRoboImage("$SHOTS/playlists-menu-light.png")
    }

    @Test
    fun smartPlaylistPage() {
        val rules = SmartRules(rules = listOf(SmartRule(SmartField.Genre, SmartOperator.Is, "Folk"), SmartRule(SmartField.Year, SmartOperator.AtLeast, "2015")), order = SmartOrder.Newest, limit = 25)
        val picked = SmartPlaylists.select(rules, songs, emptyMap(), emptyMap(), System.currentTimeMillis())
        val smart = PlaylistView(Playlist(3, "New folk", "", emptyList(), 3, smart = rules), picked.first().cover, picked)
        var editing = false
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                PlaylistPage(smart, page(), object : PlaylistPageActions {
                    override fun editRules() {
                        editing = true
                    }
                }, {})
            }
        }
        // No rules line under the header: Edit rules is in the ⋮ menu.
        compose.onAllNodesWithTag("smart rules").assertCountEquals(0)
        compose.onRoot().captureRoboImage("$SHOTS/smart-playlist-page-dark.png")
        compose.onNodeWithContentDescription("More options").performClick()
        compose.onNodeWithText("Edit rules").performClick()
        assertTrue(editing)
    }

    @Test
    fun smartPlaylistEditor() {
        var saved: Pair<String, SmartRules>? = null
        compose.setContent {
            AmbertuneTheme(darkTheme = true) {
                SmartPlaylistEditor(
                    initialName = "",
                    initial = SmartRules(rules = listOf(SmartRule(SmartField.Genre, SmartOperator.Contains, "folk"), SmartRule(SmartField.Plays, SmartOperator.AtLeast, ""))),
                    count = { SmartPlaylists.select(it, songs, emptyMap(), emptyMap(), 0).size },
                    onSave = { name, rules -> saved = name to rules },
                    onDismiss = {},
                )
            }
        }
        compose.onNodeWithText("7 songs match").assertExists() // the play count rule isn't filled in: left out
        compose.onNodeWithTag("smart name").performTextInput("Folk")
        captureScreenRoboImage("$SHOTS/smart-editor-dark.png")
        compose.onNodeWithTag("smart save").performClick()
        assertEquals("Folk", saved?.first)
        assertEquals(2, saved?.second?.rules?.size)
    }
}
