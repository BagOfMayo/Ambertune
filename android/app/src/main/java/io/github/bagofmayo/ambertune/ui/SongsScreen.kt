package io.github.bagofmayo.ambertune.ui

import androidx.compose.ui.zIndex
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectVerticalDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBars
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.draw.alpha
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.layout.boundsInParent
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.DpOffset
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.ScanStatus
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.SongSort
import io.github.bagofmayo.ambertune.library.SongsView
import io.github.bagofmayo.ambertune.library.TextSearch
import io.github.bagofmayo.ambertune.library.formatLength
import kotlinx.coroutines.launch
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlin.math.roundToInt

/** What a song's hold menu can do: the same menu everywhere, in the PC's order. */
interface SongMenuActions {
    fun playNext(song: Song) {}
    fun addToQueue(song: Song) {}
    fun addToPlaylist(song: Song) {}
    fun setLiked(song: Song, liked: Boolean) {}
    fun goToArtist(song: Song) {}
    fun goToAlbum(song: Song) {}

    /** Puts a picture from the phone's photos into the song's file as its cover. */
    fun setCover(song: Song) {}

    /** Edit song info: what the song's file says about it. */
    fun editInfo(song: Song) {}

    /** Hide song: it stays in the music folder but leaves every list (the menu's last item, as on the PC). */
    fun hide(song: Song) {}
}

/** What the Songs screen can ask for. */
interface SongsActions : SongMenuActions {
    fun search(query: String)
    fun sortBy(sort: SongSort)
    fun rescan()
    fun changeFolder()

    /** Plays the list as it's shown, from the song at [index]. */
    fun play(index: Int) {}

    /** Plays the whole list as it's shown: from the top, or shuffled. */
    fun playAll(shuffle: Boolean) {}
    fun openSettings() {}
}

