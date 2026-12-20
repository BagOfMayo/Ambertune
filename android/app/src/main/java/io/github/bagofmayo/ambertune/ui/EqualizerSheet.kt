package io.github.bagofmayo.ambertune.ui

import io.github.bagofmayo.ambertune.ui.theme.ambertuneSwitchColors
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectVerticalDragGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.setProgress
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.playback.SoundControl
import io.github.bagofmayo.ambertune.playback.SoundSettings
import kotlin.math.abs
import kotlin.math.roundToInt

/** The equalizer, sliding up from the bottom (on the PC it slides in at the bottom right). Changes are heard at once. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun EqualizerSheet(
    sound: SoundSettings,
    onChange: (SoundSettings) -> Unit,
    onDismiss: () -> Unit,
    /** The playing song's name (null: no song): then the settings can be for it only, as on the PC. */
    songTitle: String? = null,
    forThisSong: Boolean = false,
    onForThisSong: (Boolean) -> Unit = {},
) {
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = MaterialTheme.colorScheme.surfaceBright,
    ) {
        Column(Modifier.navigationBarsPadding()) {
            EqualizerPanel(sound, onChange)
            if (songTitle != null) ScopeChoice(songTitle, forThisSong, onForThisSong)
        }
    }
}

/** Whom the settings are for: every song (but songs with their own), or only the playing song (as on the PC). */
@Composable
private fun ScopeChoice(songTitle: String, forThisSong: Boolean, onChoose: (Boolean) -> Unit) {
    Column(Modifier.fillMaxWidth().padding(start = 8.dp, end = 20.dp, bottom = 16.dp)) {
        ScopeWay(stringResource(R.string.save_for_every_song), stringResource(R.string.save_for_every_song_text), !forThisSong, "every song") { onChoose(false) }
        ScopeWay(stringResource(R.string.save_for_this_song), stringResource(R.string.save_for_this_song_text, songTitle), forThisSong, "this song") { onChoose(true) }
    }
}

@Composable
private fun ScopeWay(title: String, text: String, selected: Boolean, tag: String, onSelect: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().selectable(selected, role = androidx.compose.ui.semantics.Role.RadioButton, onClick = onSelect).padding(vertical = 6.dp).testTag(tag),
        verticalAlignment = Alignment.Top,
    ) {
        androidx.compose.material3.RadioButton(selected = selected, onClick = null, modifier = Modifier.padding(horizontal = 12.dp))
        Column {
            Text(title, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium, color = MaterialTheme.colorScheme.onSurface)
            Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 2, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
        }
    }
}

@Composable
fun EqualizerPanel(sound: SoundSettings, onChange: (SoundSettings) -> Unit, modifier: Modifier = Modifier) {
    val colors = MaterialTheme.colorScheme
    // While a slider is dragged it's heard at once; it's saved when let go.
    var dragged by remember { mutableStateOf<SoundSettings?>(null) }
    val shown = dragged ?: sound
    Column(modifier.fillMaxWidth().padding(horizontal = 20.dp).padding(bottom = 16.dp).testTag("equalizer")) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.equalizer), style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold, color = colors.onSurface, modifier = Modifier.weight(1f))
            OutlinedButton(onClick = { onChange(shown.copy(gains = List(10) { 0.0 })) }) { Text(stringResource(R.string.equalizer_reset)) }
        }
        Spacer(Modifier.height(8.dp))
        LabeledSwitch(stringResource(R.string.equalizer_switch), shown.equalizerOn, "equalizer on") { onChange(shown.copy(equalizerOn = it)) }
        LabeledSwitch(stringResource(R.string.mono), shown.mono, "mono") { onChange(shown.copy(mono = it)) }
        PresetPicker(shown) { gains -> onChange(shown.copy(equalizerOn = true, gains = gains)) }
        Spacer(Modifier.height(8.dp))
        Row(Modifier.fillMaxWidth().alpha(if (shown.equalizerOn) 1f else 0.5f)) {
            // The scale on the left.
            Column(Modifier.height(BAND_HEIGHT + 40.dp).padding(end = 6.dp), horizontalAlignment = Alignment.End) {
                Spacer(Modifier.height(20.dp))
                Box(Modifier.height(BAND_HEIGHT)) {
                    Text("+12 dB", fontSize = 11.sp, color = colors.onSurfaceVariant, modifier = Modifier.align(Alignment.TopEnd))
                    Text("0", fontSize = 11.sp, color = colors.onSurfaceVariant, modifier = Modifier.align(Alignment.CenterEnd))
                    Text("−12 dB", fontSize = 11.sp, color = colors.onSurfaceVariant, modifier = Modifier.align(Alignment.BottomEnd))
                }
            }
            for (band in 0 until 10) {
                BandSlider(
                    frequency = SoundSettings.FREQUENCIES[band],
                    gain = shown.gain(band),
                    onDrag = { gain ->
                        val next = shown.copy(gains = List(10) { if (it == band) gain else shown.gain(it) })
                        dragged = next
                        SoundControl.apply(next) // heard at once
                    },
                    onDone = {
                        dragged?.let(onChange)
                        dragged = null
                    },
                    modifier = Modifier.weight(1f),
                )
            }
        }
    }
}

