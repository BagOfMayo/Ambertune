package io.github.bagofmayo.ambertune.ui

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.zIndex
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.AlbumGroup
import io.github.bagofmayo.ambertune.library.ArtistGroup
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.PictureKind
import io.github.bagofmayo.ambertune.library.Song
import java.text.DateFormat
import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Date
import java.util.Locale
import kotlin.math.roundToInt

private val ROW_HEIGHT = 64.dp
private val HANDLE_WIDTH = 52.dp

/** What every page shows the same way: the playing song, the hearts, and the song menu. */
data class PageContext(
    val covers: CoverStore?,
    val playingUri: String?,
    val likes: Map<String, Long>,
    val menu: SongMenuActions,
    val actions: GroupActions,
    /** The liked albums' keys (a small heart on their tiles). */
    val albumLikes: Map<String, Long> = emptyMap(),
    /** Where the cover's colour glows (Settings › Appearance › Use colour from the cover). */
    val glowing: Set<io.github.bagofmayo.ambertune.playback.GlowPlace> = emptySet(),
)

/** A page above the tabs: a bar with Back, its name and (maybe) a menu, then its content. */
@Composable
fun PageScaffold(
    title: String,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    menu: (@Composable () -> Unit)? = null,
    content: @Composable ColumnScope.() -> Unit,
) {
    Surface(modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        Column(Modifier.fillMaxSize().statusBarsPadding()) {
            // As tall as a tab's title bar, so Back, the name and ⋮ sit where the tabs' do.
            Row(Modifier.fillMaxWidth().height(64.dp).padding(start = 4.dp, end = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = onBack) { Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back)) }
                Text(
                    title,
                    style = MaterialTheme.typography.titleLarge,
                    color = MaterialTheme.colorScheme.onBackground,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f).padding(start = 4.dp),
                )
                menu?.invoke()
            }
            content()
        }
    }
}

/** A list's "nothing here" note: centred, a little below the top (the same on tabs, pages, Stats and the queue). */
@Composable
fun EmptyNote(text: String, modifier: Modifier = Modifier) {
    Text(
        text,
        style = MaterialTheme.typography.bodyLarge,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        textAlign = androidx.compose.ui.text.style.TextAlign.Center,
        modifier = modifier.fillMaxWidth().padding(top = 48.dp, start = 24.dp, end = 24.dp),
    )
}

/**
 * A page's top: the picture on the left, the name and facts on the right ([link] makes the second line tappable,
 * an album's artist), and Play and Shuffle under them.
 */
