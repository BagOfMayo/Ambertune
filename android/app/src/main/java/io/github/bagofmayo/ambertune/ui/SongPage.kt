package io.github.bagofmayo.ambertune.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.foundation.layout.offset
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.AlbumGroup
import io.github.bagofmayo.ambertune.library.LibraryIndex
import io.github.bagofmayo.ambertune.library.MoreByArtist
import io.github.bagofmayo.ambertune.library.Play
import io.github.bagofmayo.ambertune.library.ShortListen
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.formatLength

/** What the song page shows besides the song: its album, the artist's other albums and songs, its plays. */
data class SongPageInfo(
    val song: Song,
    val album: AlbumGroup?,
    /** The main artist's name, or "" for an Unknown Artist (no "More by" then). */
    val artistName: String,
    val likeIt: List<AlbumGroup>,
    /** All the artist's other songs, the most played first (the page lists the first [MoreByArtist.SHOWN]). */
    val moreBy: List<Song>,
    val plays: List<Play>,
    val listenedMs: Long,
) {
    companion object {
        fun of(song: Song, index: LibraryIndex, plays: List<Play>, playCounts: Map<String, Int>, shortListens: List<ShortListen>): SongPageInfo {
            val album = index.albumOf(song.uri)?.takeIf { !it.isUnknown }
            val artist = index.artistNamed(LibraryIndex.mainArtist(song))?.takeIf { !it.isUnknown }
            val likeIt = MoreByArtist.withSameGenre(if (artist != null) MoreByArtist.albumsLikeIt(index, artist, song, playCounts) else emptyList(), index, song, playCounts)
            val own = plays.filter { it.uri == song.uri }
            return SongPageInfo(
                song, album, artist?.name.orEmpty(), likeIt,
                if (artist != null) MoreByArtist.order(artist.songs, song, playCounts) else emptyList(),
                own,
                own.sumOf { it.listenedMs } + shortListens.filter { it.uri == song.uri }.sumOf { it.listenedMs },
            )
        }
    }
}

/**
 * A song's own page, as on the PC (opened from the full player's song name): its cover, name and artist, Play (Pause
 * while it plays), the heart and the song menu; From the album with More like it (every album the artist is on) to
 * its right; More songs by ARTIST (their most played other songs; Show all opens the artist's page); then Details.
 */
