package io.github.bagofmayo.ambertune.playback

import kotlin.math.abs
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt

/**
 * How quiet counts as silence for "Skip silence between songs", in dB below the loudest a file can be (dBFS): -60 at
 * first; -90 (only true silence) to -20 (quiet parts count too). The same rules as the desktop app's SilenceLevel.
 */
object SilenceLevel {
    const val DEFAULT = -60
    const val LOWEST = -90
    const val HIGHEST = -20

    /** Counting the volume, sound in a file louder than this (dBFS) is always played: it's music, not a fade. */
    const val VOLUME_CEILING = -15

    /** A typed level: "60" or "-60" (always meant as negative). Null when it isn't a number from 20 to 90. */
    fun parse(text: String?): Int? {
        val trimmed = text.orEmpty().trim().removeSuffix("dB").trim().replace('−', '-')
        val level = trimmed.toIntOrNull() ?: return null
        val negative = -abs(level)
        return negative.takeIf { it in LOWEST..HIGHEST }
    }

    /** The sample value (0..1) of a level: -60 dB is 0.001. */
    fun amplitude(decibels: Int): Float = 10.0.pow(decibels / 20.0).toFloat()

    /** How far the sound is turned down on its way to the speakers, in dB (volume and gain above 0). */
    fun turnedDown(volume: Float, gain: Float, phoneDb: Double): Double =
        20 * log10(volume.toDouble()) + 20 * log10(gain.toDouble()) + min(0.0, if (phoneDb.isFinite()) phoneDb else 0.0)

    /**
     * The level in the file that comes out of the speakers at [level] once the song is turned down by the player's
     * volume (0..1), the song's gain and the phone's volume ([phoneDb], 0 or less). Never above [VOLUME_CEILING]; with
     * the volume at 0 there's nothing to go by and the level is kept.
     */
    fun heard(level: Int, volume: Float, gain: Float, phoneDb: Double): Int {
        if (volume <= 0f || gain <= 0f) return level
        val inFile = (level - turnedDown(volume, gain, phoneDb)).roundToInt()
        return inFile.coerceIn(-150, max(level, VOLUME_CEILING))
    }

    /** The highest level that still means something at this volume: every level above it skips the same. */
    fun sameAbove(volume: Float, phoneDb: Double): Int = (VOLUME_CEILING + turnedDown(volume, 1f, phoneDb)).roundToInt()

    /**
     * The loudest sample (0..1) of the preview volume button's sound. Not counting the volume, it sounds exactly as
     * loud as [level] whatever the phone's volume is (made up for, up to full scale: [previewReaches]). Counting it,
     * it's the loudest sound that's skipped, played as it will play.
     */
    fun previewPeak(level: Int, followsVolume: Boolean, volume: Float, phoneDb: Double): Float {
        if (followsVolume) {
            val played = volume.coerceIn(0f, 1f)
            return amplitude(heard(level, played, 1f, phoneDb)) * played
        }
        val makeUp = 10.0.pow(-min(0.0, if (phoneDb.isFinite()) phoneDb else 0.0) / 20)
        return min(1.0, amplitude(level) * makeUp).toFloat()
    }

    /** How loud the preview reaches the speakers, not counting the volume: the level, unless the phone is turned down further. */
    fun previewReaches(level: Int, phoneDb: Double): Int =
        min(level.toDouble(), min(0.0, if (phoneDb.isFinite()) phoneDb else 0.0)).roundToInt()
}