/**
 * The Songs list: every song in the music folder, with a search box (every word must match, accents and case don't
 * matter, as on the PC), a sort menu, and pull down to look through the folder again.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SongsScreen(
    songs: List<Song>,
    total: Int,
    view: SongsView,
    scan: ScanStatus,
    folderName: String,
    covers: CoverStore?,
    actions: SongsActions,
    modifier: Modifier = Modifier,
    listState: LazyListState = rememberLazyListState(),
    /** The tab was tapped again: the list goes to the top and stays there until the whole list is in ([onAtTop]). */
    toTop: Boolean = false,
    onAtTop: () -> Unit = {},
    playingUri: String? = null,
    /** Shown under the list (the mini player); it then takes care of the navigation bar. */
    bottomBar: (@Composable () -> Unit)? = null,
    likes: Map<String, Long> = emptyMap(),
    /** Whether the list leaves room for the phone's navigation bar (not when the tabs are under it). */
    navigationBarInset: Boolean = bottomBar == null,
    /** Picking songs to add to a playlist (its + button): a mark on each row, and Add at the bottom. */
    pick: SongPick? = null,
) {
    if (pick != null) androidx.activity.compose.BackHandler(onBack = pick.onCancel)
    var pulled by remember { mutableStateOf(false) }
    val scanning = scan is ScanStatus.Looking || scan is ScanStatus.Reading
    LaunchedEffect(scanning) { if (!scanning) pulled = false }

    // A new order or search starts at the top. (The list would otherwise stay on the song that was at the top.)
    // The last one is saved, so turning the phone doesn't jump back up.
    // (A new sort keeps the list where it was: see keepPlaceOnReorder.)
    // A new search (or the search cleared) shows its list from the top. The list is filtered in the background, so
    // the jump waits for the new list and happens in the same frame it's drawn: no step through the old list first.
    // (A new sort keeps the list where it was: see keepPlaceOnReorder.)
    val top = remember { TopOnNewSearch(view.query) }
    if (view.query != top.query) {
        top.query = view.query
        top.waitingOn = songs
    } else if (top.waitingOn != null && songs !== top.waitingOn) {
        top.waitingOn = null
        listState.requestScrollToItem(0)
    }
    LaunchedEffect(view.query) {
        kotlinx.coroutines.delay(1500) // (the new list was in already, or is the same list)
        if (top.waitingOn != null) {
            top.waitingOn = null
            listState.scrollToItem(0)
        }
    }
    // The tab tapped again: to the top (with a search on, the search clearing does it as its list comes in).
    if (toTop) {
        if (top.waitingOn == null && view.query.isEmpty()) listState.requestScrollToItem(0)
        androidx.compose.runtime.SideEffect { onAtTop() }
    }
    val keepPlace = keepPlaceOnReorder(listState, songs)
    // A song that arrives at the top (a rescan found it) shows when the list was at the top, instead of landing just
    // above it. (The list keeps the song that was first in view.)
    LaunchedEffect(songs.firstOrNull()?.uri) {
        if (listState.firstVisibleItemIndex == 1) listState.scrollToItem(0)
    }

    // The keyboard closes when the search box is let go: a tap anywhere else, or the list scrolled.
    val focus = LocalFocusManager.current
    var searchBounds by remember { mutableStateOf(Rect.Zero) }
    LaunchedEffect(listState) {
        snapshotFlow { listState.isScrollInProgress }.collect { if (it) focus.clearFocus() }
    }

    // At the top, the last row you can see ends at the player bar (no sliver of the next one); Albums and Artists
    // have the same top.
    Surface(modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        // (the height is known in the first frame: no jump when the tab opens)
        androidx.compose.foundation.layout.BoxWithConstraints(Modifier.fillMaxSize().statusBarsPadding()) {
        val fit = tabFit(constraints.maxHeight)
        Column(
            Modifier
                .fillMaxSize()
                .pointerInput(Unit) {
                    awaitEachGesture {
                        // Seen before the list and the rows, and left for them: a tap on a song still plays it.
                        val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                        if (!searchBounds.contains(down.position)) focus.clearFocus()
                    }
                },
        ) {
            // The ⋮ menu is the same on every tab; the main screen gives it (here it's made from the Songs tab's own).
            val appMenu = LocalAppMenu.current ?: AppMenuActions(folderName, actions::rescan, actions::changeFolder, actions::openSettings)
            if (pick != null) {
                PickTitleBar(pick)
            } else {
                androidx.compose.runtime.CompositionLocalProvider(LocalAppMenu provides appMenu) {
                    TabTitleBar(stringResource(R.string.songs))
                }
            }
            SearchBox(
                view.query,
                actions::search,
                Modifier.padding(horizontal = 16.dp).onGloballyPositioned { searchBounds = it.boundsInParent() },
            )
            SortRow(if (view.query.isBlank()) total else songs.size, view, { keepPlace(); actions.sortBy(it) }, canPlay = songs.isNotEmpty(), onPlay = { actions.playAll(it) }, height = fit.sortRowHeight)
            when (scan) {
                is ScanStatus.Reading -> LinearProgressIndicator(
                    progress = { if (scan.total == 0) 0f else scan.done.toFloat() / scan.total },
                    modifier = Modifier.fillMaxWidth().height(2.dp),
                    drawStopIndicator = {},
                )
                ScanStatus.Looking -> LinearProgressIndicator(Modifier.fillMaxWidth().height(2.dp))
                ScanStatus.FolderMissing -> FolderMissingBanner(actions::changeFolder)
                ScanStatus.Idle -> HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            }
            PullToRefreshBox(
                isRefreshing = pulled && scanning,
                onRefresh = {
                    pulled = true
                    actions.rescan()
                },
                modifier = Modifier.weight(1f),
            ) {
                if (songs.isEmpty() && total == 0 && !scanning) {
                    // In front of the empty list and the fast scroller drawn after it (they took the button's taps).
                    androidx.compose.foundation.layout.Column(
                        Modifier.align(Alignment.TopCenter).zIndex(1f).padding(top = 48.dp, start = 24.dp, end = 24.dp).testTag("no songs"),
                        horizontalAlignment = Alignment.CenterHorizontally,
                    ) {
                        Text(
                            stringResource(R.string.no_songs_title, folderName),
                            style = MaterialTheme.typography.titleMedium,
                            color = MaterialTheme.colorScheme.onSurface,
                        )
                        Text(
                            stringResource(R.string.no_songs_yet),
                            style = MaterialTheme.typography.bodyMedium,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            textAlign = androidx.compose.ui.text.style.TextAlign.Center,
                            modifier = Modifier.padding(top = 8.dp),
                        )
                        androidx.compose.material3.OutlinedButton(onClick = actions::changeFolder, modifier = Modifier.padding(top = 16.dp)) {
                            Text(stringResource(R.string.choose_other_folder))
                        }
                    }
                } else if (songs.isEmpty() && total > 0) {
                    Text(
                        stringResource(R.string.no_matches, view.query.trim()),
                        style = MaterialTheme.typography.bodyLarge,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.align(Alignment.TopCenter).padding(top = 48.dp, start = 24.dp, end = 24.dp),
                    )
                }
                LazyColumn(
                    state = listState,
                    contentPadding = PaddingValues(
                        top = fit.gap,
                        bottom = if (navigationBarInset) WindowInsets.navigationBars.asPaddingValues().calculateBottomPadding() else 0.dp,
                    ),
                    modifier = Modifier.fillMaxSize().testTag("songs"),
                ) {
                    itemsIndexed(songs, key = { _, song -> song.uri }) { index, song ->
                        if (pick != null) {
                            val inIt = song.uri in pick.alreadyIn
                            val marked = inIt || song.uri in pick.chosen
                            SongRow(
                                song,
                                covers,
                                playing = song.uri == playingUri,
                                liked = song.uri in likes,
                                onClick = { if (!inIt) pick.onToggle(song.uri) },
                                menu = null,
                                end = {
                                    PickMark(marked, inIt, song.title) { if (!inIt) pick.onToggle(song.uri) }
                                    Spacer(Modifier.width(24.dp)) // clear of the scroll strip on the right edge (it takes taps)
                                },
                            )
                        } else {
                            SongRow(
                                song,
                                covers,
                                playing = song.uri == playingUri,
                                liked = song.uri in likes,
                                onClick = { actions.play(index) },
                                menu = actions,
                            )
                        }
                    }
                }
                FastScroller(listState, songs.size, underNavigationBar = navigationBarInset) { index ->
                    songs.getOrNull(index)?.let { scrollLabel(it, view.sort) }.orEmpty()
                }
            }
            if (pick != null) {
                androidx.compose.material3.Button(
                    onClick = pick.onConfirm,
                    enabled = pick.chosen.isNotEmpty(),
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp).testTag("pick add"),
                ) {
                    Text(
                        if (pick.chosen.isEmpty()) stringResource(R.string.pick_songs_hint)
                        else pluralStringResource(R.plurals.add_picked_songs, pick.chosen.size, pick.chosen.size),
                    )
                }
            }
            bottomBar?.invoke()
        }
    }}
}