@Composable
fun SongPage(
    info: SongPageInfo,
    page: PageContext,
    isPlaying: Boolean,
    onPlayPause: () -> Unit,
    onBack: () -> Unit,
    onAlbum: (AlbumGroup) -> Unit,
    onArtist: () -> Unit,
    /** Where the player is in its song (the waveform shows it while this song plays). */
    progress: kotlinx.coroutines.flow.StateFlow<io.github.bagofmayo.ambertune.playback.Progress>? = null,
    /** The waveform was touched: jump to that point (0-1) of the song, playing it if it isn't. */
    onSeek: (Float) -> Unit = {},
) {
    val song = info.song
    val colors = MaterialTheme.colorScheme
    val liked = song.uri in page.likes
    val isCurrent = song.uri == page.playingUri
    PageScaffold(song.title, onBack, Modifier.testTag("song page"), menu = {
        var open by remember { mutableStateOf(false) }
        Box {
            IconButton(onClick = { open = true }) { Icon(painterResource(R.drawable.ic_more_vert), stringResource(R.string.more_options)) }
            DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
                SongMenuItems(song, liked, page.menu, null, R.string.remove_from_playlist) { open = false }
                AppMenuSettings { open = false }
            }
        }
    }) {
        LazyColumn(state = rememberLazyListState(), modifier = Modifier.fillMaxSize().testTag("song page list")) {
            item(key = "header") {
                val glowCover = song.cover.takeIf { io.github.bagofmayo.ambertune.playback.GlowPlace.SongPages in page.glowing }
                // The same space above the cover, between the parts and under Play (as the album page's header).
                Column(Modifier.fillMaxWidth().pageGlow(glowCover, page.covers, 90.dp, 90.dp).padding(start = 16.dp, end = 16.dp, top = 16.dp, bottom = 12.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        TileCover(song.cover, page.covers, Modifier.size(132.dp)) // (as an album page's picture)
                        Spacer(Modifier.width(16.dp))
                        Column(Modifier.weight(1f)) {
                            Text(song.title, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold,
                                color = if (io.github.bagofmayo.ambertune.playback.TitlePlace.SongPage in LocalAccentTitles.current) colors.primary else colors.onBackground, maxLines = 3, overflow = TextOverflow.Ellipsis)
                            Text(
                                song.artist.ifBlank { stringResource(R.string.unknown_artist) },
                                style = MaterialTheme.typography.bodyLarge,
                                color = if (info.artistName.isNotEmpty()) colors.onSurface else colors.onSurfaceVariant,
                                fontWeight = FontWeight.Medium,
                                maxLines = 2,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.padding(top = 4.dp).then(if (info.artistName.isNotEmpty()) Modifier.clickable(onClick = onArtist) else Modifier),
                            )
                            // The year (the length is under the waveform).
                            val facts = song.year.takeIf { it > 0 }?.toString().orEmpty()
                            if (facts.isNotEmpty()) Text(facts, style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 4.dp))
                            // The album it's from (tap: its page).
                            val album = info.album
                            if (album != null) {
                                Text(
                                    album.title,
                                    style = MaterialTheme.typography.bodyMedium,
                                    color = colors.onSurfaceVariant,
                                    maxLines = 2,
                                    overflow = TextOverflow.Ellipsis,
                                    modifier = Modifier.padding(top = 2.dp).clickable { onAlbum(album) }.testTag("song page album"),
                                )
                            }
                        }
                    }
                    // The waveform, as a position bar (as on the PC): the played part turns gold; tap or drag to jump there.
                    if (progress != null) {
                        val context = androidx.compose.ui.platform.LocalContext.current
                        val levels by androidx.compose.runtime.produceState(io.github.bagofmayo.ambertune.playback.Waveform.cached(song.uri), song.uri) {
                            if (value == null) {
                                value = kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.Default) {
                                    io.github.bagofmayo.ambertune.playback.Waveform.read(song.uri, {
                                        io.github.bagofmayo.ambertune.playback.DecodedSong(context, android.net.Uri.parse(song.uri), sparse = true)
                                    }, disk = java.io.File(context.cacheDir, "waveforms") to "${song.uri}|${song.size}|${song.modified}")
                                }
                            }
                        }
                        WaveformBar(levels, progress, isCurrent, onSeek, Modifier.fillMaxWidth().padding(top = 16.dp), lengthMs = song.durationMs)
                    }
                    Spacer(Modifier.height(12.dp))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Button(onClick = onPlayPause, modifier = Modifier.weight(1f).testTag("song play")) {
                            val pause = isCurrent && isPlaying
                            Icon(painterResource(if (pause) R.drawable.ic_pause else R.drawable.ic_play), null, Modifier.size(20.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(stringResource(if (pause) R.string.pause else R.string.play))
                        }
                        Spacer(Modifier.width(8.dp))
                        IconButton(onClick = { page.menu.setLiked(song, !liked) }, modifier = Modifier.testTag("song like")) {
                            Icon(
                                painterResource(if (liked) R.drawable.ic_favorite else R.drawable.ic_favorite_border),
                                stringResource(if (liked) R.string.remove_from_liked else R.string.like),
                                tint = if (liked) colors.primary else colors.onSurfaceVariant,
                            )
                        }
                    }
                }
            }

            // From the album, with More like it to its right (one row that scrolls sideways). From the album moves with
            // its album; More like it moves with the first of its albums until it reaches the left edge, and stays
            // there while any of them shows.
            val albums = listOfNotNull(info.album) + info.likeIt
            if (albums.isNotEmpty()) {
                item(key = "albums") {
                    val rowState = rememberLazyListState()
                    val density = LocalDensity.current
                    val likeStart = if (info.album != null) 1 else 0
                    Column(Modifier.padding(top = 16.dp)) {
                        Box(Modifier.fillMaxWidth().padding(bottom = 8.dp).clipToBounds()) {
                            val edge = with(density) { 20.dp.roundToPx() }
                            val inset = with(density) { 4.dp.roundToPx() }
                            // Where an album's title starts (null: the album isn't in view).
                            fun start(index: Int): Int? = rowState.layoutInfo.let { row ->
                                row.visibleItemsInfo.firstOrNull { it.index == index }?.let { it.offset - row.viewportStartOffset + inset }
                            }
                            if (info.album != null) {
                                AlbumsTitle(stringResource(R.string.from_the_album), Modifier.offset { IntOffset(start(0) ?: -100_000, 0) })
                            }
                            if (info.likeIt.isNotEmpty()) {
                                AlbumsTitle(stringResource(R.string.more_like_it), Modifier.offset {
                                    val own = start(likeStart)
                                    val past = (rowState.layoutInfo.visibleItemsInfo.firstOrNull()?.index ?: 0) > likeStart
                                    IntOffset(if (own != null) maxOf(edge, own) else if (past) edge else 100_000, 0)
                                })
                            }
                        }
                        LazyRow(
                            state = rowState,
                            contentPadding = PaddingValues(horizontal = 16.dp),
                            horizontalArrangement = Arrangement.spacedBy(12.dp),
                            modifier = Modifier.testTag("song page albums"),
                        ) {
                            items(albums, key = { it.key }) { album ->
                                AlbumTile(
                                    album, page.covers, onClick = { onAlbum(album) }, actions = page.actions,
                                    modifier = Modifier.width(140.dp),
                                    subtitle = if (album === info.album) album.year.takeIf { it > 0 }?.toString() ?: album.artist else album.artist,
                                    liked = album.key in page.albumLikes,
                                )
                            }
                        }
                    }
                }
            }

            if (info.moreBy.isNotEmpty()) {
                item(key = "more by") { SectionTitle(stringResource(R.string.more_songs_by, info.artistName)) }
                val shown = info.moreBy.take(MoreByArtist.SHOWN)
                itemsIndexed(shown, key = { _, s -> "more/" + s.uri }) { i, other ->
                    SongRow(
                        other, page.covers,
                        playing = other.uri == page.playingUri,
                        liked = other.uri in page.likes,
                        onClick = { page.actions.play(info.moreBy, i) }, // the whole list, as on the PC
                        menu = page.menu,
                    )
                }
                if (info.moreBy.size > MoreByArtist.SHOWN) {
                    item(key = "show all") {
                        TextButton(onClick = onArtist, modifier = Modifier.padding(start = 8.dp)) {
                            Text(stringResource(R.string.show_all_songs, info.moreBy.size + 1))
                        }
                    }
                }
            }

            item(key = "details") {
                SectionTitle(stringResource(R.string.details))
                Details(info, page, onAlbum)
                Spacer(Modifier.height(24.dp))
            }
        }
    }
}

