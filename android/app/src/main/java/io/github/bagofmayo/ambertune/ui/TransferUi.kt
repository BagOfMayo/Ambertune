package io.github.bagofmayo.ambertune.ui

import android.text.format.Formatter
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.TransferEnd
import io.github.bagofmayo.ambertune.library.TransferState
import io.github.bagofmayo.ambertune.pairing.FinishStage
import io.github.bagofmayo.ambertune.pairing.TransferOptions
import io.github.bagofmayo.ambertune.pairing.TransferOutcome
import io.github.bagofmayo.ambertune.pairing.TransferProgress

/**
 * Sending to the PC or getting from it: first what to send and how (as a restore, straight from the other side),
 * then how it's going (with Stop), then what came over.
 */
@Composable
fun TransferDialog(
    pcName: String,
    toPc: Boolean,
    initial: TransferOptions,
    state: TransferState?,
    onStart: (TransferOptions) -> Unit,
    onStop: () -> Unit,
    onClose: () -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val running = state != null && state.end == null
    var songs by rememberSaveable { mutableStateOf(initial.songs) }
    var playlists by rememberSaveable { mutableStateOf(initial.playlists) }
    var likes by rememberSaveable { mutableStateOf(initial.likes) }
    var albums by rememberSaveable { mutableStateOf(initial.albums) }
    var pictures by rememberSaveable { mutableStateOf(initial.pictures) }
    var plays by rememberSaveable { mutableStateOf(initial.plays) }
    var sounds by rememberSaveable { mutableStateOf(initial.songSounds) }
    var replace by rememberSaveable { mutableStateOf(initial.replace) }
    val options = TransferOptions(songs, playlists, likes, albums, pictures, plays, sounds, replace)
    val title = stringResource(if (toPc) R.string.send_to_pc else R.string.get_from_pc)

    AlertDialog(
        onDismissRequest = { if (!running) onClose() },
        modifier = Modifier.testTag("transfer dialog"),
        title = { Text(title) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                when {
                    state == null -> {
                        Text(
                            stringResource(if (toPc) R.string.send_to_pc_text else R.string.get_from_pc_text, pcName),
                            style = MaterialTheme.typography.bodySmall,
                            color = colors.onSurfaceVariant,
                        )
                        Spacer(Modifier.height(12.dp))
                        Text(stringResource(if (toPc) R.string.transfer_what else R.string.transfer_what_get), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold, color = colors.primary)
                        Part(stringResource(R.string.transfer_songs), stringResource(R.string.transfer_songs_note), songs) { songs = it }
                        Part(stringResource(R.string.playlists), "", playlists) { playlists = it }
                        Part(stringResource(R.string.liked_songs), "", likes) { likes = it }
                        Part(stringResource(R.string.transfer_albums), stringResource(R.string.transfer_albums_note), albums) { albums = it }
                        Part(stringResource(R.string.transfer_pictures), stringResource(R.string.transfer_pictures_note), pictures) { pictures = it }
                        Part(stringResource(R.string.play_history), stringResource(R.string.transfer_plays_note), plays) { plays = it }
                        Part(stringResource(R.string.song_sounds_part), "", sounds) { sounds = it }
                        Spacer(Modifier.height(12.dp))
                        Text(stringResource(R.string.restore_how), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.SemiBold, color = colors.primary)
                        Way(stringResource(R.string.transfer_add), stringResource(if (toPc) R.string.transfer_add_text_pc else R.string.transfer_add_text_phone), !replace) { replace = false }
                        Way(
                            stringResource(R.string.transfer_same),
                            stringResource(if (toPc) R.string.transfer_same_text_pc else R.string.transfer_same_text_phone),
                            replace,
                        ) { replace = true }
                    }
                    state.end == null -> Progress(state)
                    else -> Ended(state.end, pcName)
                }
            }
        },
        confirmButton = {
            when {
                state == null -> TextButton(onClick = { onStart(options) }, enabled = options.anything, modifier = Modifier.testTag("start transfer")) {
                    Text(stringResource(if (toPc) R.string.send else R.string.get))
                }
                running -> TextButton(onClick = onStop, modifier = Modifier.testTag("stop transfer")) { Text(stringResource(R.string.stop)) }
                else -> TextButton(onClick = onClose, modifier = Modifier.testTag("close transfer")) { Text(stringResource(R.string.close)) }
            }
        },
        dismissButton = if (state == null) {
            { TextButton(onClick = onClose) { Text(stringResource(R.string.cancel)) } }
        } else {
            null
        },
    )
}

