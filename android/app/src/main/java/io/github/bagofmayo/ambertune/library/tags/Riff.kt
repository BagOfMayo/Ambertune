package io.github.bagofmayo.ambertune.library.tags

import java.io.ByteArrayOutputStream

/**
 * WAV files: tags in an "id3 " chunk (as TagLib# writes them: ID3v2.4, at the end), and the older LIST INFO chunk,
 * which TagLib# keeps in step when a file has one (INAM title, IART artist, IPRD album, ICRD year, IGNR genre, ITRK
 * track).
 */
internal object Riff {
    private class Chunk(val id: String, val start: Long, val size: Long, val truncated: Boolean = false) {
        val end get() = start + 8 + size + (size and 1)
    }

    private fun chunks(source: TagSource): List<Chunk> {
        val header = source.read(0, 12)
        if (header.size < 12 || header.ascii(0, 4) != "RIFF" || header.ascii(8, 4) != "WAVE") throw TagException("Not a WAV file.")
        val chunks = ArrayList<Chunk>()
        var at = 12L
        while (at + 8 <= source.size) {
            val head = source.read(at, 8)
            val id = head.ascii(0, 4)
            var size = head.le32(4)
            var truncated = false
            if (at + 8 + size > source.size) {
                if (id != "data") break
                size = source.size - at - 8 // a recording that was never finished
                truncated = true
            }
            chunks += Chunk(id, at, size, truncated)
            at += 8 + size + (size and 1)
        }
        return chunks
    }

    private fun id3Chunk(chunks: List<Chunk>) = chunks.firstOrNull { it.id == "id3 " || it.id == "ID3 " }

    private class Info(val fields: MutableList<Pair<String, String>>) {
        fun get(id: String) = fields.firstOrNull { it.first == id }?.second?.let { TagChanges.clean(it) }

        fun set(id: String, value: String?) {
            val at = fields.indexOfFirst { it.first == id }
            fields.removeAll { it.first == id }
            if (value != null) fields.add(if (at < 0) fields.size else at, id to value)
        }

        fun render(): ByteArray {
            val out = ByteArrayOutputStream()
            out.write("INFO".toByteArray(Charsets.ISO_8859_1))
            for ((id, value) in fields) {
                val bytes = value.toByteArray(Charsets.UTF_8) + 0
                out.write(id.toByteArray(Charsets.ISO_8859_1))
                out.write(le32(bytes.size.toLong()))
                out.write(bytes)
                if (bytes.size % 2 == 1) out.write(0)
            }
            return out.toByteArray()
        }

        companion object {
            fun parse(data: ByteArray): Info? {
                if (data.size < 4 || data.ascii(0, 4) != "INFO") return null
                val fields = ArrayList<Pair<String, String>>()
                var at = 4
                while (at + 8 <= data.size) {
                    val id = data.ascii(at, 4)
                    val size = data.le32(at + 4).toInt()
                    if (size < 0 || at + 8 + size > data.size) break
                    fields += id to String(data, at + 8, size, Charsets.UTF_8).substringBefore('\u0000')
                    at += 8 + size + (size and 1)
                }
                return Info(fields)
            }
        }
    }

    private fun infoOf(source: TagSource, chunks: List<Chunk>): Pair<Chunk, Info>? {
        for (chunk in chunks.filter { it.id == "LIST" && it.size in 4..(16L shl 20) }) {
            val info = Info.parse(source.readFully(chunk.start + 8, chunk.size.toInt())) ?: continue
            return chunk to info
        }
        return null
    }

    fun read(source: TagSource): FileTags {
        val chunks = chunks(source)
        val id3 = id3Chunk(chunks)?.takeIf { it.size in 10..(256L shl 20) }?.let {
            try {
                Id3Tag.parse(source.readFully(it.start + 8, it.size.toInt())).toFileTags()
            } catch (_: TagException) {
                null
            }
        } ?: FileTags()
        val info = infoOf(source, chunks)?.second ?: return id3
        // As TagLib#'s combined tag: the ID3 value first, else the INFO one.
        return id3.copy(
            title = id3.title ?: info.get("INAM"),
            artist = id3.artist ?: info.get("IART"),
            album = id3.album ?: info.get("IPRD"),
            year = id3.year.takeIf { it > 0 } ?: info.get("ICRD")?.let { Regex("""^\d{4}""").find(it)?.value?.toInt() } ?: 0,
            genre = id3.genre ?: SongGenres.join(listOfNotNull(info.get("IGNR"))),
            track = id3.track.takeIf { it > 0 } ?: info.get("ITRK")?.substringBefore('/')?.trim()?.toIntOrNull() ?: 0,
        )
    }