/** Picking songs for a playlist in the Songs tab (the playlist's + button). */
class SongPick(
    val playlistName: String,
    /** Songs the playlist has already (marked, and can't be picked again: a playlist holds each song once). */
    val alreadyIn: Set<String>,
    val chosen: Set<String>,
    val onToggle: (String) -> Unit,
    val onConfirm: () -> Unit,
    val onCancel: () -> Unit,
)

// In place of the tab's title while picking: Close (stop picking), and which playlist the songs go to.
@Composable
private fun PickTitleBar(pick: SongPick) {
    Row(Modifier.fillMaxWidth().height(64.dp).padding(start = 4.dp, end = 16.dp), verticalAlignment = Alignment.CenterVertically) {
        androidx.compose.material3.IconButton(onClick = pick.onCancel, modifier = Modifier.testTag("pick cancel")) {
            Icon(painterResource(R.drawable.ic_close), stringResource(R.string.cancel))
        }
        Text(
            stringResource(R.string.add_to_named_playlist, pick.playlistName),
            style = MaterialTheme.typography.titleLarge,
            maxLines = 1,
            overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis,
            modifier = Modifier.padding(start = 8.dp).weight(1f),
        )
    }
}

// The mark on a row's right while picking: an empty ring, or a filled gold circle with a tick (dimmed: in it already).
@Composable
private fun PickMark(marked: Boolean, already: Boolean, title: String, onClick: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    val label = stringResource(if (already) R.string.pick_already_in else if (marked) R.string.pick_unmark else R.string.pick_mark, title)
    Box(
        Modifier
            .size(48.dp)
            .clickable(enabled = !already, onClick = onClick)
            .semantics { contentDescription = label }
            .testTag("pick mark"),
        contentAlignment = Alignment.Center,
    ) {
        Box(
            Modifier
                .size(24.dp)
                .alpha(if (already) 0.45f else 1f)
                .then(
                    if (marked) Modifier.background(colors.primary, androidx.compose.foundation.shape.CircleShape)
                    else Modifier.border(2.dp, colors.onSurfaceVariant, androidx.compose.foundation.shape.CircleShape),
                ),
            contentAlignment = Alignment.Center,
        ) {
            if (marked) Icon(painterResource(R.drawable.ic_check), null, tint = colors.onPrimary, modifier = Modifier.size(16.dp))
        }
    }
}

