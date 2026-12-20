package io.github.bagofmayo.ambertune.ui

import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.PrimaryTabRow
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Tab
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
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.DpOffset
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.AlbumGroup
import io.github.bagofmayo.ambertune.library.ArtistGroup
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.LibraryIndex
import io.github.bagofmayo.ambertune.library.OwnPicture
import io.github.bagofmayo.ambertune.library.PlayStats
import io.github.bagofmayo.ambertune.library.StatsPeriod
import io.github.bagofmayo.ambertune.library.TagGroup
import io.github.bagofmayo.ambertune.library.TagKind

/** What the More tab's rows say under their names. */
data class MoreSummary(
    val plays: Int = 0,
    val listenedMs: Long = 0,
    val genres: Int = 0,
    val firstYear: Int = 0,
    val lastYear: Int = 0,
    /** Liked songs. */
    val liked: Int = 0,
)

/**
 * The More tab: Liked songs, then the PC's pages of their own (Stats, Genres, Years, Find duplicates, Tidy up,
 * Hidden songs), one list. Small
 * things about the playing song (the sleep timer, the equalizer) are in the full player's ⋮ menu instead.
 */
@Composable
fun MoreTab(
    summary: MoreSummary,
    onStats: () -> Unit,
    onGenres: () -> Unit,
    onYears: () -> Unit,
    onDuplicates: () -> Unit = {},
    onTidy: () -> Unit = {},
    onHidden: () -> Unit = {},
    hiddenCount: Int = 0,
    modifier: Modifier = Modifier,
    onLiked: () -> Unit = {},
) {
    Surface(modifier.fillMaxSize().testTag("more tab"), color = MaterialTheme.colorScheme.background) {
      Column(Modifier.fillMaxSize().statusBarsPadding()) {
        TabTitleBar(stringResource(R.string.more))
       Column(Modifier.weight(1f).verticalScroll(androidx.compose.foundation.rememberScrollState())) {
        SpecialRow(R.drawable.ic_favorite, stringResource(R.string.liked), pluralStringResource(R.plurals.song_count, summary.liked, summary.liked), onLiked)
        SpecialRow(
            R.drawable.ic_bar_chart,
            stringResource(R.string.stats),
            if (summary.plays == 0) stringResource(R.string.stats_text)
            else pluralStringResource(R.plurals.play_count, summary.plays, summary.plays) + " · " + stringResource(R.string.time_played, formatListened(summary.listenedMs)),
            onStats,
        )
        SpecialRow(
            R.drawable.ic_genre,
            stringResource(R.string.genres),
            if (summary.genres == 0) stringResource(R.string.genres_text) else pluralStringResource(R.plurals.genre_count, summary.genres, summary.genres),
            onGenres,
        )
        SpecialRow(
            R.drawable.ic_calendar,
            stringResource(R.string.years),
            if (summary.firstYear == 0) stringResource(R.string.years_text) else stringResource(R.string.years_span, summary.firstYear, summary.lastYear),
            onYears,
        )
        SpecialRow(R.drawable.ic_content_copy, stringResource(R.string.find_duplicates), stringResource(R.string.find_duplicates_text), onDuplicates)
        SpecialRow(R.drawable.ic_wrench, stringResource(R.string.tidy_up), stringResource(R.string.tidy_up_text), onTidy)
        SpecialRow(
            R.drawable.ic_visibility_off,
            stringResource(R.string.hidden_songs),
            if (hiddenCount == 0) stringResource(R.string.hidden_none) else pluralStringResource(R.plurals.hidden_count, hiddenCount, hiddenCount),
            onHidden,
        )
       }
      }
    }
}

/** A genre's, year's or decade's name in the phone's words ("No genre", "No year"). */
@Composable
fun tagName(tag: TagGroup): String = when {
    tag.isUnknown && tag.kind == TagKind.Genre -> stringResource(R.string.no_genre)
    tag.isUnknown -> stringResource(R.string.no_year)
    else -> tag.name
}

/** "3 albums · 25 songs", as on the PC. */
@Composable
fun tagSummary(tag: TagGroup): String {
    val songs = pluralStringResource(R.plurals.song_count, tag.songs.size, tag.songs.size)
    return if (tag.albums.isEmpty()) songs else pluralStringResource(R.plurals.album_count, tag.albums.size, tag.albums.size) + " · " + songs
}

/**
 * The Genres or Years page: every genre (by name, "No genre" last), or every decade followed by its years (newest
 * first, "No year" last). Tap one for its page; hold it for play, queue and add to a playlist.
 */
