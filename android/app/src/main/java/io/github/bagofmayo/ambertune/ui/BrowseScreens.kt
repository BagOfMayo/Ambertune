package io.github.bagofmayo.ambertune.ui

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.material3.IconButton
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.zIndex
import kotlin.math.roundToInt
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.DpOffset
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.AlbumGroup
import io.github.bagofmayo.ambertune.library.ArtistGroup
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.LibraryIndex
import io.github.bagofmayo.ambertune.library.Playlist
import io.github.bagofmayo.ambertune.library.PictureKind
import io.github.bagofmayo.ambertune.library.Song
import java.text.Collator

/** What can be done with a group of songs (an album, an artist, a playlist): their hold menus and Play buttons. */
interface GroupActions {
    /** Plays [songs] from [start]; [shuffle] turns shuffle on or off (null: as it is). */
    fun play(songs: List<Song>, start: Int = 0, shuffle: Boolean? = null) {}
    fun playNext(songs: List<Song>) {}
    fun addToQueue(songs: List<Song>) {}
    fun addToPlaylist(songs: List<Song>) {}

    /** Gives an album, artist, genre or year a picture of its own (Android's photo picker opens). */
    fun changePicture(kind: PictureKind, key: String) {}
    fun removePicture(kind: PictureKind, key: String) {}

    fun setAlbumLiked(album: AlbumGroup, liked: Boolean) {}

    /** Edit song info for all of [songs] at once, and the cover for all of them (as on the PC). */
    fun editInfo(songs: List<Song>) {}
    fun setCover(songs: List<Song>) {}
}

enum class AlbumSort {
    Title, Artist, Year, RecentlyAdded, MostPlayed;

    /** Newest, latest and most played first read best for these (as the Songs tab's orders); A to Z for the rest. */
    val startsDescending get() = this == Year || this == RecentlyAdded || this == MostPlayed
}

enum class ArtistSort {
    MostSongs, Name, MostPlayed;

    val startsDescending get() = this != Name
}

/** The orders of the Albums and Artists tabs ("Unknown Album" and "Unknown Artist" always last, as on the PC). */
object BrowseOrder {
    private val collator get() = Collator.getInstance().apply { strength = Collator.PRIMARY }

    fun plays(songs: List<Song>, counts: Map<String, Int>): Int = songs.sumOf { counts[it.uri] ?: 0 }

    /**
     * The albums in [sort]'s order, A to Z / oldest / least first, or the other way round when [descending]. Albums
     * that tie keep a natural order (by title) either way; albums without a year stay after those with one.
     */
    fun albums(albums: List<AlbumGroup>, sort: AlbumSort, counts: Map<String, Int>, descending: Boolean = sort.startsDescending): List<AlbumGroup> {
        val c = collator
        val byTitle = Comparator<AlbumGroup> { a, b -> c.compare(a.title, b.title) }
        val primary: Comparator<AlbumGroup> = when (sort) {
            AlbumSort.Title -> byTitle
            AlbumSort.Artist -> Comparator { a, b -> c.compare(LibraryIndex.sortName(a.artist), LibraryIndex.sortName(b.artist)) }
            AlbumSort.Year -> compareBy { it.year }
            AlbumSort.RecentlyAdded -> compareBy { it.latestAdded }
            AlbumSort.MostPlayed -> {
                val plays = albums.associateWith { plays(it.songs, counts) }
                compareBy { plays[it] }
            }
        }
        val ties: Comparator<AlbumGroup> = when (sort) {
            AlbumSort.Title -> Comparator { a, b -> c.compare(a.artist, b.artist) }
            AlbumSort.Artist -> compareByDescending<AlbumGroup> { it.year }.then(byTitle) // an artist's newest album first
            else -> byTitle
        }
        val order = (if (descending) primary.reversed() else primary).then(ties)
        val unknownLast = compareBy<AlbumGroup> { it.isUnknown }
        return albums.sortedWith(if (sort == AlbumSort.Year) unknownLast.thenBy { it.year <= 0 }.then(order) else unknownLast.then(order))
    }

