package io.github.bagofmayo.ambertune.playback

import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.BaseAudioProcessor
import androidx.media3.common.util.UnstableApi
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.max
import kotlin.math.pow
import kotlin.math.roundToInt
import kotlin.math.sin

/**
 * The equalizer and mono, as on the PC: on or off, ten bands an octave apart (each -12 to +12 dB), and mono (both ears
 * hear everything).
 */
data class SoundSettings(val equalizerOn: Boolean = false, val gains: List<Double> = List(10) { 0.0 }, val mono: Boolean = false) {
    fun gain(band: Int): Double = clamp(gains.getOrElse(band) { 0.0 })

    /** On, with at least one band boosted or cut. */
    val active: Boolean get() = equalizerOn && (0 until 10).any { gain(it) != 0.0 }

    companion object {
        /** The bands' centre frequencies, in Hz. */
        val FREQUENCIES = listOf(32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000)
        const val MAX_GAIN = 12.0

        fun clamp(gain: Double): Double = if (gain.isFinite()) (gain.coerceIn(-MAX_GAIN, MAX_GAIN) * 10).roundToInt() / 10.0 else 0.0

        /** "Bass boost", "Custom"… */
        fun presetName(gains: List<Double>): String =
            PRESETS.firstOrNull { (_, preset) -> preset.indices.all { abs(preset[it] - gains.getOrElse(it) { 0.0 }) < 0.05 } }?.first ?: CUSTOM

        const val CUSTOM = "Custom"

        /** The desktop app's ready-made settings, "Flat" first. */
        val PRESETS: List<Pair<String, List<Double>>> = listOf(
            "Flat" to listOf(0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            "Bass boost" to listOf(6, 5, 4, 2, 0, 0, 0, 0, 0, 0),
            "Bass reduce" to listOf(-6, -5, -4, -2, 0, 0, 0, 0, 0, 0),
            "Treble boost" to listOf(0, 0, 0, 0, 0, 1, 2, 4, 5, 6),
            "Treble reduce" to listOf(0, 0, 0, 0, 0, -1, -2, -4, -5, -6),
            "Rock" to listOf(5, 4, 2, 0, -1, -1, 1, 3, 4, 5),
            "Pop" to listOf(-1, 1, 3, 4, 3, 1, 0, -1, -1, -1),
            "Jazz" to listOf(3, 2, 1, 2, -1, -1, 0, 1, 2, 3),
            "Classical" to listOf(4, 3, 2, 1, 0, 0, 0, 1, 2, 3),
            "Electronic" to listOf(5, 4, 1, 0, -2, 1, 0, 1, 4, 5),
            "Hip-hop" to listOf(5, 4, 2, 3, -1, -1, 1, -1, 2, 3),
            "Vocal" to listOf(-2, -2, -1, 1, 3, 4, 3, 1, 0, -1),
            "Acoustic" to listOf(4, 3, 2, 1, 1, 1, 2, 2, 3, 2),
            "Loudness" to listOf(5, 4, 1, 0, -1, 0, -1, 1, 4, 5),
            "Small speakers" to listOf(5, 4, 3, 2, 1, 0, -1, -2, -2, -3),
        ).map { (name, gains) -> name to gains.map { it.toDouble() } }
    }
}

/** The sound settings every player reads (the audio threads too). A change applies to the song playing at once. */
object SoundControl {
    @Volatile
    var settings: SoundSettings = SoundSettings()
        private set

    @Volatile
    var version: Int = 0
        private set

    fun apply(settings: SoundSettings) {
        this.settings = settings
        version++
    }
}

/** One band's peaking filter (the RBJ cookbook's, as NAudio's BiQuadFilter.PeakingEQ on the PC). */
class PeakingFilter {
    private var b0 = 1.0
    private var b1 = 0.0
    private var b2 = 0.0
    private var a1 = 0.0
    private var a2 = 0.0
    private var x1 = 0.0
    private var x2 = 0.0
    private var y1 = 0.0
    private var y2 = 0.0

    fun set(sampleRate: Int, frequency: Double, q: Double, gainDb: Double) {
        val a = 10.0.pow(gainDb / 40)
        val w0 = 2 * PI * frequency / sampleRate
        val alpha = sin(w0) / (2 * q)
        val a0 = 1 + alpha / a
        b0 = (1 + alpha * a) / a0
        b1 = -2 * cos(w0) / a0
        b2 = (1 - alpha * a) / a0
        a1 = -2 * cos(w0) / a0
        a2 = (1 - alpha / a) / a0
    }

