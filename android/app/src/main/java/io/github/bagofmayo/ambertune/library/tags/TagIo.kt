package io.github.bagofmayo.ambertune.library.tags

import java.io.OutputStream
import java.nio.ByteBuffer
import java.nio.channels.Channels
import java.nio.channels.FileChannel

/** A song file to read from anywhere (a file, or a file Android's folder access opened). */
class TagSource(private val channel: FileChannel) {
    val size: Long = channel.size()

    /** Up to [length] bytes from [position] (fewer at the end of the file). */
    fun read(position: Long, length: Int): ByteArray {
        if (position >= size || length <= 0) return ByteArray(0)
        val count = minOf(length.toLong(), size - position).toInt()
        val buffer = ByteBuffer.allocate(count)
        var at = position
        while (buffer.hasRemaining()) {
            val read = channel.read(buffer, at)
            if (read <= 0) break
            at += read
        }
        return if (buffer.position() == count) buffer.array() else buffer.array().copyOf(buffer.position())
    }

    /** Exactly [length] bytes, or a [TagException] when the file ends first. */
    fun readFully(position: Long, length: Int): ByteArray {
        if (length < 0 || position < 0 || position + length > size) throw TagException("The file ends too soon.")
        val bytes = read(position, length)
        if (bytes.size != length) throw TagException("The file ends too soon.")
        return bytes
    }

    /** Copies [length] bytes from [position] to [out]. */
    fun copyTo(position: Long, length: Long, out: OutputStream) {
        if (length <= 0) return
        if (position + length > size) throw TagException("The file ends too soon.")
        val target = Channels.newChannel(out)
        var done = 0L
        while (done < length) {
            val moved = channel.transferTo(position + done, length - done, target)
            if (moved <= 0) {
                // Some channels move nothing at a time: copy by hand.
                val chunk = read(position + done, minOf(1L shl 20, length - done).toInt())
                if (chunk.isEmpty()) throw TagException("The file ends too soon.")
                out.write(chunk)
                done += chunk.size
            } else {
                done += moved
            }
        }
    }
}

/** A new file, as pieces: new bytes, and stretches copied from the old file as they are. */
sealed interface Piece {
    class Bytes(val bytes: ByteArray) : Piece
    class Copy(val position: Long, val length: Long) : Piece
}

/** Writes the pieces out; returns the new file's size. */
fun List<Piece>.writeTo(source: TagSource, out: OutputStream): Long {
    var total = 0L
    for (piece in this) {
        when (piece) {
            is Piece.Bytes -> {
                out.write(piece.bytes)
                total += piece.bytes.size
            }
            is Piece.Copy -> {
                source.copyTo(piece.position, piece.length, out)
                total += piece.length
            }
        }
    }
    out.flush()
    return total
}

internal fun ByteArray.u8(at: Int) = this[at].toInt() and 0xFF
internal fun ByteArray.be16(at: Int) = (u8(at) shl 8) or u8(at + 1)
internal fun ByteArray.be32(at: Int): Long = (u8(at).toLong() shl 24) or (u8(at + 1).toLong() shl 16) or (u8(at + 2).toLong() shl 8) or u8(at + 3).toLong()
internal fun ByteArray.le32(at: Int): Long = (u8(at + 3).toLong() shl 24) or (u8(at + 2).toLong() shl 16) or (u8(at + 1).toLong() shl 8) or u8(at).toLong()
internal fun ByteArray.be64(at: Int): Long = (be32(at) shl 32) or be32(at + 4)
internal fun ByteArray.ascii(at: Int, length: Int) = String(this, at, length, Charsets.ISO_8859_1)

internal fun be32(value: Long) = byteArrayOf((value shr 24).toByte(), (value shr 16).toByte(), (value shr 8).toByte(), value.toByte())
internal fun le32(value: Long) = byteArrayOf(value.toByte(), (value shr 8).toByte(), (value shr 16).toByte(), (value shr 24).toByte())
internal fun be64(value: Long) = be32(value ushr 32) + be32(value and 0xFFFFFFFFL)

/** The front cover's MIME type, from its first bytes (as the PC's TagWriter.ImageMimeType). */
internal fun imageMime(image: ByteArray): String = when {
    image.size >= 8 && image.u8(0) == 0x89 && image.ascii(1, 3) == "PNG" -> "image/png"
    image.size >= 6 && image.ascii(0, 3) == "GIF" -> "image/gif"
    image.size >= 2 && image.ascii(0, 2) == "BM" -> "image/bmp"
    image.size >= 12 && image.ascii(0, 4) == "RIFF" && image.ascii(8, 4) == "WEBP" -> "image/webp"
    else -> "image/jpeg"
}
