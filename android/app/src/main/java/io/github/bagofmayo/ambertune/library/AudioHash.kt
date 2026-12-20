package io.github.bagofmayo.ambertune.library

import java.io.EOFException
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.nio.ByteBuffer
import java.nio.channels.FileChannel
import java.security.MessageDigest

/**
 * A fingerprint of a song file's sound, exactly as the PC app makes it (AudioHash.cs, rules version 1): SHA-256 of
 * the audio data only, leaving out the tags (title, artist, cover...), so editing them doesn't change it, while
 * another recording or encoding does. It's how the phone and the PC tell they have the same song, whatever the file
 * is called on each.
 *
 * The bytes hashed, by container (recognised from the file's content, not its extension):
 * - MP3 and ADTS AAC: everything between the ID3v2 tags at the start (and any zero bytes around them) and the ID3v1,
 *   APEv2, Lyrics3v2 and appended ID3v2 tags at the end;
 * - FLAC: the audio frames after the metadata blocks (ID3 tags around the stream are left out as for MP3);
 * - WAV: the body of the "data" chunk; AIFF: the body of the "SSND" chunk;
 * - MP4 (.m4a): the bodies of the "mdat" boxes, in file order;
 * - WMA (ASF): the Data Object after its 24-byte object header.
 *
 * A file whose layout isn't recognised, or that has no audio bytes, is hashed whole. The result is lowercase hex.
 * The tests compare it with the PC app's own results on the same files (app/src/test/resources/desktop-reference).
 * When the rules change on the PC, [VERSION] goes up there and here together.
 */
object AudioHash {
    /** The version of the rules above, as on the PC (written into library files). */
    const val VERSION = 1

    private val asfHeaderObject = bytes(0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C)
    private val asfDataObject = bytes(0x36, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C)

    private fun bytes(vararg values: Int) = ByteArray(values.size) { values[it].toByte() }

    /** The fingerprint of a file on disk. */
    fun compute(file: File, isActive: () -> Boolean = { true }): String =
        RandomAccessFile(file, "r").use { compute(it.channel, isActive) }

    /**
     * The fingerprint of a whole file's content, read through [channel] (only positional reads: it may be shared).
     * [isActive] is asked between pieces: false stops it ([java.util.concurrent.CancellationException]).
     * @throws IOException the file can't be read, or got shorter while it was read.
     */
    fun compute(channel: FileChannel, isActive: () -> Boolean = { true }): String {
        val source = Source(channel)
        var regions = audioRegions(source)
        if (regions == null || regions.sumOf { it.second } == 0L) regions = listOf(0L to source.length)

        val sha = MessageDigest.getInstance("SHA-256")
        val buffer = ByteBuffer.allocate(1 shl 16)
        for ((start, length) in regions) {
            var position = start
            var left = length
            while (left > 0) {
                if (!isActive()) throw java.util.concurrent.CancellationException("Stopped")
                buffer.clear()
                buffer.limit(minOf(buffer.capacity().toLong(), left).toInt())
                val read = channel.read(buffer, position)
                if (read <= 0) throw EOFException("The file got shorter while it was read.")
                sha.update(buffer.array(), 0, read)
                position += read
                left -= read
            }
        }
        return sha.digest().joinToString("") { "%02x".format(it.toInt() and 0xFF) }
    }

    /** A file read at given places. */
    internal class Source(private val channel: FileChannel) {
        val length: Long = channel.size()

        /** Up to [count] bytes from [position] (fewer at the end of the file). */
        fun readAt(position: Long, count: Int): ByteArray {
            if (position < 0 || position >= length) return ByteArray(0)
            val buffer = ByteBuffer.allocate(count)
            var at = position
            while (buffer.hasRemaining()) {
                val read = channel.read(buffer, at)
                if (read <= 0) break
                at += read
            }
            return if (buffer.position() == count) buffer.array() else buffer.array().copyOf(buffer.position())
        }
    }

