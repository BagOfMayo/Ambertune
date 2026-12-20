package io.github.bagofmayo.ambertune.playback

import io.github.bagofmayo.ambertune.library.LibraryDatabase
import io.github.bagofmayo.ambertune.library.Song
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import kotlin.math.PI
import kotlin.math.log10
import kotlin.math.sin

/** The volume evened out (BS.1770 loudness, as the PC), songs' own sound settings, and the waveform's shape. */
@RunWith(RobolectricTestRunner::class)
class SoundOfSongsTest {
    /** A made-up song: [seconds] of a sine at [amplitude] in every channel (or silence). */
    private class Tone(override val sampleRate: Int, override val channels: Int, seconds: Double, amplitude: Double, hz: Double = 997.0, shape: (Double) -> Double = { 1.0 }) : PcmSource {
        private val frames = (seconds * sampleRate).toInt()
        private val samples = FloatArray(frames * channels) { i ->
            val t = (i / channels).toDouble() / sampleRate
            (amplitude * shape(t / seconds) * sin(2 * PI * hz * t)).toFloat()
        }
        private var at = 0
        override val durationMs = (seconds * 1000).toLong()
        override fun read(buffer: FloatArray): Int {
            val count = minOf(buffer.size, samples.size - at)
            if (count <= 0) return 0
            System.arraycopy(samples, at, buffer, 0, count)
            at += count
            return count
        }
        override fun seekMs(ms: Long) {
            at = ((ms * sampleRate / 1000).toInt() * channels).coerceIn(0, samples.size)
        }
        override fun close() {}
    }

    @Test
    fun aToneMeasuresAsTheStandardSays() {
        // BS.1770: a 997 Hz sine at 0 dBFS in one channel is -3.01 LUFS; 20 dB quieter, -23.01.
        val one = Loudness.measure(Tone(48_000, 1, 10.0, 0.1))!!
        assertEquals(-23.01, one.lufs, 0.1)
        assertEquals(0.1, one.peak, 0.001)
        // The same in both ears is 3 dB louder, at any sample rate.
        assertEquals(-20.0, Loudness.measure(Tone(44_100, 2, 10.0, 0.1))!!.lufs, 0.1)
        // Silence, or less than 400 ms of sound: not measurable.
        assertNull(Loudness.measure(Tone(48_000, 2, 5.0, 0.0)))
        assertNull(Loudness.measure(Tone(48_000, 2, 0.3, 0.5)))
    }

    @Test
    fun songsAreBroughtToMinus14LufsWithinLimits() {
        assertEquals(1f, Loudness.gainFor(-14.0), 1e-4f)
        assertEquals(9.0, 20 * log10(Loudness.gainFor(-23.0).toDouble()), 0.01) // a quiet song: 9 dB louder
        assertEquals(-6.0, 20 * log10(Loudness.gainFor(-8.0).toDouble()), 0.01) // a loud one: 6 dB quieter
        assertEquals(12.0, 20 * log10(Loudness.gainFor(-40.0).toDouble()), 0.01) // at most 12 dB louder
        assertEquals(-15.0, 20 * log10(Loudness.gainFor(5.0).toDouble()), 0.01) // at most 15 dB quieter
        for (unknown in listOf(null, Loudness.NOT_MEASURABLE, Double.NaN, -80.0)) assertEquals(1f, Loudness.gainFor(unknown))
    }

    @Test
    fun theWaveformFollowsTheSongsLoudnessAndKeepsShortPeaks() {
        // Getting louder from start to end: the slices rise, the loudest is 1.
        val levels = Waveform.shape(Tone(8_000, 2, 20.0, 0.8, hz = 440.0) { 0.1 + 0.9 * it })!!
        assertEquals(Waveform.BARS, levels.size)
        assertEquals(1f, levels.max(), 1e-6f)
        assertTrue(levels.first() < 0.2f)
        assertTrue((1 until levels.size step 40).all { levels[it] >= levels[it - 1] - 0.02f })
        assertNull(Waveform.shape(Tone(8_000, 1, 3.0, 0.0)))
        // Fewer bars than slices: each bar is the loudest slice it covers.
        val spike = FloatArray(400) { if (it == 123) 1f else 0.1f }
        val bars = Waveform.resample(spike, 50)
        assertEquals(1f, bars.max())
        assertEquals(1, bars.count { it == 1f })
        assertArrayEquals(floatArrayOf(0f, 0f), Waveform.resample(null, 2), 0f)
    }

    // ---- Songs' own sound settings and loudness in the library

    private val context = RuntimeEnvironment.getApplication()

    @After
    fun cleanUp() {
        context.deleteDatabase("sound-test.db")
    }

    @Test
    fun ownSettingsAndLoudnessFollowARenamedSongAndAKeptCopy() {
        LibraryDatabase(context, "sound-test.db").use { db ->
            val a = Song("content://t/a", "a.mp3", "A")
            val b = Song("content://t/b", "b.mp3", "B")
            db.update(listOf(a, b), emptyList())
            val rock = SoundSettings(true, List(10) { it - 4.5 }, false)
            db.setSongSound(a.uri, rock)
            db.setLoudness(a.uri, -9.5, 0.98)
            assertEquals(mapOf(a.uri to rock.copy(gains = List(10) { (it - 4.5).coerceIn(-12.0, 12.0) })), db.songSounds())

            db.moveSong(a.uri, "content://t/a2")
            assertEquals(setOf("content://t/a2"), db.songSounds().keys)
            assertEquals(mapOf("content://t/a2" to -9.5), db.loudness())

            // A copy removed as a duplicate: its own settings go to the kept one, unless that has its own.
            db.mergeSong("content://t/a2", b.uri)
            assertEquals(setOf(b.uri), db.songSounds().keys)
            assertTrue(db.loudness().isEmpty())
            db.setSongSound(b.uri, null)
            assertTrue(db.songSounds().isEmpty())
        }
    }
}
