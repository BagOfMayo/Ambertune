package io.github.bagofmayo.ambertune.ui

import android.content.res.Resources
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.BackupException
import io.github.bagofmayo.ambertune.library.BackupWork
import io.github.bagofmayo.ambertune.library.PackageCounts
import io.github.bagofmayo.ambertune.library.PendingRestore
import io.github.bagofmayo.ambertune.library.RestoreOptions
import io.github.bagofmayo.ambertune.library.RestoreResult
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

/** What Settings' Backup and restore shows. */
data class BackupSectionState(
    /** (songs with a sound fingerprint, all songs). */
    val fingerprints: Pair<Int, Int> = 0 to 0,
    val work: BackupWork? = null,
    /** The last backup's or failure's line, shown under the buttons. */
    val message: String? = null,
    /** False before a music folder is chosen (a restore needs it to find the songs). */
    val hasFolder: Boolean = true,
)

interface BackupActions {
    fun backUp()

    fun restore()
}

/** The section's options: Back up, Restore from a backup, and how far the fingerprints are. */
@Composable
fun ColumnScope.BackupOptions(state: BackupSectionState, actions: BackupActions) {
    val colors = MaterialTheme.colorScheme
    Text(stringResource(R.string.backup_text), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp))
    val busy = state.work != null
    Row(Modifier.fillMaxWidth().padding(vertical = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        Button(onClick = actions::backUp, enabled = !busy, modifier = Modifier.testTag("back up")) { Text(stringResource(R.string.back_up)) }
        OutlinedButton(onClick = actions::restore, enabled = !busy && state.hasFolder, modifier = Modifier.testTag("restore")) {
            Text(stringResource(R.string.restore_from_backup))
        }
    }
    state.work?.let { work ->
        Row(Modifier.padding(bottom = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
            Spacer(Modifier.size(12.dp))
            Text(
                when (work) {
                    BackupWork.BackingUp -> stringResource(R.string.backing_up)
                    BackupWork.Reading -> stringResource(R.string.reading_backup)
                    BackupWork.Restoring -> stringResource(R.string.restoring)
                    is BackupWork.Fingerprinting -> stringResource(R.string.fingerprinting_for_restore, work.done, work.total)
                },
                style = MaterialTheme.typography.bodyMedium,
                color = colors.onSurface,
            )
        }
    }
    if (state.work == null && state.message != null) {
        Text(state.message, style = MaterialTheme.typography.bodyMedium, color = colors.primary, modifier = Modifier.padding(bottom = 8.dp).testTag("backup message"))
    }
    val (ready, all) = state.fingerprints
    if (all > 0) {
        Text(
            if (ready >= all) stringResource(R.string.fingerprints_done) else stringResource(R.string.fingerprints_progress, ready, all),
            style = MaterialTheme.typography.titleSmall,
            color = colors.onSurface,
            modifier = Modifier.padding(top = 4.dp),
        )
        Text(stringResource(R.string.fingerprints_text), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(bottom = 8.dp))
    }
}

/** "Backed up: 313 songs, 2 playlists, 5 liked songs and 40 plays." */
fun backedUpMessage(res: Resources, counts: PackageCounts): String = res.getString(
    R.string.backed_up,
    res.getQuantityString(R.plurals.song_count, counts.songs, counts.songs),
    res.getQuantityString(R.plurals.playlist_count, counts.playlists, counts.playlists),
    res.getQuantityString(R.plurals.liked_song_count, counts.likedSongs, counts.likedSongs),
    res.getQuantityString(R.plurals.play_count, counts.plays, counts.plays),
)

/** The line for a backup file that can't be used, or a restore that failed. */
fun backupProblem(res: Resources, error: Throwable, restoring: Boolean): String = res.getString(
    when ((error as? BackupException)?.reason) {
        BackupException.Reason.NotABackup -> R.string.not_a_backup
        BackupException.Reason.Newer -> R.string.backup_newer
        BackupException.Reason.Damaged -> R.string.backup_damaged
        null -> if (restoring) R.string.restore_failed else R.string.backup_unreadable
    },
)

/** The restore window: what's in the backup, what to restore, and whether it's added or replaces what's here. */
@Composable
fun RestoreDialog(pending: PendingRestore, onRestore: (RestoreOptions) -> Unit, onDismiss: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    val counts = pending.manifest.counts
    var playlists by rememberSaveable { mutableStateOf(counts.playlists > 0) }
    var likes by rememberSaveable { mutableStateOf(counts.likedSongs + counts.likedAlbums > 0) }
    var pictures by rememberSaveable { mutableStateOf(counts.pictures > 0) }
    var plays by rememberSaveable { mutableStateOf(counts.plays > 0) }
    var sounds by rememberSaveable { mutableStateOf(counts.songSounds > 0) }
    var replace by rememberSaveable { mutableStateOf(false) }
    AlertDialog(
        onDismissRequest = onDismiss,
        modifier = Modifier.testTag("restore dialog"),
        title = { Text(stringResource(R.string.restore_from_backup)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                Text(pending.name, style = MaterialTheme.typography.titleSmall, color = colors.onSurface)
                val made = pending.manifest.created.takeIf { it > 0 }?.let {
                    DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM, FormatStyle.SHORT).format(Instant.ofEpochMilli(it).atZone(ZoneId.systemDefault()))
                }
                if (made != null) {
                    Text(
                        stringResource(R.string.restore_made, made, pending.manifest.createdBy ?: "Ambertune"),
                        style = MaterialTheme.typography.bodySmall,
                        color = colors.onSurfaceVariant,
                    )
                }
                Text(
                    pluralStringResource(R.plurals.song_count, counts.songs, counts.songs),
                    style = MaterialTheme.typography.bodySmall,
                    color = colors.onSurfaceVariant,
                )
                Spacer(Modifier.height(12.dp))
                Text(stringResource(R.string.restore_what), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold, color = colors.primary)
                // As on the PC: a part the backup has none of starts unticked, but can be ticked (replacing it with nothing).
                Part(stringResource(R.string.playlists), pluralStringResource(R.plurals.playlist_count, counts.playlists, counts.playlists), playlists) { playlists = it }
                Part(
                    stringResource(R.string.liked_songs_part),
                    pluralStringResource(R.plurals.song_count, counts.likedSongs, counts.likedSongs) + ", " + pluralStringResource(R.plurals.album_count, counts.likedAlbums, counts.likedAlbums),
                    likes,
                ) { likes = it }
                Part(stringResource(R.string.pictures_part), pluralStringResource(R.plurals.picture_count, counts.pictures, counts.pictures), pictures) { pictures = it }
                Part(stringResource(R.string.play_history), pluralStringResource(R.plurals.play_count, counts.plays, counts.plays), plays) { plays = it }
                Part(stringResource(R.string.song_sounds_part), pluralStringResource(R.plurals.song_count, counts.songSounds, counts.songSounds), sounds) { sounds = it }
                Spacer(Modifier.height(12.dp))
                Text(stringResource(R.string.restore_how), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold, color = colors.primary)
                Way(stringResource(R.string.restore_add), stringResource(R.string.restore_add_text), !replace) { replace = false }
                Way(stringResource(R.string.restore_replace), stringResource(R.string.restore_replace_text), replace) { replace = true }
                if (counts.songFiles > 0) {
                    Spacer(Modifier.height(8.dp))
                    Text(stringResource(R.string.restore_song_files_note), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                }
            }
        },
        confirmButton = {
            TextButton(
                onClick = { onRestore(RestoreOptions(playlists, likes, plays, pictures, replace, sounds)) },
                enabled = playlists || likes || plays || pictures || sounds,
            ) { Text(stringResource(R.string.restore)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}

@Composable
internal fun Part(title: String, count: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(
        Modifier.fillMaxWidth().toggleable(checked, role = Role.Checkbox, onValueChange = onChange).padding(vertical = 2.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Checkbox(checked = checked, onCheckedChange = null, modifier = Modifier.padding(end = 12.dp))
        Text(title, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurface, modifier = Modifier.weight(1f))
        Text(count, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable
internal fun Way(title: String, text: String, selected: Boolean, onSelect: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().selectable(selected, role = Role.RadioButton, onClick = onSelect).padding(vertical = 4.dp),
        verticalAlignment = Alignment.Top,
    ) {
        RadioButton(selected = selected, onClick = null, modifier = Modifier.padding(end = 12.dp, top = 2.dp))
        Column {
            Text(title, style = MaterialTheme.typography.bodyLarge, color = MaterialTheme.colorScheme.onSurface)
            Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

/** What a restore did, in a window (more than a short message can hold). */
@Composable
fun RestoreDoneDialog(result: RestoreResult, options: RestoreOptions, onDismiss: () -> Unit) {
    val lines = buildList {
        val parts = buildList {
            if (options.playlists) add(pluralStringResource(R.plurals.playlist_count, result.playlists, result.playlists))
            if (options.likes) add(pluralStringResource(R.plurals.liked_song_count, result.likes, result.likes))
            if (options.likes && result.likedAlbums > 0) add(pluralStringResource(R.plurals.liked_album_count, result.likedAlbums, result.likedAlbums))
            if (options.pictures) add(pluralStringResource(R.plurals.picture_count, result.pictures, result.pictures))
            if (options.plays) add(pluralStringResource(R.plurals.play_count, result.plays, result.plays))
            if (options.songSounds && result.songSounds > 0) add(pluralStringResource(R.plurals.song_sound_count, result.songSounds, result.songSounds))
        }
        add(parts.joinToString(", ") + ".")
        if (result.missingSongs > 0) add(pluralStringResource(R.plurals.restore_missing, result.missingSongs, result.missingSongs))
    }
    AlertDialog(
        onDismissRequest = onDismiss,
        modifier = Modifier.testTag("restore done"),
        title = { Text(stringResource(R.string.restore_done)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                lines.forEach { Text(it, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurface) }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.ok)) } },
    )
}