/** Where song titles are in the accent colour (Settings › Appearance); all places unless turned off. */
/** Settings › Appearance › Use colour from the cover › Playing song: the playing song's row glows in its cover's colour. */
val LocalPlayingRowGlow = androidx.compose.runtime.compositionLocalOf { true }

val LocalAccentTitles = androidx.compose.runtime.compositionLocalOf { io.github.bagofmayo.ambertune.playback.TitlePlace.entries.toSet() }

/** What the Songs list waits for to go to the top: the list for a new search ([waitingOn]: the one shown before it). */
private class TopOnNewSearch(var query: String) {
    var waitingOn: List<Song>? = null
}

/**
 * Where the search box being typed in is (in the window), or null: a touch anywhere else closes the keyboard
 * ([closeKeyboardOnTouchOutside], at the app's root).
 */
internal object TypingIn {
    /** The whole search box. */
    var bounds by mutableStateOf<Rect?>(null)

    /** Where a touch keeps typing (the text and a little after it, the clear button); elsewhere in the box closes. */
    var keep: () -> List<Rect> = { emptyList() }
}

/** At the app's root: a touch outside the search box being typed in (a song, an album, a tab, …) closes the keyboard. */
@Composable
fun Modifier.closeKeyboardOnTouchOutside(): Modifier {
    val focus = LocalFocusManager.current
    var root by remember { mutableStateOf<androidx.compose.ui.layout.LayoutCoordinates?>(null) }
    return this
        .onGloballyPositioned { root = it }
        .pointerInput(Unit) {
            awaitEachGesture {
                // Seen before everything under it, and left for them: the tap still does what it does.
                val down = awaitFirstDown(requireUnconsumed = false, pass = PointerEventPass.Initial)
                val box = TypingIn.bounds ?: return@awaitEachGesture
                val at = root?.localToWindow(down.position) ?: return@awaitEachGesture
                if (!box.contains(at)) {
                    focus.clearFocus()
                    TypingIn.bounds = null
                } else if (TypingIn.keep().none { it.contains(at) }) {
                    // In the box, but in the empty space right of the text: closes too (and isn't a tap on the field,
                    // which would open the keyboard again).
                    down.consume()
                    focus.clearFocus()
                    TypingIn.bounds = null
                }
            }
        }
}

