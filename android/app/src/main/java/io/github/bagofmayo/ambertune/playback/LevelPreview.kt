package io.github.bagofmayo.ambertune.playback

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sin

/**
 * The preview volume button's sound (the speaker beside the silence level): plays [PreviewSound] through the music
 * volume, so the phone's volume counts as it does for songs.
 */
object LevelPreview {
    private var track: AudioTrack? = null

    /** Plays the chord with its loudest sample at [peak] (0..1; [SilenceLevel.previewPeak]). Stops one still playing. */
    @Synchronized
    fun play(peak: Float) {
        stop()
        val sound = PreviewSound.chord(peak.coerceIn(0f, 1f))
        // The same samples on both sides, as on the PC (a one-channel sound may be played quieter on each side).
        val stereo = FloatArray(sound.size * 2) { sound[it / 2] }
        val bytes = stereo.size * 4
        val made = runCatching {
            AudioTrack.Builder()
                .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
                .setAudioFormat(
                    AudioFormat.Builder()
                        .setEncoding(AudioFormat.ENCODING_PCM_FLOAT)
                        .setSampleRate(PreviewSound.RATE)
                        .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                        .build(),
                )
                .setTransferMode(AudioTrack.MODE_STATIC)
                .setBufferSizeInBytes(bytes)
                .build()
        }.getOrNull() ?: return
        if (made.write(stereo, 0, stereo.size, AudioTrack.WRITE_BLOCKING) < 0) {
            made.release()
            return
        }
        made.setNotificationMarkerPosition(sound.size)
        made.setPlaybackPositionUpdateListener(object : AudioTrack.OnPlaybackPositionUpdateListener {
            override fun onMarkerReached(t: AudioTrack) = release(t)
            override fun onPeriodicNotification(t: AudioTrack) {}
        })
        track = made
        runCatching { made.play() }.onFailure { release(made) }
    }

    @Synchronized
    fun stop() {
        track?.let(::release)
    }

    @Synchronized
    private fun release(t: AudioTrack) {
        runCatching { t.stop() }
        t.release()
        if (track === t) track = null
    }
}

/**
 * Two seconds of a soft A major chord (A4, C#5, E5 with a little of their octaves), faded in and out (no clicks),
 * scaled so its loudest sample is the peak: the desktop app's sound. Silence is found by the loudest sample, and a
 * chord is about 8 dB under its peak, like much music.
 */
object PreviewSound {
    const val RATE = 44100
    private const val LENGTH = RATE * 2
    private const val FADE = RATE / 10 // 100 ms
    private val notes = doubleArrayOf(440.0, 554.37, 659.26)
    private val phases = doubleArrayOf(0.0, 2.1, 4.2) // spread, so the notes don't all peak together

    fun chord(peak: Float): FloatArray {
        val raw = DoubleArray(LENGTH)
        var loudest = 0.0
        for (i in 0 until LENGTH) {
            val t = i.toDouble() / RATE
            var value = 0.0
            for (n in notes.indices) {
                value += sin(2 * PI * notes[n] * t + phases[n]) + 0.3 * sin(4 * PI * notes[n] * t + phases[n])
            }
            raw[i] = value * min(1.0, min(i, LENGTH - 1 - i) / FADE.toDouble())
            loudest = max(loudest, abs(raw[i]))
        }
        val scale = if (loudest > 0) peak / loudest else 0.0
        return FloatArray(LENGTH) { (raw[it] * scale).toFloat() }
    }
}