    fun transform(x: Double): Double {
        val y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2
        x2 = x1
        x1 = x
        y2 = y1
        y1 = y
        return y
    }
}

/**
 * The equalizer and mono at work on the sound, inside the player (16-bit or float samples). As on the PC: a boost first
 * lowers the whole sound by half the largest boost, a limiter keeps a boosted song from clipping, then mono when on.
 */
@UnstableApi
class EqualizerProcessor : BaseAudioProcessor() {
    private var filters: Array<Array<PeakingFilter>>? = null // [channel][band]
    private var builtVersion = -1
    private var preamp = 1.0
    private var limit = 1.0
    private var release = 0.0
    private var mono = false

    /**
     * "Even out the volume": how much louder this player plays the song now (1 or more; quieter songs are turned
     * down with the player's volume instead). Changes glide over about a third of a second.
     */
    @Volatile
    var boost: Float = 1f
    private var boostNow = 1.0
    private var glide = 0.0

    override fun onConfigure(inputAudioFormat: AudioProcessor.AudioFormat): AudioProcessor.AudioFormat {
        if (inputAudioFormat.encoding != C.ENCODING_PCM_16BIT && inputAudioFormat.encoding != C.ENCODING_PCM_FLOAT) {
            throw AudioProcessor.UnhandledAudioFormatException(inputAudioFormat)
        }
        builtVersion = -1 // worked out again for the new format
        return inputAudioFormat
    }

    override fun queueInput(inputBuffer: ByteBuffer) {
        val format = inputAudioFormat
        val size = inputBuffer.remaining()
        if (size == 0) return
        val output = replaceOutputBuffer(size)
        val float = format.encoding == C.ENCODING_PCM_FLOAT
        val channels = format.channelCount
        if (SoundControl.version != builtVersion) build(format.sampleRate, channels)
        val bands = filters
        val input = inputBuffer.order(ByteOrder.nativeOrder())
        output.order(ByteOrder.nativeOrder())
        val bytes = if (float) 4 else 2
        val frame = DoubleArray(channels)
        val target = boost.toDouble()
        if (glide == 0.0 || format.sampleRate > 0) glide = 1 - exp(-1.0 / (0.1 * maxOf(1, format.sampleRate)))
        while (input.remaining() >= bytes * channels) {
            var peak = 0.0
            if (boostNow != target) boostNow = if (abs(target - boostNow) < 1e-4) target else boostNow + (target - boostNow) * glide
            val boosted = boostNow > 1.0001
            for (c in 0 until channels) {
                var value = if (float) input.float.toDouble() else input.short / 32768.0
                if (boosted) value *= boostNow
                if (bands != null) {
                    value *= preamp
                    for (filter in bands[c]) value = filter.transform(value)
                }
                frame[c] = value
                peak = max(peak, abs(value))
            }
            if (bands != null || boosted) {
                // Instant attack, a slow release: a boosted peak is turned down only as much as it must.
                val recovered = minOf(1.0, limit + (1 - limit) * release)
                limit = if (peak * recovered > 0.99) 0.99 / peak else recovered
                if (limit < 1.0) for (c in 0 until channels) frame[c] *= limit
            }
            if (mono && channels > 1) {
                val average = frame.average()
                frame.fill(average)
            }
            for (c in 0 until channels) {
                val value = frame[c].coerceIn(-1.0, 1.0)
                if (float) output.putFloat(value.toFloat()) else output.putShort((value * 32767).roundToInt().toShort())
            }
        }
        input.position(input.limit())
        output.flip()
    }

    private fun build(sampleRate: Int, channels: Int) {
        val settings = SoundControl.settings
        builtVersion = SoundControl.version
        mono = settings.mono
        release = 1 - exp(-1.0 / (0.15 * sampleRate)) // about 150 ms
        if (!settings.active || sampleRate <= 0 || channels <= 0) {
            filters = null
            limit = 1.0
            return
        }
        // Every band below the top of what the sample rate can hold.
        val bands = SoundSettings.FREQUENCIES.withIndex().filter { it.value < sampleRate * 0.45 }
        preamp = 10.0.pow(-max(0.0, (0 until 10).maxOf { settings.gain(it) }) / 2 / 20)
        val existing = filters
        if (existing != null && existing.size == channels && existing[0].size == bands.size) {
            // A change while playing: new settings for the same filters, so the sound goes on without a click.
            for (row in existing) bands.forEachIndexed { i, band -> row[i].set(sampleRate, band.value.toDouble(), BAND_Q, settings.gain(band.index)) }
            return
        }
        filters = Array(channels) {
            Array(bands.size) { i -> PeakingFilter().apply { set(sampleRate, bands[i].value.toDouble(), BAND_Q, settings.gain(bands[i].index)) } }
        }
    }

    override fun onFlush() {
        filters = null // after a jump the filters don't ring with the old place's sound
        builtVersion = -1
        limit = 1.0
    }

    override fun onReset() = onFlush()

    private companion object {
        const val BAND_Q = 1.41 // about an octave between the -3 dB points
    }
}
