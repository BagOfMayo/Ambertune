package io.github.bagofmayo.ambertune.playback

import android.content.Context
import android.content.SharedPreferences
import androidx.core.content.edit
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.flow.distinctUntilChanged

/** The playback settings, as on the PC (Settings › Playback and the equalizer), and the cover colour setting. */
data class PlaybackPrefs(
    /** "Even out the volume between songs" (on unless turned off, as on the PC); off: songs play as recorded. */
    val evenVolume: Boolean = true,
    /** "Skip silence between songs" (off unless turned on). */
    val skipSilence: Boolean = false,
    /** How quiet counts as silence, in dBFS (-90 to -20). */
    val silenceLevel: Int = SilenceLevel.DEFAULT,
    /** "Count the phone's volume": what's too quiet to hear at it counts as silence too (off unless turned on). */
    val silenceFollowsVolume: Boolean = false,
    /** Fade each song into the next over this many seconds, 0 to 12 (0: no crossfade). */
    val crossfadeSeconds: Int = 0,
    /** No crossfade between songs of the same album (on by default: live and continuous albums flow on). */
    val crossfadeKeepAlbums: Boolean = true,
    val sound: SoundSettings = SoundSettings(),
    /** Appearance: dark, light, or as the phone is set (the default). */
    val theme: io.github.bagofmayo.ambertune.ui.theme.AppTheme = io.github.bagofmayo.ambertune.ui.theme.AppTheme.System,
    /** Appearance: the accent colour ("" gold, a preset's key, "phone" or "#RRGGBB"; see AccentPalette). */
    val accent: String = "",
    /** The tour was shown (or skipped): it isn't shown by itself again. */
    val tourSeen: Boolean = false,
    /** Appearance: "Use colour from the cover" (the glow behind the player's cover; on unless turned off). */
    val coverColours: Boolean = true,
    /** The places that don't glow (the user unticked them under "Use colour from the cover"); all glow at first. */
    val glowOff: Set<GlowPlace> = emptySet(),
    /** Appearance: "Song titles in the accent colour" (on unless turned off). */
    val accentTitles: Boolean = true,
    /** The places whose song titles stay plain (unticked under it); all are in the accent colour at first. */
    val accentTitlesOff: Set<TitlePlace> = emptySet(),
) {
    /** Is a song's title in the accent colour in [place]? */
    fun accentTitle(place: TitlePlace) = accentTitles && place !in accentTitlesOff

    /** Does [place] show the cover's colour? */
    fun glows(place: GlowPlace) = coverColours && place !in glowOff
}

/** Where the cover's colour can glow, as the PC's ticks under "Use colour from the cover". */
enum class GlowPlace { MiniPlayer, FullPlayer, PlayingSong, SongPages, Albums, Playlists, Artists }

/** Where a song's title can be in the accent colour: the playing song's row in song lists, and a song's page. */
enum class TitlePlace { SongLists, SongPage, AlbumPage }

/** Where the playback settings are kept: the app's own preferences file "playback". */
class PlaybackSettingsStore(context: Context) {
    private val prefs: SharedPreferences = context.getSharedPreferences(FILE, Context.MODE_PRIVATE)

