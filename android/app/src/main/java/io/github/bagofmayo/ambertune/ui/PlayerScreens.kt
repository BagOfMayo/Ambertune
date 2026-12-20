package io.github.bagofmayo.ambertune.ui

import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.basicMarquee
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectVerticalDragGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.testTag
import androidx.compose.material3.HorizontalDivider
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.setProgress
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.media3.common.Player
import io.github.bagofmayo.ambertune.R
import io.github.bagofmayo.ambertune.playback.SleepTimer
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.Song
import io.github.bagofmayo.ambertune.library.formatLength
import io.github.bagofmayo.ambertune.playback.PlayerActions
import io.github.bagofmayo.ambertune.playback.PlayerState
import io.github.bagofmayo.ambertune.playback.Progress
import io.github.bagofmayo.ambertune.playback.QueueEntry
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** Whether the screen is in the dark theme (by its background). */
@Composable
fun isDarkTheme(): Boolean = MaterialTheme.colorScheme.background.luminance() < 0.5f

/** The playing song's cover colour, made right for a glow on this theme; transparent when off or with no cover. */
@Composable
fun rememberGlow(cover: String, store: CoverStore?, enabled: Boolean): Color {
    val dark = isDarkTheme()
    val base by produceState(if (enabled) BigCovers.cachedColour(cover) else null, cover, store, enabled) {
        value = if (!enabled || cover.isEmpty() || store == null) null
        else BigCovers.cachedColour(cover) ?: withContext(Dispatchers.IO) { BigCovers.colour(store, cover) }
    }
    val target = base?.let { CoverColor.forGlow(it, dark) } ?: Color.Transparent
    val shown by animateColorAsState(target, label = "glow")
    return shown
}

/**
 * A page header's glow (as on the PC's pages): the cover's colour (an artist's picture on theirs) spreading from
 * behind the picture, whose middle is at [centerX], [centerY]. Nothing when [cover] is null (that place is unticked).
 */
@Composable
fun Modifier.pageGlow(cover: String?, store: CoverStore?, centerX: androidx.compose.ui.unit.Dp, centerY: androidx.compose.ui.unit.Dp): Modifier {
    val glow = rememberGlow(cover.orEmpty(), store, cover != null)
    val dark = isDarkTheme()
    return drawBehind {
        if (glow.alpha > 0f) {
            drawRect(
                Brush.radialGradient(
                    0f to glow.copy(alpha = glow.alpha * if (dark) 0.42f else 0.30f),
                    1f to Color.Transparent,
                    center = androidx.compose.ui.geometry.Offset(centerX.toPx(), centerY.toPx()),
                    radius = size.width * 0.8f,
                ),
            )
        }
    }
}

/** A song's big cover, or a music note on a plain tile when it has none. */
@Composable
fun BigCover(name: String, store: CoverStore?, modifier: Modifier = Modifier) {
    val bitmap by produceState(BigCovers.cached(name), name, store) {
        value = if (name.isEmpty() || store == null) null
        else BigCovers.cached(name) ?: withContext(Dispatchers.IO) { BigCovers.load(store, name) }
    }
    Box(modifier.background(MaterialTheme.colorScheme.surfaceContainerHigh), contentAlignment = Alignment.Center) {
        val image = bitmap
        if (image != null) {
            Image(image, stringResource(R.string.cover_description), Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
        } else {
            Icon(
                painterResource(R.drawable.ic_music_note),
                null,
                tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.5f),
                modifier = Modifier.fillMaxSize(0.4f),
            )
        }
    }
}

private fun QueueEntry.subtitle(): String = if (album == Song.UNKNOWN_ALBUM) artist else "$artist · $album"

/**
 * The bar at the bottom while a song is loaded: its cover, name and artist, Previous, Play/Pause, Next and the queue, and under
 * them a thin line showing where in the song it is. A tap (or a swipe up) opens the full player.
 */
