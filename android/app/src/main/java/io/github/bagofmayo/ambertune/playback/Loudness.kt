package io.github.bagofmayo.ambertune.playback

import kotlin.math.abs
import kotlin.math.log10
import kotlin.math.pow
import kotlin.math.round
import kotlin.math.tan

/** How loud a song is: integrated loudness (LUFS, ITU-R BS.1770 / EBU R128) and its highest sample (0..1+). */
data class LoudnessInfo(val lufs: Double, val peak: Double)

/**
 * "Even out the volume between songs", as on the PC: songs are played louder or quieter so they all sound about as
 * loud as each other. The target is -14 LUFS, the level most streaming services use.
 */
object Loudness {
    /** The loudness every song is brought to. */
    const val TARGET_LUFS = -14.0

    /** Kept for a song that couldn't be measured (silent, too short or unreadable): played as recorded. */
    const val NOT_MEASURABLE = -999.0

    private const val MAX_BOOST_DB = 12.0
    private const val MAX_CUT_DB = -15.0

    /** The gain (a factor, 1 = unchanged) that brings a song of [lufs] to the target. */
    fun gainFor(lufs: Double?): Float {
        if (lufs == null || lufs.isNaN() || lufs.isInfinite() || lufs <= -70) return 1f
        val db = (TARGET_LUFS - lufs).coerceIn(MAX_CUT_DB, MAX_BOOST_DB)
        return 10.0.pow(db / 20).toFloat()
    }

    /** Measures a decoded song to its end: its loudness, or null for silence or less than 400 ms of sound. */
    fun measure(source: PcmSource, stop: () -> Boolean = { false }): LoudnessInfo? {
        val meter = LoudnessMeter(source.sampleRate, source.channels)
        val buffer = FloatArray(maxOf(1, source.sampleRate * source.channels / 2))
        while (true) {
            if (stop()) return null
            val read = source.read(buffer)
            if (read <= 0) break
            meter.add(buffer, read)
        }
        return meter.result
    }
}

/**
 * Measures integrated loudness as ITU-R BS.1770-4 defines it (the PC's LoudnessMeter): K-weighting, 400 ms blocks
 * overlapping by 75%, an absolute gate at -70 LUFS and a relative gate 10 LU below the ungated level.
 */
class LoudnessMeter(sampleRate: Int, private val channels: Int) {
    private val weights = DoubleArray(channels) { 1.0 }.also { w ->
        // Front channels count once, surrounds 1.41 times; the low-frequency channel not at all.
        if (channels == 6 || channels == 8) {
            w[3] = 0.0
            for (c in 4 until channels) w[c] = 1.41
        } else if (channels == 5) {
            w[3] = 1.41
            w[4] = 1.41
        }
    }
    private val shelf = Array(channels) { Biquad.shelf(sampleRate) }
    private val highPass = Array(channels) { Biquad.highPass(sampleRate) }
    private val framesPerStep = maxOf(1, sampleRate / 10)
    private val steps = ArrayList<Double>() // weighted mean square of each 100 ms step
    private var stepEnergy = 0.0
    private var stepFrames = 0
    private var peak = 0.0

    /** Adds interleaved samples (full scale = 1.0). */
    fun add(samples: FloatArray, count: Int = samples.size) {
        var i = 0
        while (i + channels <= count) {
            var energy = 0.0
            for (c in 0 until channels) {
                val sample = samples[i + c].toDouble()
                val magnitude = abs(sample)
                if (magnitude > peak) peak = magnitude
                if (weights[c] == 0.0) continue
                val filtered = highPass[c].process(shelf[c].process(sample))
                energy += weights[c] * filtered * filtered
            }
            stepEnergy += energy
            if (++stepFrames == framesPerStep) {
                steps += stepEnergy / framesPerStep
                stepEnergy = 0.0
                stepFrames = 0
            }
            i += channels
        }
    }

    /** The loudness so far, or null for silence or less than 400 ms of sound. */
    val result: LoudnessInfo?
        get() {
            if (steps.size < 4) return null
            val blocks = DoubleArray(steps.size - 3) { (steps[it] + steps[it + 1] + steps[it + 2] + steps[it + 3]) / 4 }
            val absolute = blocks.filter { lufs(it) > -70 }
            if (absolute.isEmpty()) return null
            val relativeGate = lufs(absolute.average()) - 10
            val gated = absolute.filter { lufs(it) > relativeGate }
            if (gated.isEmpty()) return null
            return LoudnessInfo(round(lufs(gated.average()) * 100) / 100, round(peak * 10_000) / 10_000)
        }

    private fun lufs(meanSquare: Double) = if (meanSquare <= 0) Double.NEGATIVE_INFINITY else -0.691 + 10 * log10(meanSquare)

    // One second-order filter section (direct form I).
    private class Biquad(val b0: Double, val b1: Double, val b2: Double, val a1: Double, val a2: Double) {
        private var x1 = 0.0
        private var x2 = 0.0
        private var y1 = 0.0
        private var y2 = 0.0

        fun process(x: Double): Double {
            val y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2
            x2 = x1
            x1 = x
            y2 = y1
            y1 = y
            return y
        }

        companion object {
            // The K-weighting filters for any sample rate (BS.1770's 48 kHz coefficients, re-derived for the rate).
            fun shelf(rate: Int): Biquad {
                val f0 = 1681.974450955533
                val gain = 3.999843853973347
                val q = 0.7071752369554196
                val k = tan(Math.PI * f0 / rate)
                val vh = 10.0.pow(gain / 20)
                val vb = vh.pow(0.4996667741545416)
                val a0 = 1 + k / q + k * k
                return Biquad((vh + vb * k / q + k * k) / a0, 2 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0)
            }

            fun highPass(rate: Int): Biquad {
                val f0 = 38.13547087602444
                val q = 0.5003270373238773
                val k = tan(Math.PI * f0 / rate)
                val a0 = 1 + k / q + k * k
                return Biquad(1.0, -2.0, 1.0, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0)
            }
        }
    }
}