    fun read(): PlaybackPrefs = PlaybackPrefs(
        evenVolume = prefs.getBoolean(EVEN_VOLUME, true),
        skipSilence = prefs.getBoolean(SKIP_SILENCE, false),
        silenceLevel = prefs.getInt(SILENCE_LEVEL, SilenceLevel.DEFAULT).coerceIn(SilenceLevel.LOWEST, SilenceLevel.HIGHEST),
        silenceFollowsVolume = prefs.getBoolean(SILENCE_FOLLOWS_VOLUME, false),
        crossfadeSeconds = prefs.getInt(CROSSFADE, 0).coerceIn(0, 12),
        crossfadeKeepAlbums = prefs.getBoolean(CROSSFADE_KEEP_ALBUMS, true),
        sound = SoundSettings(
            equalizerOn = prefs.getBoolean(EQUALIZER_ON, false),
            gains = prefs.getString(EQUALIZER_GAINS, null)?.split(',')?.map { it.toDoubleOrNull() ?: 0.0 }?.let { list -> List(10) { list.getOrElse(it) { 0.0 } } }
                ?: List(10) { 0.0 },
            mono = prefs.getBoolean(MONO, false),
        ),
        coverColours = prefs.getBoolean(COVER_COLOURS, true),
        glowOff = prefs.getString(GLOW_OFF, "").orEmpty().split(',').mapNotNull { name -> GlowPlace.entries.firstOrNull { it.name == name } }.toSet(),
        accentTitles = prefs.getBoolean(ACCENT_TITLES, true),
        accentTitlesOff = prefs.getString(ACCENT_TITLES_OFF, "").orEmpty().split(',').mapNotNull { name -> TitlePlace.entries.firstOrNull { it.name == name } }.toSet(),
        theme = io.github.bagofmayo.ambertune.ui.theme.AppTheme.entries.firstOrNull { it.name == prefs.getString(THEME, null) }
            ?: io.github.bagofmayo.ambertune.ui.theme.AppTheme.System,
        accent = io.github.bagofmayo.ambertune.ui.theme.AccentPalette.normalize(prefs.getString(ACCENT, "")),
        tourSeen = prefs.getBoolean(TOUR_SEEN, false),
    )

    fun write(settings: PlaybackPrefs) = prefs.edit {
        putBoolean(EVEN_VOLUME, settings.evenVolume)
        putBoolean(SKIP_SILENCE, settings.skipSilence)
        putInt(SILENCE_LEVEL, settings.silenceLevel)
        putBoolean(SILENCE_FOLLOWS_VOLUME, settings.silenceFollowsVolume)
        putInt(CROSSFADE, settings.crossfadeSeconds)
        putBoolean(CROSSFADE_KEEP_ALBUMS, settings.crossfadeKeepAlbums)
        putBoolean(EQUALIZER_ON, settings.sound.equalizerOn)
        putString(EQUALIZER_GAINS, (0 until 10).joinToString(",") { settings.sound.gain(it).toString() })
        putBoolean(MONO, settings.sound.mono)
        putBoolean(COVER_COLOURS, settings.coverColours)
        putString(GLOW_OFF, settings.glowOff.joinToString(",") { it.name })
        putBoolean(ACCENT_TITLES, settings.accentTitles)
        putString(ACCENT_TITLES_OFF, settings.accentTitlesOff.joinToString(",") { it.name })
        putString(THEME, settings.theme.name)
        putString(ACCENT, settings.accent)
        putBoolean(TOUR_SEEN, settings.tourSeen)
    }

    fun update(change: (PlaybackPrefs) -> PlaybackPrefs) = write(change(read()))

    /** The settings now, then again every time they change. */
    fun changes(): Flow<PlaybackPrefs> = callbackFlow {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ -> trySend(read()) }
        prefs.registerOnSharedPreferenceChangeListener(listener)
        trySend(read())
        awaitClose { prefs.unregisterOnSharedPreferenceChangeListener(listener) }
    }.distinctUntilChanged()

    private companion object {
        const val FILE = "playback"
        const val EVEN_VOLUME = "even_volume"
        const val SKIP_SILENCE = "skip_silence"
        const val SILENCE_LEVEL = "silence_level"
        const val SILENCE_FOLLOWS_VOLUME = "silence_follows_volume"
        const val CROSSFADE = "crossfade_seconds"
        const val CROSSFADE_KEEP_ALBUMS = "crossfade_keep_albums"
        const val EQUALIZER_ON = "equalizer_on"
        const val EQUALIZER_GAINS = "equalizer_gains"
        const val MONO = "mono"
        const val COVER_COLOURS = "cover_colours"
        const val GLOW_OFF = "glow_off"
        const val ACCENT_TITLES = "accent_titles"
        const val ACCENT_TITLES_OFF = "accent_titles_off"
        const val THEME = "theme"
        const val ACCENT = "accent"
        const val TOUR_SEEN = "tour_seen"
    }
}