private val BAND_HEIGHT = 200.dp

@Composable
private fun LabeledSwitch(label: String, checked: Boolean, tag: String, onChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().height(48.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(label, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.Medium, color = MaterialTheme.colorScheme.onSurface, modifier = Modifier.weight(1f))
        Switch(checked = checked, onCheckedChange = onChange, colors = ambertuneSwitchColors(), modifier = Modifier.testTag(tag))
    }
}

@Composable
private fun PresetPicker(sound: SoundSettings, onPick: (List<Double>) -> Unit) {
    var open by remember { mutableStateOf(false) }
    val current = SoundSettings.presetName(sound.gains)
    Box {
        TextButton(onClick = { open = true }) {
            Text(stringResource(R.string.preset) + ": ", color = MaterialTheme.colorScheme.onSurfaceVariant)
            Text(current, fontWeight = FontWeight.SemiBold, color = MaterialTheme.colorScheme.onSurface)
            Icon(painterResource(R.drawable.ic_expand_more), null, Modifier.size(20.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
            for ((name, gains) in SoundSettings.PRESETS) {
                val picked = name == current
                DropdownMenuItem(
                    text = { Text(name, color = if (picked) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurface, fontWeight = if (picked) FontWeight.SemiBold else FontWeight.Normal) },
                    leadingIcon = {
                        if (picked) Icon(painterResource(R.drawable.ic_check), null, tint = MaterialTheme.colorScheme.primary) else Spacer(Modifier.size(24.dp))
                    },
                    onClick = {
                        open = false
                        onPick(gains)
                    },
                )
            }
        }
    }
}

/** One band: its gain above, a slider from -12 to +12 dB (half-dB steps), and its frequency below. */
@Composable
private fun BandSlider(frequency: Int, gain: Double, onDrag: (Double) -> Unit, onDone: () -> Unit, modifier: Modifier = Modifier) {
    val colors = MaterialTheme.colorScheme
    val name = if (frequency >= 1000) "${frequency / 1000}k" else frequency.toString()
    val gainText = when {
        abs(gain) < 0.05 -> "0"
        gain > 0 -> "+" + format(gain)
        else -> "−" + format(-gain)
    }
    val drag by rememberUpdatedState(onDrag)
    val done by rememberUpdatedState(onDone)
    val label = stringResource(R.string.band_label, if (frequency >= 1000) "${frequency / 1000} kHz" else "$frequency Hz", gainText)
    fun gainAt(y: Float, height: Float): Double {
        val fraction = (y / height).coerceIn(0f, 1f)
        val raw = SoundSettings.MAX_GAIN - fraction * 2 * SoundSettings.MAX_GAIN
        return (raw * 2).roundToInt() / 2.0
    }
    Column(modifier, horizontalAlignment = Alignment.CenterHorizontally) {
        Text(gainText, fontSize = 11.sp, color = if (abs(gain) < 0.05) colors.onSurfaceVariant else colors.primary, textAlign = TextAlign.Center, modifier = Modifier.height(20.dp))
        Box(
            Modifier
                .height(BAND_HEIGHT)
                .fillMaxWidth()
                .testTag("band $frequency")
                .semantics {
                    contentDescription = label
                    progressBarRangeInfo = ProgressBarRangeInfo(gain.toFloat(), -12f..12f, steps = 47)
                    setProgress { target ->
                        onDrag((target.coerceIn(-12f, 12f) * 2).roundToInt() / 2.0)
                        onDone()
                        true
                    }
                }
                .pointerInput(Unit) {
                    detectVerticalDragGestures(
                        onDragStart = { drag(gainAt(it.y, size.height.toFloat())) },
                        onDragEnd = { done() },
                        onDragCancel = { done() },
                    ) { change, _ ->
                        change.consume()
                        drag(gainAt(change.position.y, size.height.toFloat()))
                    }
                }
                .pointerInput(Unit) {
                    detectTapGestures { offset ->
                        drag(gainAt(offset.y, size.height.toFloat()))
                        done()
                    }
                }
                .drawBehind {
                    val track = 4.dp.toPx()
                    val x = size.width / 2
                    val middle = size.height / 2
                    val y = (size.height * (1 - (gain + SoundSettings.MAX_GAIN) / (2 * SoundSettings.MAX_GAIN))).toFloat()
                    drawRoundRect(colors.onSurface.copy(alpha = 0.16f), Offset(x - track / 2, 0f), Size(track, size.height), CornerRadius(track / 2))
                    drawLine(colors.onSurfaceVariant.copy(alpha = 0.5f), Offset(x - 8.dp.toPx(), middle), Offset(x + 8.dp.toPx(), middle), 1.dp.toPx())
                    val top = minOf(y, middle)
                    drawRoundRect(colors.primary, Offset(x - track / 2, top), Size(track, abs(y - middle)), CornerRadius(track / 2))
                    drawCircle(colors.primary, 9.dp.toPx(), Offset(x, y))
                },
        )
        Text(name, fontSize = 11.sp, color = colors.onSurfaceVariant, modifier = Modifier.height(20.dp).padding(top = 4.dp))
    }
}

private fun format(value: Double): String = if (value % 1.0 == 0.0) value.toInt().toString() else "%.1f".format(value)
