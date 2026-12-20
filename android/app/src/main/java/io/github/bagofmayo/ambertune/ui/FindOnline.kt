package io.github.bagofmayo.ambertune.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.CoverImages
import io.github.bagofmayo.ambertune.library.lookup.AlbumInfo
import io.github.bagofmayo.ambertune.library.lookup.AlbumTrack
import io.github.bagofmayo.ambertune.library.lookup.LookupCandidate
import io.github.bagofmayo.ambertune.library.lookup.LookupException
import io.github.bagofmayo.ambertune.library.lookup.LookupFailure
import io.github.bagofmayo.ambertune.library.lookup.LookupMatcher
import io.github.bagofmayo.ambertune.library.lookup.MusicBrainzClient
import io.github.bagofmayo.ambertune.library.lookup.SongToMatch
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.util.Locale

/** The options the user unticked stay unticked while Ambertune runs, as on the PC. */
private val unticked = HashSet<String>()

/** The "Fill in" options, as on the PC: each with the fields it fills. */
private enum class FillOption(val label: Int, val fields: Set<InfoField>) {
    Title(R.string.detail_title, setOf(InfoField.Title)),
    Artist(R.string.smart_artist, setOf(InfoField.Artist)),
    Album(R.string.detail_album, setOf(InfoField.Album)),
    AlbumArtist(R.string.detail_album_artist, setOf(InfoField.AlbumArtist)),
    Numbers(R.string.track_and_disc, setOf(InfoField.Track, InfoField.Disc)),
    Year(R.string.detail_year, setOf(InfoField.Year)),
    Genre(R.string.detail_genre, setOf(InfoField.Genre)),
    Cover(R.string.cover, emptySet()),
}

@Composable
private fun failureText(failure: LookupFailure) = stringResource(
    when (failure) {
        LookupFailure.NoConnection -> R.string.lookup_no_connection
        LookupFailure.NoAnswer -> R.string.lookup_no_answer
        LookupFailure.Busy -> R.string.lookup_busy_failed
        LookupFailure.NotFound -> R.string.lookup_not_found
        LookupFailure.Failed -> R.string.lookup_failed
        LookupFailure.Unreadable -> R.string.lookup_unreadable
    },
)

/** "4:03", or "1:02:03" for an hour or more. */
private fun lengthText(ms: Long): String {
    val seconds = ms / 1000
    return if (seconds >= 3600) String.format(Locale.ROOT, "%d:%02d:%02d", seconds / 3600, seconds / 60 % 60, seconds % 60)
    else String.format(Locale.ROOT, "%d:%02d", seconds / 60, seconds % 60)
}

private fun country(code: String?): String? = when (code) {
    null, "", "XU" -> null
    "XW" -> "Worldwide"
    "XE" -> "Europe"
    else -> Locale("", code).getDisplayCountry(Locale.ENGLISH).ifBlank { code }
}

/**
 * Find online, as on the PC: searches MusicBrainz for the song (or, for several songs, their album), shows the best
 * matches first, and for the chosen one its album, which songs it fits and its cover. "Use this" hands the info back
 * to Edit song info, which saves nothing until Save.
 */
