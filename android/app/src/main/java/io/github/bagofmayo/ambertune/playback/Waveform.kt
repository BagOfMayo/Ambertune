package io.github.bagofmayo.ambertune.playback

import kotlin.math.max
import kotlin.math.min
import kotlin.math.sqrt

/**
 * The shape of a song's sound for the waveform on its page, as on the PC: how loud each slice of it is ([BARS] slices,
 * 0-1, the loudest 1). The whole song is decoded once; the shape is kept for songs opened again while the file is
 * the same.
 */
object Waveform {
    /** How many slices a song's shape has (finer than the bars drawn: the bar picks from them for its width). */
    const val BARS = 400

    private val cache = object : LinkedHashMap<String, FloatArray>(64, 0.75f, true) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, FloatArray>?) = size > 100
    }

    fun cached(key: String): FloatArray? = synchronized(cache) { cache[key] }

    /**
     * The shape of [key]'s song (decoded from [open] when not known yet), or null when it has no sound or can't be read.
     * With [disk] (a folder, and the name the song's file has there: its address, size and date), shapes are kept on
     * the phone too, so a song's waveform shows at once the next time.
     */
    fun read(key: String, open: () -> PcmSource, stop: () -> Boolean = { false }, disk: Pair<java.io.File, String>? = null): FloatArray? {
        cached(key)?.let { return it }
        val file = disk?.let { (folder, id) -> java.io.File(folder, sha(id) + ".wave") }
        file?.takeIf { it.length() == BARS * 4L }?.let { saved ->
            runCatching {
                val buffer = java.nio.ByteBuffer.wrap(saved.readBytes())
                FloatArray(BARS) { buffer.float }
            }.getOrNull()?.let { levels ->
                synchronized(cache) { cache[key] = levels }
                return levels
            }
        }
        val levels = runCatching { open().use { shape(it, stop) } }.getOrNull() ?: return null
        synchronized(cache) { cache[key] = levels }
        if (file != null && levels.size == BARS) {
            runCatching {
                file.parentFile?.mkdirs()
                val buffer = java.nio.ByteBuffer.allocate(BARS * 4)
                levels.forEach { buffer.putFloat(it) }
                file.writeBytes(buffer.array())
            }
        }
        return levels
    }

    private fun sha(text: String) = java.security.MessageDigest.getInstance("SHA-256").digest(text.toByteArray())
        .joinToString("") { "%02x".format(it) }.take(32)

    /** The shape of what [source] plays (read to the end), or null when it has no sound at all. */
    fun shape(source: PcmSource, stop: () -> Boolean = { false }): FloatArray? {
        val channels = max(1, source.channels)
        val rate = max(1, source.sampleRate)
        // The loudness (RMS) of every 20 ms block; slices are made from these once the real length is known.
        // Every 4th frame is enough for a picture of 400 bars, and four times quicker.
        val step = 4
        val blockFrames = max(1, rate / 50 / step)
        val blocks = ArrayList<Float>(15_000)
        val buffer = FloatArray(blockFrames * channels * 25)
        var sum = 0.0
        var frames = 0
        while (true) {
            if (stop()) return null
            val read = source.read(buffer)
            if (read <= 0) break
            var i = 0
            val stride = channels * step
            while (i + channels <= read) {
                var frame = 0f
                for (c in 0 until channels) {
                    val s = buffer[i + c]
                    frame += s * s
                }
                sum += frame / channels
                if (++frames == blockFrames) {
                    blocks += sqrt(sum / frames).toFloat()
                    sum = 0.0
                    frames = 0
                }
                i += stride
            }
        }
        if (frames > 0) blocks += sqrt(sum / frames).toFloat()
        return slice(blocks, BARS)
    }

    /** [count] slices from the blocks' loudness (RMS of each slice's blocks), the loudest 1; null for silence. */
    fun slice(blocks: List<Float>, count: Int): FloatArray? {
        if (blocks.isEmpty() || count <= 0) return null
        val levels = FloatArray(count)
        for (bar in 0 until count) {
            val from = (bar.toLong() * blocks.size / count).toInt()
            val to = max(from + 1, ((bar + 1).toLong() * blocks.size / count).toInt())
            var squares = 0.0
            for (b in from until min(to, blocks.size)) squares += blocks[b].toDouble() * blocks[b]
            levels[bar] = sqrt(squares / (to - from)).toFloat()
        }
        val loudest = levels.max()
        if (loudest <= 1e-5f) return null
        for (i in levels.indices) levels[i] /= loudest
        return levels
    }

    /** [count] bars from the slices: each bar the loudest slice it covers, so a short loud moment isn't lost. */
    fun resample(levels: FloatArray?, count: Int): FloatArray {
        val bars = FloatArray(max(0, count))
        if (levels == null || levels.isEmpty() || count <= 0) return bars
        for (i in 0 until count) {
            val from = i * levels.size.toDouble() / count
            val to = (i + 1) * levels.size.toDouble() / count
            val first = min(levels.size - 1, kotlin.math.floor(from).toInt())
            val last = min(levels.size - 1, max(first, kotlin.math.ceil(to).toInt() - 1))
            var loudest = 0f
            for (s in first..last) loudest = max(loudest, levels[s])
            bars[i] = loudest.coerceIn(0f, 1f)
        }
        return bars
    }
}
