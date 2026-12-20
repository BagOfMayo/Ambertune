package io.github.bagofmayo.ambertune.ui

import androidx.compose.animation.core.animateFloatAsState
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
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.FileNamePattern
import io.github.bagofmayo.ambertune.library.LibraryViewModel
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.lookup.MusicBrainzClient
import io.github.bagofmayo.ambertune.library.lookup.SongToMatch
import io.github.bagofmayo.ambertune.library.tags.FileTags
import io.github.bagofmayo.ambertune.library.tags.SongFiles
import io.github.bagofmayo.ambertune.library.tags.SongLyrics

private fun Song.fileName() = path.substringAfterLast('/')

/** What the library knows about a song, as tags (when its file can't be read). */
/** These tags, with each empty field taken from [known]. */
internal fun FileTags.orFrom(known: FileTags) = copy(
    title = title?.takeIf { it.isNotBlank() } ?: known.title,
    artist = artist?.takeIf { it.isNotBlank() } ?: known.artist,
    album = album?.takeIf { it.isNotBlank() } ?: known.album,
    albumArtist = albumArtist?.takeIf { it.isNotBlank() } ?: known.albumArtist,
    track = track.takeIf { it > 0 } ?: known.track,
    disc = disc.takeIf { it > 0 } ?: known.disc,
    year = year.takeIf { it > 0 } ?: known.year,
    genre = genre?.takeIf { it.isNotBlank() } ?: known.genre,
)

private fun Song.asTags() = FileTags(
    title, artist.takeUnless { it == Song.UNKNOWN_ARTIST }, album.takeUnless { it == Song.UNKNOWN_ALBUM }, albumArtist.ifBlank { null },
    track, disc, year, genre.ifBlank { null }, rating,
)

/**
 * Edit song info with what it needs: reads the files' tags, opens Find online when asked, and saves through the
 * library (which also renames the file for Save and rename file).
 */
@Composable
fun SongInfoHost(
    songs: List<Song>,
    library: LibraryViewModel,
    client: MusicBrainzClient,
    onSaved: (LibraryViewModel.SongEditResult) -> Unit,
    onDismiss: () -> Unit,
    lyricsOpen: Boolean = false,
) {
    var tags by remember(songs) { mutableStateOf<List<FileTags>?>(null) }
    // The file's own tags; a field the file doesn't give (or that Ambertune's reader can't find in it) shows what the
    // library has, which Android's reader found: the editor never opens empty for a song that has a title.
    LaunchedEffect(songs) { tags = songs.map { song -> library.fileTags(song)?.orFrom(song.asTags()) ?: song.asTags() } }
    var finding by remember { mutableStateOf<Map<InfoField, String>?>(null) }
    var lookup by remember { mutableStateOf<LookupChoice?>(null) }
    val pattern = library.renamePattern.value
    SongInfoEditor(
        songs = songs,
        tags = tags,
        writable = songs.all { SongFiles.canWrite(it.fileName()) },
        renamed = { FileNamePattern.apply(pattern, it)?.let { name -> name + "." + songs[0].fileName().substringAfterLast('.', "") } },
        onFindOnline = { finding = it },
        lookup = lookup,
        onLookupUsed = { lookup = null },
        onSave = { changes, rename, cover ->
            library.editSongs(songs.zip(changes.map { it.takeIf { c -> c.hasFieldChanges } }), rename, cover, onSaved)
            onDismiss()
        },
        onDismiss = onDismiss,
        lyricsOpen = lyricsOpen,
    )
    finding?.let { typed ->
        val loaded = tags ?: return@let
        val single = songs.size == 1
        FindOnlineDialog(
            client = client,
            songs = songs.mapIndexed { i, song ->
                SongToMatch(
                    if (single) typed[InfoField.Title] ?: loaded[i].title.orEmpty() else loaded[i].title.orEmpty(),
                    loaded[i].artist, loaded[i].track, loaded[i].disc, song.durationMs, song.fileName(),
                )
            },
            discs = loaded.map { it.disc },
            search = if (single) typed[InfoField.Title] ?: loaded[0].title.orEmpty()
            else typed[InfoField.Album] ?: loaded.firstNotNullOfOrNull { it.album }.orEmpty(),
            artist = (if (single) typed[InfoField.Artist] else typed[InfoField.AlbumArtist] ?: typed[InfoField.Artist])
                ?: loaded.firstNotNullOfOrNull { it.albumArtist ?: it.artist }.orEmpty(),
            onUse = {
                lookup = it
                finding = null
            },
            onDismiss = { finding = null },
        )
    }
}

