package io.github.bagofmayo.ambertune.playback

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.Calendar

/**
 * The sleep timer, as on the PC: pause the music at a time (in 15 minutes… 2 hours, after a time you type, or at a
 * time of day), or at the end of the song playing now. The last 10 seconds fade out, and the music pauses when the
 * time is up; the volume is back to normal for the next Play. The player (PlaybackService) carries it out; the screens
 * set it. Both run in the app, so this is shared directly.
 */
object SleepTimer {
    sealed interface Plan {
        /** Pause at [endAt] (milliseconds since 1970). */
        data class At(val endAt: Long) : Plan

        /** Pause when the song playing now ends. */
        data object EndOfSong : Plan
    }

    /** How long the music fades out before it pauses. */
    const val FADE_MS = 10_000L

    /** The choices in the sleep timer's list, in minutes. */
    val MINUTES = listOf(15, 30, 45, 60, 90, 120)

    /** The longest time that can be typed: 23 h 59 min. */
    const val MAX_MINUTES = 23 * 60 + 59

    private val _plan = MutableStateFlow<Plan?>(null)
    val plan: StateFlow<Plan?> = _plan.asStateFlow()

    fun pauseIn(minutes: Int, now: Long = System.currentTimeMillis()) {
        _plan.value = Plan.At(now + minutes.coerceIn(1, MAX_MINUTES) * 60_000L)
    }

    /** At a time of day: today, or tomorrow if that time has passed today. */
    fun pauseAt(hour: Int, minute: Int, now: Long = System.currentTimeMillis()) {
        _plan.value = Plan.At(nextTimeOfDay(hour, minute, now))
    }

    fun pauseAtEndOfSong() {
        _plan.value = Plan.EndOfSong
    }

    fun turnOff() {
        _plan.value = null
    }

    fun nextTimeOfDay(hour: Int, minute: Int, now: Long): Long {
        val at = Calendar.getInstance().apply {
            timeInMillis = now
            set(Calendar.HOUR_OF_DAY, hour)
            set(Calendar.MINUTE, minute)
            set(Calendar.SECOND, 0)
            set(Calendar.MILLISECOND, 0)
        }
        if (at.timeInMillis <= now) at.add(Calendar.DAY_OF_YEAR, 1)
        return at.timeInMillis
    }

    /** The volume for the time left: full until the last 10 seconds, then down to nothing. */
    fun volumeFor(leftMs: Long): Float = if (leftMs >= FADE_MS) 1f else (leftMs.coerceAtLeast(0).toFloat() / FADE_MS)
}