    fun write(source: TagSource, changes: TagChanges?, cover: ByteArray?): List<Piece> {
        val chunks = chunks(source)
        val old = id3Chunk(chunks)
        val tag = old?.takeIf { it.size in 10..(256L shl 20) }?.let {
            try {
                Id3Tag.parse(source.readFully(it.start + 8, it.size.toInt()))
            } catch (_: TagException) {
                null
            }
        } ?: Id3Tag.empty(4)
        if (changes != null && changes.hasFieldChanges) tag.apply(changes)
        if (cover != null) tag.setCover(cover)
        val tagBytes = tag.render(fitInto = -1).let { trimPadding(it) }

        val info = infoOf(source, chunks)
        if (info != null && changes != null) {
            val fields = info.second
            changes.title?.let { fields.set("INAM", TagChanges.clean(it)) }
            changes.artist?.let { fields.set("IART", TagChanges.clean(it)) }
            changes.album?.let { fields.set("IPRD", TagChanges.clean(it)) }
            changes.year?.let { fields.set("ICRD", it.takeIf { year -> year in 1..9999 }?.toString()) }
            changes.genre?.let { fields.set("IGNR", SongGenres.join(SongGenres.split(it))) }
            changes.track?.let { fields.set("ITRK", it.takeIf { track -> track > 0 }?.toString()) }
        }

        // Every chunk as it was (the changed INFO in its place), the ID3 chunk last.
        val pieces = ArrayList<Piece>()
        var total = 4L // "WAVE"
        for (chunk in chunks) {
            if (chunk === old) continue
            if (info != null && chunk === info.first) {
                val body = info.second.render()
                val bytes = "LIST".toByteArray(Charsets.ISO_8859_1) + le32(body.size.toLong()) + body + (if (body.size % 2 == 1) byteArrayOf(0) else ByteArray(0))
                pieces += Piece.Bytes(bytes)
                total += bytes.size
                continue
            }
            val length = minOf(chunk.end, source.size) - chunk.start
            if (chunk.truncated) {
                // A recording that was never finished: its sound chunk gets its real length, so chunks can follow it.
                pieces += Piece.Bytes(chunk.id.toByteArray(Charsets.ISO_8859_1) + le32(chunk.size))
                pieces += Piece.Copy(chunk.start + 8, length - 8)
            } else {
                pieces += Piece.Copy(chunk.start, length)
            }
            total += length
            if (chunk.end > source.size) {
                pieces += Piece.Bytes(ByteArray((chunk.end - source.size).toInt())) // the pad byte the last chunk lacked
                total += chunk.end - source.size
            }
        }
        val id3 = "id3 ".toByteArray(Charsets.ISO_8859_1) + le32(tagBytes.size.toLong()) + tagBytes + (if (tagBytes.size % 2 == 1) byteArrayOf(0) else ByteArray(0))
        pieces += Piece.Bytes(id3)
        total += id3.size
        if (total > 0xFFFFFFFFL) throw TagException("The WAV file is too big to change.")
        pieces.add(0, Piece.Bytes("RIFF".toByteArray(Charsets.ISO_8859_1) + le32(total) + "WAVE".toByteArray(Charsets.ISO_8859_1)))
        return pieces
    }

    // A tag inside a chunk needs no padding: the chunk is rewritten each time.
    private fun trimPadding(tag: ByteArray): ByteArray {
        if (tag.u8(5) and 0x10 != 0) return tag
        val size = Id3Text.unsyncsafe(tag, 6)
        var end = 10 + size
        // The frames end where the zeros begin (frames never start with a zero byte).
        var at = 10
        while (at + 10 <= end && tag[at].toInt() != 0) {
            val frameSize = if (tag.u8(3) >= 4) Id3Text.unsyncsafe(tag, at + 4) else tag.be32(at + 4).toInt()
            at += 10 + frameSize
        }
        end = at.coerceAtMost(end)
        val out = tag.copyOf(end)
        Id3Text.syncsafe(end - 10).copyInto(out, 6)
        return out
    }
}