    /** Where the sound is: (start, length) ranges in file order; null when the layout isn't recognised. */
    internal fun audioRegions(source: Source): List<Pair<Long, Long>>? {
        var end = source.length
        val head = source.readAt(0, 16)
        if (head.isAscii(0, "RIFF") && head.isAscii(8, "WAVE")) return chunk(source, 12, end, bigEndian = false, wanted = "data")
        if (head.isAscii(0, "FORM") && (head.isAscii(8, "AIFF") || head.isAscii(8, "AIFC"))) return chunk(source, 12, end, bigEndian = true, wanted = "SSND")
        if (head.isAscii(4, "ftyp")) return mp4(source, end)
        if (head.contentEquals(asfHeaderObject)) return asf(source, end)

        val start = skipLeadingTags(source, end)
        end = trailingTagsStart(source, start, end)
        if (source.readAt(start, 4).isAscii(0, "fLaC")) return flac(source, start + 4, end)
        return if (end > start) listOf(start to end - start) else null
    }

    // RIFF (little-endian sizes) and AIFF (big-endian) files: a list of chunks, each padded to an even length.
    private fun chunk(source: Source, from: Long, end: Long, bigEndian: Boolean, wanted: String): List<Pair<Long, Long>>? {
        var position = from
        while (position + 8 <= end) {
            val header = source.readAt(position, 8)
            if (header.size < 8) return null
            val size = if (bigEndian) header.uint32BigEndian(4) else header.uint32LittleEndian(4)
            val body = position + 8
            if (header.isAscii(0, wanted)) return listOf(body to minOf(size, end - body)) // an unfinished file may claim more
            position = body + size + (size and 1)
        }
        return null
    }

    // MP4: boxes of [32-bit size][type], where size 1 means a 64-bit size follows and 0 means "to the end of the file".
    private fun mp4(source: Source, end: Long): List<Pair<Long, Long>>? {
        val regions = ArrayList<Pair<Long, Long>>()
        var position = 0L
        while (position + 8 <= end) {
            val header = source.readAt(position, 16)
            var size = header.uint32BigEndian(0)
            var headerSize = 8
            if (size == 1L) {
                if (header.size < 16) return null
                size = header.int64BigEndian(8) // as the PC reads it: a size past 2^63 is negative there too
                headerSize = 16
            } else if (size == 0L) {
                size = end - position
            }
            if (size < headerSize) return null

            val boxEnd = if (size > end - position) end else position + size
            if (header.isAscii(4, "mdat")) regions += (position + headerSize) to (boxEnd - position - headerSize)
            position = boxEnd
        }
        return regions.ifEmpty { null }
    }

    // ASF (WMA): top-level objects of [16-byte GUID][64-bit little-endian size].
    private fun asf(source: Source, end: Long): List<Pair<Long, Long>>? {
        var position = 0L
        while (position + 24 <= end) {
            val header = source.readAt(position, 24)
            val size = header.int64LittleEndian(16)
            val objectEnd = if (size < 24 || size > end - position) end else position + size
            if (header.copyOfRange(0, 16).contentEquals(asfDataObject)) return listOf((position + 24) to (objectEnd - position - 24))
            if (size < 24) return null
            position = objectEnd
        }
        return null
    }

    // FLAC: metadata blocks of [last flag + type][24-bit size], then the audio frames.
    private fun flac(source: Source, from: Long, end: Long): List<Pair<Long, Long>>? {
        var position = from
        while (true) {
            val header = source.readAt(position, 4)
            if (header.size < 4) return null
            position += 4 + ((header.u(1) shl 16) or (header.u(2) shl 8) or header.u(3))
            if (position > end) return null
            if (header.u(0) and 0x80 != 0) return listOf(position to end - position)
        }
    }

    // ID3v2 tags at the start, and zero bytes before, between or after them (a tag editor may take those into a tag's
    // padding, or leave padding behind).
    private fun skipLeadingTags(source: Source, end: Long): Long {
        var position = 0L
        while (true) {
            val next = skipZeros(source, skipId3v2(source, position, end), end)
            if (next == position) return position
            position = next
        }
    }

    // ID3v2 tags: "ID3", version, flags, then a 28-bit "syncsafe" size (+10 for a footer).
    private fun skipId3v2(source: Source, from: Long, end: Long): Long {
        var position = from
        while (position + 10 <= end) {
            val header = source.readAt(position, 10)
            if (header.size < 10 || !header.isAscii(0, "ID3") || header.u(3) == 0xFF || header.u(4) == 0xFF || !header.isSyncsafe(6)) break
            val next = position + 10 + header.syncsafe(6) + (if (header.u(5) and 0x10 != 0) 10 else 0)
            if (next > end) break
            position = next
        }
        return position
    }