    /** The artists in [sort]'s order, or the other way round when [descending]; ties by name either way. */
    fun artists(artists: List<ArtistGroup>, sort: ArtistSort, counts: Map<String, Int>, descending: Boolean = sort.startsDescending): List<ArtistGroup> {
        val c = collator
        val byName = Comparator<ArtistGroup> { a, b -> c.compare(LibraryIndex.sortName(a.name), LibraryIndex.sortName(b.name)) }
        val primary: Comparator<ArtistGroup> = when (sort) {
            ArtistSort.MostSongs -> compareBy { it.songs.size }
            ArtistSort.Name -> byName
            ArtistSort.MostPlayed -> {
                val plays = artists.associateWith { plays(it.songs, counts) }
                compareBy { plays[it] }
            }
        }
        val order = (if (descending) primary.reversed() else primary).then(byName)
        return artists.sortedWith(compareBy<ArtistGroup> { it.isUnknown }.then(order))
    }
}

/** What the ⋮ menu at the top right of every tab holds: the music folder (Rescan, Change folder) and Settings. */
class AppMenuActions(val folderName: String, val rescan: () -> Unit, val changeFolder: () -> Unit, val openSettings: () -> Unit)

/** Given by the main screen to every tab, so each has the same ⋮ menu in the same place. */
val LocalAppMenu = androidx.compose.runtime.compositionLocalOf<AppMenuActions?> { null }

/**
 * A tab's title bar: its name, and the same ⋮ menu at the right on every tab. A tab's own items ([menu], e.g. the
 * Playlists tab's New playlist) come first in it.
 */
@Composable
fun TabTitleBar(
    title: String,
    modifier: Modifier = Modifier,
    menu: (@Composable (close: () -> Unit) -> Unit)? = null,
) {
    Row(
        modifier.fillMaxWidth().height(64.dp).padding(start = 20.dp, end = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            title,
            style = MaterialTheme.typography.headlineSmall,
            fontWeight = FontWeight.SemiBold,
            color = MaterialTheme.colorScheme.onBackground,
            modifier = Modifier.weight(1f),
        )
        AppMenuButton(menu)
    }
}

@Composable
private fun AppMenuButton(extra: (@Composable (close: () -> Unit) -> Unit)?) {
    val app = LocalAppMenu.current
    if (app == null && extra == null) return
    var open by remember { mutableStateOf(false) }
    Box {
        IconButton(onClick = { open = true }, modifier = Modifier.tourTarget("settings").testTag("tab menu")) {
            Icon(painterResource(R.drawable.ic_more_vert), stringResource(R.string.more_options))
        }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
            val close = { open = false }
            if (extra != null) {
                extra(close)
                if (app != null) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant, modifier = Modifier.padding(vertical = 4.dp))
            }
            if (app != null) {
                Text(
                    stringResource(R.string.music_folder_named, app.folderName),
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
                )
                DropdownMenuItem(
                    text = { Text(stringResource(R.string.rescan)) },
                    leadingIcon = { Icon(painterResource(R.drawable.ic_refresh), null) },
                    onClick = { close(); app.rescan() },
                )
                DropdownMenuItem(
                    text = { Text(stringResource(R.string.change_folder)) },
                    leadingIcon = { Icon(painterResource(R.drawable.ic_folder), null) },
                    onClick = { close(); app.changeFolder() },
                )
                AppMenuSettings(close)
            }
        }
    }
}

/** Settings, at the bottom of every ⋮ menu (a page's too), after a line. */
@Composable
fun AppMenuSettings(close: () -> Unit) {
    val app = LocalAppMenu.current ?: return
    HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant, modifier = Modifier.padding(vertical = 4.dp))
    DropdownMenuItem(
        text = { Text(stringResource(R.string.settings)) },
        leadingIcon = { Icon(painterResource(R.drawable.ic_settings), null) },
        onClick = { close(); app.openSettings() },
        modifier = Modifier.testTag("menu settings"),
    )
}

/**
 * The line under a tab's search box, the same on every tab: the order on the left; how many there are, then small
 * Play and Shuffle buttons, on the right (where a thumb reaches them).
 */