@Composable
fun MiniPlayer(
    state: PlayerState,
    progress: Progress,
    covers: CoverStore?,
    glowOn: Boolean,
    actions: PlayerActions,
    onOpen: () -> Unit,
    modifier: Modifier = Modifier,
    /** Off when the tabs are under it (they take care of the phone's navigation bar). */
    insetNavigationBar: Boolean = true,
    onQueue: (() -> Unit)? = null,
) {
    val song = state.current ?: return
    val glow = rememberGlow(song.cover, covers, glowOn)
    val colors = MaterialTheme.colorScheme
    val openLabel = stringResource(R.string.open_player)
    Surface(color = colors.surfaceContainerLow, modifier = modifier.fillMaxWidth().testTag("mini player")) {
        Column(
            Modifier
                .drawBehind {
                    // The cover's colour glows from behind the cover, fading across the bar (as on the PC's player bar).
                    if (glow.alpha > 0f) {
                        drawRect(
                            Brush.horizontalGradient(
                                // Stronger than a page's glow: the bar is small.
                                0f to glow.copy(alpha = glow.alpha * if (isDarkBackground(colors.background)) 0.58f else 0.45f),
                                0.45f to glow.copy(alpha = glow.alpha * if (isDarkBackground(colors.background)) 0.28f else 0.20f),
                                0.9f to Color.Transparent,
                            ),
                        )
                    }
                }
                .then(if (insetNavigationBar) Modifier.navigationBarsPadding() else Modifier),
        ) {
            Row(
                Modifier
                    .fillMaxWidth()
                    .height(64.dp)
                    .clickable(onClickLabel = openLabel, onClick = onOpen)
                    .pointerInput(Unit) {
                        var pulled = 0f
                        detectVerticalDragGestures(onDragStart = { pulled = 0f }, onDragEnd = { if (pulled < -24.dp.toPx()) onOpen() }) { change, amount ->
                            change.consume()
                            pulled += amount
                        }
                    }
                    .padding(start = 12.dp, end = 4.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                SmallCover(song.cover, covers, size = 44.dp)
                Spacer(Modifier.width(12.dp))
                Column(Modifier.weight(1f)) {
                    Text(
                        song.title,
                        style = MaterialTheme.typography.bodyLarge,
                        fontWeight = FontWeight.Medium,
                        color = colors.onSurface,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                    Text(
                        song.subtitle(),
                        style = MaterialTheme.typography.bodyMedium,
                        color = colors.onSurfaceVariant,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                IconButton(onClick = actions::previous, modifier = Modifier.size(44.dp).testTag("mini previous")) {
                    Icon(painterResource(R.drawable.ic_skip_previous), stringResource(R.string.previous_song), Modifier.size(26.dp), tint = colors.onSurface)
                }
                IconButton(onClick = actions::playPause, modifier = Modifier.size(44.dp).testTag("mini play")) {
                    Icon(
                        painterResource(if (state.playing) R.drawable.ic_pause else R.drawable.ic_play),
                        stringResource(if (state.playing) R.string.pause else R.string.play),
                        tint = colors.onSurface,
                        modifier = Modifier.size(30.dp),
                    )
                }
                IconButton(onClick = actions::next, enabled = state.hasNext(), modifier = Modifier.size(44.dp)) {
                    Icon(painterResource(R.drawable.ic_skip_next), stringResource(R.string.next_song), Modifier.size(26.dp))
                }
                if (onQueue != null) {
                    IconButton(onClick = onQueue, modifier = Modifier.size(44.dp).testTag("mini queue")) {
                        Icon(painterResource(R.drawable.ic_queue_music), stringResource(R.string.queue), Modifier.size(24.dp), tint = colors.onSurface)
                    }
                }
            }
            ThinProgress(progress) // under the song
        }
    }
}

private fun isDarkBackground(color: Color) = color.luminance() < 0.5f

private fun Color.orBlack() = if (alpha > 0.01f) this else Color.Black

private fun PlayerState.hasNext(): Boolean =
    currentInQueue in 0 until queue.size - 1 || (repeatMode != Player.REPEAT_MODE_OFF && queue.isNotEmpty())

@Composable
private fun ThinProgress(progress: Progress) {
    val accent = MaterialTheme.colorScheme.primary
    val track = MaterialTheme.colorScheme.outlineVariant
    val fraction = if (progress.lengthMs > 0) (progress.positionMs.toFloat() / progress.lengthMs).coerceIn(0f, 1f) else 0f
    Box(
        Modifier
            .fillMaxWidth()
            .height(2.dp)
            .drawBehind {
                drawRect(track)
                drawRect(accent, size = Size(size.width * fraction, size.height))
            },
    )
}

/**
 * The full player: the big cover with its colour glowing behind it, the song's name and artist, the seek bar, and
 * shuffle, previous, play/pause, next and repeat. The equalizer and the queue are at the bottom.
 */
@Composable
fun FullPlayer(
    state: PlayerState,
    progress: Progress,
    covers: CoverStore?,
    glowOn: Boolean,
    equalizerOn: Boolean,
    actions: PlayerActions,
    onClose: () -> Unit,
    onQueue: () -> Unit,
    onEqualizer: () -> Unit,
    modifier: Modifier = Modifier,
    /** Whether the song is liked (null: no heart), and tapping the heart. */
    liked: Boolean? = null,
    onLike: () -> Unit = {},
    /** Tapping the song's name (its album) and the line under it (its artist). */
    onAlbum: (() -> Unit)? = null,
    onArtist: (() -> Unit)? = null,
    /** The song's own page (a tap on its name, as on the PC). */
    onSong: (() -> Unit)? = null,
    /** The sleep timer (set in the ⋮ menu; its time left shows at the bottom while it's on). */
    sleepPlan: SleepTimer.Plan? = null,
    onSleepTimer: () -> Unit = {},
    /** The song's stars (null: none to give, the file can't hold them), giving them, its lyrics and its info. */
    rating: Int? = null,
    onRate: (Int) -> Unit = {},
    onLyrics: (() -> Unit)? = null,
    onEditInfo: (() -> Unit)? = null,
) {
    val song = state.current
    val colors = MaterialTheme.colorScheme
    val glow = rememberGlow(song?.cover.orEmpty(), covers, glowOn)
    val dark = isDarkTheme()
    Surface(modifier.fillMaxSize().testTag("full player"), color = colors.background) {
        BoxWithConstraints(
            Modifier
                .fillMaxSize()
                .drawBehind {
                    if (glow.alpha > 0f) {
                        // A soft light in the cover's colour, strongest behind the cover.
                        drawRect(
                            Brush.radialGradient(
                                0f to glow.copy(alpha = glow.alpha * if (dark) 0.50f else 0.38f),
                                1f to Color.Transparent,
                                center = Offset(size.width / 2, size.width * 0.62f),
                                radius = size.width * 1.05f,
                            ),
                        )
                    }
                }
                .pointerInput(Unit) {
                    // Swiping down closes the player.
                    var pulled = 0f
                    detectVerticalDragGestures(onDragStart = { pulled = 0f }, onDragEnd = { if (pulled > 80.dp.toPx()) onClose() }) { change, amount ->
                        change.consume()
                        pulled += amount
                    }
                },
        ) {
            val coverSize = minOf(maxWidth - 48.dp, maxHeight * 0.46f)
            Column(
                Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().padding(horizontal = 24.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                Row(Modifier.fillMaxWidth().height(56.dp), verticalAlignment = Alignment.CenterVertically) {
                    IconButton(onClick = onClose, modifier = Modifier.padding(start = 0.dp)) {
                        Icon(painterResource(R.drawable.ic_expand_more), stringResource(R.string.close_player), Modifier.size(30.dp))
                    }
                    Spacer(Modifier.weight(1f))
                    PlayerMenu(sleepPlan, equalizerOn, onSleepTimer, onEqualizer, rating, onRate, onLyrics, onEditInfo)
                }
                Spacer(Modifier.weight(0.6f))
                BigCover(
                    song?.cover.orEmpty(),
                    covers,
                    Modifier
                        .size(coverSize)
                        .shadow(20.dp, RoundedCornerShape(14.dp), ambientColor = glow.orBlack(), spotColor = glow.orBlack())
                        .clip(RoundedCornerShape(14.dp)),
                )
                Spacer(Modifier.weight(0.5f))
                // The heart is at the title's level, so the artist and album line has the whole width.
                Column(Modifier.fillMaxWidth()) {
                    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            song?.title.orEmpty(),
                            style = MaterialTheme.typography.headlineSmall,
                            fontWeight = FontWeight.SemiBold,
                            color = colors.onSurface,
                            maxLines = 1,
                            modifier = Modifier.weight(1f)
                                .then((onSong ?: onAlbum)?.let { Modifier.clickable(onClick = it).testTag("song name") } ?: Modifier)
                                .basicMarquee(),
                        )
                        if (liked != null) {
                            IconButton(onClick = onLike, modifier = Modifier.testTag("like")) {
                                Icon(
                                    painterResource(if (liked) R.drawable.ic_favorite else R.drawable.ic_favorite_border),
                                    stringResource(if (liked) R.string.remove_from_liked else R.string.like),
                                    tint = if (liked) colors.primary else colors.onSurfaceVariant,
                                    modifier = Modifier.size(28.dp),
                                )
                            }
                        }
                    }
                        // The artist and the album, each tappable on its own (their pages), with room between them.
                        Row(Modifier.fillMaxWidth().basicMarquee(), verticalAlignment = Alignment.CenterVertically) {
                            val style = MaterialTheme.typography.bodyLarge
                            Text(
                                song?.artist.orEmpty(),
                                style = style,
                                color = colors.onSurfaceVariant,
                                maxLines = 1,
                                modifier = Modifier.then(if (onArtist != null) Modifier.clickable(onClick = onArtist) else Modifier).testTag("player artist"),
                            )
                            val album = song?.album?.takeIf { it.isNotBlank() && it != Song.UNKNOWN_ALBUM }
                            if (album != null) {
                                Text("·", style = style, color = colors.onSurfaceVariant, modifier = Modifier.padding(horizontal = 12.dp))
                                Text(
                                    album,
                                    style = style,
                                    color = colors.onSurfaceVariant,
                                    maxLines = 1,
                                    modifier = Modifier.then(if (onAlbum != null) Modifier.clickable(onClick = onAlbum) else Modifier).testTag("player album"),
                                )
                            }
                        }
                }
                Spacer(Modifier.height(18.dp))
                SeekArea(progress, actions::seekTo)
                Spacer(Modifier.height(10.dp))
                Controls(state, actions)
                Spacer(Modifier.height(16.dp))
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    if (sleepPlan != null) {
                        // The sleep timer is on: its time left (tap for its choices and Turn off).
                        val left = sleepLeftMs(sleepPlan)
                        TextButton(onClick = onSleepTimer, modifier = Modifier.testTag("sleep left")) {
                            Icon(painterResource(R.drawable.ic_bedtime), null, tint = colors.primary, modifier = Modifier.size(20.dp))
                            Spacer(Modifier.width(8.dp))
                            Text(
                                if (left != null) formatLeft(left) else stringResource(R.string.sleep_end_of_song),
                                color = colors.primary,
                            )
                        }
                    }
                    Spacer(Modifier.weight(1f))
                    androidx.compose.material3.OutlinedButton(
                        onClick = onQueue,
                        contentPadding = androidx.compose.foundation.layout.PaddingValues(horizontal = 20.dp, vertical = 12.dp),
                        modifier = Modifier.testTag("open queue"),
                    ) {
                        Icon(painterResource(R.drawable.ic_queue_music), null, tint = colors.onSurface, modifier = Modifier.size(26.dp))
                        Spacer(Modifier.width(10.dp))
                        Text(stringResource(R.string.queue), color = colors.onSurface, style = MaterialTheme.typography.titleMedium)
                    }
                }
                Spacer(Modifier.weight(1f))
            }
        }
    }
}

/** The seek bar with the time so far and the song's length; dragging shows where it will go before letting go. */
@Composable
private fun SeekArea(progress: Progress, onSeek: (Long) -> Unit) {
    var dragging by remember { mutableStateOf<Float?>(null) }
    val length = progress.lengthMs
    val fraction = dragging ?: if (length > 0) (progress.positionMs.toFloat() / length).coerceIn(0f, 1f) else 0f
    val colors = MaterialTheme.colorScheme
    val thumb by animateDpAsState(if (dragging != null) 9.dp else 6.dp, label = "thumb")
    val label = stringResource(R.string.seek_bar)
    Column(Modifier.fillMaxWidth()) {
        Box(
            Modifier
                .fillMaxWidth()
                .height(28.dp)
                .testTag("seek bar")
                .semantics {
                    contentDescription = label
                    progressBarRangeInfo = ProgressBarRangeInfo(fraction, 0f..1f)
                    setProgress { target ->
                        onSeek((target.coerceIn(0f, 1f) * length).toLong())
                        true
                    }
                }
                .pointerInput(length) {
                    detectHorizontalDragGestures(
                        onDragStart = { dragging = (it.x / size.width).coerceIn(0f, 1f) },
                        onDragEnd = {
                            dragging?.let { onSeek((it * length).toLong()) }
                            dragging = null
                        },
                        onDragCancel = { dragging = null },
                    ) { change, _ ->
                        change.consume()
                        dragging = (change.position.x / size.width).coerceIn(0f, 1f)
                    }
                }
                .pointerInput(length) { detectTapGestures { onSeek(((it.x / size.width).coerceIn(0f, 1f) * length).toLong()) } }
                .drawBehind {
                    val track = 4.dp.toPx()
                    val y = size.height / 2
                    drawRoundRect(colors.onSurface.copy(alpha = 0.16f), Offset(0f, y - track / 2), Size(size.width, track), CornerRadius(track / 2))
                    drawRoundRect(colors.primary, Offset(0f, y - track / 2), Size(size.width * fraction, track), CornerRadius(track / 2))
                    drawCircle(colors.primary, thumb.toPx(), Offset(size.width * fraction, y))
                },
        )
        Row(Modifier.fillMaxWidth()) {
            Text(
                formatLength((fraction * length).toLong()),
                style = MaterialTheme.typography.bodySmall,
                color = colors.onSurfaceVariant,
            )
            Spacer(Modifier.weight(1f))
            Text(formatLength(length), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
        }
    }
}

@Composable
private fun Controls(state: PlayerState, actions: PlayerActions) {
    val colors = MaterialTheme.colorScheme
    Row(Modifier.fillMaxWidth().widthIn(max = 420.dp), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
        ToggleButton(
            R.drawable.ic_shuffle,
            stringResource(if (state.shuffle) R.string.shuffle_on else R.string.shuffle_off),
            state.shuffle,
            actions::toggleShuffle,
        )
        IconButton(onClick = actions::previous, modifier = Modifier.size(56.dp)) {
            Icon(painterResource(R.drawable.ic_skip_previous), stringResource(R.string.previous_song), Modifier.size(36.dp), tint = colors.onSurface)
        }
        Surface(
            onClick = actions::playPause,
            shape = CircleShape,
            color = colors.primary,
            contentColor = colors.onPrimary,
            modifier = Modifier.size(72.dp).testTag("play"),
        ) {
            Box(contentAlignment = Alignment.Center) {
                Icon(
                    painterResource(if (state.playing) R.drawable.ic_pause else R.drawable.ic_play),
                    stringResource(if (state.playing) R.string.pause else R.string.play),
                    Modifier.size(40.dp),
                )
            }
        }
        IconButton(onClick = actions::next, enabled = state.hasNext(), modifier = Modifier.size(56.dp)) {
            Icon(painterResource(R.drawable.ic_skip_next), stringResource(R.string.next_song), Modifier.size(36.dp))
        }
        ToggleButton(
            if (state.repeatMode == Player.REPEAT_MODE_ONE) R.drawable.ic_repeat_one else R.drawable.ic_repeat,
            stringResource(
                when (state.repeatMode) {
                    Player.REPEAT_MODE_ALL -> R.string.repeat_all
                    Player.REPEAT_MODE_ONE -> R.string.repeat_one
                    else -> R.string.repeat_off
                },
            ),
            state.repeatMode != Player.REPEAT_MODE_OFF,
            actions::cycleRepeat,
        )
    }
}

/** Shuffle and repeat: gold with a dot under it when on. */
@Composable
private fun ToggleButton(icon: Int, label: String, on: Boolean, onClick: () -> Unit, size: Dp = 48.dp) {
    val colors = MaterialTheme.colorScheme
    IconButton(onClick = onClick, modifier = Modifier.size(size)) {
        // On: in the accent colour (no dot under it).
        Icon(painterResource(icon), label, tint = if (on) colors.primary else colors.onSurfaceVariant, modifier = Modifier.size(26.dp))
    }
}

/**
 * The full player's ⋮ menu: the small things about listening that the PC has in its player bar (the sleep timer,
 * the equalizer; later stars, lyrics and song info), kept off the screen until wanted.
 */
@Composable
private fun PlayerMenu(
    sleepPlan: SleepTimer.Plan?,
    equalizerOn: Boolean,
    onSleepTimer: () -> Unit,
    onEqualizer: () -> Unit,
    rating: Int?,
    onRate: (Int) -> Unit,
    onLyrics: (() -> Unit)?,
    onEditInfo: (() -> Unit)?,
) {
    var open by remember { mutableStateOf(false) }
    val colors = MaterialTheme.colorScheme
    Box {
        IconButton(onClick = { open = true }, modifier = Modifier.testTag("player menu")) {
            Icon(painterResource(R.drawable.ic_more_vert), stringResource(R.string.more_options))
        }
        DropdownMenu(expanded = open, onDismissRequest = { open = false }, shape = RoundedCornerShape(12.dp)) {
            if (rating != null) {
                // The song's stars, given right here (saved in its file, as on the PC).
                Row(Modifier.padding(horizontal = 12.dp, vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    StarRow(rating, onRate)
                }
            }
            if (onLyrics != null) {
                DropdownMenuItem(
                    text = { Text(stringResource(R.string.lyrics)) },
                    leadingIcon = { Icon(painterResource(R.drawable.ic_lyrics), null) },
                    onClick = {
                        open = false
                        onLyrics()
                    },
                    modifier = Modifier.testTag("menu lyrics"),
                )
            }
            if (onEditInfo != null) {
                DropdownMenuItem(
                    text = { Text(stringResource(R.string.edit_song_info)) },
                    leadingIcon = { Icon(painterResource(R.drawable.ic_edit), null) },
                    onClick = {
                        open = false
                        onEditInfo()
                    },
                    modifier = Modifier.testTag("menu edit info"),
                )
            }
            if (rating != null || onLyrics != null || onEditInfo != null) {
                HorizontalDivider(color = colors.outlineVariant, modifier = Modifier.padding(vertical = 4.dp))
            }
            val left = sleepLeftMs(sleepPlan)
            DropdownMenuItem(
                text = { Text(stringResource(R.string.sleep_timer)) },
                leadingIcon = { Icon(painterResource(R.drawable.ic_bedtime), null, tint = if (sleepPlan != null) colors.primary else colors.onSurfaceVariant) },
                trailingIcon = {
                    Text(
                        when {
                            left != null -> formatLeft(left)
                            sleepPlan != null -> stringResource(R.string.sleep_end_of_song)
                            else -> stringResource(R.string.sleep_off)
                        },
                        style = MaterialTheme.typography.labelLarge,
                        color = if (sleepPlan != null) colors.primary else colors.onSurfaceVariant,
                    )
                },
                onClick = {
                    open = false
                    onSleepTimer()
                },
            )
            DropdownMenuItem(
                text = { Text(stringResource(R.string.equalizer)) },
                leadingIcon = { Icon(painterResource(R.drawable.ic_equalizer), null, tint = if (equalizerOn) colors.primary else colors.onSurfaceVariant) },
                trailingIcon = {
                    Text(
                        stringResource(if (equalizerOn) R.string.on else R.string.sleep_off),
                        style = MaterialTheme.typography.labelLarge,
                        color = if (equalizerOn) colors.primary else colors.onSurfaceVariant,
                    )
                },
                onClick = {
                    open = false
                    onEqualizer()
                },
            )
        }
    }
}