/** Stars from 0 to 5 in a row; tapping the star that's already the last lit one takes them all away (as on the PC). */
@Composable
fun StarRow(stars: Int, onRate: (Int) -> Unit, modifier: Modifier = Modifier, size: Int = 28) {
    val colors = MaterialTheme.colorScheme
    Row(modifier.testTag("stars"), horizontalArrangement = Arrangement.spacedBy(2.dp)) {
        for (n in 1..5) {
            val lit = n <= stars
            Icon(
                painterResource(if (lit) R.drawable.ic_star else R.drawable.ic_star_border),
                null,
                tint = if (lit) colors.primary else colors.onSurfaceVariant,
                modifier = Modifier
                    .size(size.dp)
                    .clip(RoundedCornerShape(50))
                    .clickable { onRate(if (n == stars) 0 else n) }
                    .padding(2.dp)
                    .semantics { contentDescription = "star $n" },
            )
        }
    }
}

/**
 * The lyrics page, as on the PC: time-stamped lyrics follow the song (the line being sung lit and kept in view; tap a
 * line to go there), others show as they are. Says where they come from, and offers Add lyrics / Edit lyrics.
 */
@Composable
fun LyricsPage(
    song: Song,
    library: LibraryViewModel,
    positionMs: Long,
    onSeek: (Long) -> Unit,
    onEdit: () -> Unit,
    onBack: () -> Unit,
    /** Changes when the song's files change, so the lyrics are read again. */
    version: Any? = null,
) {
    val colors = MaterialTheme.colorScheme
    var loaded by remember(song.uri, version) { mutableStateOf(false) }
    var lyrics by remember(song.uri, version) { mutableStateOf<SongLyrics?>(null) }
    LaunchedEffect(song.uri, version) {
        lyrics = library.lyrics(song)
        loaded = true
    }
    Surface(Modifier.fillMaxSize().testTag("lyrics page"), color = colors.background) {
        Column(Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding()) {
            Row(Modifier.fillMaxWidth().height(64.dp).padding(start = 4.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = onBack) { Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back)) }
                Column(Modifier.weight(1f).padding(start = 4.dp)) {
                    Text(stringResource(R.string.lyrics), style = MaterialTheme.typography.titleLarge)
                    Text("${song.title} · ${song.artist}", style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, maxLines = 1)
                }
                if (lyrics != null) IconButton(onClick = onEdit, modifier = Modifier.testTag("edit lyrics")) { Icon(painterResource(R.drawable.ic_edit), stringResource(R.string.edit_lyrics)) }
            }
            val current = lyrics
            when {
                !loaded -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
                current == null -> Column(
                    Modifier.fillMaxSize().padding(32.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.Center,
                ) {
                    Text(stringResource(R.string.no_lyrics), style = MaterialTheme.typography.titleMedium, textAlign = TextAlign.Center)
                    Spacer(Modifier.height(16.dp))
                    Button(onClick = onEdit, modifier = Modifier.testTag("add lyrics")) { Text(stringResource(R.string.add_lyrics)) }
                }
                else -> {
                    val now = if (current.isSynced) current.lineAt(positionMs) else -1
                    val list = rememberLazyListState()
                    LaunchedEffect(now) { if (now >= 0) list.animateScrollToItem(maxOf(0, now - 3)) }
                    LazyColumn(
                        Modifier.weight(1f).fillMaxWidth(),
                        state = list,
                        contentPadding = PaddingValues(horizontal = 24.dp, vertical = 16.dp),
                        verticalArrangement = Arrangement.spacedBy(if (current.isSynced) 10.dp else 2.dp),
                    ) {
                        itemsIndexed(current.lines) { i, line ->
                            val lit = i == now
                            val alpha by animateFloatAsState(if (!current.isSynced || lit) 1f else 0.55f, label = "line")
                            Text(
                                line.text.ifEmpty { " " },
                                style = if (current.isSynced) MaterialTheme.typography.titleLarge else MaterialTheme.typography.bodyLarge,
                                fontWeight = if (lit) FontWeight.Bold else FontWeight.Normal,
                                color = if (lit) colors.primary else colors.onBackground,
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .graphicsLayer { this.alpha = alpha }
                                    .then(if (line.timeMs != null) Modifier.clip(RoundedCornerShape(8.dp)).clickable { onSeek(line.timeMs) } else Modifier),
                            )
                        }
                    }
                    Text(
                        when {
                            current.lrcFile != null && current.isSynced -> stringResource(R.string.lyrics_from_lrc_synced, current.lrcFile.substringAfterLast('/'))
                            current.lrcFile != null -> stringResource(R.string.lyrics_from_lrc, current.lrcFile.substringAfterLast('/'))
                            current.isSynced -> stringResource(R.string.lyrics_follow)
                            else -> stringResource(R.string.lyrics_from_file)
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.onSurfaceVariant,
                        modifier = Modifier.padding(horizontal = 24.dp, vertical = 12.dp).testTag("lyrics source"),
                    )
                }
            }
        }
    }
}
