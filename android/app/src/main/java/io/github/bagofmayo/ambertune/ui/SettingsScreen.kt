package io.github.bagofmayo.ambertune.ui

import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.input.pointer.pointerInput
import io.github.bagofmayo.ambertune.ui.theme.AccentPalette
import io.github.bagofmayo.ambertune.ui.theme.AppTheme
import io.github.bagofmayo.ambertune.ui.theme.ambertuneSwitchColors
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Slider
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.library.FileNamePattern
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.material3.OutlinedTextField
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import io.github.bagofmayo.ambertune.playback.PlaybackPrefs
import io.github.bagofmayo.ambertune.playback.SilenceLevel
import io.github.bagofmayo.ambertune.playback.SoundSettings
import kotlin.math.roundToInt
import kotlinx.coroutines.launch
import androidx.compose.foundation.layout.offset
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInParent

/** The phone's media volume, for the silence level's line and its speaker button. */
data class PhoneVolumeNow(val turnedDownDb: Double = 0.0, val off: Boolean = false)

/**
 * Settings: Playback (Skip silence between songs, the crossfade), Sound (the equalizer, mono), Appearance (the
 * cover's colour) and Backup and restore. Each section with settings ends with Reset to defaults; an option's own
 * options are inside it.
 */
@Composable
fun SettingsScreen(
    prefs: PlaybackPrefs,
    volume: PhoneVolumeNow,
    onChange: (PlaybackPrefs) -> Unit,
    onPreview: (level: Int) -> Unit,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
    backup: BackupSectionState = BackupSectionState(),
    backupActions: BackupActions? = null,
    /** How "Save and rename file" names files, and changing it (null: the section isn't shown). */
    renamePattern: String? = null,
    onRenamePattern: (String) -> Unit = {},
    /** The phone's own accent colour (Android 12 and later), for "Phone's colour"; null: not offered. */
    phoneAccent: Color? = null,
    /** Help: the tour again, and Report a problem (null: the section isn't shown). */
    help: HelpActions? = null,
    /** Your PC: the paired PCs and pairing (null: the section isn't shown). */
    pairing: PairingActions? = null,
    pcs: List<io.github.bagofmayo.ambertune.pairing.PairedPc> = emptyList(),
    pcStatus: Map<String, io.github.bagofmayo.ambertune.pairing.PcStatus> = emptyMap(),
    /** Every section open at the start (the tests' pictures); else they start folded, as on the PC. */
    allOpen: Boolean = false,
) = androidx.compose.runtime.CompositionLocalProvider(LocalSectionsOpen provides allOpen) {
    val colors = MaterialTheme.colorScheme
    val defaults = PlaybackPrefs()
    Surface(modifier.fillMaxSize().testTag("settings"), color = colors.background) {
        Column(Modifier.fillMaxSize().statusBarsPadding()) {
            Row(Modifier.fillMaxWidth().height(64.dp).padding(start = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = onBack) { Icon(painterResource(R.drawable.ic_arrow_back), stringResource(R.string.back)) }
                Spacer(Modifier.width(4.dp))
                Text(stringResource(R.string.settings), style = MaterialTheme.typography.titleLarge, color = colors.onBackground)
            }
            val scroll = rememberScrollState()
            val pins = remember { SectionPins() }
            Box(Modifier.fillMaxSize()) {
            androidx.compose.runtime.CompositionLocalProvider(LocalSectionPins provides pins) {
            Column(
                Modifier
                    .fillMaxSize()
                    .verticalScroll(scroll)
                    .navigationBarsPadding()
                    .padding(horizontal = 16.dp)
                    .padding(bottom = 24.dp),
            ) {
                Section(
                    stringResource(R.string.section_appearance),
                    first = true,
                    onReset = {
                        onChange(prefs.copy(coverColours = defaults.coverColours, glowOff = defaults.glowOff, theme = defaults.theme, accent = defaults.accent, accentTitles = defaults.accentTitles, accentTitlesOff = defaults.accentTitlesOff))
                    },
                ) {
                    GroupTitle(stringResource(R.string.theme_title), stringResource(R.string.theme_text))
                    VolumeWay(stringResource(R.string.theme_dark), stringResource(R.string.theme_dark_text), prefs.theme == AppTheme.Dark, "theme dark") {
                        onChange(prefs.copy(theme = AppTheme.Dark))
                    }
                    VolumeWay(stringResource(R.string.theme_light), stringResource(R.string.theme_light_text), prefs.theme == AppTheme.Light, "theme light") {
                        onChange(prefs.copy(theme = AppTheme.Light))
                    }
                    VolumeWay(stringResource(R.string.theme_phone), stringResource(R.string.theme_phone_text), prefs.theme == AppTheme.System, "theme phone") {
                        onChange(prefs.copy(theme = AppTheme.System))
                    }
                    Divider()
                    AccentOptions(prefs.accent, phoneAccent) { onChange(prefs.copy(accent = it)) }
                    Divider()
                    SwitchOption(
                        title = stringResource(R.string.cover_colours),
                        text = stringResource(R.string.cover_colours_text),
                        checked = prefs.coverColours,
                        onCheckedChange = { onChange(prefs.copy(coverColours = it)) },
                        tag = "cover colours",
                    ) {
                        // Each place, as the PC's ticks; only while the parent is on.
                        GlowPlaces(prefs.glowOff, enabled = prefs.coverColours) { onChange(prefs.copy(glowOff = it)) }
                    }
                    Divider()
                    SwitchOption(
                        title = stringResource(R.string.accent_titles),
                        text = stringResource(R.string.accent_titles_text),
                        checked = prefs.accentTitles,
                        onCheckedChange = { onChange(prefs.copy(accentTitles = it)) },
                        tag = "accent titles",
                    ) {
                        // Each place; only while the parent is on.
                        TitlePlaces(prefs.accentTitlesOff, enabled = prefs.accentTitles) { onChange(prefs.copy(accentTitlesOff = it)) }
                    }
                }
                Section(
                    stringResource(R.string.section_playback),
                    onReset = {
                        onChange(
                            prefs.copy(
                                evenVolume = defaults.evenVolume,
                                skipSilence = defaults.skipSilence,
                                silenceLevel = defaults.silenceLevel,
                                silenceFollowsVolume = defaults.silenceFollowsVolume,
                                crossfadeSeconds = defaults.crossfadeSeconds,
                                crossfadeKeepAlbums = defaults.crossfadeKeepAlbums,
                            ),
                        )
                    },
                ) {
                    GroupTitle(stringResource(R.string.volume_title), stringResource(R.string.volume_text))
                    VolumeWay(stringResource(R.string.even_volume), stringResource(R.string.even_volume_text), prefs.evenVolume, "even volume") {
                        onChange(prefs.copy(evenVolume = true))
                    }
                    VolumeWay(stringResource(R.string.as_recorded), stringResource(R.string.as_recorded_text), !prefs.evenVolume, "as recorded") {
                        onChange(prefs.copy(evenVolume = false))
                    }
                    Divider()
                    GroupTitle(stringResource(R.string.song_starts_ends), stringResource(R.string.song_starts_ends_text))
                    SwitchOption(
                        title = stringResource(R.string.skip_silence),
                        text = stringResource(R.string.skip_silence_text),
                        checked = prefs.skipSilence,
                        onCheckedChange = { onChange(prefs.copy(skipSilence = it)) },
                        tag = "skip silence",
                    ) {
                        SilenceLevelRow(prefs, volume, enabled = prefs.skipSilence, onChange = onChange, onPreview = onPreview)
                        SwitchOption(
                            title = stringResource(R.string.count_phone_volume),
                            text = stringResource(R.string.count_phone_volume_text),
                            checked = prefs.silenceFollowsVolume,
                            enabled = prefs.skipSilence,
                            onCheckedChange = { onChange(prefs.copy(silenceFollowsVolume = it)) },
                            tag = "count volume",
                        )
                    }
                    Divider()
                    CrossfadeOption(prefs, onChange)
                }
                if (renamePattern != null) {
                    var typed by remember(renamePattern) { mutableStateOf(renamePattern) }
                    Section(
                        stringResource(R.string.section_renaming),
                        onReset = {
                            typed = FileNamePattern.DEFAULT
                            onRenamePattern(FileNamePattern.DEFAULT)
                        },
                    ) {
                        RenamingOptions(typed) {
                            typed = it
                            if (FileNamePattern.validate(it) == null) onRenamePattern(it.trim())
                        }
                    }
                }
                if (backupActions != null) {
                    Section(stringResource(R.string.section_backup), onReset = null) { BackupOptions(backup, backupActions) }
                }
                if (pairing != null) {
                    Section(stringResource(R.string.section_your_pc), onReset = null) { YourPcOptions(pcs, pcStatus, pairing) }
                }
                if (help != null) {
                    Section(stringResource(R.string.section_help), onReset = null) { HelpOptions(help) }
                }
            }
            }
            PinnedSection(pins, scroll)
            }
        }
    }
}