@Composable
fun PageHeader(
    title: String,
    lines: List<String>,
    songs: List<Song>,
    actions: GroupActions,
    picture: @Composable (Modifier) -> Unit,
    link: (() -> Unit)? = null,
    /** An album's or playlist's heart next to Play and Shuffle (null: none). */
    liked: Boolean? = null,
    onLike: () -> Unit = {},
    /** A small button in the heart's place (an artist's search), when there's no heart. */
    button: (@Composable () -> Unit)? = null,
    /** The cover whose colour glows behind the header (null: no glow). */
    glowCover: String? = null,
    covers: CoverStore? = null,
    /** Pixels the three equal spaces grow (or shrink, below 0) by in all, shared out evenly (see rememberHeaderStretch). */
    stretchPx: Int = 0,
    /** The name in the accent colour (an album's, as Settings › Appearance says). */
    accentTitle: Boolean = false,
) {
    val colors = MaterialTheme.colorScheme
    val density = androidx.compose.ui.platform.LocalDensity.current
    val share = stretchPx / 3
    val (above, between, under) = with(density) { Triple((16.dp.roundToPx() + share).toDp(), (12.dp.roundToPx() + share).toDp(), (12.dp.roundToPx() + stretchPx - 2 * share).toDp()) }
    // The same space above the picture, between it and Play, and under Play (Play and the heart keep 4 dp of touch
    // room above and below them, so 12 + 4 = 16 there).
    Column(Modifier.fillMaxWidth().pageGlow(glowCover, covers, 82.dp, 82.dp).padding(start = 16.dp, end = 16.dp, top = above, bottom = under)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            picture(Modifier.size(132.dp))
            Spacer(Modifier.width(16.dp))
            Column(Modifier.weight(1f)) {
                Text(title, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold, color = if (accentTitle) colors.primary else colors.onBackground, maxLines = 3, overflow = TextOverflow.Ellipsis)
                lines.forEachIndexed { i, line ->
                    val linked = i == 0 && link != null
                    Text(
                        line,
                        style = MaterialTheme.typography.bodyMedium,
                        color = if (linked) colors.onBackground else colors.onSurfaceVariant, // the artist: white (black in the light theme)
                        fontWeight = if (linked) FontWeight.Medium else FontWeight.Normal,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.padding(top = 4.dp).then(if (linked) Modifier.clickable(onClick = link!!) else Modifier),
                    )
                }
            }
        }
        Spacer(Modifier.height(between))
        Row(horizontalArrangement = Arrangement.spacedBy(12.dp), verticalAlignment = Alignment.CenterVertically) {
            Button(onClick = { actions.play(songs, shuffle = false) }, enabled = songs.isNotEmpty(), modifier = Modifier.weight(1f).testTag("page play")) {
                Icon(painterResource(R.drawable.ic_play), null, Modifier.size(20.dp))
                Spacer(Modifier.width(6.dp))
                Text(stringResource(R.string.play_all))
            }
            OutlinedButton(onClick = { actions.play(songs, shuffle = true) }, enabled = songs.isNotEmpty(), modifier = Modifier.weight(1f)) {
                Icon(painterResource(R.drawable.ic_shuffle), null, Modifier.size(20.dp))
                Spacer(Modifier.width(6.dp))
                Text(stringResource(R.string.shuffle_play))
            }
            if (liked != null) {
                IconButton(onClick = onLike, modifier = Modifier.testTag("page like")) {
                    Icon(
                        painterResource(if (liked) R.drawable.ic_favorite else R.drawable.ic_favorite_border),
                        stringResource(if (liked) R.string.remove_from_liked else R.string.like),
                        tint = if (liked) colors.primary else colors.onSurfaceVariant,
                    )
                }
            } else {
                button?.invoke()
            }
        }
    }
}

/**
 * The ⋮ menu of an album's, artist's, genre's or year's page: Add to queue, Add to playlist, then Change picture…
 * and (when it has one of its own) Remove picture.
 */
@Composable
fun GroupPageMenu(songs: List<Song>, actions: GroupActions, picture: Pair<PictureKind, String>?, hasOwnPicture: Boolean) {
    var open by remember { mutableStateOf(false) }
    Box {
        IconButton(onClick = { open = true }, modifier = Modifier.testTag("page menu")) { Icon(painterResource(R.drawable.ic_more_vert), stringResource(R.string.more_options)) }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
            @Composable
            fun item(text: Int, icon: Int, action: () -> Unit) = DropdownMenuItem(
                text = { Text(stringResource(text)) },
                leadingIcon = { Icon(painterResource(icon), null) },
                onClick = {
                    open = false
                    action()
                },
            )
            item(R.string.play_next, R.drawable.ic_playlist_play) { actions.playNext(songs) }
            item(R.string.add_to_queue, R.drawable.ic_queue_music) { actions.addToQueue(songs) }
            item(R.string.add_to_playlist, R.drawable.ic_playlist_add) { actions.addToPlaylist(songs) }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant, modifier = Modifier.padding(vertical = 4.dp))
            if (picture != null) {
                item(R.string.change_picture, R.drawable.ic_image) { actions.changePicture(picture.first, picture.second) }
                if (hasOwnPicture) item(R.string.remove_picture, R.drawable.ic_close) { actions.removePicture(picture.first, picture.second) }
            }
            if (songs.isNotEmpty()) {
                item(R.string.set_cover_all, R.drawable.ic_image) { actions.setCover(songs) }
                item(R.string.edit_info_all, R.drawable.ic_edit) { actions.editInfo(songs) }
            }
            AppMenuSettings { open = false }
        }
    }
}

@Composable
fun SectionTitle(text: String) {
    Text(
        text,
        style = MaterialTheme.typography.titleMedium,
        fontWeight = FontWeight.SemiBold,
        color = MaterialTheme.colorScheme.onBackground,
        modifier = Modifier.padding(start = 20.dp, end = 20.dp, top = 16.dp, bottom = 8.dp),
    )
}