@Composable
internal fun SearchBox(query: String, onChange: (String) -> Unit, modifier: Modifier = Modifier, labelRes: Int = R.string.search_songs) {
    val focus = LocalFocusManager.current
    val colors = MaterialTheme.colorScheme
    val label = stringResource(labelRes) // read out by screen readers
    var focused by remember { mutableStateOf(false) }
    var where by remember { mutableStateOf<Rect?>(null) }
    var field by remember { mutableStateOf<androidx.compose.ui.layout.LayoutCoordinates?>(null) }
    var clear by remember { mutableStateOf<androidx.compose.ui.layout.LayoutCoordinates?>(null) }
    var layout by remember { mutableStateOf<androidx.compose.ui.text.TextLayoutResult?>(null) }
    val after = with(androidx.compose.ui.platform.LocalDensity.current) { 56.dp.toPx() } // about six letters past the text
    androidx.compose.runtime.DisposableEffect(focused, where) {
        if (focused) {
            TypingIn.bounds = where
            TypingIn.keep = {
                listOfNotNull(
                    // From the box's left edge to a little past the text's end (a tap there moves the cursor).
                    where?.let { box ->
                        val f = field?.takeIf { it.isAttached }
                        val end = f?.let { it.localToWindow(androidx.compose.ui.geometry.Offset(layout?.getLineRight(0) ?: 0f, 0f)).x + after }
                        val right = minOf(end ?: box.right, f?.boundsInWindow()?.right ?: box.right)
                        Rect(box.left, box.top, maxOf(box.left, right), box.bottom)
                    },
                    clear?.takeIf { it.isAttached }?.boundsInWindow(),
                )
            }
        }
        onDispose { if (TypingIn.bounds == where) TypingIn.bounds = null }
    }
    Row(
        modifier
            .onGloballyPositioned { where = it.boundsInWindow() }
            .fillMaxWidth()
            .height(48.dp)
            .background(colors.surfaceContainer, RoundedCornerShape(24.dp))
            .padding(start = 14.dp, end = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Icon(painterResource(R.drawable.ic_search), null, tint = colors.onSurfaceVariant, modifier = Modifier.size(22.dp))
        Spacer(Modifier.width(10.dp))
        Box(Modifier.weight(1f), contentAlignment = Alignment.CenterStart) {
            if (query.isEmpty()) {
                Text(label, style = MaterialTheme.typography.bodyLarge, color = colors.onSurfaceVariant)
            }
            BasicTextField(
                value = query,
                onValueChange = onChange,
                singleLine = true,
                textStyle = MaterialTheme.typography.bodyLarge.copy(color = colors.onSurface),
                cursorBrush = SolidColor(colors.primary),
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                keyboardActions = androidx.compose.foundation.text.KeyboardActions(onSearch = { focus.clearFocus() }),
                onTextLayout = { layout = it },
                modifier = Modifier.fillMaxWidth().testTag("search").semantics { contentDescription = label }
                    .onFocusChanged { focused = it.isFocused }
                    .onGloballyPositioned { field = it },
            )
        }
        if (query.isNotEmpty()) {
            IconButton(onClick = { onChange("") }, modifier = Modifier.onGloballyPositioned { clear = it }) {
                Icon(painterResource(R.drawable.ic_close), stringResource(R.string.clear_search), tint = colors.onSurfaceVariant)
            }
        } else {
            Spacer(Modifier.width(12.dp))
        }
    }
}

private val sortNames = mapOf(
    SongSort.Title to R.string.sort_title,
    SongSort.Artist to R.string.sort_artist,
    SongSort.Album to R.string.sort_album,
    SongSort.DateAdded to R.string.sort_date_added,
    SongSort.Length to R.string.sort_length,
)

@Composable
private fun SortRow(count: Int, view: SongsView, onSort: (SongSort) -> Unit, canPlay: Boolean, onPlay: (shuffle: Boolean) -> Unit, height: androidx.compose.ui.unit.Dp = 48.dp) {
    // The scan's progress line (or a divider) comes right under it.
    CountSortRow(pluralStringResource(R.plurals.song_count, count, count), onPlay, canPlay, tag = "songs", divider = false, height = height) {
        var open by remember { mutableStateOf(false) }
        Box {
            val direction = stringResource(if (view.descending) R.string.sort_descending else R.string.sort_ascending)
            TextButton(onClick = { open = true }) {
                Icon(painterResource(R.drawable.ic_sort), null, Modifier.size(18.dp))
                Spacer(Modifier.width(6.dp))
                Text(stringResource(sortNames.getValue(view.sort)), style = MaterialTheme.typography.labelLarge)
                Spacer(Modifier.width(2.dp))
                Icon(
                    painterResource(if (view.descending) R.drawable.ic_arrow_down else R.drawable.ic_arrow_up),
                    direction,
                    Modifier.size(16.dp),
                )
            }
            DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
                Text(
                    stringResource(R.string.sort_by),
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp),
                )
                for ((sort, name) in sortNames) {
                    val current = sort == view.sort
                    DropdownMenuItem(
                        text = {
                            Text(
                                stringResource(name),
                                color = if (current) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurface,
                                fontWeight = if (current) FontWeight.SemiBold else FontWeight.Normal,
                            )
                        },
                        leadingIcon = {
                            if (current) Icon(painterResource(R.drawable.ic_check), null, tint = MaterialTheme.colorScheme.primary)
                            else Spacer(Modifier.size(24.dp))
                        },
                        trailingIcon = {
                            // The current order shows its direction; picking it again turns it round.
                            if (current) {
                                Icon(
                                    painterResource(if (view.descending) R.drawable.ic_arrow_down else R.drawable.ic_arrow_up),
                                    direction,
                                    tint = MaterialTheme.colorScheme.primary,
                                    modifier = Modifier.size(18.dp),
                                )
                            }
                        },
                        onClick = {
                            open = false
                            onSort(sort)
                        },
                    )
                }
            }
        }
    }
}