@Composable
fun CountSortRow(
    count: String,
    onPlay: ((shuffle: Boolean) -> Unit)? = null,
    canPlay: Boolean = true,
    tag: String = "tab",
    divider: Boolean = true,
    /** The row's height (the Songs tab gives up a few dp so its rows end at the player bar). */
    height: androidx.compose.ui.unit.Dp = 48.dp,
    sort: @Composable () -> Unit,
) {
    Row(
        Modifier.fillMaxWidth().height(height).testTag("$tag row").padding(start = 4.dp, end = 16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        sort()
        Spacer(Modifier.weight(1f))
        Text(
            count,
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
            maxLines = 1,
        )
        if (onPlay != null) {
            Spacer(Modifier.width(12.dp))
            PlayShuffleButtons(canPlay, tag, onPlay)
        }
    }
    if (divider) HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
}

/** Play and Shuffle as two small round buttons: grey, with gold icons. */
@Composable
fun PlayShuffleButtons(enabled: Boolean, tag: String, onPlay: (shuffle: Boolean) -> Unit) {
    val colors = androidx.compose.material3.IconButtonDefaults.filledTonalIconButtonColors(
        containerColor = MaterialTheme.colorScheme.surfaceContainer, // the search box's grey
        contentColor = MaterialTheme.colorScheme.primary,
    )
    androidx.compose.material3.FilledTonalIconButton(
        onClick = { onPlay(false) },
        enabled = enabled,
        colors = colors,
        modifier = Modifier.size(36.dp).testTag("$tag play"),
    ) {
        Icon(painterResource(R.drawable.ic_play), stringResource(R.string.play), Modifier.size(20.dp))
    }
    Spacer(Modifier.width(8.dp))
    androidx.compose.material3.FilledTonalIconButton(
        onClick = { onPlay(true) },
        enabled = enabled,
        colors = colors,
        modifier = Modifier.size(36.dp).testTag("$tag shuffle"),
    ) {
        Icon(painterResource(R.drawable.ic_shuffle), stringResource(R.string.shuffle_play), Modifier.size(18.dp))
    }
}

/** "No … match “words”", under a tab's search box. */
@Composable
private fun NoMatches(query: String) {
    Text(
        stringResource(R.string.no_matches, query.trim()),
        style = MaterialTheme.typography.bodyLarge,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        textAlign = androidx.compose.ui.text.style.TextAlign.Center,
        modifier = Modifier.fillMaxWidth().padding(top = 48.dp, start = 24.dp, end = 24.dp),
    )
}

/** Every word of [query] in one of [texts] (accents and capitals don't matter), as the Songs tab's search. */
private fun matchesAll(terms: List<String>, vararg texts: String): Boolean {
    if (terms.isEmpty()) return true
    val folded = texts.joinToString("\u0000") { io.github.bagofmayo.ambertune.library.TextSearch.fold(it) }
    return terms.all { it in folded }
}

/**
 * A button showing the current order and its direction (as the Songs tab's); it opens the list of orders, where the
 * current one shows its direction and picking it again turns it round.
 */
@Composable
fun <T> SortButton(current: T, descending: Boolean, options: List<Pair<T, Int>>, onPick: (T) -> Unit) {
    var open by remember { mutableStateOf(false) }
    val direction = stringResource(if (descending) R.string.sort_descending else R.string.sort_ascending)
    val arrow = if (descending) R.drawable.ic_arrow_down else R.drawable.ic_arrow_up
    Box {
        TextButton(onClick = { open = true }) {
            Icon(painterResource(R.drawable.ic_sort), null, Modifier.size(18.dp))
            Spacer(Modifier.width(6.dp))
            Text(stringResource(options.first { it.first == current }.second), style = MaterialTheme.typography.labelLarge)
            Spacer(Modifier.width(2.dp))
            Icon(painterResource(arrow), direction, Modifier.size(16.dp))
        }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
            Text(
                stringResource(R.string.sort_by),
                style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
            )
            for ((value, name) in options) {
                val selected = value == current
                DropdownMenuItem(
                    text = {
                        Text(
                            stringResource(name),
                            color = if (selected) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurface,
                            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal,
                        )
                    },
                    leadingIcon = {
                        if (selected) Icon(painterResource(R.drawable.ic_check), null, tint = MaterialTheme.colorScheme.primary)
                        else Spacer(Modifier.size(24.dp))
                    },
                    trailingIcon = {
                        if (selected) Icon(painterResource(arrow), direction, tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(18.dp))
                    },
                    onClick = {
                        open = false
                        onPick(value)
                    },
                )
            }
        }
    }
}

