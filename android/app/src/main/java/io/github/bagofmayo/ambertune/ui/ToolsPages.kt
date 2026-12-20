package io.github.bagofmayo.ambertune.ui

import android.text.format.Formatter
import androidx.compose.foundation.BorderStroke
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
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.PrimaryTabRow
import androidx.compose.material3.Surface
import androidx.compose.material3.Tab
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.CaseField
import io.github.bagofmayo.ambertune.library.CaseFix
import io.github.bagofmayo.ambertune.library.CaseReason
import io.github.bagofmayo.ambertune.library.Capitalization
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.DuplicateFinder
import io.github.bagofmayo.ambertune.library.DuplicateGroup
import io.github.bagofmayo.ambertune.library.DuplicateKind
import io.github.bagofmayo.ambertune.library.FileOrganizer
import io.github.bagofmayo.ambertune.library.LibraryIndex
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.formatLength
import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Date
import java.util.Locale

// ---------------------------------------------------------------- Hidden songs

/** A hidden song: its file (null while it's away from the music folder) and when it was hidden. */
data class HiddenRow(val uri: String, val song: Song?, val hidden: Long)

private val dayMonth = SimpleDateFormat("d MMM", Locale.getDefault())

@Composable
private fun hiddenWhen(time: Long): String {
    val day = Calendar.getInstance().apply { timeInMillis = time; set(Calendar.HOUR_OF_DAY, 0); set(Calendar.MINUTE, 0); set(Calendar.SECOND, 0); set(Calendar.MILLISECOND, 0) }
    val today = Calendar.getInstance().apply { set(Calendar.HOUR_OF_DAY, 0); set(Calendar.MINUTE, 0); set(Calendar.SECOND, 0); set(Calendar.MILLISECOND, 0) }
    val days = ((today.timeInMillis - day.timeInMillis) / 86_400_000L).toInt()
    return when (days) {
        0 -> stringResource(R.string.hidden_today)
        1 -> stringResource(R.string.hidden_yesterday)
        else -> stringResource(R.string.hidden_on, dayMonth.format(Date(time)))
    }
}

/**
 * Hidden songs, as on the PC: the songs left out of everything, the latest hidden first, each with Unhide; Unhide all
 * at the top.
 */
@Composable
fun HiddenSongsPage(rows: List<HiddenRow>, covers: CoverStore?, onUnhide: (List<String>) -> Unit, onBack: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    PageScaffold(
        stringResource(R.string.hidden_songs), onBack, Modifier.testTag("hidden songs"),
        menu = { if (rows.isNotEmpty()) TextButton(onClick = { onUnhide(rows.map { it.uri }) }) { Text(stringResource(R.string.unhide_all)) } },
    ) {
        if (rows.isEmpty()) {
            EmptyNote(R.drawable.ic_visibility_off, stringResource(R.string.no_hidden_songs), stringResource(R.string.no_hidden_songs_text))
            return@PageScaffold
        }
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 24.dp)) {
            item {
                Text(stringResource(R.string.hidden_songs_text), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, modifier = Modifier.padding(16.dp, 4.dp, 16.dp, 12.dp))
            }
            items(rows.sortedByDescending { it.hidden }, key = { it.uri }) { row ->
                Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    TileCover(row.song?.cover.orEmpty(), covers, Modifier.size(48.dp), RoundedCornerShape(6.dp))
                    Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                        Text(row.song?.title ?: android.net.Uri.decode(row.uri).substringAfterLast('/').substringBeforeLast('.'), style = MaterialTheme.typography.bodyLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(
                            row.song?.let { "${it.artist} · ${it.album}" } ?: stringResource(R.string.hidden_file_away),
                            style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis,
                        )
                        Text(hiddenWhen(row.hidden), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                    }
                    OutlinedButton(onClick = { onUnhide(listOf(row.uri)) }) { Text(stringResource(R.string.unhide)) }
                }
            }
        }
    }
}