    private fun skipZeros(source: Source, from: Long, end: Long): Long {
        var position = from
        val limit = minOf(end, position + (1 shl 20))
        while (position < limit) {
            val chunk = source.readAt(position, minOf(4096L, limit - position).toInt())
            if (chunk.isEmpty()) break
            val firstNonZero = chunk.indexOfFirst { it != 0.toByte() }
            if (firstNonZero >= 0) return position + firstNonZero
            position += chunk.size
        }
        return position
    }

    // Tags at the end, in any order: ID3v1 (128 bytes, with an optional 227-byte "TAG+" before it), APEv2 (its footer
    // gives its size), Lyrics3v2 (a 6-digit size before "LYRICS200") and an appended ID3v2 tag (a "3DI" footer).
    private fun trailingTagsStart(source: Source, start: Long, from: Long): Long {
        var end = from
        while (end > start) {
            val room = end - start
            if (room >= 128 && source.readAt(end - 128, 3).isAscii(0, "TAG")) {
                end -= 128
                if (end - start >= 227 && source.readAt(end - 227, 4).isAscii(0, "TAG+")) end -= 227
                continue
            }

            if (room >= 32) {
                val footer = source.readAt(end - 32, 32)
                if (footer.isAscii(0, "APETAGEX")) {
                    val size = footer.uint32LittleEndian(12) // with the footer, without the header
                    val hasHeader = footer.uint32LittleEndian(20) and 0x80000000L != 0L
                    val total = size + if (hasHeader) 32 else 0
                    if (total < 32 || total > room) break
                    end -= total
                    continue
                }
            }

            if (room >= 15) {
                val tail = source.readAt(end - 15, 15)
                if (tail.isAscii(6, "LYRICS200")) {
                    val digits = String(tail, 0, 6, Charsets.ISO_8859_1)
                    val size = if (digits.all { it in '0'..'9' }) digits.toLong() else -1
                    if (size >= 0 && size + 15 <= room) {
                        end -= size + 15
                        continue
                    }
                }
            }

            if (room >= 20) {
                val footer = source.readAt(end - 10, 10)
                if (footer.isAscii(0, "3DI") && footer.isSyncsafe(6) && footer.syncsafe(6) + 20 <= room) {
                    end -= footer.syncsafe(6) + 20
                    continue
                }
            }
            break
        }
        return end
    }

    private fun ByteArray.u(index: Int) = this[index].toInt() and 0xFF

    private fun ByteArray.isSyncsafe(offset: Int) = (u(offset) or u(offset + 1) or u(offset + 2) or u(offset + 3)) and 0x80 == 0

    private fun ByteArray.syncsafe(offset: Int): Long =
        ((u(offset) shl 21) or (u(offset + 1) shl 14) or (u(offset + 2) shl 7) or u(offset + 3)).toLong()

    private fun ByteArray.uint32BigEndian(offset: Int): Long =
        (u(offset).toLong() shl 24) or (u(offset + 1).toLong() shl 16) or (u(offset + 2).toLong() shl 8) or u(offset + 3).toLong()

    private fun ByteArray.uint32LittleEndian(offset: Int): Long =
        (u(offset + 3).toLong() shl 24) or (u(offset + 2).toLong() shl 16) or (u(offset + 1).toLong() shl 8) or u(offset).toLong()

    private fun ByteArray.int64BigEndian(offset: Int): Long = (0 until 8).fold(0L) { value, i -> (value shl 8) or u(offset + i).toLong() }

    private fun ByteArray.int64LittleEndian(offset: Int): Long = (7 downTo 0).fold(0L) { value, i -> (value shl 8) or u(offset + i).toLong() }

    private fun ByteArray.isAscii(offset: Int, text: String): Boolean {
        if (size < offset + text.length) return false
        for (i in text.indices) if (this[offset + i] != text[i].code.toByte()) return false
        return true
    }
}