/** The hold menu of an album, artist or playlist: Play, then the queue and playlist items as in a song's menu. */
@Composable
fun GroupMenu(
    open: Boolean,
    songs: List<Song>,
    actions: GroupActions,
    onClose: () -> Unit,
    offset: DpOffset = DpOffset(16.dp, (-8).dp),
    /** What its own picture is for (Change picture…, and Remove picture when [hasOwnPicture]); null: none. */
    picture: Pair<PictureKind, String>? = null,
    hasOwnPicture: Boolean = false,
    /** A playlist's: in place of the song edits (those are in its page's ⋮ menu), the playlist's own (Rename, Delete). */
    own: (@Composable (item: @Composable (text: Int, icon: Int, action: () -> Unit) -> Unit) -> Unit)? = null,
) {
    DropdownMenu(expanded = open, onDismissRequest = onClose, shape = RoundedCornerShape(12.dp), offset = offset) {
        @Composable
        fun item(text: Int, icon: Int, action: () -> Unit) = DropdownMenuItem(
            text = { Text(stringResource(text)) },
            leadingIcon = { Icon(painterResource(icon), null) },
            onClick = {
                onClose()
                action()
            },
        )
        item(R.string.play, R.drawable.ic_play) { actions.play(songs, shuffle = false) }
        item(R.string.shuffle_play, R.drawable.ic_shuffle) { actions.play(songs, shuffle = true) }
        item(R.string.play_next, R.drawable.ic_playlist_play) { actions.playNext(songs) }
        item(R.string.add_to_queue, R.drawable.ic_queue_music) { actions.addToQueue(songs) }
        item(R.string.add_to_playlist, R.drawable.ic_playlist_add) { actions.addToPlaylist(songs) }
        HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant, modifier = Modifier.padding(vertical = 4.dp))
        if (picture != null) {
            item(R.string.change_picture, R.drawable.ic_image) { actions.changePicture(picture.first, picture.second) }
            if (hasOwnPicture) item(R.string.remove_picture, R.drawable.ic_close) { actions.removePicture(picture.first, picture.second) }
        }
        if (own != null) {
            own { text, icon, action -> item(text, icon, action) }
        } else {
            item(R.string.set_cover_all, R.drawable.ic_image) { actions.setCover(songs) }
            item(R.string.edit_info_all, R.drawable.ic_edit) { actions.editInfo(songs) }
        }
    }
}

private val albumSorts = listOf(
    AlbumSort.Title to R.string.sort_title,
    AlbumSort.Artist to R.string.sort_artist,
    AlbumSort.Year to R.string.sort_year,
    AlbumSort.RecentlyAdded to R.string.sort_recently_added,
    AlbumSort.MostPlayed to R.string.sort_most_played,
)

