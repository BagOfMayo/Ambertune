package io.github.bagofmayo.ambertune.playback

import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor
import io.github.bagofmayo.ambertune.library.CoverStore
import io.github.bagofmayo.ambertune.library.Song
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.sin
import kotlin.math.sqrt

/** Picking up where you left off, the player's items, and the equalizer and mono at work on the sound. */
@RunWith(RobolectricTestRunner::class)
class QueueAndSoundTest {
    @get:Rule
    val temp = TemporaryFolder()

    @After
    fun soundBack() = SoundControl.apply(SoundSettings())

    // ---------- The saved queue ----------

    @Test
    fun theQueueComesBackAsItWas() {
        val store = QueueStore(temp.root)
        val queue = SavedQueue(listOf("content://a", "content://b", "content://c"), index = 1, positionMs = 61_500, shuffle = true, repeatMode = 2,
            listenStarted = 1_765_000_000_000, listenedMs = 45_000, playId = 12)
        store.save(queue)
        assertEquals(queue, QueueStore(temp.root).read())
    }

    @Test
    fun theSongsAreWrittenOnlyWhenTheyChange() {
        val store = QueueStore(temp.root)
        val songs = File(temp.root, "queue.txt")
        store.save(SavedQueue(listOf("content://a", "content://b"), 0, 0, false, 0))
        songs.setLastModified(1_000_000_000_000)
        store.save(SavedQueue(listOf("content://a", "content://b"), 1, 12_000, false, 0), songsChanged = false)
        assertEquals(1_000_000_000_000, songs.lastModified()) // only where it stands was written
        assertEquals(12_000, store.read()!!.positionMs)
        store.save(SavedQueue(listOf("content://b"), 0, 0, false, 0), songsChanged = true)
        assertEquals(listOf("content://b"), store.read()!!.uris)
    }

    @Test
    fun aDamagedOrMissingQueueIsNothingToPickUp() {
        val store = QueueStore(temp.root)
        assertNull(store.read())
        File(temp.root, "queue.txt").writeText("something else\ncontent://a\n")
        assertNull(store.read())
        File(temp.root, "queue.txt").writeText("ambertune-queue 1\ncontent://a\ncontent://b\n")
        File(temp.root, "queue-state.txt").writeText("7\n-5\nx\n9\n")
        val read = store.read()!!
        assertEquals(1, read.index) // kept inside the queue
        assertEquals(0, read.positionMs)
        assertFalse(read.shuffle)
        assertEquals(2, read.repeatMode)
        store.clear()
        assertNull(store.read())
    }

    // ---------- The player's items ----------

    @Test
    fun anItemCarriesTheSongAndWhereItsSoundIs() {
        val covers = CoverStore(temp.newFolder("covers"))
        val song = Song("content://x/1", "A/B/1.mp3", "Harbor Lights", "Neon Harbor", "Night Signals", durationMs = 200_000, cover = "abc")
        val item = QueueItems.of(song, covers, SilenceTrim(1_950, 197_300))
        assertEquals("content://x/1", item.mediaId)
        assertEquals("Harbor Lights", item.mediaMetadata.title)
        assertEquals("abc", item.mediaMetadata.extras!!.getString(QueueItems.EXTRA_COVER))
        assertEquals(200_000, item.mediaMetadata.extras!!.getLong(QueueItems.EXTRA_LENGTH))
        assertEquals(SilenceTrim(1_950, 197_300), QueueItems.trimOf(item))
        assertNull(QueueItems.trimOf(QueueItems.withTrim(item, null)))
        assertNull(QueueItems.trimOf(QueueItems.withTrim(item, SilenceTrim.NONE))) // the whole song: no clipping
    }

    @Test
    fun songsOfOneAlbumAreKnown() {
        val covers = CoverStore(temp.newFolder("covers"))
        fun item(album: String, artist: String, albumArtist: String = "") =
            QueueItems.of(Song("content://${album.hashCode()}/$artist", "x.mp3", "T", artist, album, albumArtist), covers)
        assertTrue(QueueItems.sameAlbum(item("Tidal", "Copper Coast"), item("Tidal", "copper coast")))
        assertFalse(QueueItems.sameAlbum(item("Tidal", "Copper Coast"), item("Orbit", "Copper Coast")))
        assertFalse(QueueItems.sameAlbum(item(Song.UNKNOWN_ALBUM, "A"), item(Song.UNKNOWN_ALBUM, "A"))) // not an album
        assertTrue(QueueItems.sameAlbum(item("Mix", "One", "Various Artists"), item("Mix", "Two", "Various Artists")))
    }

    // ---------- The equalizer and mono ----------

    @Test
    fun offTheSoundIsLeftAsItIs() {
        val input = tone(1000.0, 0.5)
        assertEquals(rms(input), rms(process(input)), 0.0005)
    }

    @Test
    fun aBoostedBandIsLouderAndTheOthersAreNot() {
        val gains = List(10) { if (SoundSettings.FREQUENCIES[it] == 1000) 12.0 else 0.0 }
        SoundControl.apply(SoundSettings(equalizerOn = true, gains = gains))
        val boosted = rms(process(tone(1000.0, 0.1)))
        // +12 dB at 1 kHz, the whole sound 6 dB down first (half the largest boost): about +6 dB, twice as loud.
        assertEquals(2.0, boosted / rms(tone(1000.0, 0.1)), 0.15)
        val other = rms(process(tone(60.0, 0.1)))
        assertEquals(0.5, other / rms(tone(60.0, 0.1)), 0.06) // far from the band: only the 6 dB down
    }

    @Test
    fun aBoostNeverClips() {
        SoundControl.apply(SoundSettings(equalizerOn = true, gains = List(10) { 12.0 }))
        val out = process(tone(1000.0, 0.95))
        assertTrue(out.maxOf { abs(it) } <= 0.99f + 1e-4f)
    }

    @Test
    fun monoMixesLeftAndRight() {
        SoundControl.apply(SoundSettings(mono = true))
        val left = FloatArray(2000) { if (it % 2 == 0) 0.6f else 0f } // left only
        val out = process(left)
        for (i in out.indices step 2) {
            assertEquals(0.3f, out[i], 1e-5f)
            assertEquals(0.3f, out[i + 1], 1e-5f)
        }
    }

    private fun tone(frequency: Double, peak: Double, rate: Int = 44100): FloatArray =
        FloatArray(rate * 2) { (peak * sin(2 * PI * frequency * (it / 2) / rate)).toFloat() } // 1 s stereo

    private fun rms(samples: FloatArray): Double {
        val tail = samples.copyOfRange(samples.size / 2, samples.size) // after the filters settle
        return sqrt(tail.sumOf { it.toDouble() * it } / tail.size)
    }

    private fun process(samples: FloatArray): FloatArray {
        val processor = EqualizerProcessor()
        processor.configure(AudioProcessor.AudioFormat(44100, 2, C.ENCODING_PCM_FLOAT))
        processor.flush(AudioProcessor.StreamMetadata.DEFAULT)
        val input = ByteBuffer.allocateDirect(samples.size * 4).order(ByteOrder.nativeOrder())
        samples.forEach { input.putFloat(it) }
        input.flip()
        processor.queueInput(input)
        val output = processor.output.order(ByteOrder.nativeOrder())
        return FloatArray(output.remaining() / 4) { output.float }
    }
}