// Everything about the song and its file, as the PC's song page ends.
@Composable
private fun Details(info: SongPageInfo, page: PageContext, onAlbum: (AlbumGroup) -> Unit) {
    val song = info.song
    val colors = MaterialTheme.colorScheme
    val facts = buildList<Triple<Int, String, (() -> Unit)?>> {
        if (info.album != null) add(Triple(R.string.detail_album, song.album, { onAlbum(info.album) }))
        if (song.albumArtist.isNotBlank()) add(Triple(R.string.detail_album_artist, song.albumArtist, null))
        if (song.track > 0) {
            val count = info.album?.songs?.size ?: 0
            var text = if (count >= song.track) stringResource(R.string.track_of, song.track, count) else song.track.toString()
            if (song.disc > 1) text += " · " + stringResource(R.string.disc_number, song.disc).lowercase()
            add(Triple(R.string.detail_track, text, null))
        }
        if (song.year > 0) add(Triple(R.string.detail_year, song.year.toString(), null))
        if (song.genre.isNotBlank()) add(Triple(R.string.detail_genre, song.genre.replace(";", ","), null))
        if (song.durationMs > 0) add(Triple(R.string.detail_length, formatLength(song.durationMs), null))
        add(Triple(R.string.detail_liked, page.likes[song.uri]?.let { playedLabel(it) } ?: stringResource(R.string.no), null))
        add(Triple(R.string.detail_plays, if (info.plays.isEmpty()) stringResource(R.string.not_played_yet) else pluralStringResource(R.plurals.times, info.plays.size, info.plays.size), null))
        add(Triple(R.string.detail_time_played, if (info.listenedMs < 1000) stringResource(R.string.none_yet) else formatListened(info.listenedMs), null))
        info.plays.minOfOrNull { it.played }?.let { add(Triple(R.string.detail_first_played, playedLabel(it), null)) }
        info.plays.maxOfOrNull { it.played }?.let { add(Triple(R.string.detail_last_played, playedLabel(it), null)) }
        if (song.added > 0) add(Triple(R.string.detail_added, playedLabel(song.added), null))
        if (song.modified > 0) add(Triple(R.string.detail_file_changed, playedLabel(song.modified), null))
        add(Triple(R.string.detail_file_type, song.path.substringAfterLast('.', "").uppercase(), null))
        if (song.size > 0) add(Triple(R.string.detail_size, if (song.size >= 1024 * 1024) "%.1f MB".format(song.size / (1024.0 * 1024)) else "${maxOf(1, song.size / 1024)} KB", null))
        add(Triple(R.string.detail_file_name, song.path.substringAfterLast('/'), null))
        if ('/' in song.path) add(Triple(R.string.detail_folder, song.path.substringBeforeLast('/'), null))
    }
    Column(Modifier.padding(horizontal = 20.dp).testTag("song details")) {
        for ((label, value, open) in facts) {
            Row(Modifier.fillMaxWidth().padding(vertical = 6.dp)) {
                Text(stringResource(label), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, modifier = Modifier.width(128.dp))
                Text(
                    value,
                    style = MaterialTheme.typography.bodyMedium,
                    color = if (open != null) colors.primary else colors.onSurface,
                    modifier = Modifier.weight(1f).then(if (open != null) Modifier.clickable(onClick = open) else Modifier),
                )
            }
        }
    }
}

/** "From the album" / "More like it", over the song page's sideways row of albums. */
@Composable
private fun AlbumsTitle(text: String, modifier: Modifier) {
    Text(
        text,
        style = MaterialTheme.typography.titleMedium,
        fontWeight = FontWeight.SemiBold,
        color = MaterialTheme.colorScheme.onBackground,
        maxLines = 1,
        softWrap = false,
        modifier = modifier,
    )
}