/** The Albums tab: every album as a cover tile, two or more across. Tap to open, hold for its menu. */
@Composable
fun AlbumsTab(
    albums: List<AlbumGroup>,
    covers: CoverStore?,
    sort: AlbumSort,
    onSort: (AlbumSort) -> Unit,
    onOpen: (AlbumGroup) -> Unit,
    actions: GroupActions,
    modifier: Modifier = Modifier,
    likedAlbums: Map<String, Long> = emptyMap(),
    descending: Boolean = sort.startsDescending,
) {
    Surface(modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        // The same top as the Songs tab's (its sort row and where the list starts).
        // (the height is known in the first frame: no jump when the tab opens)
        androidx.compose.foundation.layout.BoxWithConstraints(Modifier.fillMaxSize().statusBarsPadding()) {
        val fit = tabFit(constraints.maxHeight)
        Column(Modifier.fillMaxSize()) {
            TabTitleBar(stringResource(R.string.albums))
            var query by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf("") }
            SearchBox(query, { query = it }, Modifier.padding(horizontal = 16.dp), R.string.search_albums)
            val terms = io.github.bagofmayo.ambertune.library.TextSearch.terms(query)
            val shown = remember(albums, query) { albums.filter { matchesAll(terms, it.title, it.artist) } }
            val count = shown.count { !it.isUnknown }
            val gridState = rememberLazyGridState()
            val keepPlace = keepPlaceOnReorder(gridState, shown)
            // Play and Shuffle: the albums shown, one after the other, in their order here.
            CountSortRow(
                pluralStringResource(R.plurals.album_count, count, count),
                onPlay = { shuffle -> actions.play(shown.flatMap { it.songs }, shuffle = shuffle) },
                canPlay = shown.isNotEmpty(),
                tag = "albums",
                height = fit.sortRowHeight,
            ) { SortButton(sort, descending, albumSorts) { keepPlace(); onSort(it) } }
            if (shown.isEmpty() && terms.isNotEmpty()) NoMatches(query)
            LazyVerticalGrid(
                columns = GridCells.Adaptive(150.dp),
                state = gridState,
                contentPadding = PaddingValues(start = 12.dp, end = 12.dp, top = fit.gap + 4.dp, bottom = 16.dp),
                horizontalArrangement = Arrangement.spacedBy(12.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
                modifier = Modifier.fillMaxSize().testTag("albums"),
            ) {
                items(shown, key = { it.key }) { album -> AlbumTile(album, covers, { onOpen(album) }, actions, liked = album.key in likedAlbums) }
            }
        }
    }}
}

/** An album's cover with its title and artist under it. */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun AlbumTile(
    album: AlbumGroup,
    covers: CoverStore?,
    onClick: () -> Unit,
    actions: GroupActions?,
    modifier: Modifier = Modifier,
    subtitle: String = album.artist,
    /** A liked album: a small heart on its cover, as on the PC. */
    liked: Boolean = false,
) {
    var menu by remember { mutableStateOf(false) }
    Box(modifier) {
        Column(
            Modifier
                .clip(RoundedCornerShape(10.dp))
                .combinedClickable(onClick = onClick, onLongClick = { if (actions != null) menu = true })
                .padding(bottom = 4.dp),
        ) {
            Box {
                TileCover(album.cover, covers, Modifier.fillMaxWidth().aspectRatio(1f))
                if (liked) {
                    Box(
                        Modifier.align(Alignment.BottomEnd).padding(6.dp).size(26.dp)
                            .background(MaterialTheme.colorScheme.surface.copy(alpha = 0.85f), CircleShape),
                        contentAlignment = Alignment.Center,
                    ) {
                        Icon(painterResource(R.drawable.ic_favorite), stringResource(R.string.liked), tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(16.dp))
                    }
                }
            }
            Spacer(Modifier.height(8.dp))
            Text(
                album.title,
                style = MaterialTheme.typography.bodyLarge,
                fontWeight = FontWeight.Medium,
                color = MaterialTheme.colorScheme.onSurface,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(horizontal = 2.dp),
            )
            Text(
                subtitle,
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(horizontal = 2.dp),
            )
        }
        if (actions != null) GroupMenu(menu, album.songs, actions, onClose = { menu = false }, picture = PictureKind.Album to album.key, hasOwnPicture = album.hasOwnPicture)
    }
}

private val artistSorts = listOf(
    ArtistSort.MostSongs to R.string.sort_most_songs,
    ArtistSort.Name to R.string.sort_name,
    ArtistSort.MostPlayed to R.string.sort_most_played,
)

/** "2 albums · 14 songs", as on the PC. */
@Composable
fun artistSummary(artist: ArtistGroup): String {
    val songs = pluralStringResource(R.plurals.song_count, artist.songs.size, artist.songs.size)
    return if (artist.albumCount == 0) songs else pluralStringResource(R.plurals.album_count, artist.albumCount, artist.albumCount) + " · " + songs
}

