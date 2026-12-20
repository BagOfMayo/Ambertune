package io.github.bagofmayo.ambertune.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.lookup.SongProposal
import io.github.bagofmayo.ambertune.library.tags.FileTags
import io.github.bagofmayo.ambertune.library.tags.TagChanges

/** The fields Edit song info has, as on the PC (lyrics only for one song). */
enum class InfoField { Title, Artist, Album, AlbumArtist, Track, Disc, Year, Genre, Lyrics }

/** What Find online hands back: per song what its fields become (null: no match), which fields to fill, and a cover. */
class LookupChoice(val proposals: List<SongProposal?>, val fields: Set<InfoField>, val cover: ByteArray?)

private fun FileTags.value(field: InfoField): String = when (field) {
    InfoField.Title -> title.orEmpty()
    InfoField.Artist -> artist.orEmpty()
    InfoField.Album -> album.orEmpty()
    InfoField.AlbumArtist -> albumArtist.orEmpty()
    InfoField.Track -> track.takeIf { it > 0 }?.toString().orEmpty()
    InfoField.Disc -> disc.takeIf { it > 0 }?.toString().orEmpty()
    InfoField.Year -> year.takeIf { it > 0 }?.toString().orEmpty()
    InfoField.Genre -> genre.orEmpty()
    InfoField.Lyrics -> lyrics.orEmpty()
}

private fun SongProposal.value(field: InfoField): String? = when (field) {
    InfoField.Title -> title
    InfoField.Artist -> artist
    InfoField.Album -> album
    InfoField.AlbumArtist -> albumArtist
    InfoField.Track -> if (trackNumber > 0) trackNumber.toString() else if (noAlbum) "" else null
    InfoField.Disc -> discNumber?.let { if (it > 0) it.toString() else "" } ?: if (noAlbum) "" else null
    InfoField.Year -> year?.toString()
    InfoField.Genre -> genre
    InfoField.Lyrics -> null
}

/** The changes for one song: each field whose new text differs from what the file has. Null when a number isn't one. */
private fun changesFor(old: FileTags, values: Map<InfoField, String>): TagChanges? {
    fun text(field: InfoField) = values[field]?.takeIf { it.trim() != old.value(field).trim() }
    fun number(field: InfoField, max: Int): Int? {
        val typed = values[field] ?: return null
        if (typed.trim() == old.value(field)) return null
        if (typed.isBlank()) return 0
        return typed.trim().toIntOrNull()?.takeIf { it in 0..max } ?: -1
    }
    val track = number(InfoField.Track, 9999)
    val disc = number(InfoField.Disc, 999)
    val year = number(InfoField.Year, 9999)
    if (track == -1 || disc == -1 || year == -1) return null
    return TagChanges(
        title = text(InfoField.Title), artist = text(InfoField.Artist), album = text(InfoField.Album), albumArtist = text(InfoField.AlbumArtist),
        track = track, disc = disc, year = year, genre = text(InfoField.Genre),
        lyrics = values[InfoField.Lyrics]?.takeIf { (it.trim()) != old.value(InfoField.Lyrics).trim() },
    )
}

/**
 * Edit song info, as on the PC: title, artist, album, album artist, track and disc numbers, year, genre and (for one
 * song) lyrics, saved into the music files. For several songs, a field where they differ shows "Several values
 * (kept)" and changes only when something is typed into it. Find online fills the fields from MusicBrainz; nothing is
 * saved until Save. Save and rename file also names the file after its info (Settings › Renaming song files).
 */