@Composable
private fun TrackNumber(number: Int, width: androidx.compose.ui.unit.Dp = 48.dp) {
    Box(Modifier.size(width, 48.dp), contentAlignment = Alignment.Center) {
        Text(
            number.toString(),
            style = MaterialTheme.typography.bodyLarge,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

/** "1 h 12 min", "38 min". */
fun formatTotal(durationMs: Long): String {
    val minutes = (durationMs + 30_000) / 60_000
    return if (minutes >= 60) "${minutes / 60} h ${minutes % 60} min" else "$minutes min"
}

/** An album: its cover, title, artist (tap for the artist's page), year, and its songs by disc and track number. */
@Composable
fun AlbumPage(album: AlbumGroup, page: PageContext, onBack: () -> Unit, onArtist: (String) -> Unit, modifier: Modifier = Modifier) {
    val count = pluralStringResource(R.plurals.song_count, album.songs.size, album.songs.size)
    val facts = listOfNotNull(album.year.takeIf { it > 0 }?.toString(), count, formatTotal(album.durationMs)).joinToString(" · ")
    val liked = album.key in page.albumLikes
    PageScaffold(album.title, onBack, modifier.testTag("album page"), menu = {
        GroupPageMenu(album.songs, page.actions, if (album.isUnknown) null else PictureKind.Album to album.key, album.hasOwnPicture)
    }) {
        val listState = rememberLazyListState()
        // At the top, the last row ends at the player bar; the header's spaces take up the difference.
        val stretch = rememberHeaderFit(listState, album.songs.size)
        LazyColumn(state = listState, modifier = Modifier.fillMaxSize().whenFitted(stretch).testTag("album page list")) {
            item {
                PageHeader(
                    album.title, listOf(album.artist, facts), album.songs, page.actions, picture = { TileCover(album.cover, page.covers, it) }, link = { onArtist(album.artist) },
                    glowCover = album.cover.takeIf { io.github.bagofmayo.ambertune.playback.GlowPlace.Albums in page.glowing }, covers = page.covers,
                    liked = if (album.isUnknown) null else liked, onLike = { page.actions.setAlbumLiked(album, !liked) },
                    stretchPx = stretch.px,
                    accentTitle = io.github.bagofmayo.ambertune.playback.TitlePlace.AlbumPage in LocalAccentTitles.current,
                )
                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            }
            var disc = -1
            // Track numbers (with the covers) where every song has one; otherwise the covers alone, as in other lists.
            val numbered = album.songs.all { it.track > 0 }
            album.songs.forEachIndexed { index, song ->
                val songDisc = maxOf(song.disc, 1)
                if (album.discs > 1 && songDisc != disc) {
                    disc = songDisc
                    item(key = "disc$songDisc") { SectionTitle(stringResource(R.string.disc_number, songDisc)) }
                }
                item(key = song.uri) {
                    SongRow(
                        song,
                        page.covers,
                        playing = song.uri == page.playingUri,
                        liked = song.uri in page.likes,
                        onClick = { page.actions.play(album.songs, index) },
                        menu = page.menu,
                        // The track number, then the song's cover, centred under the album's cover: the row's 16 dp
                        // + 38 + 4 + half of 48 = 82 dp, the header's 16 + half of 132.
                        leading = if (numbered) ({
                            androidx.compose.foundation.layout.Row(verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                                TrackNumber(song.track, width = 38.dp)
                                androidx.compose.foundation.layout.Spacer(Modifier.width(4.dp))
                                TileCover(song.cover, page.covers, Modifier.size(48.dp), shape = androidx.compose.foundation.shape.RoundedCornerShape(8.dp))
                            }
                        }) else null,
                        // The artist only where it isn't the album's (a compilation, a guest).
                        subtitle = if (song.artist.trim().equals(album.artist, ignoreCase = true)) "" else song.artist,
                    )
                }
            }
        }
    }
}


/**
 * A page's search (artist, genre, year, Liked): the button in the heart's place opens a box under the header, and only
 * what matches every typed word stays on the page.
 */
class PageSearch(open: androidx.compose.runtime.MutableState<Boolean>, query: androidx.compose.runtime.MutableState<String>) {
    var open by open
    var query by query
    private val words get() = query.trim().lowercase().split(' ').filter { it.isNotEmpty() }
    val active: Boolean get() = words.isNotEmpty()
    fun matches(vararg texts: String): Boolean = words.let { w -> w.all { word -> texts.any { it.lowercase().contains(word) } } }
    fun toggle() {
        open = !open
        if (!open) query = ""
    }
}

@Composable
fun rememberPageSearch(key: Any): PageSearch {
    val open = rememberSaveable(key) { mutableStateOf(false) }
    val query = rememberSaveable(key) { mutableStateOf("") }
    return remember(open, query) { PageSearch(open, query) }
}

/** The search button, for [PageHeader]'s button slot. */
@Composable
fun PageSearchButton(search: PageSearch, label: Int) {
    IconButton(onClick = search::toggle, modifier = Modifier.testTag("page search")) {
        Icon(
            painterResource(R.drawable.ic_search), stringResource(label),
            tint = if (search.open) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
        )
    }
}

/** The search box under the header (while open), and "No songs match" when nothing does ([nothing]). */
fun LazyListScope.pageSearchBox(search: PageSearch, label: Int, nothing: Boolean) {
    if (search.open) {
        item(key = "search") {
            val focus = remember { FocusRequester() }
            SearchBox(search.query, { search.query = it }, Modifier.padding(horizontal = 16.dp).focusRequester(focus), label)
            LaunchedEffect(Unit) { focus.requestFocus() }
        }
    }
    if (search.active && nothing) {
        item(key = "no matches") {
            EmptyNote(stringResource(R.string.no_matches, search.query.trim()))
        }
    }
}

/** An artist: their picture, albums and the albums they're featured on (sideways rows), then all their songs. */
@Composable
fun ArtistPage(artist: ArtistGroup, page: PageContext, onBack: () -> Unit, onAlbum: (AlbumGroup) -> Unit, modifier: Modifier = Modifier) {
    PageScaffold(artist.name, onBack, modifier.testTag("artist page"), menu = {
        GroupPageMenu(artist.songs, page.actions, if (artist.isUnknown) null else PictureKind.Artist to artist.key, artist.hasOwnPicture)
    }) {
        // Search (the button in the heart's place): only the albums, featured albums and songs that match are shown.
        val search = rememberPageSearch(artist.key)
        val albums = artist.albums.filter { !it.isUnknown || artist.albums.size > 1 }.filter { search.matches(it.title, it.artist) }
        val featured = artist.featuredAlbums.filter { search.matches(it.title, it.artist) }
        val songs = artist.songs.filter { search.matches(it.title, it.album, it.artist) }
        val listState = rememberLazyListState()
        // At the top, the last row ends at the player bar; the header's spaces take up the difference.
        val stretch = rememberHeaderFit(listState, songs.size)
        LazyColumn(state = listState, modifier = Modifier.fillMaxSize().whenFitted(stretch)) {
            item {
                PageHeader(
                    artist.name,
                    listOf(artistSummary(artist), formatTotal(artist.songs.sumOf { it.durationMs })),
                    artist.songs,
                    page.actions,
                    picture = { TileCover(artist.cover, page.covers, it, shape = CircleShape, placeholder = R.drawable.ic_person) },
                    button = { PageSearchButton(search, R.string.search_artist_songs) },
                    glowCover = artist.cover.takeIf { io.github.bagofmayo.ambertune.playback.GlowPlace.Artists in page.glowing }, covers = page.covers,
                    stretchPx = stretch.px,
                )
            }
            pageSearchBox(search, R.string.search_artist_songs, nothing = albums.isEmpty() && featured.isEmpty() && songs.isEmpty())
            albumRow(albums, R.string.albums, page, onAlbum)
            albumRow(featured, R.string.featured_on, page, onAlbum)
            if (songs.isNotEmpty()) item { SectionTitle(stringResource(R.string.songs)) }
            itemsIndexed(songs, key = { _, song -> song.uri }) { index, song ->
                SongRow(
                    song,
                    page.covers,
                    playing = song.uri == page.playingUri,
                    liked = song.uri in page.likes,
                    onClick = { page.actions.play(songs, index) },
                    menu = page.menu,
                    subtitle = if (song.album == Song.UNKNOWN_ALBUM) song.artist else song.album,
                )
            }
        }
    }
}

fun LazyListScope.albumRow(albums: List<AlbumGroup>, title: Int, page: PageContext, onAlbum: (AlbumGroup) -> Unit) {
    if (albums.isEmpty()) return
    item(key = "row$title") {
        Column {
            SectionTitle(stringResource(title))
            LazyRow(contentPadding = PaddingValues(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                items(albums, key = { it.key }) { album ->
                    AlbumTile(
                        album,
                        page.covers,
                        onClick = { onAlbum(album) },
                        actions = page.actions,
                        modifier = Modifier.width(140.dp),
                        subtitle = if (title == R.string.featured_on) album.artist else album.year.takeIf { it > 0 }?.toString().orEmpty(),
                        liked = album.key in page.albumLikes,
                    )
                }
            }
        }
    }
}

/** A row for a playlist's song that isn't in the music folder now: it keeps its place until it comes back. */
private fun missingSong(uri: String) = Song(
    uri = uri, path = "", title = Uri.decode(uri.substringAfterLast('/')).substringAfterLast('/').substringBeforeLast('.'),
    artist = "", album = Song.UNKNOWN_ALBUM, albumArtist = "", genre = "", year = 0, track = 0, disc = 0,
    durationMs = 0, size = 0, modified = 0, added = 0, cover = "",
)

/** What a playlist page can change. */
interface PlaylistPageActions {
    fun setLiked(liked: Boolean) {}
    fun editRules() {}
    fun export() {}
    fun rename(name: String) {}
    fun delete() {}
    fun remove(position: Int) {}
    fun move(from: Int, to: Int) {}
    fun setPicture(picture: Uri?) {}
    /** The + button: pick songs in the Songs tab to add. */
    fun addSongs() {}
}

/**
 * A playlist: its picture, name and songs, in your order. Drag a song's handle to move it; hold it for its menu
 * (with Remove from playlist). The ⋮ menu renames it, sets its picture or deletes it.
 */
@Composable
fun PlaylistPage(view: PlaylistView, page: PageContext, actions: PlaylistPageActions, onBack: () -> Unit, modifier: Modifier = Modifier) {
    var renaming by rememberSaveable { mutableStateOf(false) }
    var deleting by rememberSaveable { mutableStateOf(false) }
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri -> if (uri != null) actions.setPicture(uri) }
    val smart = view.playlist.isSmart
    val songs = view.songs
    val playable = view.available
    val listState = rememberLazyListState()
    val res = androidx.compose.ui.platform.LocalContext.current.resources
    val reorder = rememberReorderState(listState, ROW_HEIGHT, first = 1) // (after the header)
    val stretch = rememberHeaderFit(listState, songs.size) // the last row at the player bar (see AlbumPage)
    val colors = MaterialTheme.colorScheme

    PageScaffold(
        view.playlist.name,
        onBack,
        modifier.testTag("playlist page"),
        menu = {
            var open by remember { mutableStateOf(false) }
            // + : pick songs in the Songs tab to add (not to a smart playlist: its rules choose its songs).
            if (!smart) {
                IconButton(onClick = actions::addSongs, modifier = Modifier.testTag("playlist add songs")) {
                    Icon(painterResource(R.drawable.ic_add), stringResource(R.string.add_songs))
                }
            }
            Box {
                IconButton(onClick = { open = true }) { Icon(painterResource(R.drawable.ic_more_vert), stringResource(R.string.more_options)) }
                DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
                    @Composable
                    fun item(text: Int, icon: Int, action: () -> Unit) = DropdownMenuItem(
                        text = { Text(stringResource(text)) },
                        leadingIcon = { Icon(painterResource(icon), null) },
                        onClick = {
                            open = false
                            action()
                        },
                    )
                    item(R.string.add_to_queue, R.drawable.ic_queue_music) { page.actions.addToQueue(playable) }
                    item(R.string.add_to_playlist, R.drawable.ic_playlist_add) { page.actions.addToPlaylist(playable) }
                    HorizontalDivider(color = colors.outlineVariant, modifier = Modifier.padding(vertical = 4.dp))
                    item(R.string.set_cover_all, R.drawable.ic_image) { page.actions.setCover(playable) }
                    item(R.string.edit_info_all, R.drawable.ic_edit) { page.actions.editInfo(playable) }
                    HorizontalDivider(color = colors.outlineVariant, modifier = Modifier.padding(vertical = 4.dp))
                    if (smart) item(R.string.edit_rules, R.drawable.ic_smart_playlist) { actions.editRules() }
                    item(R.string.export_m3u, R.drawable.ic_file_save) { actions.export() }
                    item(R.string.set_playlist_cover, R.drawable.ic_image) {
                        pick.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
                    }
                    if (view.playlist.cover.isNotEmpty()) item(R.string.use_first_song_cover, R.drawable.ic_music_note) { actions.setPicture(null) }
                    item(R.string.rename, R.drawable.ic_edit) { renaming = true }
                    item(R.string.delete, R.drawable.ic_delete) { deleting = true }
                    AppMenuSettings { open = false }
                }
            }
        },
    ) {
        // A smart playlist's songs come from its rules: they can't be moved or taken out by hand.
        Box(Modifier.weight(1f).reorderable(reorder, songs.size, HANDLE_WIDTH, enabled = !smart, onMove = actions::move)) {
            LazyColumn(state = listState, modifier = Modifier.fillMaxSize().whenFitted(stretch).testTag("playlist songs")) {
                item(key = "header") {
                    val count = pluralStringResource(R.plurals.song_count, songs.size, songs.size)
                    val liked = view.playlist.liked != null
                    PageHeader(
                        view.playlist.name,
                        listOfNotNull(
                            if (smart) stringResource(R.string.smart_playlist).uppercase() else null,
                            count + if (playable.isEmpty()) "" else " · " + formatTotal(playable.sumOf { it.durationMs }),
                        ),
                        playable,
                        page.actions,
                        picture = { PlaylistPicture(view, page.covers, it) },
                        liked = liked,
                        onLike = { actions.setLiked(!liked) },
                        glowCover = view.cover.takeIf { io.github.bagofmayo.ambertune.playback.GlowPlace.Playlists in page.glowing }, covers = page.covers,
                        stretchPx = stretch.px,
                    )
                    // A smart playlist's rules aren't written out under it: ⋮ › Edit rules shows and changes them.
                    HorizontalDivider(color = colors.outlineVariant)
                    if (songs.isEmpty()) {
                        EmptyNote(stringResource(if (smart) R.string.smart_empty else R.string.playlist_empty))
                    }
                }
                itemsIndexed(songs, key = { position, song -> "$position/${song?.uri}" }) { position, song ->
                    val shift by animateFloatAsState(reorder.shiftOf(position, songs.size), label = "make room")
                    PlaylistSongRow(
                        song, if (smart) song?.uri.orEmpty() else view.playlist.uris[position], position, playable, page, actions,
                        Modifier.graphicsLayer { translationY = shift }.alpha(if (position == reorder.from) 0f else 1f),
                        smart,
                    )
                }
            }
            val from = reorder.from
            if (from in songs.indices) {
                // The song being moved, lifted above the list under the finger.
                Surface(
                    color = colors.surfaceContainerHighest,
                    shadowElevation = 8.dp,
                    shape = RoundedCornerShape(8.dp),
                    modifier = Modifier.zIndex(1f).offset { IntOffset(0, reorder.liftedTop.roundToInt()) },
                ) {
                    PlaylistSongRow(songs[from], view.playlist.uris[from], from, playable, page, actions, Modifier)
                }
            }
        }
    }

    if (renaming) {
        NameDialog(R.string.rename_playlist, view.playlist.name, R.string.save, onDone = { actions.rename(it); renaming = false }, onDismiss = { renaming = false })
    }
    if (deleting) {
        AlertDialog(
            onDismissRequest = { deleting = false },
            title = { Text(stringResource(R.string.delete_playlist)) },
            text = { Text(stringResource(R.string.delete_playlist_question, view.playlist.name)) },
            confirmButton = { TextButton(onClick = { deleting = false; actions.delete() }) { Text(stringResource(R.string.delete)) } },
            dismissButton = { TextButton(onClick = { deleting = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
}

@Composable
private fun PlaylistSongRow(
    song: Song?,
    uri: String,
    position: Int,
    playable: List<Song>,
    page: PageContext,
    actions: PlaylistPageActions,
    modifier: Modifier,
    smart: Boolean = false,
) {
    val shown = song ?: missingSong(uri)
    SongRow(
        shown,
        page.covers,
        modifier = modifier,
        playing = song != null && song.uri == page.playingUri,
        liked = song != null && song.uri in page.likes,
        onClick = { if (song != null) page.actions.play(playable, playable.indexOf(song).coerceAtLeast(0)) },
        menu = if (song != null) page.menu else null,
        subtitle = if (song == null) stringResource(R.string.missing_song) else if (song.album == Song.UNKNOWN_ALBUM) song.artist else "${song.artist} · ${song.album}",
        onRemove = if (smart) null else ({ actions.remove(position) }),
        dimmed = song == null,
        end = if (smart) null else ({
            Box(Modifier.width(HANDLE_WIDTH).fillMaxHeight(), contentAlignment = Alignment.Center) {
                Icon(painterResource(R.drawable.ic_drag_handle), stringResource(R.string.drag_to_move), tint = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }),
    )
}

/** One row of Liked songs, Recently played or Most played: the song and what's on its right. */
data class ListedSong(val song: Song, val trailing: String)

/**
 * Liked songs, Recently played and Most played: a list of songs under a header with Play and Shuffle. Tap a song
 * to play the list from it.
 */
@Composable
fun SongListPage(
    title: String,
    icon: Int,
    facts: String,
    rows: List<ListedSong>,
    empty: String,
    page: PageContext,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    /** Shown between the header and the songs (the Liked page's liked albums and playlists), given the search. */
    extra: (LazyListScope.(PageSearch) -> Unit)? = null,
    /** The search button's label (null: no search). */
    searchLabel: Int? = null,
    /** Whether [extra] shows anything for the search now (so "No songs match" isn't shown under it). */
    extraMatches: (PageSearch) -> Boolean = { false },
) {
    val search = rememberPageSearch(title)
    val shown = rows.filter { search.matches(it.song.title, it.song.artist, it.song.album) }
    val songs = remember(shown) { shown.map { it.song } }
    val colors = MaterialTheme.colorScheme
    PageScaffold(title, onBack, modifier) {
        val listState = rememberLazyListState()
        // At the top, the last row ends at the player bar; the header's spaces take up the difference.
        val stretch = rememberHeaderFit(listState, shown.size)
        LazyColumn(state = listState, modifier = Modifier.fillMaxSize().whenFitted(stretch).testTag("song list page")) {
            item {
                PageHeader(title, listOf(facts), songs, page.actions, picture = {
                    Box(it.background(colors.primaryContainer, RoundedCornerShape(10.dp)), contentAlignment = Alignment.Center) {
                        Icon(painterResource(icon), null, tint = colors.primary, modifier = Modifier.size(56.dp))
                    }
                }, button = searchLabel?.let { label -> { PageSearchButton(search, label) } }, stretchPx = stretch.px)
                HorizontalDivider(color = colors.outlineVariant, modifier = Modifier.testTag("page header line"))
                if (rows.isEmpty() && extra == null) {
                    EmptyNote(empty)
                }
            }
            if (searchLabel != null) pageSearchBox(search, searchLabel, nothing = shown.isEmpty() && !extraMatches(search))
            extra?.invoke(this, search)
            itemsIndexed(shown, key = { index, row -> "$index/${row.song.uri}" }) { index, row ->
                SongRow(
                    row.song,
                    page.covers,
                    playing = row.song.uri == page.playingUri,
                    liked = row.song.uri in page.likes,
                    onClick = { page.actions.play(songs, index) },
                    menu = page.menu,
                    trailing = row.trailing,
                )
            }
        }
    }
}

/** When a song was played: "Today 14:02", "Yesterday 09:10", "3 Dec", "3 Dec 2025". */
@Composable
fun playedLabel(played: Long, now: Long = System.currentTimeMillis()): String {
    val time = DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(played))
    val day = Calendar.getInstance().apply { timeInMillis = now }
    val then = Calendar.getInstance().apply { timeInMillis = played }
    fun sameDay(a: Calendar, b: Calendar) = a.get(Calendar.YEAR) == b.get(Calendar.YEAR) && a.get(Calendar.DAY_OF_YEAR) == b.get(Calendar.DAY_OF_YEAR)
    if (sameDay(day, then)) return stringResource(R.string.today_at, time)
    day.add(Calendar.DAY_OF_YEAR, -1)
    if (sameDay(day, then)) return stringResource(R.string.yesterday_at, time)
    val pattern = if (then.get(Calendar.YEAR) == Calendar.getInstance().apply { timeInMillis = now }.get(Calendar.YEAR)) "d MMM" else "d MMM yyyy"
    return SimpleDateFormat(pattern, Locale.getDefault()).format(Date(played))
}

/** Asks for a name (a new playlist, a new name for one). */
@Composable
fun NameDialog(title: Int, initial: String, confirm: Int, onDone: (String) -> Unit, onDismiss: () -> Unit) {
    var text by remember { mutableStateOf(TextFieldValue(initial, TextRange(0, initial.length))) }
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { focus.requestFocus() }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(title)) },
        text = {
            OutlinedTextField(
                value = text,
                onValueChange = { text = it },
                singleLine = true,
                label = { Text(stringResource(R.string.playlist_name)) },
                modifier = Modifier.focusRequester(focus).testTag("name field"),
            )
        },
        confirmButton = {
            TextButton(onClick = { onDone(text.text.trim()) }, enabled = text.text.isNotBlank()) { Text(stringResource(confirm)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}

/** Picking the playlist songs go to: New playlist… first, then your playlists. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AddToPlaylistSheet(playlists: List<PlaylistView>, covers: CoverStore?, onNew: () -> Unit, onPick: (PlaylistView) -> Unit, onDismiss: () -> Unit) {
    ModalBottomSheet(onDismissRequest = onDismiss) {
        Text(
            stringResource(R.string.add_to_playlist),
            style = MaterialTheme.typography.titleMedium,
            fontWeight = FontWeight.SemiBold,
            modifier = Modifier.padding(start = 20.dp, bottom = 8.dp),
        )
        LazyColumn(contentPadding = PaddingValues(bottom = 24.dp)) {
            item {
                Row(
                    Modifier.fillMaxWidth().height(64.dp).clickable(onClick = onNew).padding(horizontal = 16.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Box(Modifier.size(44.dp).background(MaterialTheme.colorScheme.primaryContainer, RoundedCornerShape(8.dp)), contentAlignment = Alignment.Center) {
                        Icon(painterResource(R.drawable.ic_add), null, tint = MaterialTheme.colorScheme.primary)
                    }
                    Spacer(Modifier.width(14.dp))
                    Text(stringResource(R.string.new_playlist_dots), style = MaterialTheme.typography.bodyLarge)
                }
            }
            items(playlists, key = { it.playlist.id }) { view ->
                Row(
                    Modifier.fillMaxWidth().height(64.dp).clickable { onPick(view) }.padding(horizontal = 16.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    TileCover(view.cover, covers, Modifier.size(44.dp), shape = RoundedCornerShape(8.dp), placeholder = R.drawable.ic_queue_music)
                    Spacer(Modifier.width(14.dp))
                    Column(Modifier.weight(1f)) {
                        Text(view.playlist.name, style = MaterialTheme.typography.bodyLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(
                            pluralStringResource(R.plurals.song_count, view.songs.size, view.songs.size),
                            style = MaterialTheme.typography.bodyMedium,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
            }
        }
    }
}

/** The Liked page's row: liked playlists and albums as tiles, the most recently liked first within each. */
fun LazyListScope.likedRow(
    playlists: List<PlaylistView>,
    albums: List<AlbumGroup>,
    page: PageContext,
    onPlaylist: (PlaylistView) -> Unit,
    onAlbum: (AlbumGroup) -> Unit,
) {
    if (playlists.isEmpty() && albums.isEmpty()) return // (a search left none)
    item(key = "liked row") {
        Column {
            SectionTitle(stringResource(R.string.liked_playlists_and_albums))
            LazyRow(contentPadding = PaddingValues(horizontal = 16.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                items(playlists, key = { "p" + it.playlist.id }) { view ->
                    Column(Modifier.width(140.dp).clip(RoundedCornerShape(10.dp)).clickable { onPlaylist(view) }.padding(bottom = 4.dp)) {
                        PlaylistPicture(view, page.covers, Modifier.fillMaxWidth().aspectRatio(1f))
                        Spacer(Modifier.height(8.dp))
                        Text(view.playlist.name, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(
                            stringResource(R.string.playlist_word) + " · " + pluralStringResource(R.plurals.song_count, view.songs.size, view.songs.size),
                            style = MaterialTheme.typography.bodyMedium,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            maxLines = 1,
                        )
                    }
                }
                items(albums, key = { "a" + it.key }) { album ->
                    AlbumTile(album, page.covers, onClick = { onAlbum(album) }, actions = page.actions, modifier = Modifier.width(140.dp), liked = true)
                }
            }
        }
    }
}