/** The accent colour, as on the PC: gold, the presets, the phone's colour, or any colour (a hue strip and a code). */
@Composable
private fun AccentOptions(accent: String, phone: Color?, onChange: (String) -> Unit) {
    val colors = MaterialTheme.colorScheme
    val dark = colors.background.luminance() < 0.5f
    GroupTitle(stringResource(R.string.accent_title), stringResource(R.string.accent_text))
    var customOpen by remember { mutableStateOf(AccentPalette.isCustom(accent)) }
    val choices = buildList {
        for (preset in AccentPalette.presets) add(Triple(preset.key, preset.name, AccentPalette.shown(preset.key, dark)))
        if (phone != null) add(Triple(AccentPalette.PHONE, stringResource(R.string.accent_phone), AccentPalette.shown(AccentPalette.PHONE, dark, phone)))
    }
    androidx.compose.foundation.layout.FlowRow(
        Modifier.fillMaxWidth().padding(top = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(10.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        for ((key, name, shade) in choices) {
            Swatch(shade, name, selected = !customOpen && accent == key) {
                customOpen = false
                onChange(key)
            }
        }
        val customShade = if (AccentPalette.isCustom(accent)) AccentPalette.shown(accent, dark) else null
        Swatch(customShade, stringResource(R.string.accent_custom), selected = customOpen, rainbow = customShade == null) {
            customOpen = true
            if (!AccentPalette.isCustom(accent)) onChange(AccentPalette.toHex(AccentPalette.base(accent, phone))) // from the colour showing now
        }
    }
    if (customOpen) CustomAccent(accent, onChange)
}

@Composable
private fun Swatch(color: Color?, name: String, selected: Boolean, rainbow: Boolean = false, onClick: () -> Unit) {
    val ring = MaterialTheme.colorScheme.onSurface
    Box(
        Modifier
            .size(40.dp)
            .clip(CircleShape)
            .then(if (selected) Modifier.border(3.dp, ring, CircleShape) else Modifier)
            .padding(if (selected) 5.dp else 0.dp)
            .clip(CircleShape)
            .background(
                if (rainbow) androidx.compose.ui.graphics.Brush.sweepGradient((0..6).map { AccentPalette.fromHue(it * 60.0) })
                else androidx.compose.ui.graphics.SolidColor(color ?: Color.Gray),
            )
            .selectable(selected, role = androidx.compose.ui.semantics.Role.RadioButton, onClick = onClick)
            .semantics { contentDescription = name }
            .testTag("accent $name"),
    )
}

/** Any colour: drag along the colours, or type a colour code (as on the PC). */
@Composable
private fun CustomAccent(accent: String, onChange: (String) -> Unit) {
    val colors = MaterialTheme.colorScheme
    val current = AccentPalette.parse(accent) ?: AccentPalette.presets[0].dark
    var hue by remember(accent) { mutableStateOf(AccentPalette.hueOf(current).toFloat()) }
    var code by remember(accent) { mutableStateOf(accent.uppercase()) }
    Column(Modifier.fillMaxWidth().padding(top = 12.dp)) {
        Box(
            Modifier
                .fillMaxWidth()
                .height(28.dp)
                .clip(RoundedCornerShape(14.dp))
                .background(androidx.compose.ui.graphics.Brush.horizontalGradient((0..12).map { AccentPalette.fromHue(it * 30.0) }))
                .testTag("hue strip")
                .pointerInput(Unit) {
                    detectTapGestures { offset ->
                        hue = (offset.x / size.width * 360).coerceIn(0f, 359.9f)
                        onChange(AccentPalette.toHex(AccentPalette.fromHue(hue.toDouble())))
                    }
                }
                .pointerInput(Unit) {
                    detectHorizontalDragGestures(onDragEnd = { onChange(AccentPalette.toHex(AccentPalette.fromHue(hue.toDouble()))) }) { change, _ ->
                        change.consume()
                        hue = (change.position.x / size.width * 360).coerceIn(0f, 359.9f)
                    }
                }
                .drawWithContent {
                    drawContent()
                    val x = hue / 360f * size.width
                    drawCircle(Color.White, size.height / 2 - 2.dp.toPx(), androidx.compose.ui.geometry.Offset(x.coerceIn(size.height / 2, size.width - size.height / 2), size.height / 2), style = androidx.compose.ui.graphics.drawscope.Stroke(3.dp.toPx()))
                },
        )
        OutlinedTextField(
            value = code,
            onValueChange = { text ->
                code = text.take(7)
                AccentPalette.parse(code)?.takeIf { code.trim().trimStart('#').length == 6 }?.let { onChange(AccentPalette.toHex(it)) }
            },
            label = { Text(stringResource(R.string.accent_code)) },
            singleLine = true,
            modifier = Modifier.padding(top = 10.dp).width(180.dp).testTag("accent code"),
        )
        Text(stringResource(R.string.accent_custom_text), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 4.dp))
    }
}

/** Renaming song files, as on the PC: the pattern, Default, a button per field, and what's wrong with it. */
@Composable
private fun RenamingOptions(pattern: String, onChange: (String) -> Unit) {
    val colors = MaterialTheme.colorScheme
    var field by remember { mutableStateOf(TextFieldValue(pattern, TextRange(pattern.length))) }
    if (field.text != pattern) field = TextFieldValue(pattern, TextRange(pattern.length))
    Text(stringResource(R.string.rename_text), style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 8.dp))
    Row(Modifier.padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
        OutlinedTextField(
            value = field,
            onValueChange = {
                field = it
                onChange(it.text)
            },
            label = { Text(stringResource(R.string.rename_pattern)) },
            singleLine = true,
            isError = FileNamePattern.validate(pattern) != null,
            modifier = Modifier.weight(1f).testTag("rename pattern"),
        )
        Spacer(Modifier.width(8.dp))
        OutlinedButton(onClick = { onChange(FileNamePattern.DEFAULT) }, enabled = pattern.trim() != FileNamePattern.DEFAULT) {
            Text(stringResource(R.string.rename_default))
        }
    }
    // Each button puts its field where the cursor is.
    FlowRow(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        val labels = mapOf(
            "artist" to R.string.smart_artist, "title" to R.string.detail_title, "album" to R.string.detail_album,
            "albumartist" to R.string.detail_album_artist, "track" to R.string.field_track_number, "disc" to R.string.field_disc_number,
            "year" to R.string.detail_year, "genre" to R.string.detail_genre,
        )
        for (name in FileNamePattern.FIELDS) {
            OutlinedButton(
                onClick = {
                    val token = "{$name}"
                    val start = field.selection.min
                    val text = field.text.substring(0, start) + token + field.text.substring(field.selection.max)
                    field = TextFieldValue(text, TextRange(start + token.length))
                    onChange(text)
                },
                contentPadding = PaddingValues(horizontal = 10.dp, vertical = 0.dp),
                modifier = Modifier.height(32.dp),
            ) { Text(stringResource(labels.getValue(name)), style = MaterialTheme.typography.labelMedium) }
        }
    }
    val problem = when (val p = FileNamePattern.validate(pattern)) {
        null -> null
        FileNamePattern.Problem.Empty -> stringResource(R.string.rename_problem_empty)
        FileNamePattern.Problem.CloseWithoutOpen -> stringResource(R.string.rename_problem_close)
        FileNamePattern.Problem.OpenWithoutClose -> stringResource(R.string.rename_problem_open)
        is FileNamePattern.Problem.UnknownField -> stringResource(R.string.rename_problem_unknown, p.field, FileNamePattern.FIELDS.joinToString(" ") { "{$it}" })
        FileNamePattern.Problem.NoTitle -> stringResource(R.string.rename_problem_title)
        is FileNamePattern.Problem.BadCharacters -> stringResource(R.string.rename_problem_characters, p.characters)
    }
    if (problem != null) Text(problem, style = MaterialTheme.typography.bodyMedium, color = colors.error, modifier = Modifier.padding(top = 2.dp).testTag("rename problem"))
    Text(stringResource(R.string.rename_note), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant, modifier = Modifier.padding(top = 4.dp, bottom = 4.dp))
}