/** The Artists tab: everyone your songs name (featured artists too), the ones with the most songs first. */
@Composable
fun ArtistsTab(
    artists: List<ArtistGroup>,
    covers: CoverStore?,
    sort: ArtistSort,
    onSort: (ArtistSort) -> Unit,
    onOpen: (ArtistGroup) -> Unit,
    actions: GroupActions,
    modifier: Modifier = Modifier,
    descending: Boolean = sort.startsDescending,
) {
    Surface(modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        // The same top as the Songs tab's (its sort row and where the list starts).
        // (the height is known in the first frame: no jump when the tab opens)
        androidx.compose.foundation.layout.BoxWithConstraints(Modifier.fillMaxSize().statusBarsPadding()) {
        val fit = tabFit(constraints.maxHeight)
        Column(Modifier.fillMaxSize()) {
            TabTitleBar(stringResource(R.string.artists))
            // Search, as on the Songs tab: every word somewhere in the name (accents and capitals don't matter).
            var query by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf("") }
            SearchBox(query, { query = it }, Modifier.padding(horizontal = 16.dp), R.string.search_artists)
            val terms = io.github.bagofmayo.ambertune.library.TextSearch.terms(query)
            val shown = remember(artists, query) { artists.filter { matchesAll(terms, it.name) } }
            val count = shown.count { !it.isUnknown }
            val listState = rememberLazyListState()
            val keepPlace = keepPlaceOnReorder(listState, shown)
            // Play and Shuffle: the artists shown, each one's songs (a song two of them share, once).
            CountSortRow(
                pluralStringResource(R.plurals.artist_count, count, count),
                onPlay = { shuffle -> actions.play(shown.flatMap { it.songs }.distinctBy { it.uri }, shuffle = shuffle) },
                canPlay = shown.isNotEmpty(),
                tag = "artists",
                height = fit.sortRowHeight,
            ) { SortButton(sort, descending, artistSorts) { keepPlace(); onSort(it) } }
            if (shown.isEmpty() && terms.isNotEmpty()) NoMatches(query)
            LazyColumn(state = listState, contentPadding = PaddingValues(top = fit.gap), modifier = Modifier.fillMaxSize().testTag("artists")) {
                items(shown, key = { it.key }) { artist -> ArtistRow(artist, covers, { onOpen(artist) }, actions) }
            }
        }
    }}
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun ArtistRow(artist: ArtistGroup, covers: CoverStore?, onClick: () -> Unit, actions: GroupActions) {
    var menu by remember { mutableStateOf(false) }
    Box {
        Row(
            Modifier
                .fillMaxWidth()
                .height(SONG_ROW_HEIGHT) // laid out as a song row on the Songs tab
                .combinedClickable(onClick = onClick, onLongClick = { menu = true })
                .padding(start = 16.dp, end = 20.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            TileCover(artist.cover, covers, Modifier.size(48.dp), shape = CircleShape, placeholder = R.drawable.ic_person)
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(
                    artist.name,
                    style = MaterialTheme.typography.bodyLarge,
                    color = MaterialTheme.colorScheme.onSurface,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    artistSummary(artist),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        GroupMenu(
            menu, artist.songs, actions, onClose = { menu = false }, offset = DpOffset(56.dp, (-8).dp),
            picture = if (artist.isUnknown) null else PictureKind.Artist to artist.key, hasOwnPicture = artist.hasOwnPicture,
        )
    }
}


/** A playlist with what its row and page show: its picture (its own, or its first song's cover) and its songs. */
data class PlaylistView(val playlist: Playlist, val cover: String, val songs: List<Song?>) {
    val available: List<Song> get() = songs.filterNotNull()
}

/**
 * The Playlists tab: your playlists with a New playlist button (Liked songs, Recently played and Most played are on
 * the More tab).
 */
@Composable
fun PlaylistsTab(
    playlists: List<PlaylistView>,
    covers: CoverStore?,
    onOpen: (PlaylistView) -> Unit,
    onNew: () -> Unit,
    actions: GroupActions,
    modifier: Modifier = Modifier,
    onNewSmart: () -> Unit = {},
    onImport: () -> Unit = {},
    /** A playlist dragged by its handle to another place: your own order, as on the PC. */
    onMove: (Int, Int) -> Unit = { _, _ -> },
    /** A playlist's own actions (Rename, Edit rules, Delete), for its hold menu. */
    playlistActions: (PlaylistView) -> PlaylistPageActions = { object : PlaylistPageActions {} },
) {
    var renaming by remember { mutableStateOf<PlaylistView?>(null) }
    var deleting by remember { mutableStateOf<PlaylistView?>(null) }
    renaming?.let { view ->
        NameDialog(R.string.rename_playlist, view.playlist.name, R.string.save, onDone = { playlistActions(view).rename(it); renaming = null }, onDismiss = { renaming = null })
    }
    deleting?.let { view ->
        androidx.compose.material3.AlertDialog(
            onDismissRequest = { deleting = null },
            title = { Text(stringResource(R.string.delete_playlist)) },
            text = { Text(stringResource(R.string.delete_playlist_question, view.playlist.name)) },
            confirmButton = { TextButton(onClick = { deleting = null; playlistActions(view).delete() }) { Text(stringResource(R.string.delete)) } },
            dismissButton = { TextButton(onClick = { deleting = null }) { Text(stringResource(R.string.cancel)) } },
        )
    }
    val own: @Composable (PlaylistView, @Composable (Int, Int, () -> Unit) -> Unit) -> Unit = { view, item ->
        if (view.playlist.isSmart) item(R.string.edit_rules, R.drawable.ic_smart_playlist) { playlistActions(view).editRules() }
        item(R.string.rename, R.drawable.ic_edit) { renaming = view }
        item(R.string.delete, R.drawable.ic_delete) { deleting = view }
    }
    val colors = MaterialTheme.colorScheme
    val listState = rememberLazyListState()
    val reorder = rememberReorderState(listState, PLAYLIST_ROW, first = 1)
    Surface(modifier.fillMaxSize(), color = colors.background) {
        Column(Modifier.fillMaxSize().statusBarsPadding()) {
            TabTitleBar(stringResource(R.string.playlists), menu = { close ->
                @Composable
                fun item(text: Int, icon: Int, action: () -> Unit) = DropdownMenuItem(
                    text = { Text(stringResource(text)) },
                    leadingIcon = { Icon(painterResource(icon), null) },
                    onClick = {
                        close()
                        action()
                    },
                )
                item(R.string.new_playlist, R.drawable.ic_add, onNew)
                item(R.string.new_smart_playlist, R.drawable.ic_smart_playlist, onNewSmart)
                item(R.string.import_m3u, R.drawable.ic_file_open, onImport)
            })
            Box(Modifier.weight(1f).reorderable(reorder, playlists.size, HANDLE, enabled = playlists.size > 1, onMove = onMove)) {
                LazyColumn(state = listState, modifier = Modifier.fillMaxSize().testTag("playlists")) {
                    item(key = "title") {
                        Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                            Text(
                                stringResource(R.string.your_playlists),
                                style = MaterialTheme.typography.titleMedium,
                                fontWeight = FontWeight.SemiBold,
                                color = colors.onBackground,
                                modifier = Modifier.weight(1f),
                            )
                            TextButton(onClick = onNew) {
                                Icon(painterResource(R.drawable.ic_add), null, Modifier.size(18.dp))
                                Spacer(Modifier.width(6.dp))
                                Text(stringResource(R.string.new_playlist))
                            }
                            // A smart playlist: its songs chosen by rules.
                            TextButton(onClick = onNewSmart, modifier = Modifier.testTag("new smart playlist")) {
                                Icon(painterResource(R.drawable.ic_smart_playlist), null, Modifier.size(18.dp))
                                Spacer(Modifier.width(6.dp))
                                Text(stringResource(R.string.smart_short))
                            }
                        }
                    }
                    if (playlists.isEmpty()) {
                        item(key = "none") {
                            Text(
                                stringResource(R.string.no_playlists),
                                style = MaterialTheme.typography.bodyMedium,
                                color = colors.onSurfaceVariant,
                                modifier = Modifier.padding(horizontal = 20.dp, vertical = 12.dp),
                            )
                        }
                    }
                    itemsIndexed(playlists, key = { _, it -> it.playlist.id }) { position, view ->
                        val shift by animateFloatAsState(reorder.shiftOf(position, playlists.size), label = "make room")
                        PlaylistRow(
                            view, covers, { onOpen(view) }, actions, handle = playlists.size > 1, own = own,
                            modifier = Modifier.graphicsLayer { translationY = shift }.alpha(if (position == reorder.from) 0f else 1f),
                        )
                    }
                }
                val from = reorder.from
                if (from in playlists.indices) {
                    Surface(
                        color = colors.surfaceContainerHighest,
                        shadowElevation = 8.dp,
                        shape = RoundedCornerShape(8.dp),
                        modifier = Modifier.zIndex(1f).offset { IntOffset(0, reorder.liftedTop.roundToInt()) },
                    ) {
                        PlaylistRow(playlists[from], covers, {}, actions, handle = true)
                    }
                }
            }
        }
    }
}

private val PLAYLIST_ROW = 72.dp
private val HANDLE = 52.dp

@Composable
fun SpecialRow(icon: Int, title: String, subtitle: String?, onClick: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    Row(
        Modifier.fillMaxWidth().height(72.dp).clickable(onClick = onClick).padding(horizontal = 16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(52.dp).background(colors.primaryContainer, RoundedCornerShape(10.dp)), contentAlignment = Alignment.Center) {
            Icon(painterResource(icon), null, tint = colors.primary, modifier = Modifier.size(26.dp))
        }
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium, color = colors.onSurface)
            if (subtitle != null) Text(subtitle, style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun PlaylistRow(
    view: PlaylistView,
    covers: CoverStore?,
    onClick: () -> Unit,
    actions: GroupActions,
    handle: Boolean = false,
    modifier: Modifier = Modifier,
    own: (@Composable (PlaylistView, @Composable (Int, Int, () -> Unit) -> Unit) -> Unit)? = null,
) {
    var menu by remember { mutableStateOf(false) }
    val colors = MaterialTheme.colorScheme
    Box(modifier) {
        Row(
            Modifier
                .fillMaxWidth()
                .height(PLAYLIST_ROW)
                .combinedClickable(onClick = onClick, onLongClick = { menu = true })
                .padding(start = 16.dp, end = if (handle) 0.dp else 16.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            PlaylistPicture(view, covers, Modifier.size(52.dp))
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        view.playlist.name,
                        style = MaterialTheme.typography.bodyLarge,
                        fontWeight = FontWeight.Medium,
                        color = colors.onSurface,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false),
                    )
                    if (view.playlist.liked != null) {
                        Spacer(Modifier.width(6.dp))
                        Icon(painterResource(R.drawable.ic_favorite), stringResource(R.string.liked), tint = colors.primary, modifier = Modifier.size(14.dp))
                    }
                }
                Text(
                    (if (view.playlist.isSmart) stringResource(R.string.smart_playlist) + " · " else "") +
                        pluralStringResource(R.plurals.song_count, view.songs.size, view.songs.size),
                    style = MaterialTheme.typography.bodyMedium,
                    color = colors.onSurfaceVariant,
                )
            }
            if (handle) {
                Box(Modifier.width(HANDLE).fillMaxHeight(), contentAlignment = Alignment.Center) {
                    Icon(painterResource(R.drawable.ic_drag_handle), stringResource(R.string.drag_to_move), tint = colors.onSurfaceVariant)
                }
            }
        }
        GroupMenu(menu, view.available, actions, onClose = { menu = false }, offset = DpOffset(72.dp, (-8).dp), own = own?.let { o -> { item -> o(view, item) } })
    }
}

/** A playlist's picture; a smart playlist's has a small cog on it, as on the PC. */
@Composable
fun PlaylistPicture(view: PlaylistView, covers: CoverStore?, modifier: Modifier = Modifier) {
    Box(modifier) {
        TileCover(view.cover, covers, Modifier.fillMaxSize(), placeholder = if (view.playlist.isSmart) R.drawable.ic_smart_playlist else R.drawable.ic_queue_music)
        if (view.playlist.isSmart && view.cover.isNotEmpty()) {
            Box(
                Modifier.align(Alignment.BottomEnd).padding(3.dp).size(20.dp).background(MaterialTheme.colorScheme.surface.copy(alpha = 0.9f), CircleShape),
                contentAlignment = Alignment.Center,
            ) {
                Icon(painterResource(R.drawable.ic_settings), stringResource(R.string.smart_playlist), tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(14.dp))
            }
        }
    }
}