@Composable
private fun EmptyNote(icon: Int, title: String, text: String, action: (@Composable () -> Unit)? = null) {
    Column(Modifier.fillMaxSize().padding(32.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
        Icon(painterResource(icon), null, Modifier.size(48.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        Spacer(Modifier.height(12.dp))
        Text(title, style = MaterialTheme.typography.titleMedium, textAlign = TextAlign.Center)
        Spacer(Modifier.height(6.dp))
        Text(text, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant, textAlign = TextAlign.Center)
        if (action != null) {
            Spacer(Modifier.height(16.dp))
            action()
        }
    }
}

// ---------------------------------------------------------------- Find duplicates

/** What Find duplicates needs from the rest of the app. */
interface DuplicateActions {
    suspend fun find(): List<DuplicateGroup>
    fun play(song: Song)
    fun keepAll(group: DuplicateGroup)
    fun showKeptAgain()

    /** Removes the copies (copy → the one kept): Android's trash where the phone has it, else deleted, after asking. */
    fun remove(removals: List<Pair<Song, Song>>)
}

/**
 * Find duplicates, as on the PC: identical copies (the same sound) first, then likely ones (same title and artist,
 * about the same length). Tick the copies to keep; Keep selected removes the others, whose likes, playlist places
 * and plays move to a kept copy. Keep all stops offering the group.
 */
@Composable
fun DuplicatesPage(
    actions: DuplicateActions,
    /** Changes when the songs, likes or kept groups change, so it looks again. */
    version: Any,
    keptCount: Int,
    likes: Map<String, Long>,
    playlistCounts: Map<String, Int>,
    /** Android's trash is there (Android 11 and later); else removed copies are deleted for good. */
    hasTrash: Boolean,
    onBack: () -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    var groups by remember { mutableStateOf<List<DuplicateGroup>?>(null) }
    var search by remember { mutableStateOf(0) }
    LaunchedEffect(version, search) { groups = actions.find() }
    // The copies ticked to keep, by group: the suggested one at first.
    val keep = remember { mutableStateMapOf<String, Set<String>>() }
    var asking by remember { mutableStateOf<List<Pair<Song, Song>>?>(null) }
    PageScaffold(stringResource(R.string.find_duplicates), onBack, Modifier.testTag("duplicates")) {
        val list = groups
        when {
            list == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
            list.isEmpty() -> EmptyNote(
                R.drawable.ic_content_copy,
                stringResource(R.string.no_duplicates),
                stringResource(if (keptCount > 0) R.string.no_duplicates_kept_text else R.string.no_duplicates_text),
            ) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = { search++ }) { Text(stringResource(R.string.search_again)) }
                    if (keptCount > 0) OutlinedButton(onClick = actions::showKeptAgain) { Text(pluralStringResource(R.plurals.show_kept_groups, keptCount, keptCount)) }
                }
            }
            else -> LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                item {
                    Text(stringResource(if (hasTrash) R.string.duplicates_text else R.string.duplicates_text_no_trash), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                    val identical = list.filter { it.kind == DuplicateKind.Identical }
                    if (identical.isNotEmpty()) {
                        Button(
                            onClick = {
                                asking = identical.flatMap { g ->
                                    val kept = keep[g.signature] ?: setOf(g.suggested.uri)
                                    val stays = g.copies.first { it.uri in kept }
                                    g.copies.filter { it.uri !in kept }.map { it to stays }
                                }
                            },
                            modifier = Modifier.padding(top = 8.dp),
                        ) { Text(stringResource(R.string.remove_identical_copies)) }
                    }
                }
                items(list, key = { it.signature }) { group ->
                    val kept = keep[group.signature] ?: setOf(group.suggested.uri)
                    GroupCard(group, kept, likes, playlistCounts, onToggle = { uri ->
                        val now = if (uri in kept) kept - uri else kept + uri
                        if (now.isNotEmpty()) keep[group.signature] = now
                    }, onPlay = actions::play, onKeepSelected = {
                        val stays = group.copies.first { it.uri in kept }
                        asking = group.copies.filter { it.uri !in kept }.map { it to stays }
                    }, onKeepAll = { actions.keepAll(group) })
                }
                if (keptCount > 0) item {
                    TextButton(onClick = actions::showKeptAgain) { Text(pluralStringResource(R.plurals.show_kept_groups, keptCount, keptCount)) }
                }
            }
        }
    }
    asking?.let { removals ->
        if (removals.isEmpty()) {
            asking = null
            return@let
        }
        val n = removals.size
        AlertDialog(
            onDismissRequest = { asking = null },
            title = { Text(if (hasTrash) pluralStringResource(R.plurals.trash_copies_title, n, n) else pluralStringResource(R.plurals.delete_copies_title, n, n)) },
            text = {
                Column {
                    Text(stringResource(R.string.keeping), fontWeight = FontWeight.SemiBold)
                    for (song in removals.map { it.second }.distinct()) Text(song.path, style = MaterialTheme.typography.bodySmall)
                    Spacer(Modifier.height(8.dp))
                    Text(stringResource(if (hasTrash) R.string.moving_to_trash else R.string.deleting), fontWeight = FontWeight.SemiBold)
                    for ((song, _) in removals) Text(song.path, style = MaterialTheme.typography.bodySmall)
                    Spacer(Modifier.height(8.dp))
                    Text(stringResource(if (hasTrash) R.string.copies_trash_note else R.string.copies_delete_note))
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    asking = null
                    actions.remove(removals)
                }) { Text(stringResource(if (hasTrash) R.string.move_to_trash else R.string.delete)) }
            },
            dismissButton = { TextButton(onClick = { asking = null }) { Text(stringResource(R.string.cancel)) } },
        )
    }
}