private val LocalSectionsOpen = androidx.compose.runtime.compositionLocalOf { false }

/**
 * A section: its name with an arrow (tap to open or fold it, as on the PC; folded at first), its options on a card,
 * and Reset to defaults at its bottom (when it has settings).
 */
@Composable
private fun Section(title: String, onReset: (() -> Unit)?, first: Boolean = false, content: @Composable ColumnScope.() -> Unit) {
    val colors = MaterialTheme.colorScheme
    val startOpen = LocalSectionsOpen.current
    var open by androidx.compose.runtime.saveable.rememberSaveable(title) { mutableStateOf(startOpen) }
    val pins = LocalSectionPins.current
    androidx.compose.runtime.DisposableEffect(pins, title) {
        pins?.folds?.set(title) { open = false }
        onDispose {
            pins?.folds?.remove(title)
            pins?.places?.remove(title)
        }
    }
    Column(
        Modifier.onGloballyPositioned { c ->
            // Where the section is in the list (not moved by scrolling), for the header pinned at the top.
            val top = c.positionInParent().y
            val place = SectionPlace(top, top + c.size.height, open)
            if (pins != null && pins.places[title] != place) pins.places[title] = place
        },
    ) {
        // A thin line between sections, as on the PC.
        if (!first) HorizontalDivider(color = colors.outlineVariant, modifier = Modifier.padding(top = 8.dp))
        SectionHeader(title, open, lit = open && pins?.lit == title, Modifier.padding(top = if (first) 8.dp else 0.dp).testTag("section $title")) {
            open = !open
            pins?.lit = title
        }
        if (open) Surface(color = colors.surfaceContainer, shape = RoundedCornerShape(16.dp), modifier = Modifier.fillMaxWidth().padding(bottom = 8.dp)) {
            Column(Modifier.padding(horizontal = 16.dp, vertical = 8.dp)) {
                content()
                if (onReset != null) {
                    Divider()
                    OutlinedButton(onClick = onReset, modifier = Modifier.padding(vertical = 8.dp)) {
                        Text(stringResource(R.string.reset_to_defaults))
                    }
                }
            }
        }
    }
}

