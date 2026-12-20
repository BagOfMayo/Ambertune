package io.github.bagofmayo.ambertune.playback

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.sin

/** "Skip silence between songs": the levels and the finding, with the desktop app's cases (the phone's volume in place of Windows'). */
class SkipSilenceTest {
    // ---------- The level ----------

    @Test
    fun aTypedLevelIsRead() {
        val cases = mapOf("-60" to -60, "60" to -60, " -45 dB " to -45, "−70" to -70, "-90" to -90, "-20" to -20, "-91" to null, "-10" to null, "" to null, "loud" to null)
        for ((text, expected) in cases) assertEquals(text, expected, SilenceLevel.parse(text))
    }

    @Test
    fun theLevelIsWhatReachesTheSpeakers() {
        data class Case(val level: Int, val volume: Float, val gain: Float, val phoneDb: Double, val expected: Int)
        listOf(
            Case(-60, 1f, 1f, 0.0, -60), // full volume: the level itself
            Case(-60, 0.5f, 1f, 0.0, -54),
            Case(-60, 1f, 1f, -20.0, -40), // the phone 20 dB down
            Case(-60, 0.5f, 1f, -20.0, -34),
            Case(-60, 1f, 2f, 0.0, -66),
            Case(-60, 0.01f, 1f, -30.0, -15), // very low: never above -15 dB (that's music, not a fade)
            Case(-20, 0.01f, 1f, -30.0, -15),
            Case(-60, 0f, 1f, -30.0, -60), // muted: nothing to go by, the level is kept
            Case(-60, 1f, 1f, 6.0, -60), // never louder than full
            Case(-60, 1f, 1f, Double.NaN, -60),
        ).forEach { assertEquals(it.toString(), it.expected, SilenceLevel.heard(it.level, it.volume, it.gain, it.phoneDb)) }
    }

    @Test
    fun turnedFarDownLevelsAboveAPointAllReachTheCeiling() {
        assertEquals(-15, SilenceLevel.sameAbove(1f, 0.0))
        val sameAbove = SilenceLevel.sameAbove(1f, -37.0)
        assertEquals(-52, sameAbove)
        assertEquals(SilenceLevel.VOLUME_CEILING, SilenceLevel.heard(sameAbove + 1, 1f, 1f, -37.0))
        assertTrue(SilenceLevel.heard(sameAbove - 1, 1f, 1f, -37.0) < SilenceLevel.VOLUME_CEILING)
    }

    @Test
    fun thePreviewNotCountingTheVolumeSoundsExactlyAtTheLevel() {
        // The phone 6 dB down: played 6 dB louder, so -20 still reaches the speakers.
        assertEquals(SilenceLevel.amplitude(-20) * 1.9953f, SilenceLevel.previewPeak(-20, false, 1f, -6.0), 1e-4f)
        assertEquals(-20, SilenceLevel.previewReaches(-20, -6.0))
        assertEquals(SilenceLevel.amplitude(-60), SilenceLevel.previewPeak(-60, false, 1f, 0.0), 1e-7f)
        // The phone 30 dB down: full scale is the most it can play, -30 at the speakers.
        assertEquals(1f, SilenceLevel.previewPeak(-20, false, 1f, -30.0), 0f)
        assertEquals(-30, SilenceLevel.previewReaches(-20, -30.0))
    }

    @Test
    fun thePreviewCountingTheVolumePlaysTheLoudestSkippedSound() {
        // The phone 20 dB down: what's quieter than -40 in the file is skipped; the preview is -40 in the file.
        assertEquals(SilenceLevel.amplitude(-40), SilenceLevel.previewPeak(-60, true, 1f, -20.0), 1e-6f)
    }

    @Test
    fun thePreviewSoundPeaksAtTheLevelForTwoSeconds() {
        val sound = PreviewSound.chord(SilenceLevel.amplitude(-40))
        assertEquals(PreviewSound.RATE * 2, sound.size)
        assertEquals(0.01f, sound.maxOf { abs(it) }, 0.0001f)
        assertEquals(0f, sound.first(), 0f) // faded in and out: no clicks
        assertEquals(0f, sound.last(), 0f)
        assertTrue(sound.contentEquals(PreviewSound.chord(SilenceLevel.amplitude(-40)))) // the same every time
    }