@Composable
private fun GroupCard(
    group: DuplicateGroup,
    kept: Set<String>,
    likes: Map<String, Long>,
    playlistCounts: Map<String, Int>,
    onToggle: (String) -> Unit,
    onPlay: (Song) -> Unit,
    onKeepSelected: () -> Unit,
    onKeepAll: () -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val context = LocalContext.current
    Surface(color = colors.surfaceContainer, shape = RoundedCornerShape(16.dp), modifier = Modifier.fillMaxWidth().testTag("duplicate group")) {
        Column(Modifier.padding(12.dp)) {
            Text("${group.suggested.title} — ${group.suggested.artist}", style = MaterialTheme.typography.titleMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text(
                stringResource(if (group.kind == DuplicateKind.Identical) R.string.duplicates_identical else R.string.duplicates_likely),
                style = MaterialTheme.typography.bodySmall, color = colors.primary,
            )
            for (copy in group.copies) {
                val checked = copy.uri in kept
                Row(
                    Modifier.fillMaxWidth().padding(top = 8.dp).toggleable(checked, role = Role.Checkbox) { onToggle(copy.uri) },
                    verticalAlignment = Alignment.Top,
                ) {
                    Checkbox(checked, null, Modifier.padding(top = 2.dp))
                    Column(Modifier.weight(1f).padding(start = 8.dp)) {
                        Text(copy.path, style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium)
                        val bitrate = group.soundBitrate(copy)
                        Text(
                            listOfNotNull(
                                DuplicateFinder.formatOf(copy),
                                if (DuplicateFinder.isLossless(copy)) stringResource(R.string.lossless) else if (bitrate > 0) stringResource(R.string.about_kbps, bitrate) else null,
                                formatLength(copy.durationMs),
                                Formatter.formatShortFileSize(context, copy.size),
                            ).joinToString(" · "),
                            style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant,
                        )
                        val info = listOfNotNull(
                            copy.album.takeUnless { it == Song.UNKNOWN_ALBUM || it.isBlank() },
                            copy.year.takeIf { it > 0 }?.toString(),
                            copy.genre.takeIf { it.isNotBlank() },
                            if (copy.cover.isNotEmpty()) stringResource(R.string.has_cover) else stringResource(R.string.no_cover_word),
                        )
                        Text(info.joinToString(" · "), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                        val notes = listOfNotNull(
                            if (copy.uri in likes) stringResource(R.string.liked_word) else null,
                            playlistCounts[copy.uri]?.takeIf { it > 0 }?.let { pluralStringResource(R.plurals.in_playlists, it, it) },
                            if (group.kind == DuplicateKind.Likely && group.soundsIdenticalToAnother(copy)) stringResource(R.string.sounds_identical) else null,
                            if (copy === group.suggested) stringResource(R.string.suggested) else null,
                        )
                        if (notes.isNotEmpty()) Text(notes.joinToString(" · "), style = MaterialTheme.typography.bodySmall, color = colors.primary)
                    }
                    TextButton(onClick = { onPlay(copy) }) { Text(stringResource(R.string.play)) }
                }
            }
            Row(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = onKeepSelected, enabled = kept.size < group.copies.size) { Text(stringResource(R.string.keep_selected)) }
                OutlinedButton(onClick = onKeepAll) { Text(stringResource(R.string.keep_all)) }
            }
        }
    }
}

// ---------------------------------------------------------------- Tidy up

/** What Tidy up needs from the rest of the app. */
interface TidyActions {
    /** [flatten]: every song out of its folders, right into the music folder (the way back). */
    suspend fun planMoves(flatten: Boolean): List<FileOrganizer.Move>
    fun fix(fixes: List<CaseFix>)
    fun choosePicture(songs: List<Song>)
    fun findOnline(songs: List<Song>)
    fun openAlbum(key: String)
    fun openSong(song: Song)
    fun move(moves: List<FileOrganizer.Move>)
}

enum class TidySection { Capitalisation, Covers, Organise }

/**
 * Tidy up, as on the PC: song info in capitals or small letters (tick, edit, then fix, with undo); albums and songs
 * without a cover (choose a picture or find one online); and moving the files into Artist/Album folders (with undo).
 */
@Composable
fun TidyUpPage(
    songs: List<Song>,
    index: LibraryIndex,
    covers: CoverStore?,
    folderName: String,
    actions: TidyActions,
    /** Changes when songs change, so the plans are made again. */
    version: Any,
    onBack: () -> Unit,
) {
    var section by rememberSaveable { mutableStateOf(TidySection.Capitalisation) }
    val fixes = remember(songs) { Capitalization.find(songs) }
    PageScaffold(stringResource(R.string.tidy_up), onBack, Modifier.testTag("tidy up")) {
        PrimaryTabRow(selectedTabIndex = section.ordinal) {
            for (s in TidySection.entries) {
                Tab(
                    selected = section == s,
                    onClick = { section = s },
                    text = {
                        Text(
                            stringResource(
                                when (s) {
                                    TidySection.Capitalisation -> R.string.capitalisation
                                    TidySection.Covers -> R.string.missing_covers
                                    TidySection.Organise -> R.string.organise_files
                                },
                            ),
                            maxLines = 1, overflow = TextOverflow.Ellipsis,
                        )
                    },
                )
            }
        }
        when (section) {
            TidySection.Capitalisation -> CapitalisationPart(fixes, actions)
            TidySection.Covers -> CoversPart(index, covers, actions)
            TidySection.Organise -> OrganisePart(songs.size, folderName, fixes.isNotEmpty(), actions, version) { section = TidySection.Capitalisation }
        }
    }
}

@Composable
private fun CapitalisationPart(fixes: List<CaseFix>, actions: TidyActions) {
    val colors = MaterialTheme.colorScheme
    // Ticks and typed text, by (field, from): kept while the page is open, as on the PC.
    val unticked = remember { mutableStateListOf<Pair<CaseField, String>>() }
    val typed = remember { mutableStateMapOf<Pair<CaseField, String>, String>() }
    var asking by remember { mutableStateOf(false) }
    if (fixes.isEmpty()) {
        EmptyNote(R.drawable.ic_check, stringResource(R.string.nothing_to_fix), stringResource(R.string.nothing_to_fix_text))
        return
    }
    fun toOf(fix: CaseFix) = typed[fix.field to fix.from] ?: fix.to
    fun canFix(fix: CaseFix) = Capitalization.spaced(toOf(fix)).let { it.isNotEmpty() && it != fix.from }
    val chosen = fixes.filter { (it.field to it.from) !in unticked && canFix(it) }
    Column(Modifier.fillMaxSize()) {
        LazyColumn(Modifier.weight(1f), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            item {
                Text(stringResource(R.string.capitalisation_text), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                val songCount = fixes.flatMap { it.songs }.distinctBy { it.uri }.size
                Text(
                    pluralStringResource(R.plurals.fix_count, fixes.size, fixes.size) + " · " + pluralStringResource(R.plurals.for_songs, songCount, songCount) +
                        " · " + stringResource(R.string.ticked_count, chosen.size),
                    style = MaterialTheme.typography.bodySmall, color = colors.primary, modifier = Modifier.padding(top = 8.dp),
                )
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TextButton(onClick = { unticked.clear() }) { Text(stringResource(R.string.tick_all)) }
                    TextButton(onClick = { unticked.clear(); unticked.addAll(fixes.map { it.field to it.from }) }) { Text(stringResource(R.string.untick_all)) }
                }
            }
            items(fixes, key = { "${it.field}\u0000${it.from}" }) { fix ->
                val key = fix.field to fix.from
                val ticked = key !in unticked
                Surface(color = colors.surfaceContainer, shape = RoundedCornerShape(12.dp), modifier = Modifier.fillMaxWidth()) {
                    Row(Modifier.padding(8.dp), verticalAlignment = Alignment.Top) {
                        Checkbox(ticked, { if (it) unticked.remove(key) else unticked.add(key) })
                        Column(Modifier.weight(1f)) {
                            Text(
                                stringResource(
                                    when (fix.field) {
                                        CaseField.Artist -> R.string.smart_artist
                                        CaseField.AlbumArtist -> R.string.detail_album_artist
                                        CaseField.Album -> R.string.detail_album
                                        CaseField.Title -> R.string.detail_title
                                    },
                                ) + " · " + stringResource(
                                    when (fix.reason) {
                                        CaseReason.AllCaps -> R.string.reason_caps
                                        CaseReason.AllLower -> R.string.reason_lower
                                        CaseReason.SpelledTwoWays -> R.string.reason_two_ways
                                        CaseReason.Spaces -> R.string.reason_spaces
                                    },
                                ) + " · " + pluralStringResource(R.plurals.song_count, fix.songs.size, fix.songs.size),
                                style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant,
                            )
                            Text(fix.from, style = MaterialTheme.typography.bodyLarge)
                            OutlinedTextField(
                                toOf(fix), { typed[key] = it }, singleLine = true,
                                label = { Text(stringResource(R.string.becomes)) },
                                modifier = Modifier.fillMaxWidth().padding(top = 4.dp),
                            )
                        }
                    }
                }
            }
        }
        Button(
            onClick = { asking = true },
            enabled = chosen.isNotEmpty(),
            modifier = Modifier.fillMaxWidth().padding(16.dp).navigationBarsPadding().testTag("fix ticked"),
        ) { Text(pluralStringResource(R.plurals.fix_ticked, chosen.size, chosen.size)) }
    }
    if (asking) {
        val songs = chosen.flatMap { it.songs }.distinctBy { it.uri }.size
        val what = pluralStringResource(R.plurals.song_count, songs, songs)
        AlertDialog(
            onDismissRequest = { asking = false },
            title = { Text(stringResource(R.string.change_info_of, what)) },
            text = { Text(pluralStringResource(R.plurals.fixes_written, chosen.size, chosen.size, what)) },
            confirmButton = {
                TextButton(onClick = {
                    asking = false
                    actions.fix(chosen.map { it.copy(to = toOf(it)) })
                }) { Text(stringResource(R.string.fix)) }
            },
            dismissButton = { TextButton(onClick = { asking = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
}

@Composable
private fun CoversPart(index: LibraryIndex, covers: CoverStore?, actions: TidyActions) {
    val colors = MaterialTheme.colorScheme
    // Albums with songs without a cover, then songs without an album, as on the PC.
    data class Missing(val title: String, val artist: String, val songs: List<Song>, val total: Int, val albumKey: String?, val cover: String)
    val rows = remember(index) {
        val collator = java.text.Collator.getInstance().apply { strength = java.text.Collator.SECONDARY }
        val albums = index.albums.filter { !it.isUnknown }
            .sortedWith { a, b -> collator.compare(a.artist, b.artist).takeIf { it != 0 } ?: collator.compare(a.title, b.title) }
            .mapNotNull { album -> album.songs.filter { it.cover.isEmpty() }.takeIf { it.isNotEmpty() }?.let { Missing(album.title, album.artist, it, album.songs.size, album.key, album.cover) } }
        val loose = index.albums.filter { it.isUnknown }.flatMap { it.songs }.filter { it.cover.isEmpty() }
            .sortedWith { a, b -> collator.compare(a.artist, b.artist).takeIf { it != 0 } ?: collator.compare(a.title, b.title) }
            .map { Missing(it.title, it.artist, listOf(it), 1, null, "") }
        albums + loose
    }
    if (rows.isEmpty()) {
        EmptyNote(R.drawable.ic_image, stringResource(R.string.every_song_has_cover), stringResource(R.string.every_song_has_cover_text))
        return
    }
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        item {
            Text(stringResource(R.string.missing_covers_text), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
            val albums = rows.count { it.albumKey != null }
            val loose = rows.size - albums
            val parts = listOfNotNull(
                albums.takeIf { it > 0 }?.let { pluralStringResource(R.plurals.album_count, it, it) },
                loose.takeIf { it > 0 }?.let { pluralStringResource(R.plurals.songs_without_album, it, it) },
            )
            val songs = rows.sumOf { it.songs.size }
            Text(
                parts.joinToString(stringResource(R.string.and_joiner)) + " · " + pluralStringResource(R.plurals.songs_without_cover, songs, songs),
                style = MaterialTheme.typography.bodySmall, color = colors.primary, modifier = Modifier.padding(top = 8.dp),
            )
        }
        items(rows, key = { it.albumKey ?: it.songs[0].uri }) { row ->
            Surface(color = colors.surfaceContainer, shape = RoundedCornerShape(12.dp), modifier = Modifier.fillMaxWidth()) {
                Column(Modifier.padding(12.dp)) {
                    Row(
                        Modifier.fillMaxWidth().clickable { if (row.albumKey != null) actions.openAlbum(row.albumKey) else actions.openSong(row.songs[0]) },
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        TileCover(row.cover, covers, Modifier.size(48.dp), RoundedCornerShape(6.dp))
                        Column(Modifier.weight(1f).padding(start = 12.dp)) {
                            Text(row.title, style = MaterialTheme.typography.bodyLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(row.artist, style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            Text(
                                when {
                                    row.albumKey == null -> stringResource(R.string.song_without_album)
                                    row.songs.size == row.total -> pluralStringResource(R.plurals.album_all_songs, row.total, row.total)
                                    else -> stringResource(R.string.album_some_songs, row.songs.size, row.total)
                                },
                                style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant,
                            )
                        }
                    }
                    Row(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedButton(onClick = { actions.choosePicture(row.songs) }) { Text(stringResource(R.string.choose_picture)) }
                        OutlinedButton(onClick = { actions.findOnline(row.songs) }) { Text(stringResource(R.string.find_online)) }
                    }
                }
            }
        }
    }
}

@Composable
private fun OrganisePart(songCount: Int, folderName: String, capitalsWaiting: Boolean, actions: TidyActions, version: Any, onCapitals: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    var moves by remember { mutableStateOf<List<FileOrganizer.Move>?>(null) }
    var asking by remember { mutableStateOf(false) }
    // Which way: into Artist/Album folders, or back out of them (every song right in the music folder).
    var flatten by rememberSaveable { mutableStateOf(false) }
    LaunchedEffect(version, flatten) {
        moves = null
        moves = actions.planMoves(flatten)
    }
    val plan = moves
    Column(Modifier.fillMaxSize()) {
    Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, top = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        FilterChip(
            selected = !flatten, onClick = { flatten = false },
            label = { Text(stringResource(R.string.organise_into_folders)) }, modifier = Modifier.testTag("into folders"),
        )
        FilterChip(
            selected = flatten, onClick = { flatten = true },
            label = { Text(stringResource(R.string.organise_flatten)) }, modifier = Modifier.testTag("all in music folder"),
        )
    }
    when {
        plan == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
        plan.isEmpty() -> EmptyNote(
            R.drawable.ic_folder, stringResource(R.string.files_tidy),
            stringResource(if (flatten) R.string.files_flat_text else R.string.files_tidy_text),
        )
        else -> Column(Modifier.fillMaxSize()) {
            LazyColumn(Modifier.weight(1f), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                item {
                    Text(
                        stringResource(if (flatten) R.string.flatten_text else R.string.organise_text, folderName),
                        style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant,
                    )
                    if (capitalsWaiting && !flatten) {
                        Text(
                            stringResource(R.string.organise_capitals_tip),
                            style = MaterialTheme.typography.bodyMedium, color = colors.primary,
                            modifier = Modifier.padding(top = 8.dp).clickable(onClick = onCapitals),
                        )
                    }
                    Text(
                        stringResource(R.string.would_move, plan.size, pluralStringResource(R.plurals.song_count, songCount, songCount)),
                        style = MaterialTheme.typography.bodySmall, color = colors.primary, modifier = Modifier.padding(top = 8.dp),
                    )
                }
                items(plan, key = { it.song.uri }) { move ->
                    Column(Modifier.fillMaxWidth()) {
                        Text(move.from, style = MaterialTheme.typography.bodyMedium)
                        Text(
                            stringResource(R.string.now_in, if ('/' in move.to) move.to.substringBeforeLast('/') else folderName),
                            style = MaterialTheme.typography.bodySmall, color = colors.primary,
                        )
                    }
                }
            }
            Button(
                onClick = { asking = true },
                modifier = Modifier.fillMaxWidth().padding(16.dp).navigationBarsPadding().testTag("move files"),
            ) { Text(pluralStringResource(R.plurals.move_files, plan.size, plan.size)) }
        }
    }
    }
    if (asking && plan != null) {
        AlertDialog(
            onDismissRequest = { asking = false },
            title = { Text(pluralStringResource(R.plurals.move_files_title, plan.size, plan.size)) },
            text = { Text(stringResource(if (flatten) R.string.flatten_files_text else R.string.move_files_text, folderName)) },
            confirmButton = {
                TextButton(onClick = {
                    asking = false
                    actions.move(plan)
                }) { Text(stringResource(R.string.move)) }
            },
            dismissButton = { TextButton(onClick = { asking = false }) { Text(stringResource(R.string.cancel)) } },
        )
    }
}

