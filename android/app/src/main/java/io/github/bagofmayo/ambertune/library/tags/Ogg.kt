package io.github.bagofmayo.ambertune.library.tags

import java.io.ByteArrayOutputStream

/**
 * Ogg Vorbis, Opus and Ogg FLAC files: the comments in the stream's second packet. Read only: the desktop app doesn't
 * write tags into Ogg files either.
 */
internal object Ogg {
    /** The first [count] packets of the stream (from the start of the file). */
    private fun packets(source: TagSource, count: Int): List<ByteArray> {
        val packets = ArrayList<ByteArray>()
        var current = ByteArrayOutputStream()
        var at = 0L
        var pages = 0
        while (packets.size < count && at + 27 <= source.size && pages < 2000) {
            val header = source.readFully(at, 27)
            if (header.ascii(0, 4) != "OggS") throw TagException("Not an Ogg file.")
            val segments = header.u8(26)
            val table = source.readFully(at + 27, segments)
            var body = at + 27 + segments
            for (i in 0 until segments) {
                val lace = table.u8(i)
                current.write(source.readFully(body, lace))
                body += lace
                if (lace < 255) {
                    packets += current.toByteArray()
                    current = ByteArrayOutputStream()
                    if (packets.size == count) break
                }
            }
            if (current.size() > 64 shl 20) throw TagException("The Ogg comments are too big.")
            at = at + 27 + segments + table.sumOf { it.toInt() and 0xFF }
            pages++
        }
        return packets
    }

    fun read(source: TagSource): FileTags {
        val packets = packets(source, 2)
        if (packets.size < 2) throw TagException("The Ogg file ends too soon.")
        val first = packets[0]
        val comments = packets[1]
        val parsed = when {
            first.size >= 7 && first.ascii(1, 6) == "vorbis" && comments.size >= 7 && comments.u8(0) == 3 -> VorbisComments.parse(comments, 7)
            first.size >= 8 && first.ascii(0, 8) == "OpusHead" && comments.size >= 8 && comments.ascii(0, 8) == "OpusTags" -> VorbisComments.parse(comments, 8)
            // Ogg FLAC: the comment block's 4-byte header comes first.
            first.size >= 5 && first.ascii(1, 4) == "FLAC" && comments.size >= 4 && comments.u8(0) and 0x7F == 4 -> VorbisComments.parse(comments, 4)
            else -> throw TagException("An Ogg file Ambertune doesn't know.")
        }
        return parsed.toFileTags(null)
    }
}