@Composable
fun SongInfoEditor(
    songs: List<Song>,
    /** Each song's tags as its file has them (null while they're read). */
    tags: List<FileTags>?,
    writable: Boolean,
    /** What "Save and rename file" would call the (first) file with these tags. */
    renamed: (FileTags) -> String?,
    onFindOnline: (current: Map<InfoField, String>) -> Unit,
    /** What Find online chose, to fill in (once). */
    lookup: LookupChoice?,
    onLookupUsed: () -> Unit,
    onSave: (changes: List<TagChanges>, rename: Boolean, cover: ByteArray?) -> Unit,
    onDismiss: () -> Unit,
    lyricsOpen: Boolean = false,
) {
    val colors = MaterialTheme.colorScheme
    val single = songs.size == 1
    val fields = InfoField.entries.filter { single || it != InfoField.Lyrics }
    // What each field holds: typed text, or (several songs) null while it keeps every song's own value.
    val values = remember { mutableStateMapOf<InfoField, String?>() }
    val several = remember { mutableStateMapOf<InfoField, Boolean>() }
    val filledFromLookup = remember { mutableStateMapOf<InfoField, Boolean>() }
    var perSong by remember { mutableStateOf<List<SongProposal?>?>(null) }
    var lookupFields by remember { mutableStateOf<Set<InfoField>>(emptySet()) }
    var cover by remember { mutableStateOf<ByteArray?>(null) }
    var showLyrics by rememberSaveable { mutableStateOf(lyricsOpen) }
    var problem by remember { mutableStateOf(false) }

    LaunchedEffect(tags) {
        if (tags == null || values.isNotEmpty()) return@LaunchedEffect
        for (field in fields) {
            val all = tags.map { it.value(field) }.distinct()
            if (all.size == 1) values[field] = all[0] else {
                values[field] = null
                several[field] = true
            }
        }
    }
    LaunchedEffect(lookup) {
        val choice = lookup ?: return@LaunchedEffect
        if (tags == null) return@LaunchedEffect
        if (single) {
            val proposal = choice.proposals.firstOrNull()
            if (proposal != null) {
                for (field in choice.fields) {
                    proposal.value(field)?.let {
                        values[field] = it
                        filledFromLookup[field] = true
                    }
                }
            }
        } else {
            // Fields every matched song gets the same value for are shown; the rest are filled per song when saved.
            perSong = choice.proposals
            lookupFields = choice.fields
            for (field in choice.fields) {
                val matched = choice.proposals.filterNotNull().mapNotNull { it.value(field) }.distinct()
                if (matched.size == 1 && choice.proposals.all { it != null }) {
                    values[field] = matched[0]
                    several[field] = false
                }
                filledFromLookup[field] = true
            }
        }
        if (choice.cover != null) cover = choice.cover
        onLookupUsed()
    }

    fun changesOf(): List<TagChanges>? {
        val loaded = tags ?: return null
        return loaded.mapIndexed { i, old ->
            val typed = HashMap<InfoField, String>()
            for (field in fields) {
                val value = values[field]
                if (value != null) typed[field] = value
                else perSong?.getOrNull(i)?.takeIf { field in lookupFields }?.value(field)?.let { typed[field] = it }
            }
            changesFor(old, typed) ?: return null
        }
    }

    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Surface(Modifier.fillMaxSize().testTag("song info"), color = colors.background) {
            Column(Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().imePadding()) {
                Row(Modifier.fillMaxWidth().height(64.dp).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    IconButton(onClick = onDismiss) { Icon(painterResource(R.drawable.ic_close), stringResource(R.string.cancel)) }
                    Text(
                        if (single) stringResource(R.string.edit_song_info) else pluralStringResource(R.plurals.edit_info_songs, songs.size, songs.size),
                        style = MaterialTheme.typography.titleLarge,
                        modifier = Modifier.weight(1f).padding(start = 4.dp),
                    )
                    TextButton(
                        onClick = {
                            val changes = changesOf()
                            if (changes == null) problem = true else onSave(changes, false, cover)
                        },
                        enabled = tags != null && writable,
                        modifier = Modifier.testTag("info save"),
                    ) { Text(stringResource(R.string.save)) }
                }
                val focus = LocalFocusManager.current
                val scroll = rememberScrollState()
                // Only a finger dragging the list closes the keyboard: the scroll that brings a tapped field into view doesn't.
                LaunchedEffect(scroll) { scroll.interactionSource.interactions.collect { if (it is androidx.compose.foundation.interaction.DragInteraction.Start) focus.clearFocus() } }
                Column(
                    Modifier.weight(1f).pointerInput(Unit) { detectTapGestures { focus.clearFocus() } }.verticalScroll(scroll).padding(horizontal = 16.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    if (tags == null) {
                        Box(Modifier.fillMaxWidth().padding(32.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
                    } else {
                    if (!writable) {
                        Text(stringResource(R.string.info_not_writable), style = MaterialTheme.typography.bodyMedium, color = colors.error)
                    }
                    @Composable
                    fun field(field: InfoField, label: Int, modifier: Modifier = Modifier, number: Boolean = false, hint: Int? = null) {
                        val value = values[field]
                        OutlinedTextField(
                            value = value.orEmpty(),
                            onValueChange = {
                                values[field] = it
                                filledFromLookup[field] = false
                                problem = false
                            },
                            label = { Text(stringResource(label)) },
                            // Songs that differ here keep their own values unless something is typed (said under the field,
                            // where it shows without tapping).
                            supportingText = when {
                                value == null && several[field] == true -> ({ Text(stringResource(R.string.several_values), color = colors.primary) })
                                hint != null -> ({ Text(stringResource(hint)) })
                                else -> null
                            },
                            singleLine = true,
                            enabled = writable,
                            keyboardOptions = if (number) KeyboardOptions(keyboardType = KeyboardType.Number) else KeyboardOptions.Default,
                            colors = if (filledFromLookup[field] == true) OutlinedTextFieldDefaults.colors(unfocusedBorderColor = colors.primary) else OutlinedTextFieldDefaults.colors(),
                            modifier = modifier.fillMaxWidth().testTag("info ${field.name}"),
                        )
                    }
                    field(InfoField.Title, R.string.detail_title)
                    field(InfoField.Artist, R.string.smart_artist)
                    field(InfoField.Album, R.string.detail_album)
                    field(InfoField.AlbumArtist, R.string.detail_album_artist)
                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        field(InfoField.Track, R.string.track_number, Modifier.weight(1f), number = true)
                        field(InfoField.Disc, R.string.disc_field, Modifier.weight(1f), number = true)
                        field(InfoField.Year, R.string.detail_year, Modifier.weight(1f), number = true)
                    }
                    field(InfoField.Genre, R.string.detail_genre, hint = R.string.genre_hint)
                    if (problem) Text(stringResource(R.string.info_numbers_problem), color = colors.error, style = MaterialTheme.typography.bodyMedium)
                    if (single) {
                        Row(
                            Modifier.fillMaxWidth().clip(RoundedCornerShape(8.dp)).clickable { showLyrics = !showLyrics }.padding(vertical = 8.dp).testTag("info lyrics fold"),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(stringResource(R.string.lyrics), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold, color = colors.primary, modifier = Modifier.weight(1f))
                            if (!showLyrics && !values[InfoField.Lyrics].isNullOrBlank()) {
                                Text(stringResource(R.string.has_lyrics), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                                Spacer(Modifier.width(8.dp))
                            }
                            Icon(painterResource(R.drawable.ic_expand_more), null, modifier = Modifier.size(20.dp).rotate(if (showLyrics) 180f else 0f))
                        }
                        AnimatedVisibility(showLyrics) {
                            Column {
                                OutlinedTextField(
                                    value = values[InfoField.Lyrics].orEmpty(),
                                    onValueChange = { values[InfoField.Lyrics] = it },
                                    enabled = writable,
                                    modifier = Modifier.fillMaxWidth().heightIn(min = 160.dp).testTag("info lyrics"),
                                )
                                Text(stringResource(R.string.lyrics_times_hint), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 4.dp))
                            }
                        }
                    }
                    cover?.let { bytes ->
                        val image = remember(bytes) { android.graphics.BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.asImageBitmap() }
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            if (image != null) Image(image, null, contentScale = ContentScale.Crop, modifier = Modifier.size(72.dp).clip(RoundedCornerShape(8.dp)))
                            Spacer(Modifier.width(12.dp))
                            Text(stringResource(R.string.new_cover_from_lookup), style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
                            TextButton(onClick = { cover = null }) { Text(stringResource(R.string.dont_use_it)) }
                        }
                    }
                    Text(stringResource(R.string.info_saved_in_files), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                    OutlinedButton(
                        onClick = { onFindOnline(values.mapNotNull { (k, v) -> v?.let { k to it } }.toMap()) },
                        enabled = writable,
                        modifier = Modifier.testTag("find online"),
                    ) {
                        Icon(painterResource(R.drawable.ic_search), null, Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Text(stringResource(R.string.find_online))
                    }
                    // Save and rename file: the name it would get, kept up to date while typing.
                    val preview = if (single) {
                        val typed = changesOf()
                        typed?.firstOrNull()?.applyTo(tags[0])?.let(renamed)
                    } else {
                        null
                    }
                    // Save (left of it, as at the top) and Save and rename file.
                    Row(Modifier.fillMaxWidth()) {
                        Button(
                            onClick = {
                                val changes = changesOf()
                                if (changes == null) problem = true else onSave(changes, false, cover)
                            },
                            enabled = tags != null && writable,
                            border = BorderStroke(0.dp, colors.primary),
                            modifier = Modifier.weight(1f).testTag("info save bottom"),
                        ) { Text(stringResource(R.string.save)) }
                        Spacer(Modifier.width(8.dp))
                        Button(
                            onClick = {
                                val changes = changesOf()
                                if (changes == null) problem = true else onSave(changes, true, cover)
                            },
                            enabled = writable,
                            border = BorderStroke(0.dp, colors.primary),
                            modifier = Modifier.weight(2f).testTag("info save rename"),
                        ) { Text(stringResource(R.string.save_and_rename), maxLines = 1) }
                    }
                    if (preview != null) {
                        Text(stringResource(R.string.renamed_to, preview), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                    }
                    Spacer(Modifier.height(16.dp))
                    }
                }
            }
        }
    }
}
