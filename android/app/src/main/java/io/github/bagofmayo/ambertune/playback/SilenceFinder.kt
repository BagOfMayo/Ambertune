package io.github.bagofmayo.ambertune.playback

import java.io.Closeable
import kotlin.math.abs
import kotlin.math.max

/**
 * Where a song's sound starts and ends, for "Skip silence between songs": the song is played from [startMs] and ends
 * at [endMs] (null: at the end of the file).
 */
data class SilenceTrim(val startMs: Long, val endMs: Long?) {
    companion object {
        val NONE = SilenceTrim(0, null)
    }
}

/** A song's sound, decoded: samples as floats from -1 to 1, channels interleaved. */
interface PcmSource : Closeable {
    val sampleRate: Int
    val channels: Int

    /** The song's length, or 0 when unknown. */
    val durationMs: Long

    /** Reads samples into [buffer] (whole frames); returns how many, 0 or less at the end. */
    fun read(buffer: FloatArray): Int

    /** The next read starts at [ms]. */
    fun seekMs(ms: Long)
}

/**
 * Finds the silence at the start and end of a song, the same way as the desktop app: only the two ends are decoded
 * (the first seconds until the sound starts, and the last 20 seconds, further back only while they're all silent).
 * Silences shorter than half a second are part of the song; a little is kept on both sides so no attack or echo is cut;
 * a song silent for its first minute is left as it is.
 */
object SilenceFinder {
    private const val MINIMUM_SILENCE_MS = 500.0
    private const val LEAD_IN_MS = 50.0
    private const val TAIL_MS = 300.0
    private const val WINDOW_MS = 20_000.0
    private const val MAXIMUM_LEADING_MS = 60_000.0

    fun find(source: PcmSource, level: Int = SilenceLevel.DEFAULT): SilenceTrim {
        val threshold = SilenceLevel.amplitude(level)
        val channels = max(1, source.channels)
        val rate = source.sampleRate
        if (rate <= 0) return SilenceTrim.NONE
        val buffer = FloatArray(rate / 10 * channels) // 100 ms

        // The start: read until the first sound.
        var first: Double? = null
        var frames = 0L
        val maximumFrames = (MAXIMUM_LEADING_MS / 1000 * rate).toLong()
        while (frames < maximumFrames) {
            val read = source.read(buffer)
            if (read <= 0) break
            val loud = firstLoud(buffer, read, threshold)
            if (loud >= 0) {
                first = ms(frames + loud / channels, rate)
                break
            }
            frames += read / channels
        }
        val soundStart = first ?: return SilenceTrim.NONE // silent for a minute (or all through): left as it is
        val start = if (soundStart >= MINIMUM_SILENCE_MS) soundStart - LEAD_IN_MS else 0.0

        // The end: the last 20 seconds, then the 20 before them while those were all silent.
        var fileEnd: Double? = null
        var last: Double? = null
        var windowEnd = if (source.durationMs > 0) source.durationMs.toDouble() else Double.MAX_VALUE
        while (last == null) {
            val from = if (windowEnd == Double.MAX_VALUE) soundStart else max(soundStart, windowEnd - WINDOW_MS)
            source.seekMs(from.toLong())
            val limit = if (fileEnd == null) Long.MAX_VALUE else ((windowEnd - from) / 1000 * rate).toLong()
            frames = 0
            var lastLoud = -1L
            while (frames < limit) {
                val read = source.read(buffer)
                if (read <= 0) break
                val count = minOf((read / channels).toLong(), limit - frames).toInt()
                val loud = lastLoud(buffer, count * channels, threshold)
                if (loud >= 0) lastLoud = frames + loud / channels
                frames += count
            }
            // The first window (the file's last seconds) is read to the very end: that's where the file ends.
            if (fileEnd == null) fileEnd = from + ms(frames, rate)
            if (lastLoud >= 0) {
                last = from + ms(lastLoud + 1, rate)
            } else if (from <= soundStart) {
                break
            }
            windowEnd = from
        }

        val soundEnd = last
        val end = if (soundEnd != null && fileEnd!! - (soundEnd + TAIL_MS) >= MINIMUM_SILENCE_MS) soundEnd + TAIL_MS else null
        return SilenceTrim(start.toLong(), end?.toLong())
    }

    private fun firstLoud(samples: FloatArray, count: Int, threshold: Float): Int {
        for (i in 0 until count) if (abs(samples[i]) > threshold) return i
        return -1
    }

    private fun lastLoud(samples: FloatArray, count: Int, threshold: Float): Int {
        for (i in count - 1 downTo 0) if (abs(samples[i]) > threshold) return i
        return -1
    }

    private fun ms(frames: Long, rate: Int) = frames * 1000.0 / rate
}
