package io.github.bagofmayo.ambertune.ui

import android.text.format.DateFormat
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TimeInput
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.material3.rememberTimePickerState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.playback.SleepTimer
import kotlinx.coroutines.delay
import java.util.Calendar
import java.util.Date

/** The time left on the clock, ticking each second while a time is set; null otherwise. */
@Composable
fun sleepLeftMs(plan: SleepTimer.Plan?): Long? {
    var now by androidx.compose.runtime.remember { mutableLongStateOf(System.currentTimeMillis()) }
    if (plan is SleepTimer.Plan.At) {
        LaunchedEffect(plan) {
            while (true) {
                now = System.currentTimeMillis()
                delay(1000 - now % 1000)
            }
        }
        return (plan.endAt - now).coerceAtLeast(0)
    }
    return null
}

/** "24:13", "1:05:00". */
fun formatLeft(ms: Long): String {
    val seconds = (ms + 999) / 1000
    val h = seconds / 3600
    val m = seconds / 60 % 60
    val s = seconds % 60
    return if (h > 0) "%d:%02d:%02d".format(h, m, s) else "%d:%02d".format(m, s)
}

/** "24 min", "1 h 5 min": the time left, for the sentence "Pauses at 11:30 PM (in 24 min)". */
private fun roughLeft(ms: Long): String {
    val minutes = (ms + 59_999) / 60_000
    return if (minutes >= 60) "${minutes / 60} h ${minutes % 60} min" else "$minutes min"
}

/**
 * The sleep timer's choices, as on the PC: in 15, 30, 45 minutes, 1 hour, 1½ or 2 hours, at the end of this song,
 * or Set a time… (after the hours and minutes you type, or at a time of day). When it's on, it says when the music
 * will pause, with Turn off.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SleepTimerSheet(plan: SleepTimer.Plan?, onDismiss: () -> Unit) {
    val context = LocalContext.current
    var setting by rememberSaveable { mutableStateOf(false) }
    val colors = MaterialTheme.colorScheme
    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), modifier = Modifier.testTag("sleep timer")) {
        Column(Modifier.verticalScroll(rememberScrollState()).navigationBarsPadding().padding(bottom = 16.dp)) {
            Row(Modifier.padding(horizontal = 24.dp), verticalAlignment = Alignment.CenterVertically) {
                Icon(painterResource(R.drawable.ic_bedtime), null, tint = colors.primary)
                Spacer(Modifier.width(12.dp))
                Text(stringResource(R.string.sleep_timer), style = MaterialTheme.typography.titleLarge, color = colors.onSurface)
            }
            val left = sleepLeftMs(plan)
            val status = when (plan) {
                is SleepTimer.Plan.At -> stringResource(
                    R.string.sleep_pauses_at, DateFormat.getTimeFormat(context).format(Date(plan.endAt)), roughLeft(left ?: 0),
                )
                SleepTimer.Plan.EndOfSong -> stringResource(R.string.sleep_pauses_end)
                null -> null
            }
            if (status != null) {
                Row(Modifier.fillMaxWidth().padding(start = 24.dp, end = 16.dp, top = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(status, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium, color = colors.primary, modifier = Modifier.weight(1f).testTag("sleep status"))
                    OutlinedButton(onClick = {
                        SleepTimer.turnOff()
                        onDismiss()
                    }) { Text(stringResource(R.string.sleep_turn_off)) }
                }
            }
            Text(
                stringResource(R.string.sleep_text),
                style = MaterialTheme.typography.bodySmall,
                color = colors.onSurfaceVariant,
                modifier = Modifier.padding(start = 24.dp, end = 24.dp, top = 8.dp, bottom = 8.dp),
            )
            @Composable
            fun choice(text: String, action: () -> Unit) = Text(
                text,
                style = MaterialTheme.typography.bodyLarge,
                color = colors.onSurface,
                modifier = Modifier.fillMaxWidth().clickable {
                    action()
                    onDismiss()
                }.padding(horizontal = 24.dp, vertical = 14.dp),
            )
            for (minutes in SleepTimer.MINUTES) {
                val label = when (minutes) {
                    60 -> stringResource(R.string.sleep_in_hour)
                    90 -> stringResource(R.string.sleep_in_hour_half)
                    else -> if (minutes % 60 == 0) stringResource(R.string.sleep_in_hours, minutes / 60) else stringResource(R.string.sleep_in_minutes, minutes)
                }
                choice(label) { SleepTimer.pauseIn(minutes) }
            }
            choice(stringResource(R.string.sleep_end_of_song)) { SleepTimer.pauseAtEndOfSong() }
            Text(
                stringResource(R.string.sleep_set_time),
                style = MaterialTheme.typography.bodyLarge,
                color = colors.onSurface,
                modifier = Modifier.fillMaxWidth().clickable { setting = true }.padding(horizontal = 24.dp, vertical = 14.dp),
            )
        }
    }
    if (setting) {
        SetSleepTimeDialog(
            onSet = {
                setting = false
                onDismiss()
            },
            onDismiss = { setting = false },
        )
    }
}

/** Set a time…: after the hours and minutes typed (up to 23 h 59 min), or at a time of day (tomorrow if it has passed). */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SetSleepTimeDialog(onSet: () -> Unit, onDismiss: () -> Unit) {
    val context = LocalContext.current
    var at by rememberSaveable { mutableStateOf(false) }
    var hours by rememberSaveable { mutableStateOf("") }
    var minutes by rememberSaveable { mutableStateOf("") }
    val later = Calendar.getInstance().apply { add(Calendar.HOUR_OF_DAY, 1) }
    val clock = rememberTimePickerState(later.get(Calendar.HOUR_OF_DAY), 0, DateFormat.is24HourFormat(context))
    val total = (hours.toIntOrNull() ?: 0) * 60 + (minutes.toIntOrNull() ?: 0)
    val valid = at || total in 1..SleepTimer.MAX_MINUTES
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.sleep_set_time).trimEnd('…')) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                    SegmentedButton(selected = !at, onClick = { at = false }, shape = SegmentedButtonDefaults.itemShape(0, 2)) { Text(stringResource(R.string.sleep_after)) }
                    SegmentedButton(selected = at, onClick = { at = true }, shape = SegmentedButtonDefaults.itemShape(1, 2)) { Text(stringResource(R.string.sleep_at)) }
                }
                if (at) {
                    TimeInput(clock, modifier = Modifier.align(Alignment.CenterHorizontally))
                } else {
                    Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        OutlinedTextField(
                            hours, { hours = it.filter(Char::isDigit).take(2) }, label = { Text(stringResource(R.string.hours)) },
                            singleLine = true, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), modifier = Modifier.weight(1f).testTag("sleep hours"),
                        )
                        OutlinedTextField(
                            minutes, { minutes = it.filter(Char::isDigit).take(4) }, label = { Text(stringResource(R.string.minutes)) },
                            singleLine = true, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), modifier = Modifier.weight(1f).testTag("sleep minutes"),
                        )
                    }
                    Text(
                        stringResource(R.string.sleep_after_hint),
                        style = MaterialTheme.typography.bodySmall,
                        color = if (total > SleepTimer.MAX_MINUTES) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        },
        confirmButton = {
            TextButton(enabled = valid, onClick = {
                if (at) SleepTimer.pauseAt(clock.hour, clock.minute) else SleepTimer.pauseIn(total)
                onSet()
            }) { Text(stringResource(R.string.set)) }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}