/** A section's name with its arrow: tap to open or fold it. Gold while it's the one opened last and still open. */
@Composable
private fun SectionHeader(title: String, open: Boolean, lit: Boolean, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    val turn by androidx.compose.animation.core.animateFloatAsState(if (open) 180f else 0f, label = "arrow")
    Row(
        modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(12.dp))
            .clickable(onClickLabel = stringResource(if (open) R.string.fold_section else R.string.open_section), onClick = onClick)
            .padding(start = 4.dp, end = 8.dp)
            .height(52.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(
            title,
            style = MaterialTheme.typography.titleMedium,
            fontWeight = FontWeight.SemiBold,
            color = if (lit) colors.primary else colors.onSurface,
            modifier = Modifier.weight(1f),
        )
        Icon(
            painterResource(R.drawable.ic_expand_more),
            null,
            tint = if (lit) colors.primary else colors.onSurfaceVariant,
            modifier = Modifier.size(24.dp).graphicsLayer { rotationZ = turn },
        )
    }
}

/** Where a section is in the settings list (top and bottom, in the list's own pixels) and whether it's open. */
private data class SectionPlace(val top: Float, val bottom: Float, val open: Boolean)

private class SectionPins {
    val places = androidx.compose.runtime.mutableStateMapOf<String, SectionPlace>()
    val folds = HashMap<String, () -> Unit>()
    /** The section opened last: its name is gold while it's open, also while its settings are changed. */
    var lit by mutableStateOf<String?>(null)
}