@Composable
fun FindOnlineDialog(
    client: MusicBrainzClient,
    songs: List<SongToMatch>,
    discs: List<Int>,
    search: String,
    artist: String,
    onUse: (LookupChoice) -> Unit,
    onDismiss: () -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val res = LocalContext.current.resources
    val album = songs.size > 1
    val scope = rememberCoroutineScope()
    var query by remember { mutableStateOf(search) }
    var who by remember { mutableStateOf(artist) }
    var status by remember { mutableStateOf<String?>(null) }
    var statusProblem by remember { mutableStateOf(false) }
    var working by remember { mutableStateOf(false) }
    val results = remember { mutableStateListOf<LookupCandidate>() }
    var chosen by remember { mutableStateOf<LookupCandidate?>(null) }
    var found by remember { mutableStateOf<AlbumInfo?>(null) }
    var matches by remember { mutableStateOf<List<AlbumTrack?>?>(null) }
    var details by remember { mutableStateOf<String?>(null) }
    var detailsProblem by remember { mutableStateOf(false) }
    var cover by remember { mutableStateOf<ByteArray?>(null) }
    var coverLoading by remember { mutableStateOf(false) }
    var searchJob by remember { mutableStateOf<Job?>(null) }
    var loadJob by remember { mutableStateOf<Job?>(null) }
    val focus = LocalFocusManager.current

    fun searchNow() {
        focus.clearFocus()
        searchJob?.cancel()
        loadJob?.cancel()
        results.clear()
        chosen = null
        val what = query.trim()
        if (what.isEmpty()) {
            status = res.getString(if (album) R.string.lookup_type_album else R.string.lookup_type_title)
            statusProblem = false
            return
        }
        status = res.getString(R.string.lookup_searching)
        statusProblem = false
        working = true
        client.onBusy = { busy -> if (busy) status = res.getString(R.string.lookup_busy) }
        searchJob = scope.launch {
            try {
                val list = if (album) client.findAlbums(what, who.trim(), songs.size)
                else client.findSongs(what, who.trim(), songs[0].lengthMs.takeIf { it > 0 })
                results.addAll(list)
                status = when (list.size) {
                    0 -> res.getString(R.string.lookup_nothing)
                    1 -> res.getString(R.string.lookup_one)
                    else -> res.getString(R.string.lookup_many, list.size)
                }
                statusProblem = list.isEmpty()
            } catch (e: CancellationException) {
                throw e
            } catch (e: LookupException) {
                status = null
                statusProblem = true
                status = res.getString(
                    when (e.reason) {
                        LookupFailure.NoConnection -> R.string.lookup_no_connection
                        LookupFailure.NoAnswer -> R.string.lookup_no_answer
                        LookupFailure.Busy -> R.string.lookup_busy_failed
                        LookupFailure.NotFound -> R.string.lookup_not_found
                        LookupFailure.Failed -> R.string.lookup_failed
                        LookupFailure.Unreadable -> R.string.lookup_unreadable
                    },
                )
            } finally {
                working = false
            }
        }
    }

    fun load(candidate: LookupCandidate) {
        loadJob?.cancel()
        chosen = candidate
        found = null
        matches = null
        cover = null
        coverLoading = false
        details = res.getString(R.string.lookup_getting_album)
        detailsProblem = false
        loadJob = scope.launch {
            try {
                val info = client.album(candidate.releaseId)
                found = info
                matches = LookupMatcher.matchSongs(songs, info, candidate)
                details = null
                coverLoading = true
                val bytes = client.frontCover(info)
                cover = bytes?.let { withContext(Dispatchers.Default) { CoverImages.prepare(it) } }
                coverLoading = false
            } catch (e: CancellationException) {
                throw e
            } catch (e: LookupException) {
                details = res.getString(
                    when (e.reason) {
                        LookupFailure.NoConnection -> R.string.lookup_no_connection
                        LookupFailure.NoAnswer -> R.string.lookup_no_answer
                        LookupFailure.Busy -> R.string.lookup_busy_failed
                        LookupFailure.NotFound -> R.string.lookup_not_found
                        LookupFailure.Failed -> R.string.lookup_failed
                        LookupFailure.Unreadable -> R.string.lookup_unreadable
                    },
                )
                detailsProblem = true
                coverLoading = false
            }
        }
    }

    LaunchedEffect(Unit) { if (query.isNotBlank()) searchNow() }

    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Surface(Modifier.fillMaxSize().testTag("find online window"), color = colors.background) {
            BackHandler(enabled = chosen != null) { chosen = null }
            Column(Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().imePadding()) {
                Row(Modifier.fillMaxWidth().height(64.dp).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    if (chosen != null) {
                        IconButton(onClick = { chosen = null }) { Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back)) }
                    } else {
                        IconButton(onClick = onDismiss) { Icon(painterResource(R.drawable.ic_close), stringResource(R.string.cancel)) }
                    }
                    Text(
                        if (album) stringResource(R.string.lookup_title_album, songs.size) else stringResource(R.string.lookup_title_song),
                        style = MaterialTheme.typography.titleLarge,
                        modifier = Modifier.weight(1f).padding(start = 4.dp),
                    )
                }
                val current = chosen
                if (current == null) {
                    Column(Modifier.padding(horizontal = 16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(stringResource(if (album) R.string.lookup_intro_album else R.string.lookup_intro_song), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                        OutlinedTextField(
                            query, { query = it }, label = { Text(stringResource(if (album) R.string.detail_album else R.string.detail_title)) },
                            singleLine = true, modifier = Modifier.fillMaxWidth().testTag("lookup query"),
                            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search), keyboardActions = KeyboardActions(onSearch = { searchNow() }),
                        )
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            OutlinedTextField(
                                who, { who = it }, label = { Text(stringResource(R.string.smart_artist)) }, singleLine = true, modifier = Modifier.weight(1f),
                                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search), keyboardActions = KeyboardActions(onSearch = { searchNow() }),
                            )
                            Spacer(Modifier.width(8.dp))
                            Button(onClick = { searchNow() }, modifier = Modifier.testTag("lookup search")) { Text(stringResource(R.string.search)) }
                        }
                        val total = songs.sumOf { it.lengthMs }
                        if (songs.all { it.lengthMs > 0 }) {
                            Text(
                                if (album) stringResource(R.string.lookup_your_songs, songs.size, lengthText(total)) else stringResource(R.string.lookup_your_song, lengthText(total)),
                                style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant,
                            )
                        }
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            if (working) {
                                CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                                Spacer(Modifier.width(8.dp))
                            }
                            status?.let { Text(it, style = MaterialTheme.typography.bodyMedium, color = if (statusProblem) colors.error else colors.onSurfaceVariant, modifier = Modifier.testTag("lookup status")) }
                        }
                    }
                    LazyColumn(Modifier.weight(1f).padding(top = 4.dp).testTag("lookup results")) {
                        items(results) { candidate -> ResultRow(candidate, album) { load(candidate) } }
                    }
                    Text(
                        stringResource(R.string.lookup_credit),
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.onSurfaceVariant,
                        modifier = Modifier.padding(16.dp),
                    )
                } else {
                    AlbumDetails(
                        candidate = current, album = album, songs = songs, found = found, matches = matches, details = details, detailsProblem = detailsProblem,
                        cover = cover, coverLoading = coverLoading,
                        onUse = { options ->
                            val info = found ?: return@AlbumDetails
                            val matched = matches ?: return@AlbumDetails
                            val single = LookupMatcher.isSingle(current.kind)
                            val proposals = songs.indices.map { i ->
                                matched[i]?.let { track -> LookupMatcher.propose(info, track, discs[i]).let { if (single) it.asSingle() else it } }
                            }
                            val fields = options.filter { it != FillOption.Cover }.flatMap { it.fields }.toSet()
                            onUse(LookupChoice(proposals, fields, if (FillOption.Cover in options) cover else null))
                        },
                    )
                }
            }
        }
    }
}