@Composable
fun TagListPage(title: String, tags: List<TagGroup>, covers: CoverStore?, actions: GroupActions, onOpen: (TagGroup) -> Unit, onBack: () -> Unit) {
    PageScaffold(title, onBack, Modifier.testTag("tag list")) {
        LazyColumn(state = rememberLazyListState(), modifier = Modifier.fillMaxSize()) {
            items(tags, key = { it.key }) { tag -> TagRow(tag, covers, actions) { onOpen(tag) } }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun TagRow(tag: TagGroup, covers: CoverStore?, actions: GroupActions, onClick: () -> Unit) {
    var menu by remember { mutableStateOf(false) }
    val year = tag.kind == TagKind.Year && !tag.isUnknown // a year under its decade: moved in a little
    Box {
        Row(
            Modifier
                .fillMaxWidth()
                .height(72.dp)
                .combinedClickable(onClick = onClick, onLongClick = { menu = true })
                .padding(start = if (year) 40.dp else 16.dp, end = 16.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            TileCover(tag.cover, covers, Modifier.size(if (year) 44.dp else 52.dp), placeholder = if (tag.kind == TagKind.Genre) R.drawable.ic_genre else R.drawable.ic_calendar)
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(
                    tagName(tag),
                    style = MaterialTheme.typography.bodyLarge,
                    fontWeight = if (tag.kind == TagKind.Decade) FontWeight.SemiBold else FontWeight.Medium,
                    color = MaterialTheme.colorScheme.onSurface,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(tagSummary(tag), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1)
            }
        }
        GroupMenu(
            menu, tag.songs, actions, onClose = { menu = false }, offset = DpOffset(72.dp, (-8).dp),
            picture = OwnPicture.kindOf(tag.key) to tag.key, hasOwnPicture = tag.hasOwnPicture,
        )
    }
}

/** A genre, year or decade: its picture, Play and Shuffle, its albums (a sideways row), then all its songs. */
@Composable
fun TagPage(tag: TagGroup, page: PageContext, onBack: () -> Unit, onAlbum: (AlbumGroup) -> Unit) {
    val name = tagName(tag)
    PageScaffold(name, onBack, Modifier.testTag("tag page"), menu = {
        GroupPageMenu(tag.songs, page.actions, OwnPicture.kindOf(tag.key) to tag.key, tag.hasOwnPicture)
    }) {
        // Search (the button in the heart's place), as on an artist's page: only the albums and songs that match.
        val search = rememberPageSearch(tag.key)
        val albums = tag.albums.filter { search.matches(it.title, it.artist) }
        val songs = tag.songs.filter { search.matches(it.title, it.artist, it.album) }
        val listState = rememberLazyListState()
        // At the top, the last row ends at the player bar; the header's spaces take up the difference.
        val stretch = rememberHeaderFit(listState, songs.size)
        LazyColumn(state = listState, modifier = Modifier.fillMaxSize().whenFitted(stretch)) {
            item {
                PageHeader(
                    name,
                    listOf(tagSummary(tag), formatTotal(tag.durationMs)),
                    tag.songs,
                    page.actions,
                    picture = { TileCover(tag.cover, page.covers, it, placeholder = if (tag.kind == TagKind.Genre) R.drawable.ic_genre else R.drawable.ic_calendar) },
                    button = { PageSearchButton(search, if (tag.kind == TagKind.Genre) R.string.search_genre else R.string.search_year) },
                    stretchPx = stretch.px,
                )
            }
            pageSearchBox(search, if (tag.kind == TagKind.Genre) R.string.search_genre else R.string.search_year, nothing = albums.isEmpty() && songs.isEmpty())
            albumRow(albums, R.string.albums, page, onAlbum)
            if (songs.isNotEmpty()) item { SectionTitle(stringResource(R.string.tag_songs_title)) }
            itemsIndexed(songs, key = { _, song -> song.uri }) { index, song ->
                SongRow(
                    song,
                    page.covers,
                    playing = song.uri == page.playingUri,
                    liked = song.uri in page.likes,
                    onClick = { page.actions.play(songs, index) },
                    menu = page.menu,
                )
            }
        }
    }
}

/** Which list the Stats page shows. */
enum class StatsList(val title: Int) { Songs(R.string.songs), Artists(R.string.artists), Albums(R.string.albums), History(R.string.stats_history) }

/**
 * The Stats page, as on the PC: the most played songs, artists and albums, and the listening history, for the last 7
 * or 30 days, this year or all time, ranked by plays or by time played. Tap a song to play the list from it, an
 * artist or album to open it. ⋮ › Clear history forgets every play (after asking).
 */
@Composable
fun StatsPage(
    stats: PlayStats,
    period: StatsPeriod,
    byTime: Boolean,
    onPeriod: (StatsPeriod) -> Unit,
    onByTime: (Boolean) -> Unit,
    page: PageContext,
    onArtist: (ArtistGroup?, String) -> Unit,
    onAlbum: (AlbumGroup) -> Unit,
    onClearHistory: () -> Unit,
    onBack: () -> Unit,
    /** The listening going on now: the playing song's time played goes up as it plays. */
    live: LiveExtra = LiveExtra.NONE,
) {
    var list by rememberSaveable { mutableStateOf(StatsList.Songs) }
    var clearing by rememberSaveable { mutableStateOf(false) }
    val colors = MaterialTheme.colorScheme
    // The tab row (Songs, Artists, Albums, History) ends where the Songs tab's sort row does.
    val statusBar = androidx.compose.foundation.layout.WindowInsets.statusBars.getTop(androidx.compose.ui.platform.LocalDensity.current)
    // Search (the button by ⋮): only the list shown (Songs, Artists, Albums or History) is searched.
    val search = rememberPageSearch("stats")
    // The height is known in the first frame (no jump while the page slides in).
    androidx.compose.foundation.layout.BoxWithConstraints(Modifier.fillMaxSize()) {
    val fit = tabFit(constraints.maxHeight - statusBar)
    PageScaffold(
        stringResource(R.string.stats),
        onBack,
        Modifier.testTag("stats page"),
        menu = {
            PageSearchButton(search, R.string.search_stats)
            var open by remember { mutableStateOf(false) }
            Box {
                IconButton(onClick = { open = true }) { Icon(painterResource(R.drawable.ic_more_vert), stringResource(R.string.more_options)) }
                DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
                    DropdownMenuItem(
                        text = { Text(stringResource(R.string.clear_history)) },
                        leadingIcon = { Icon(painterResource(R.drawable.ic_delete), null) },
                        onClick = {
                            open = false
                            clearing = true
                        },
                    )
                    AppMenuSettings { open = false }
                }
            }
        },
    ) {
        // Where the tabs have their search box (less what their sort row gives up).
        Row(Modifier.fillMaxWidth().height(TAB_HEADER_HEIGHT - 64.dp - 48.dp - fit.trim) /* less the title bar and the tab row */.padding(start = 20.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(
                pluralStringResource(R.plurals.play_count, stats.totalPlays, stats.totalPlays) + " · " + stringResource(R.string.time_played, formatListened(stats.listenedMs + live.ms)),
                style = MaterialTheme.typography.titleSmall,
                color = colors.primary,
                modifier = Modifier.weight(1f).testTag("stats total"),
            )
            PeriodButton(period, onPeriod)
        }
        PrimaryTabRow(selectedTabIndex = list.ordinal, containerColor = colors.background, modifier = Modifier.testTag("stats tabs")) {
            for (l in StatsList.entries) {
                Tab(
                    selected = list == l,
                    onClick = { list = l },
                    text = { Text(stringResource(l.title), maxLines = 1) },
                    selectedContentColor = colors.primary,
                    unselectedContentColor = colors.onSurfaceVariant,
                )
            }
        }
        // By plays / By time played keeps the list where it was (not following the row in view).
        val statsListState = rememberLazyListState()
        val keepPlace = keepPlaceOnReorder(statsListState, stats)
        val shownSongs = remember(stats, search.query) { stats.songs.filter { search.matches(it.song.title, it.song.artist, it.song.album) } }
        val shownArtists = remember(stats, search.query) { stats.artists.filter { search.matches(it.name) } }
        val shownAlbums = remember(stats, search.query) { stats.albums.filter { search.matches(it.album.title, it.album.artist) } }
        val shownHistory = remember(stats, search.query) { stats.history.filter { search.matches(it.song.title, it.song.artist, it.song.album) } }
        val songs = remember(shownSongs) { shownSongs.map { it.song } }
        // The playing song's artist, when the song is on the list (as the artists' and albums' numbers are made of it).
        val liveArtist = remember(stats, live.uri) {
            stats.songs.firstOrNull { it.song.uri == live.uri }?.let { LibraryIndex.normalize(LibraryIndex.mainArtist(it.song)) }
        }
        val history = remember(shownHistory) { shownHistory.map { it.song } }
        // Play and Shuffle for the list shown, as on the PC: its songs, from the top (an artist's or album's songs,
        // one after another; a song in the history once).
        val (count, toPlay) = when (list) {
            StatsList.Songs -> pluralStringResource(R.plurals.song_count, songs.size, songs.size) to songs
            StatsList.Artists -> pluralStringResource(R.plurals.artist_count, shownArtists.size, shownArtists.size) to
                remember(shownArtists) { shownArtists.flatMap { it.artist?.songs.orEmpty() }.distinctBy { it.uri } }
            StatsList.Albums -> pluralStringResource(R.plurals.album_count, shownAlbums.size, shownAlbums.size) to
                remember(shownAlbums) { shownAlbums.flatMap { it.album.songs }.distinctBy { it.uri } }
            StatsList.History -> pluralStringResource(R.plurals.play_count, history.size, history.size) to remember(history) { history.distinctBy { it.uri } }
        }
        CountSortRow(count, onPlay = { shuffle -> page.actions.play(toPlay, shuffle = shuffle) }, canPlay = toPlay.isNotEmpty(), tag = "stats", divider = false) {
            // By plays / By time played: small, on the left of the count row (as the tabs' sort). Without the hidden
            // 48 dp touch area around each half, which set its outline a pixel low: the same space above and below it.
            androidx.compose.runtime.CompositionLocalProvider(androidx.compose.material3.LocalMinimumInteractiveComponentSize provides 0.dp) {
            SingleChoiceSegmentedButtonRow(Modifier.padding(start = 12.dp).height(34.dp)) {
                for ((i, time) in listOf(false, true).withIndex()) {
                    SegmentedButton(
                        selected = byTime == time,
                        onClick = {
                            if (byTime != time) keepPlace()
                            onByTime(time)
                        },
                        shape = SegmentedButtonDefaults.itemShape(i, 2),
                        icon = {},
                        contentPadding = PaddingValues(horizontal = 10.dp),
                        modifier = Modifier.testTag(if (time) "by time" else "by plays"),
                    ) {
                        Text(stringResource(if (time) R.string.sort_time_played else R.string.sort_plays), style = MaterialTheme.typography.labelMedium, maxLines = 1)
                    }
                }
            }
            }
        }
        val empty = when (list) {
            StatsList.Songs -> stats.songs.isEmpty()
            StatsList.Artists -> stats.artists.isEmpty()
            StatsList.Albums -> stats.albums.isEmpty()
            StatsList.History -> stats.history.isEmpty()
        }
        if (search.open) {
            val focus = remember { androidx.compose.ui.focus.FocusRequester() }
            SearchBox(search.query, { search.query = it }, Modifier.padding(horizontal = 16.dp).focusRequester(focus), R.string.search_stats)
            LaunchedEffect(Unit) { focus.requestFocus() }
        }
        if (empty) {
            EmptyNote(stringResource(R.string.stats_empty))
            return@PageScaffold
        }
        val nothing = when (list) {
            StatsList.Songs -> shownSongs.isEmpty()
            StatsList.Artists -> shownArtists.isEmpty()
            StatsList.Albums -> shownAlbums.isEmpty()
            StatsList.History -> shownHistory.isEmpty()
        }
        if (nothing) {
            EmptyNote(stringResource(R.string.no_matches_list, search.query.trim()))
            return@PageScaffold
        }
        LazyColumn(state = statsListState, modifier = Modifier.fillMaxSize().testTag("stats list")) {
            when (list) {
                StatsList.Songs -> itemsIndexed(shownSongs, key = { _, s -> s.song.uri }) { i, s ->
                    SongRow(
                        s.song, page.covers,
                        playing = s.song.uri == page.playingUri,
                        liked = s.song.uri in page.likes,
                        onClick = { page.actions.play(songs, i) },
                        menu = page.menu,
                        // The rank, then the cover (as the artists' and albums' lists).
                        leading = {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Rank(s.rank)
                                Spacer(Modifier.width(4.dp))
                                TileCover(s.song.cover, page.covers, Modifier.size(48.dp), shape = RoundedCornerShape(8.dp))
                            }
                        },
                        trailing = countLabel(s.plays, s.listenedMs + live.of(s.song.uri), byTime),
                        ranked = true,
                    )
                }
                StatsList.Artists -> items(shownArtists, key = { "artist/" + it.name }) { a ->
                    val extra = if (liveArtist != null && LibraryIndex.normalize(a.name) == liveArtist) live.ms else 0
                    RankedRow(a.rank, a.name, pluralStringResource(R.plurals.song_count, a.songs, a.songs), countLabel(a.plays, a.listenedMs + extra, byTime), a.artist?.cover.orEmpty(), page.covers, round = true) {
                        onArtist(a.artist, a.name)
                    }
                }
                StatsList.Albums -> items(shownAlbums, key = { "album/" + it.album.key }) { a ->
                    val extra = if (liveArtist != null && a.album.songs.any { it.uri == live.uri }) live.ms else 0
                    RankedRow(a.rank, a.album.title, a.album.artist, countLabel(a.plays, a.listenedMs + extra, byTime), a.album.cover, page.covers, round = false) { onAlbum(a.album) }
                }
                StatsList.History -> itemsIndexed(shownHistory, key = { i, h -> "$i/${h.song.uri}/${h.played}" }) { i, h ->
                    SongRow(
                        h.song, page.covers,
                        playing = h.song.uri == page.playingUri,
                        liked = h.song.uri in page.likes,
                        onClick = { page.actions.play(history, i) },
                        menu = page.menu,
                        trailing = playedLabel(h.played),
                    )
                }
            }
        }
    }
    }
    if (clearing) {
        AlertDialog(
            onDismissRequest = { clearing = false },
            title = { Text(stringResource(R.string.clear_history)) },
            text = { Text(stringResource(R.string.clear_history_question)) },
            confirmButton = {
                TextButton(onClick = {
                    clearing = false
                    onClearHistory()
                }) { Text(stringResource(R.string.clear)) }
            },
            dismissButton = { TextButton(onClick = { clearing = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
}

private val PERIODS = listOf(
    StatsPeriod.Week to R.string.period_week,
    StatsPeriod.Month to R.string.period_month,
    StatsPeriod.Year to R.string.period_year,
    StatsPeriod.AllTime to R.string.period_all,
)

/** The time the Stats page looks at, as the PC's: last 7 or 30 days, this year, all time. */
@Composable
private fun PeriodButton(period: StatsPeriod, onPeriod: (StatsPeriod) -> Unit) {
    var open by remember { mutableStateOf(false) }
    Box {
        TextButton(onClick = { open = true }, modifier = Modifier.testTag("stats period")) {
            Icon(painterResource(R.drawable.ic_calendar), null, Modifier.size(18.dp))
            Spacer(Modifier.width(6.dp))
            Text(stringResource(PERIODS.first { it.first == period }.second), style = MaterialTheme.typography.labelLarge)
        }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
            for ((p, label) in PERIODS) {
                DropdownMenuItem(
                    text = { Text(stringResource(label), color = if (p == period) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurface) },
                    onClick = {
                        open = false
                        onPeriod(p)
                    },
                )
            }
        }
    }
}

/** "12 plays", or (by time) "2 h 3 min"; the other one under it would crowd a phone's row. */
@Composable
private fun countLabel(plays: Int, listenedMs: Long, byTime: Boolean): String =
    if (byTime) formatListened(listenedMs) else pluralStringResource(R.plurals.play_count, plays, plays)

@Composable
private fun Rank(rank: Int) {
    Box(Modifier.size(48.dp), contentAlignment = Alignment.Center) {
        Text(rank.toString(), style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.primary, textAlign = TextAlign.Center)
    }
}

@Composable
private fun RankedRow(rank: Int, title: String, subtitle: String, trailing: String, cover: String, covers: CoverStore?, round: Boolean, onClick: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    Row(
        Modifier.fillMaxWidth().height(64.dp).clickable(onClick = onClick).padding(start = 8.dp, end = 16.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Rank(rank)
        Spacer(Modifier.width(4.dp))
        TileCover(cover, covers, Modifier.size(48.dp), shape = if (round) CircleShape else RoundedCornerShape(8.dp), placeholder = if (round) R.drawable.ic_person else R.drawable.ic_album)
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyLarge, color = colors.onSurface, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(subtitle, style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Spacer(Modifier.width(8.dp))
        Text(trailing, style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
    }
}

/** Time played, as the PC words it: "45 s", "12 min 5 s", "3 h 20 min". */
fun formatListened(ms: Long): String {
    val seconds = ms / 1000
    return when {
        seconds < 60 -> "$seconds s"
        seconds < 3600 -> "${seconds / 60} min ${seconds % 60} s"
        else -> "${seconds / 3600} h ${seconds / 60 % 60} min"
    }
}

/** The More tab's numbers. */
fun moreSummary(stats: PlayStats, index: LibraryIndex): MoreSummary {
    val years = index.years.filter { it.kind == TagKind.Year && !it.isUnknown }.map { it.name.toInt() }
    return MoreSummary(
        plays = stats.totalPlays,
        listenedMs = stats.listenedMs,
        genres = index.genres.count { !it.isUnknown },
        firstYear = years.minOrNull() ?: 0,
        lastYear = years.maxOrNull() ?: 0,
    )
}