@Composable
private fun Progress(state: TransferState) {
    val colors = MaterialTheme.colorScheme
    val context = LocalContext.current
    when (val progress = state.progress) {
        is TransferProgress.Moving -> {
            LinearProgressIndicator(
                progress = { if (progress.total > 0) (progress.done.toFloat() / progress.total).coerceIn(0f, 1f) else 0f },
                modifier = Modifier.fillMaxWidth().padding(top = 4.dp),
            )
            Text(
                stringResource(
                    R.string.transfer_count,
                    progress.filesDone,
                    pluralStringResource(R.plurals.song_count, progress.files, progress.files),
                    Formatter.formatShortFileSize(context, progress.done),
                    Formatter.formatShortFileSize(context, progress.total),
                ),
                style = MaterialTheme.typography.bodyMedium,
                color = colors.onSurface,
                modifier = Modifier.padding(top = 10.dp).testTag("transfer status"),
            )
            SecondLine(progress.current)
        }
        is TransferProgress.Finishing -> {
            val share = if (progress.total > 0) (progress.done.toFloat() / progress.total).coerceIn(0f, 1f) else null
            if (share != null) {
                LinearProgressIndicator(progress = { share }, modifier = Modifier.fillMaxWidth().padding(top = 4.dp))
            } else {
                LinearProgressIndicator(Modifier.fillMaxWidth().padding(top = 4.dp))
            }
            val what = when (progress.stage) {
                FinishStage.Copying -> stringResource(if (progress.onPc) R.string.transfer_copying_pc else R.string.transfer_copying_phone, state.pcName)
                FinishStage.Reading -> stringResource(R.string.transfer_reading)
                FinishStage.Matching -> stringResource(R.string.transfer_matching)
                FinishStage.Adding -> stringResource(if (progress.onPc) R.string.transfer_finishing_pc else R.string.transfer_finishing_phone, state.pcName)
            }
            Text(
                if (share != null) stringResource(R.string.transfer_percent, what, (share * 100).toInt()) else what,
                style = MaterialTheme.typography.bodyMedium,
                color = colors.onSurface,
                modifier = Modifier.padding(top = 10.dp).testTag("transfer status"),
            )
            SecondLine(null)
        }
        else -> {
            LinearProgressIndicator(Modifier.fillMaxWidth().padding(top = 4.dp))
            Text(stringResource(R.string.transfer_connecting, state.pcName), style = MaterialTheme.typography.bodyMedium, color = colors.onSurface,
                modifier = Modifier.padding(top = 10.dp).testTag("transfer status"))
            SecondLine(null)
        }
    }
}

// The line under the status (the song going now): always there, so the window keeps its height between songs.
@Composable
private fun SecondLine(text: String?) {
    Text(text ?: " ", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1,
        overflow = TextOverflow.Ellipsis)
}

@Composable
private fun Ended(end: TransferEnd, pcName: String) {
    val colors = MaterialTheme.colorScheme
    val text = when (end) {
        is TransferEnd.Done -> {
            // The songs always; the rest when something came.
            val parts = listOfNotNull(
                pluralStringResource(R.plurals.song_count, end.songs, end.songs),
                end.playlists.takeIf { it > 0 }?.let { pluralStringResource(R.plurals.playlist_count, it, it) },
                end.likedSongs.takeIf { it > 0 }?.let { pluralStringResource(R.plurals.liked_song_count, it, it) },
                end.likedAlbums.takeIf { it > 0 }?.let { pluralStringResource(R.plurals.liked_album_count, it, it) },
                end.plays.takeIf { it > 0 }?.let { pluralStringResource(R.plurals.play_count, it, it) },
                end.pictures.takeIf { it > 0 }?.let { pluralStringResource(R.plurals.picture_count, it, it) },
            )
            stringResource(R.string.transfer_done, parts.joinToString(", ")) +
                if (end.keptBefore) "\n\n" + stringResource(R.string.transfer_kept_before) else ""
        }
        TransferEnd.Failed -> stringResource(R.string.transfer_failed)
        TransferEnd.NoFolder -> stringResource(R.string.transfer_no_folder)
        is TransferEnd.Stopped -> when (val outcome = end.outcome) {
            TransferOutcome.Unreachable -> stringResource(R.string.transfer_unreachable, pcName)
            TransferOutcome.NotThatPc -> stringResource(R.string.pc_not_that_pc)
            TransferOutcome.Forgotten -> stringResource(R.string.pc_forgotten)
            TransferOutcome.Cancelled -> stringResource(R.string.transfer_cancelled)
            TransferOutcome.Lost -> stringResource(R.string.transfer_lost)
            is TransferOutcome.Refused -> when (outcome.reason) {
                "busy" -> stringResource(R.string.transfer_busy, pcName)
                "no-folder" -> stringResource(R.string.transfer_pc_no_folder, pcName)
                "cancelled" -> stringResource(R.string.transfer_cancelled_on_pc, pcName)
                else -> stringResource(R.string.transfer_pc_failed, pcName)
            }
            else -> stringResource(R.string.transfer_failed)
        }
    }
    Text(text, style = MaterialTheme.typography.bodyMedium, color = colors.onSurface, modifier = Modifier.testTag("transfer result"))
}