@Composable
private fun ResultRow(candidate: LookupCandidate, album: Boolean, onClick: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    val kind = candidate.kind
    val kindTitle = kind ?: stringResource(R.string.lookup_release)
    val line1 = if (album) "$kindTitle  ${candidate.album}" else candidate.title // every song result is a song: no label
    val parts = ArrayList<String>()
    if (!album) parts += stringResource(R.string.lookup_on_the, kindWord(kind), candidate.album)
    if (candidate.year > 0) parts += stringResource(R.string.lookup_released, candidate.year)
    if (album) {
        country(candidate.country)?.let { parts += stringResource(R.string.lookup_country, it) }
        candidate.format?.let { parts += stringResource(R.string.lookup_format, it) }
        if (candidate.trackCount > 0) parts += stringResource(R.string.lookup_tracks, candidate.trackCount.toString())
    } else {
        candidate.lengthMs?.let { parts += stringResource(R.string.lookup_length, lengthText(it)) }
    }
    candidate.status?.takeIf { it != "Official" }?.let { parts += stringResource(R.string.lookup_status, it) }
    Column(Modifier.fillMaxWidth().clickable(onClick = onClick).padding(horizontal = 16.dp, vertical = 10.dp)) {
        Text(line1, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium, color = colors.onSurface)
        Text(stringResource(R.string.lookup_by, candidate.artist), style = MaterialTheme.typography.bodyMedium, color = colors.onSurface)
        Text(parts.joinToString("  ·  "), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
    }
    HorizontalDivider(color = colors.outlineVariant)
}

@Composable
private fun kindWord(kind: String?): String = when {
    kind.isNullOrBlank() -> stringResource(R.string.lookup_release_word)
    kind == "EP" -> "EP"
    else -> kind.lowercase(Locale.ROOT)
}

@Composable
private fun AlbumDetails(
    candidate: LookupCandidate,
    album: Boolean,
    songs: List<SongToMatch>,
    found: AlbumInfo?,
    matches: List<AlbumTrack?>?,
    details: String?,
    detailsProblem: Boolean,
    cover: ByteArray?,
    coverLoading: Boolean,
    onUse: (Set<FillOption>) -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val ticked = remember { mutableStateListOf<FillOption>().apply { addAll(FillOption.entries.filter { it.name !in unticked }) } }
    LazyColumn(Modifier.fillMaxSize().padding(horizontal = 16.dp).testTag("lookup album")) {
        item {
            Row(verticalAlignment = Alignment.Top) {
                Box(Modifier.size(96.dp).clip(RoundedCornerShape(8.dp)), contentAlignment = Alignment.Center) {
                    val image = remember(cover) { cover?.let { android.graphics.BitmapFactory.decodeByteArray(it, 0, it.size)?.asImageBitmap() } }
                    when {
                        image != null -> Image(image, stringResource(R.string.cover), contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
                        coverLoading -> CircularProgressIndicator(Modifier.size(24.dp), strokeWidth = 2.dp)
                        found != null -> Text(stringResource(R.string.lookup_no_cover), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                    }
                }
                Spacer(Modifier.width(12.dp))
                Column(Modifier.weight(1f)) {
                    Text((candidate.kind ?: stringResource(R.string.lookup_release)), style = MaterialTheme.typography.labelMedium, color = colors.onSurfaceVariant)
                    Text(found?.title ?: candidate.album, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
                    Text(stringResource(R.string.lookup_by, found?.albumArtist ?: candidate.artist), style = MaterialTheme.typography.bodyMedium)
                    if (details != null) {
                        Text(details, style = MaterialTheme.typography.bodySmall, color = if (detailsProblem) colors.error else colors.onSurfaceVariant)
                    } else if (found != null) {
                        val parts = ArrayList<String>()
                        if (found.year > 0) {
                            parts += stringResource(R.string.lookup_released, found.year)
                            if (found.releaseYear > found.year) parts += stringResource(R.string.lookup_this_edition, found.releaseYear)
                        }
                        found.genre?.let { parts += stringResource(R.string.lookup_genre, it) }
                        parts += stringResource(
                            R.string.lookup_tracks,
                            if (found.discCount > 1) stringResource(R.string.lookup_tracks_on_discs, found.tracks.size, found.discCount) else found.tracks.size.toString(),
                        )
                        if (found.tracks.isNotEmpty() && found.tracks.all { it.lengthMs != null }) parts += stringResource(R.string.lookup_total_length, lengthText(found.tracks.sumOf { it.lengthMs!! }))
                        Text(parts.joinToString("  ·  "), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                    }
                }
            }
        }
        if (found != null && matches != null) {
            item {
                Spacer(Modifier.height(12.dp))
                Text(matchText(candidate, album, songs, found, matches), style = MaterialTheme.typography.bodyMedium, modifier = Modifier.testTag("lookup match"))
            }
            if (album) {
                items(songs.indices.toList()) { i ->
                    val song = songs[i]
                    val track = matches[i]
                    val yours = song.title.ifEmpty { song.fileName } + if (song.lengthMs > 0) " (${lengthText(song.lengthMs)})" else ""
                    Text(
                        if (track != null) stringResource(R.string.lookup_song_to_track, yours, place(found, track), track.title + (track.lengthMs?.let { " (${lengthText(it)})" } ?: ""))
                        else stringResource(R.string.lookup_song_no_match, yours),
                        style = MaterialTheme.typography.bodySmall,
                        color = if (track == null) colors.onSurfaceVariant else colors.onSurface,
                        modifier = Modifier.padding(top = 4.dp),
                    )
                }
            }
            item {
                Spacer(Modifier.height(12.dp))
                Text(stringResource(R.string.lookup_fill_in), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold, color = colors.primary)
                for (option in FillOption.entries) {
                    val available = when (option) {
                        FillOption.Year -> found.year > 0
                        FillOption.Genre -> found.genre != null || found.tracks.any { it.genre != null }
                        FillOption.Cover -> cover != null
                        else -> true
                    }
                    val checked = available && option in ticked
                    Row(
                        Modifier.fillMaxWidth().toggleable(checked, enabled = available, role = Role.Checkbox) {
                            if (it) {
                                ticked += option
                                unticked -= option.name
                            } else {
                                ticked -= option
                                unticked += option.name
                            }
                        },
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Checkbox(checked, null, enabled = available)
                        Text(stringResource(option.label), style = MaterialTheme.typography.bodyLarge, color = if (available) colors.onSurface else colors.onSurfaceVariant)
                    }
                }
                Button(
                    onClick = { onUse(ticked.filter { option -> option != FillOption.Cover || cover != null }.toSet()) },
                    enabled = matches.any { it != null },
                    modifier = Modifier.fillMaxWidth().padding(vertical = 12.dp).testTag("lookup use"),
                ) { Text(stringResource(R.string.use_this)) }
            }
        }
    }
}

private fun place(album: AlbumInfo, track: AlbumTrack) = if (album.discCount > 1) "${track.disc}-${track.number}" else "${track.number}"

@Composable
private fun matchText(candidate: LookupCandidate, album: Boolean, songs: List<SongToMatch>, found: AlbumInfo, matches: List<AlbumTrack?>): String {
    if (album) {
        val matched = matches.count { it != null }
        return when (matched) {
            songs.size -> stringResource(R.string.lookup_all_on_it, songs.size)
            0 -> stringResource(R.string.lookup_none_on_it)
            else -> stringResource(R.string.lookup_some_on_it, matched, songs.size)
        }
    }
    val track = matches[0] ?: return stringResource(R.string.lookup_not_on_it, kindWord(candidate.kind))
    val length = track.lengthMs?.let { " (${lengthText(it)})" }.orEmpty()
    return when {
        LookupMatcher.isSingle(candidate.kind) -> stringResource(R.string.lookup_on_single, if (found.tracks.size == 1) stringResource(R.string.lookup_only_track) else stringResource(R.string.lookup_track_of, track.number, found.tracks.size), track.title, track.artist, length)
        found.tracks.size == 1 -> stringResource(R.string.lookup_only_track_on, kindWord(candidate.kind), track.title, track.artist, length)
        else -> stringResource(
            R.string.lookup_track_on,
            track.number, found.tracks.count { it.disc == track.disc },
            if (found.discCount > 1) stringResource(R.string.lookup_on_disc, track.disc) else "",
            kindWord(candidate.kind), track.title, track.artist, length,
        )
    }
}