private val LocalSectionPins = androidx.compose.runtime.compositionLocalOf<SectionPins?> { null }

/**
 * The open section you're scrolling through (its header gone off the top) keeps its header pinned at the top,
 * so it can be folded without scrolling back up; the next section's line pushes it away, as a list's headers do.
 */
@Composable
private fun androidx.compose.foundation.layout.BoxScope.PinnedSection(pins: SectionPins, scroll: androidx.compose.foundation.ScrollState) {
    val density = androidx.compose.ui.platform.LocalDensity.current
    val headerPx = with(density) { 52.dp.toPx() }
    val pinned by remember(pins) {
        androidx.compose.runtime.derivedStateOf {
            val y = scroll.value
            pins.places.entries.firstOrNull { (_, p) -> p.open && p.top + headerPx / 2 < y && p.bottom - headerPx > y }?.toPair()
        }
    }
    val (title, place) = pinned ?: return
    val scope = androidx.compose.runtime.rememberCoroutineScope()
    val colors = MaterialTheme.colorScheme
    Column(
        Modifier
            .align(Alignment.TopCenter)
            .fillMaxWidth()
            .offset { androidx.compose.ui.unit.IntOffset(0, minOf(0f, place.bottom - scroll.value - headerPx).roundToInt()) }
            .background(colors.background)
            .padding(horizontal = 16.dp)
            .testTag("pinned section"),
    ) {
        SectionHeader(title, open = true, lit = pins.lit == title) {
            pins.lit = title
            pins.folds[title]?.invoke()
            scope.launch { scroll.scrollTo(place.top.roundToInt()) } // the folded section's name at the top, where you were
        }
        HorizontalDivider(color = colors.outlineVariant)
    }
}