@Composable
private fun FolderMissingBanner(onChoose: () -> Unit) {
    Surface(
        color = MaterialTheme.colorScheme.errorContainer,
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp),
    ) {
        Column(Modifier.padding(start = 16.dp, end = 8.dp, top = 12.dp, bottom = 4.dp)) {
            Text(stringResource(R.string.folder_missing), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurface)
            TextButton(onClick = onChoose, modifier = Modifier.align(Alignment.End)) { Text(stringResource(R.string.choose_folder)) }
        }
    }
}

/**
 * Song rows' highlight (the playing song, a press): with rounded corners, a little in from the screen's sides. To go
 * back to square edge-to-edge highlights, set this to false (nothing else changes: the rows' contents stay in place).
 */
const val ROUNDED_SONG_ROWS = true
private val SongRowInset get() = if (ROUNDED_SONG_ROWS) 8.dp else 0.dp
private val SongRowShape get() = if (ROUNDED_SONG_ROWS) RoundedCornerShape(12.dp) else androidx.compose.ui.graphics.RectangleShape

/**
 * A song in a list: tap to play, hold for its menu (Play next, Add to queue, Add to playlist; Like; Go to artist,
 * Go to album: the PC's order). The playing song is in gold; a liked one has a small heart.
 */
@OptIn(ExperimentalFoundationApi::class)
@Composable
fun SongRow(
    song: Song,
    covers: CoverStore?,
    modifier: Modifier = Modifier,
    playing: Boolean = false,
    liked: Boolean = false,
    onClick: () -> Unit = {},
    menu: SongMenuActions? = null,
    /** Shown in place of the cover (an album page's track numbers). */
    leading: (@Composable () -> Unit)? = null,
    subtitle: String = if (song.album == Song.UNKNOWN_ALBUM) song.artist else "${song.artist} · ${song.album}",
    /** On the right: the length, or a play count, a time. */
    trailing: String = formatLength(song.durationMs),
    /** "Remove from playlist": ends the song's own group in the menu. */
    onRemove: (() -> Unit)? = null,
    removeLabel: Int = R.string.remove_from_playlist,
    /** Missing songs (a playlist's song that's away) are dimmed and can't be played. */
    dimmed: Boolean = false,
    /** After the length (a drag handle); the row then leaves no space on the right. */
    end: (@Composable () -> Unit)? = null,
    /** The Stats page's layout (a rank before the cover): the same edges and gaps as its artists' and albums' rows. */
    ranked: Boolean = false,
) {
    var open by remember { mutableStateOf(false) }
    val colors = MaterialTheme.colorScheme
    // The playing song's row: its cover's colour, from the cover across (as on the PC), or the accent's tint without one.
    // (A row that glows never shows the tint, also not while its colour is read and fades in: no second flash.)
    val glows = playing && LocalPlayingRowGlow.current && song.cover.isNotEmpty() && covers != null
    val glow = rememberGlow(song.cover, covers, glows)
    val strong = if (isDarkTheme()) 0.5f else 0.36f
    Box(modifier) {
        Row(
            Modifier
                .fillMaxWidth()
                .height(64.dp)
                // (the inset comes off the padding inside, so the cover, title and length don't move)
                .padding(horizontal = SongRowInset)
                .clip(SongRowShape)
                .background(if (playing && !glows) colors.primaryContainer.copy(alpha = 0.6f) else Color.Transparent)
                .drawBehind {
                    if (playing && glow.alpha > 0f) {
                        drawRect(
                            androidx.compose.ui.graphics.Brush.horizontalGradient(
                                0f to glow.copy(alpha = glow.alpha * strong),
                                0.75f to Color.Transparent,
                            ),
                        )
                    }
                }
                .combinedClickable(onClick = onClick, onLongClick = { if (menu != null || onRemove != null) open = true })
                .padding(
                    start = ((if (ranked) 8.dp else 16.dp) - SongRowInset).coerceAtLeast(0.dp),
                    end = ((if (end != null) 0.dp else if (ranked) 16.dp else 20.dp) - SongRowInset).coerceAtLeast(0.dp),
                )
                .alpha(if (dimmed) 0.5f else 1f),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            if (leading != null) leading() else SmallCover(song.cover, covers)
            Spacer(Modifier.width(if (ranked) 12.dp else 14.dp))
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.Center) {
                Text(
                    song.title,
                    style = MaterialTheme.typography.bodyLarge,
                    fontWeight = if (playing) FontWeight.SemiBold else FontWeight.Normal,
                    color = if (playing && io.github.bagofmayo.ambertune.playback.TitlePlace.SongLists in LocalAccentTitles.current) colors.primary else colors.onSurface,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                if (subtitle.isNotBlank()) {
                    Text(
                        subtitle,
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            Spacer(Modifier.width(12.dp))
            // Sound settings of its own (the equalizer's "Only this song"), as the PC marks it.
            val ownSound by io.github.bagofmayo.ambertune.playback.SongSounds.own.collectAsState()
            if (song.uri in ownSound) {
                Icon(painterResource(R.drawable.ic_tune), stringResource(R.string.own_sound), tint = colors.primary, modifier = Modifier.size(14.dp).testTag("own sound"))
                Spacer(Modifier.width(6.dp))
            }
            if (liked) {
                Icon(painterResource(R.drawable.ic_favorite), stringResource(R.string.liked), tint = colors.primary, modifier = Modifier.size(14.dp))
                Spacer(Modifier.width(6.dp))
            }
            if (playing) {
                Icon(painterResource(R.drawable.ic_equalizer), stringResource(R.string.now_playing), tint = colors.primary, modifier = Modifier.size(16.dp))
                Spacer(Modifier.width(6.dp))
            }
            Text(trailing, style = if (ranked) MaterialTheme.typography.bodyMedium else MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            end?.invoke()
        }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp), offset = DpOffset(56.dp, (-8).dp)) {
            SongMenuItems(song, liked, menu, onRemove, removeLabel) { open = false }
        }
    }
}

/** A song menu's items, in groups: playing; the song itself; going to its artist and album. */
@Composable
fun SongMenuItems(song: Song, liked: Boolean, menu: SongMenuActions?, onRemove: (() -> Unit)?, removeLabel: Int, close: () -> Unit) {
    @Composable
    fun item(text: Int, icon: Int, action: () -> Unit) = DropdownMenuItem(
        text = { Text(stringResource(text)) },
        leadingIcon = { Icon(painterResource(icon), null) },
        onClick = {
            close()
            action()
        },
    )
    @Composable
    fun divider() = HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant, modifier = Modifier.padding(vertical = 4.dp))
    if (menu != null) {
        item(R.string.play_next, R.drawable.ic_playlist_play) { menu.playNext(song) }
        item(R.string.add_to_queue, R.drawable.ic_queue_music) { menu.addToQueue(song) }
        item(R.string.add_to_playlist, R.drawable.ic_playlist_add) { menu.addToPlaylist(song) }
        divider()
        item(R.string.set_cover, R.drawable.ic_image) { menu.setCover(song) }
        if (liked) item(R.string.remove_from_liked, R.drawable.ic_favorite) { menu.setLiked(song, false) }
        else item(R.string.like, R.drawable.ic_favorite_border) { menu.setLiked(song, true) }
        item(R.string.edit_info, R.drawable.ic_edit) { menu.editInfo(song) }
    }
    if (onRemove != null) item(removeLabel, R.drawable.ic_close, onRemove)
    if (menu != null) {
        divider()
        item(R.string.go_to_artist, R.drawable.ic_person) { menu.goToArtist(song) }
        item(R.string.go_to_album, R.drawable.ic_album) { menu.goToAlbum(song) }
        divider()
        item(R.string.hide_song, R.drawable.ic_visibility_off) { menu.hide(song) }
    }
}

private val monthYear = SimpleDateFormat("MMM yyyy", Locale.getDefault())

/** The bubble beside the scrollbar's handle while it's dragged: where in the list you are, by the current order. */
private fun scrollLabel(song: Song, sort: SongSort): String {
    fun initial(text: String): String {
        val first = TextSearch.fold(text).firstOrNull { it.isLetterOrDigit() } ?: return "#"
        return if (first.isLetter()) first.uppercase() else "#"
    }
    return when (sort) {
        SongSort.Title -> initial(song.title)
        SongSort.Artist -> initial(song.artist)
        SongSort.Album -> initial(song.album)
        SongSort.DateAdded -> monthYear.format(Date(song.added))
        SongSort.Length -> formatLength(song.durationMs)
    }
}

/**
 * A scrollbar for long lists: a handle on the right edge to drag through thousands of songs, with a bubble saying
 * where you are. It only shows when the list is more than a few screens long.
 */
@Composable
private fun BoxScope.FastScroller(state: LazyListState, count: Int, underNavigationBar: Boolean = true, label: (Int) -> String) {
    val visible = state.layoutInfo.visibleItemsInfo.size
    if (visible == 0 || count <= visible * 3) return
    val scope = rememberCoroutineScope()
    val density = LocalDensity.current
    var dragging by remember { mutableStateOf(false) }
    var dragIndex by remember { mutableIntStateOf(0) }
    var track by remember { mutableIntStateOf(0) }
    val width by animateDpAsState(if (dragging) 8.dp else 4.dp, label = "handle width")
    val bottom = if (underNavigationBar) WindowInsets.navigationBars.asPaddingValues().calculateBottomPadding() else 0.dp

    val handle = maxOf(with(density) { 44.dp.toPx() }, track.toFloat() * visible / count)
    val scrollable = (count - visible).coerceAtLeast(1)
    val firstSize = state.layoutInfo.visibleItemsInfo.firstOrNull()?.size?.toFloat()?.takeIf { it > 0 } ?: 1f
    val first = state.firstVisibleItemIndex + state.firstVisibleItemScrollOffset / firstSize
    val top = (track - handle) * (first / scrollable).coerceIn(0f, 1f)

    fun jumpTo(y: Float) {
        if (track <= handle) return
        val fraction = ((y - handle / 2) / (track - handle)).coerceIn(0f, 1f)
        dragIndex = (fraction * scrollable).roundToInt()
        scope.launch { state.scrollToItem(dragIndex) }
    }

    // The strip along the right edge that takes the drags.
    Box(
        Modifier
            .align(Alignment.TopEnd)
            .fillMaxHeight()
            .padding(bottom = bottom)
            .width(28.dp)
            .onSizeChanged { track = it.height }
            .testTag("scrollbar")
            .pointerInput(count, track) {
                detectVerticalDragGestures(
                    onDragStart = {
                        dragging = true
                        jumpTo(it.y)
                    },
                    onDragEnd = { dragging = false },
                    onDragCancel = { dragging = false },
                ) { change, _ ->
                    change.consume()
                    jumpTo(change.position.y)
                }
            }
            .pointerInput(count, track) { detectTapGestures { jumpTo(it.y) } },
    ) {
        Box(
            Modifier
                .align(Alignment.TopEnd)
                .offset { IntOffset(0, top.roundToInt()) }
                .padding(end = 4.dp)
                .width(width)
                .height(with(density) { handle.toDp() })
                .background(
                    if (dragging) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.45f),
                    RoundedCornerShape(4.dp),
                ),
        )
    }

    val text = if (dragging) label(dragIndex) else ""
    if (text.isNotEmpty()) {
        Surface(
            color = MaterialTheme.colorScheme.primary,
            contentColor = MaterialTheme.colorScheme.onPrimary,
            shape = RoundedCornerShape(topStart = 28.dp, bottomStart = 28.dp, topEnd = 28.dp, bottomEnd = 4.dp),
            modifier = Modifier
                .align(Alignment.TopEnd)
                .padding(end = 36.dp)
                .offset { IntOffset(0, (top + handle / 2 - 56.dp.toPx()).roundToInt().coerceAtLeast(0)) }
                .height(56.dp)
                .widthIn(min = 56.dp),
        ) {
            Box(Modifier.padding(horizontal = 18.dp), contentAlignment = Alignment.Center) {
                Text(text, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold, maxLines = 1)
            }
        }
    }
}