    // ---------- Finding the silence ----------

    @Test
    fun silenceAtBothEndsIsFound() {
        val trim = SilenceFinder.find(Pcm(44100, 2.0 to 0f, 5.0 to 0.3f, 3.0 to 0f))
        assertEquals(1950.0, trim.startMs.toDouble(), 10.0) // 50 ms before the sound
        assertEquals(7300.0, trim.endMs!!.toDouble(), 10.0) // 300 ms after it
    }

    @Test
    fun shortSilencesAndSongsThatEndInSoundAreLeftAlone() {
        assertEquals(SilenceTrim.NONE, SilenceFinder.find(Pcm(48000, 0.3 to 0f, 6.0 to 0.3f, 0.2 to 0f)))
    }

    @Test
    fun aLongSilenceAtTheEndIsFoundFurtherBack() {
        val trim = SilenceFinder.find(Pcm(22050, 4.0 to 0.3f, 50.0 to 0f))
        assertEquals(0L, trim.startMs)
        assertEquals(4300.0, trim.endMs!!.toDouble(), 10.0)
    }

    @Test
    fun aHiddenSongAfterTheSilenceKeepsTheSongPlayingToTheEnd() {
        assertNull(SilenceFinder.find(Pcm(22050, 4.0 to 0.3f, 30.0 to 0f, 3.0 to 0.3f)).endMs)
    }

    @Test
    fun aQuietTailIsSoundAtMinus60AndSilenceAtMinus40() {
        val song = { Pcm(44100, 4.0 to 0.3f, 5.0 to SilenceLevel.amplitude(-50)) }
        assertNull(SilenceFinder.find(song(), -60).endMs) // -50 dB is louder than -60: the tail is heard
        assertEquals(4300.0, SilenceFinder.find(song(), -40).endMs!!.toDouble(), 10.0)
    }

    @Test
    fun countingTheVolumeAQuietTailIsSkippedWhenThePhoneIsTurnedDown() {
        // The user's case: a part at -50 dB with the level at -60.
        val song = { Pcm(44100, 4.0 to 0.3f, 5.0 to SilenceLevel.amplitude(-50)) }
        assertNull(SilenceFinder.find(song(), SilenceLevel.heard(-60, 1f, 1f, 0.0)).endMs) // full volume: heard
        assertNull(SilenceFinder.find(song(), -60).endMs) // not counting the volume: never skipped
        val turnedDown = SilenceLevel.heard(-60, 1f, 1f, -25.0) // the phone 25 dB down: -50 can't be heard
        assertEquals(-35, turnedDown)
        assertEquals(4300.0, SilenceFinder.find(song(), turnedDown).endMs!!.toDouble(), 10.0)
    }

    /** A made-up song: stretches of a 440 Hz tone (seconds to loudest sample), stereo. */
    private class Pcm(override val sampleRate: Int, vararg val parts: Pair<Double, Float>) : PcmSource {
        override val channels = 2
        private val samples: FloatArray
        private var position = 0

        init {
            val list = ArrayList<Float>()
            var frame = 0L
            for ((seconds, peak) in parts) {
                repeat((seconds * sampleRate).toInt()) {
                    val value = (peak * sin(2 * PI * 440 * frame / sampleRate)).toFloat()
                    list += value
                    list += value
                    frame++
                }
            }
            samples = list.toFloatArray()
        }

        override val durationMs = samples.size / 2 * 1000L / sampleRate

        override fun read(buffer: FloatArray): Int {
            val count = minOf(buffer.size, samples.size - position)
            if (count <= 0) return 0
            samples.copyInto(buffer, 0, position, position + count)
            position += count
            return count
        }

        override fun seekMs(ms: Long) {
            position = ((ms * sampleRate / 1000) * 2).toInt().coerceIn(0, samples.size)
        }

        override fun close() {}
    }
}
