package io.github.bagofmayo.ambertune.playback

import android.content.Context
import android.media.AudioFormat
import android.media.MediaCodec
import android.media.MediaExtractor
import android.media.MediaFormat
import android.net.Uri
import java.nio.ByteOrder
import java.util.concurrent.ConcurrentHashMap

/**
 * A song file decoded with the phone's own decoders (MediaExtractor + MediaCodec), for finding its silence. Only the
 * parts read are decoded: a seek jumps to the nearest frame before and leaves out what comes before the place asked for.
 */
class DecodedSong(context: Context, uri: Uri, sparse: Boolean = false) : PcmSource {
    private val extractor = MediaExtractor()
    private val codec: MediaCodec
    private val info = MediaCodec.BufferInfo()
    private var pending = FloatArray(0) // decoded samples not handed out yet
    private var pendingAt = 0
    private var inputDone = false
    private var outputDone = false
    private var skipUntilUs = -1L
    private var floatOutput = false

    // Sparse (for a waveform): only short runs of the song's frames, spread evenly through it, go to the decoder; the
    // first frame of each run only primes it (it can come out wrong without the frame before) and is left out.
    private var sparseGapUs = 0L
    private var nextRunUs = 0L
    private var runLeft = 0
    private val primers = ArrayDeque<Long>()

    override val sampleRate: Int
    override val channels: Int
    override val durationMs: Long

    init {
        extractor.setDataSource(context, uri, null)
        val track = (0 until extractor.trackCount).firstOrNull {
            extractor.getTrackFormat(it).getString(MediaFormat.KEY_MIME)?.startsWith("audio/") == true
        } ?: run {
            extractor.release()
            throw IllegalArgumentException("No sound in $uri")
        }
        extractor.selectTrack(track)
        val format = extractor.getTrackFormat(track)
        sampleRate = format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
        channels = format.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
        durationMs = if (format.containsKey(MediaFormat.KEY_DURATION)) format.getLong(MediaFormat.KEY_DURATION) / 1000 else 0
        if (sparse && durationMs > 0) sparseGapUs = durationMs * 1000 / SPARSE_RUNS
        codec = MediaCodec.createDecoderByType(format.getString(MediaFormat.KEY_MIME)!!)
        try {
            codec.configure(format, null, null, 0)
            codec.start()
        } catch (e: Exception) {
            codec.release()
            extractor.release()
            throw e
        }
    }

    override fun read(buffer: FloatArray): Int {
        var written = 0
        while (written < buffer.size) {
            if (pendingAt < pending.size) {
                val count = minOf(buffer.size - written, pending.size - pendingAt)
                System.arraycopy(pending, pendingAt, buffer, written, count)
                pendingAt += count
                written += count
                continue
            }
            if (outputDone || !decodeMore()) break
        }
        return written - written % channels.coerceAtLeast(1)
    }

    override fun seekMs(ms: Long) {
        extractor.seekTo(ms * 1000, MediaExtractor.SEEK_TO_PREVIOUS_SYNC)
        codec.flush()
        pending = FloatArray(0)
        pendingAt = 0
        inputDone = false
        outputDone = false
        skipUntilUs = ms * 1000
    }