@Composable
private fun Divider() = HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant, modifier = Modifier.padding(vertical = 4.dp))

@Composable
private fun VolumeWay(title: String, text: String, selected: Boolean, tag: String, onSelect: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().selectable(selected, role = androidx.compose.ui.semantics.Role.RadioButton, onClick = onSelect).padding(vertical = 8.dp).testTag(tag),
        verticalAlignment = Alignment.Top,
    ) {
        androidx.compose.material3.RadioButton(selected = selected, onClick = null, modifier = Modifier.padding(end = 12.dp, top = 2.dp))
        Column {
            Text(title, style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.onSurface)
            Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
private fun GroupTitle(title: String, text: String) {
    Column(Modifier.padding(top = 8.dp, bottom = 4.dp)) {
        Text(title, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold, color = MaterialTheme.colorScheme.onSurface)
        Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

/** An option with a switch. Its own options ([body]) are inside it, under its text, and work only while it's on. */
@Composable
private fun SwitchOption(
    title: String,
    text: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit,
    enabled: Boolean = true,
    tag: String? = null,
    body: (@Composable ColumnScope.() -> Unit)? = null,
) {
    val colors = MaterialTheme.colorScheme
    Column(Modifier.fillMaxWidth().alpha(if (enabled) 1f else 0.45f)) {
        Row(
            Modifier
                .fillMaxWidth()
                .clickable(enabled = enabled) { onCheckedChange(!checked) }
                .padding(vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(Modifier.weight(1f)) {
                Text(title, style = MaterialTheme.typography.titleMedium, color = colors.onSurface)
                Text(text, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
            }
            Spacer(Modifier.width(12.dp))
            Switch(
                checked = checked,
                onCheckedChange = onCheckedChange,
                enabled = enabled,
                colors = ambertuneSwitchColors(),
                modifier = if (tag != null) Modifier.testTag(tag) else Modifier,
            )
        }
        if (body != null) SubOptions(Modifier.padding(bottom = 8.dp), body)
    }
}

private val GLOW_NAMES = listOf(
    io.github.bagofmayo.ambertune.playback.GlowPlace.MiniPlayer to R.string.glow_mini_player,
    io.github.bagofmayo.ambertune.playback.GlowPlace.FullPlayer to R.string.glow_full_player,
    io.github.bagofmayo.ambertune.playback.GlowPlace.PlayingSong to R.string.glow_playing_song,
    io.github.bagofmayo.ambertune.playback.GlowPlace.SongPages to R.string.glow_song_pages,
    io.github.bagofmayo.ambertune.playback.GlowPlace.Albums to R.string.glow_albums,
    io.github.bagofmayo.ambertune.playback.GlowPlace.Playlists to R.string.glow_playlists,
    io.github.bagofmayo.ambertune.playback.GlowPlace.Artists to R.string.glow_artists,
)

/** Where the cover's colour glows: a tick for each place (the mini player's can be turned off on its own). */
@Composable
private fun GlowPlaces(
    off: Set<io.github.bagofmayo.ambertune.playback.GlowPlace>,
    enabled: Boolean,
    onChange: (Set<io.github.bagofmayo.ambertune.playback.GlowPlace>) -> Unit,
) {
    FlowRow(
        Modifier.fillMaxWidth().padding(top = 4.dp).alpha(if (enabled) 1f else 0.45f),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        for ((place, name) in GLOW_NAMES) {
            val on = place !in off
            androidx.compose.material3.FilterChip(
                selected = on,
                onClick = { onChange(if (on) off + place else off - place) },
                enabled = enabled,
                label = { Text(stringResource(name)) },
                leadingIcon = if (on) {
                    { Icon(painterResource(R.drawable.ic_check), null, Modifier.size(18.dp)) }
                } else null,
                modifier = Modifier.testTag("glow ${place.name}"),
            )
        }
    }
}

@Composable
private fun TitlePlaces(
    off: Set<io.github.bagofmayo.ambertune.playback.TitlePlace>,
    enabled: Boolean,
    onChange: (Set<io.github.bagofmayo.ambertune.playback.TitlePlace>) -> Unit,
) {
    FlowRow(
        Modifier.fillMaxWidth().padding(top = 4.dp).alpha(if (enabled) 1f else 0.45f),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        for ((place, name) in listOf(
            io.github.bagofmayo.ambertune.playback.TitlePlace.SongLists to R.string.accent_titles_lists,
            io.github.bagofmayo.ambertune.playback.TitlePlace.SongPage to R.string.accent_titles_page,
            io.github.bagofmayo.ambertune.playback.TitlePlace.AlbumPage to R.string.accent_titles_album,
        )) {
            val on = place !in off
            androidx.compose.material3.FilterChip(
                selected = on,
                onClick = { onChange(if (on) off + place else off - place) },
                enabled = enabled,
                label = { Text(stringResource(name)) },
                leadingIcon = if (on) {
                    { Icon(painterResource(R.drawable.ic_check), null, Modifier.size(18.dp)) }
                } else null,
                modifier = Modifier.testTag("accent title ${place.name}"),
            )
        }
    }
}

/** An option's own options, inside it: indented, with a line down their left side. */
@Composable
private fun SubOptions(modifier: Modifier = Modifier, content: @Composable ColumnScope.() -> Unit) {
    val line = MaterialTheme.colorScheme.outlineVariant
    Column(
        modifier
            .fillMaxWidth()
            .drawBehind { drawRect(line, topLeft = Offset(2.dp.toPx(), 0f), size = Size(2.dp.toPx(), size.height)) }
            .padding(start = 18.dp),
        content = content,
    )
}

/** "Silence is quieter than − [60] dB" with the preview volume button, the level's hint and what it means now. */
@Composable
private fun SilenceLevelRow(
    prefs: PlaybackPrefs,
    volume: PhoneVolumeNow,
    enabled: Boolean,
    onChange: (PlaybackPrefs) -> Unit,
    onPreview: (Int) -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    var text by remember(prefs.silenceLevel) { mutableStateOf((-prefs.silenceLevel).toString()) }
    val typed = SilenceLevel.parse(text)
    val level = typed ?: prefs.silenceLevel
    val label = stringResource(R.string.silence_level)
    Column(Modifier.fillMaxWidth().alpha(if (enabled) 1f else 0.45f)) {
        Row(Modifier.fillMaxWidth().padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(
                stringResource(R.string.silence_quieter_than),
                style = MaterialTheme.typography.bodyLarge,
                fontWeight = FontWeight.Medium,
                color = colors.onSurface,
                modifier = Modifier.weight(1f),
            )
            // The minus is written before the box: the box takes only digits.
            Text(stringResource(R.string.minus), style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.SemiBold, color = colors.onSurface)
            Spacer(Modifier.width(4.dp))
            BasicTextField(
                value = text,
                onValueChange = { new ->
                    val digits = new.filter(Char::isDigit).take(2)
                    text = digits
                    SilenceLevel.parse(digits)?.let { if (it != prefs.silenceLevel) onChange(prefs.copy(silenceLevel = it)) }
                },
                enabled = enabled,
                singleLine = true,
                textStyle = MaterialTheme.typography.bodyLarge.copy(color = colors.onSurface, textAlign = TextAlign.Center, fontWeight = FontWeight.SemiBold),
                cursorBrush = SolidColor(colors.primary),
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword, imeAction = ImeAction.Done),
                modifier = Modifier
                    .width(52.dp)
                    .border(1.dp, if (typed == null) colors.error else colors.outline, RoundedCornerShape(8.dp))
                    .background(colors.background, RoundedCornerShape(8.dp))
                    .padding(vertical = 8.dp)
                    .testTag("silence level")
                    .semantics { contentDescription = label },
            )
            Spacer(Modifier.width(6.dp))
            Text(stringResource(R.string.decibels), style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.SemiBold, color = colors.onSurface)
            IconButton(onClick = { onPreview(level) }, enabled = enabled, modifier = Modifier.testTag("preview volume")) {
                Icon(painterResource(R.drawable.ic_volume_up), stringResource(R.string.play_level_sound), tint = colors.primary)
            }
        }
        if (typed == null) {
            Text(stringResource(R.string.silence_level_error), style = MaterialTheme.typography.bodySmall, color = colors.error)
        } else {
            Text(stringResource(R.string.silence_level_hint), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
            Spacer(Modifier.height(6.dp))
            Text(
                silenceNow(level, prefs.silenceFollowsVolume, volume),
                style = MaterialTheme.typography.bodySmall,
                fontWeight = FontWeight.Medium,
                color = colors.onSurface,
                modifier = Modifier.testTag("silence now"),
            )
        }
    }
}

/** What the level means at the phone's volume now (the desktop's line under the level, with the phone's volume). */
@Composable
fun silenceNow(level: Int, followsVolume: Boolean, volume: PhoneVolumeNow): String {
    if (!followsVolume) {
        val reaches = SilenceLevel.previewReaches(level, volume.turnedDownDb)
        return if (reaches >= level) stringResource(R.string.silence_now_exact, level)
        else stringResource(R.string.silence_now_cant_reach, level, reaches)
    }
    if (volume.off) return stringResource(R.string.silence_now_off)
    val db = volume.turnedDownDb
    val now = if (db > -0.5) stringResource(R.string.silence_volume_full) else stringResource(R.string.silence_volume_db, db.roundToInt())
    val sameAbove = SilenceLevel.sameAbove(1f, db)
    return if (level > sameAbove) stringResource(R.string.silence_same_above, now, sameAbove, SilenceLevel.VOLUME_CEILING, -sameAbove)
    else stringResource(R.string.silence_skipped_below, now, SilenceLevel.heard(level, 1f, 1f, db))
}

@Composable
private fun CrossfadeOption(prefs: PlaybackPrefs, onChange: (PlaybackPrefs) -> Unit) {
    val colors = MaterialTheme.colorScheme
    val seconds = prefs.crossfadeSeconds
    val label = stringResource(R.string.crossfade_length)
    Column(Modifier.fillMaxWidth().padding(vertical = 10.dp)) {
        Text(stringResource(R.string.crossfade), style = MaterialTheme.typography.titleMedium, color = colors.onSurface)
        Text(stringResource(R.string.crossfade_text), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
        Row(verticalAlignment = Alignment.CenterVertically) {
            Slider(
                value = seconds.toFloat(),
                onValueChange = { new -> new.roundToInt().coerceIn(0, 12).let { if (it != seconds) onChange(prefs.copy(crossfadeSeconds = it)) } },
                valueRange = 0f..12f,
                steps = 11,
                modifier = Modifier.weight(1f).testTag("crossfade").semantics { contentDescription = label },
            )
            Text(
                if (seconds == 0) stringResource(R.string.crossfade_off) else stringResource(R.string.crossfade_seconds, seconds),
                style = MaterialTheme.typography.bodyLarge,
                fontWeight = FontWeight.SemiBold,
                color = colors.onSurface,
                textAlign = TextAlign.End,
                modifier = Modifier.width(52.dp),
            )
        }
        SubOptions {
            SwitchOption(
                title = stringResource(R.string.crossfade_keep_albums),
                text = stringResource(R.string.crossfade_keep_albums_text),
                checked = prefs.crossfadeKeepAlbums,
                enabled = seconds > 0,
                onCheckedChange = { onChange(prefs.copy(crossfadeKeepAlbums = it)) },
            )
        }
    }
}