    // Feeds the decoder and takes one block of samples out; false at the end. Every free input slot is filled without
    // waiting, and it only waits for output when nothing could go in (waiting 10 ms for each of a song's thousands of
    // frames made reading a whole song take up to a minute).
    private fun decodeMore(): Boolean {
        while (true) {
            var fed = false
            while (!inputDone) {
                val index = codec.dequeueInputBuffer(0)
                if (index < 0) break
                if (sparseGapUs > 0 && runLeft == 0) {
                    while (true) {
                        val at = extractor.sampleTime
                        if (at < 0) break
                        if (at >= nextRunUs) {
                            runLeft = RUN_FRAMES
                            primers.addLast(at)
                            nextRunUs = at + sparseGapUs
                            break
                        }
                        extractor.advance()
                    }
                }
                val input = codec.getInputBuffer(index)!!
                val size = extractor.readSampleData(input, 0)
                if (size < 0) {
                    codec.queueInputBuffer(index, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
                    inputDone = true
                } else {
                    codec.queueInputBuffer(index, 0, size, extractor.sampleTime, 0)
                    extractor.advance()
                    if (runLeft > 0) runLeft--
                }
                fed = true
            }
            val out = codec.dequeueOutputBuffer(info, if (fed) 0L else 2_000L)
            when {
                out == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> {
                    val format = codec.outputFormat
                    floatOutput = format.containsKey(MediaFormat.KEY_PCM_ENCODING) &&
                        format.getInteger(MediaFormat.KEY_PCM_ENCODING) == AudioFormat.ENCODING_PCM_FLOAT
                }
                out >= 0 -> {
                    val end = info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0
                    if (sparseGapUs > 0 && !end) {
                        val at = info.presentationTimeUs
                        while (primers.isNotEmpty() && primers.first() < at) primers.removeFirst()
                        if (primers.isNotEmpty() && primers.first() == at) {
                            primers.removeFirst()
                            codec.releaseOutputBuffer(out, false)
                            continue
                        }
                    }
                    val data = codec.getOutputBuffer(out)!!.order(ByteOrder.nativeOrder())
                    data.position(info.offset)
                    data.limit(info.offset + info.size)
                    var samples = if (floatOutput) {
                        FloatArray(info.size / 4).also { data.asFloatBuffer().get(it) }
                    } else {
                        // In one go (taking them one by one through the buffer is many times slower).
                        val raw = ShortArray(info.size / 2)
                        data.asShortBuffer().get(raw)
                        val scale = 1f / 32768f
                        FloatArray(raw.size) { raw[it] * scale }
                    }
                    codec.releaseOutputBuffer(out, false)
                    // After a seek: leave out what comes before the place asked for.
                    if (skipUntilUs >= 0) {
                        val frames = samples.size / channels.coerceAtLeast(1)
                        val skipFrames = ((skipUntilUs - info.presentationTimeUs) * sampleRate / 1_000_000L).coerceIn(0, frames.toLong()).toInt()
                        if (skipFrames >= frames && !end) continue
                        samples = samples.copyOfRange(skipFrames * channels, samples.size)
                        skipUntilUs = -1
                    }
                    if (end) outputDone = true
                    pending = samples
                    pendingAt = 0
                    return samples.isNotEmpty() || !end
                }
                out == MediaCodec.INFO_TRY_AGAIN_LATER -> continue
            }
        }
    }

    private companion object {
        /** How many runs a sparse read takes from a song (two for each of the waveform's 400 bars). */
        const val SPARSE_RUNS = 800L

        /** Frames in a run: one to prime the decoder, two kept. */
        const val RUN_FRAMES = 3
    }

    override fun close() {
        runCatching { codec.stop() }
        codec.release()
        extractor.release()
    }
}

/** Measures songs' silence (in the background) and remembers it for songs played again. */
class SilenceMeasurer(private val context: Context) {
    private data class Key(val uri: String, val level: Int)

    private val known = ConcurrentHashMap<Key, SilenceTrim>()
    private val measuring = ConcurrentHashMap<Key, Any>()

    fun cached(uri: String, level: Int): SilenceTrim? = known[Key(uri, level)]

    /** The silence at the song's two ends (call it away from the screen's thread). NONE when it can't be decoded. */
    fun measure(uri: String, level: Int): SilenceTrim {
        val key = Key(uri, level)
        known[key]?.let { return it }
        // The same song asked for twice at once (as the next song and then the playing one) is measured once.
        synchronized(measuring.computeIfAbsent(key) { Any() }) {
            known[key]?.let { return it }
            val trim = runCatching { DecodedSong(context, Uri.parse(uri)).use { SilenceFinder.find(it, level) } }.getOrDefault(SilenceTrim.NONE)
            if (known.size > 500) known.clear()
            known[key] = trim
            measuring.remove(key)
            return trim
        }
    }
}
