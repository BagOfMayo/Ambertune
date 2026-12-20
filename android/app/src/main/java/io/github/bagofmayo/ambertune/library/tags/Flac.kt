package io.github.bagofmayo.ambertune.library.tags

import android.util.Base64
import java.io.ByteArrayOutputStream

/** Vorbis comments ("TITLE=…" fields, in order), as FLAC and Ogg files keep their tags. */
internal class VorbisComments(var vendor: String, val fields: MutableList<Pair<String, String>>) {
    fun all(key: String) = fields.filter { it.first.equals(key, ignoreCase = true) }.map { it.second }
    fun first(key: String) = all(key).firstNotNullOfOrNull { TagChanges.clean(it) }

    private fun names(vararg keys: String): String? {
        for (key in keys) {
            val values = all(key).mapNotNull { TagChanges.clean(it) }
            if (values.isNotEmpty()) return values.joinToString("/")
        }
        return null
    }

    private fun number(key: String) = first(key)?.substringBefore('/')?.trim()?.toIntOrNull()?.coerceAtLeast(0) ?: 0

    fun toFileTags(cover: ByteArray?) = FileTags(
        title = first("TITLE"),
        artist = names("ARTIST"),
        album = first("ALBUM"),
        albumArtist = names("ALBUMARTIST", "ALBUM ARTIST", "ENSEMBLE"),
        track = number("TRACKNUMBER").coerceAtMost(9999),
        disc = number("DISCNUMBER").coerceAtMost(999),
        year = (first("DATE") ?: first("YEAR"))?.let { Regex("""^\d{4}""").find(it)?.value?.toInt() } ?: 0,
        genre = SongGenres.join(all("GENRE")),
        rating = SongRating.scale(first("RATING")),
        lyrics = SongLyrics.normalize(first("LYRICS")) ?: SongLyrics.normalize(first("UNSYNCEDLYRICS")),
        cover = cover ?: picture(),
    )

    // Ogg files keep their cover in the comments (base64 FLAC picture blocks).
    private fun picture(): ByteArray? {
        val blocks = all("METADATA_BLOCK_PICTURE").mapNotNull {
            try {
                FlacPicture.parse(Base64.decode(it, Base64.DEFAULT))
            } catch (_: Exception) {
                null
            }
        }
        return (blocks.firstOrNull { it.type == 3 && it.data.isNotEmpty() } ?: blocks.firstOrNull { it.data.isNotEmpty() })?.data
    }

    /** Sets a field: the first one keeps its place, the others go; null removes it. */
    fun set(key: String, value: String?) = setAll(key, listOfNotNull(value))

    fun setAll(key: String, values: List<String>) {
        val at = fields.indexOfFirst { it.first.equals(key, ignoreCase = true) }
        fields.removeAll { it.first.equals(key, ignoreCase = true) }
        val insert = if (at < 0) fields.size else at.coerceAtMost(fields.size)
        fields.addAll(insert, values.map { key to it })
    }

    private fun setNumber(key: String, value: Int, pad: Boolean) {
        if (value == 0) {
            set(key, null)
            return
        }
        val total = first(key)?.substringAfter('/', "")?.trim()?.toIntOrNull() ?: 0
        val number = if (pad) String.format(java.util.Locale.ROOT, "%02d", value) else value.toString()
        set(key, if (total > 0) "$number/$total" else number)
    }

    fun apply(changes: TagChanges) {
        changes.title?.let { set("TITLE", TagChanges.clean(it)) }
        changes.artist?.let { set("ARTIST", TagChanges.clean(it)) }
        changes.albumArtist?.let {
            set("ALBUMARTIST", TagChanges.clean(it))
            set("ALBUM ARTIST", null)
            set("ENSEMBLE", null)
        }
        changes.album?.let { set("ALBUM", TagChanges.clean(it)) }
        changes.track?.let { setNumber("TRACKNUMBER", it.coerceIn(0, 9999), pad = true) }
        changes.disc?.let { setNumber("DISCNUMBER", it.coerceIn(0, 999), pad = false) }
        changes.year?.let {
            set("DATE", it.coerceIn(0, 9999).takeIf { year -> year > 0 }?.toString())
            set("YEAR", null)
        }
        changes.genre?.let { setAll("GENRE", SongGenres.split(it)) }
        changes.lyrics?.let {
            set("LYRICS", SongLyrics.normalize(it))
            set("UNSYNCEDLYRICS", null)
        }
        changes.rating?.let { set("RATING", it.coerceIn(0, 5).takeIf { stars -> stars > 0 }?.toString()) }
    }

    fun render(framingBit: Boolean = false): ByteArray {
        val out = ByteArrayOutputStream()
        val vendorBytes = vendor.toByteArray(Charsets.UTF_8)
        out.write(le32(vendorBytes.size.toLong()))
        out.write(vendorBytes)
        out.write(le32(fields.size.toLong()))
        for ((key, value) in fields) {
            val bytes = "$key=$value".toByteArray(Charsets.UTF_8)
            out.write(le32(bytes.size.toLong()))
            out.write(bytes)
        }
        if (framingBit) out.write(1)
        return out.toByteArray()
    }

    companion object {
        fun parse(data: ByteArray, from: Int = 0): VorbisComments {
            var at = from
            fun length(): Int {
                if (at + 4 > data.size) throw TagException("The comments end too soon.")
                val value = data.le32(at)
                at += 4
                if (value > data.size - at) throw TagException("The comments end too soon.")
                return value.toInt()
            }
            val vendorLength = length()
            val vendor = String(data, at, vendorLength, Charsets.UTF_8)
            at += vendorLength
            val count = if (at + 4 <= data.size) data.le32(at).also { at += 4 } else 0
            val fields = ArrayList<Pair<String, String>>()
            for (i in 0 until count) {
                if (at + 4 > data.size) break
                val size = length()
                val text = String(data, at, size, Charsets.UTF_8)
                at += size
                val equals = text.indexOf('=')
                if (equals > 0) fields += text.substring(0, equals) to text.substring(equals + 1)
            }
            return VorbisComments(vendor, fields)
        }
    }
}

/** A FLAC picture block (also base64 in Ogg comments). */
internal class FlacPicture(val type: Int, val data: ByteArray) {
    companion object {
        fun parse(block: ByteArray): FlacPicture? {
            if (block.size < 32) return null
            val type = block.be32(0).toInt()
            var at = 4
            at += 4 + block.be32(at).toInt() // MIME type
            if (at + 4 > block.size) return null
            at += 4 + block.be32(at).toInt() // description
            at += 16 // width, height, depth, colours
            if (at + 4 > block.size) return null
            val length = block.be32(at).toInt()
            at += 4
            if (length < 0 || at + length > block.size) return null
            return FlacPicture(type, block.copyOfRange(at, at + length))
        }

        fun render(type: Int, image: ByteArray): ByteArray {
            val out = ByteArrayOutputStream()
            val mime = imageMime(image).toByteArray(Charsets.ISO_8859_1)
            out.write(be32(type.toLong()))
            out.write(be32(mime.size.toLong()))
            out.write(mime)
            out.write(be32(0)) // no description
            out.write(ByteArray(16)) // width, height, depth, colours: not known
            out.write(be32(image.size.toLong()))
            out.write(image)
            return out.toByteArray()
        }
    }
}

/**
 * FLAC files: the metadata blocks after "fLaC" (an ID3v2 tag before it is kept). Tags are the Vorbis comment block,
 * covers the picture blocks. Written changes use the padding block when they fit, so the sound doesn't move.
 */
internal object Flac {
    private class Block(val type: Int, val data: ByteArray)

    private class Layout(val start: Long, val blocks: List<Block>, val audioStart: Long)

    private fun layout(source: TagSource): Layout {
        val start = Id3Tag.lengthAt(source.read(0, 10)).toLong()
        if (source.read(start, 4).let { it.size < 4 || it.ascii(0, 4) != "fLaC" }) throw TagException("Not a FLAC file.")
        var at = start + 4
        val blocks = ArrayList<Block>()
        while (true) {
            val header = source.readFully(at, 4)
            val type = header.u8(0) and 0x7F
            val length = (header.u8(1) shl 16) or (header.u8(2) shl 8) or header.u8(3)
            blocks += Block(type, source.readFully(at + 4, length))
            at += 4 + length
            if (header.u8(0) and 0x80 != 0) break
            if (type == 127) throw TagException("A damaged FLAC block.")
        }
        if (blocks.firstOrNull()?.type != 0) throw TagException("A FLAC file without its stream info.")
        return Layout(start, blocks, at)
    }

    fun read(source: TagSource): FileTags {
        val layout = layout(source)
        val comments = layout.blocks.firstOrNull { it.type == 4 }?.let { VorbisComments.parse(it.data) } ?: VorbisComments("", ArrayList())
        val pictures = layout.blocks.filter { it.type == 6 }.mapNotNull { FlacPicture.parse(it.data) }
        val cover = (pictures.firstOrNull { it.type == 3 && it.data.isNotEmpty() } ?: pictures.firstOrNull { it.data.isNotEmpty() })?.data
        return comments.toFileTags(cover)
    }

    fun write(source: TagSource, changes: TagChanges?, cover: ByteArray?): List<Piece> {
        val layout = layout(source)
        val blocks = layout.blocks.toMutableList()
        if (changes != null && changes.hasFieldChanges) {
            val at = blocks.indexOfFirst { it.type == 4 }
            val comments = if (at >= 0) VorbisComments.parse(blocks[at].data) else VorbisComments("Ambertune", ArrayList())
            comments.apply(changes)
            val block = Block(4, comments.render())
            if (at >= 0) blocks[at] = block else blocks.add(1, block)
        }
        if (cover != null) {
            val first = blocks.indexOfFirst { it.type == 6 }
            blocks.removeAll { it.type == 6 && FlacPicture.parse(it.data)?.type.let { type -> type == 3 || type == 0 } }
            val insert = if (first >= 0) first.coerceAtMost(blocks.size) else (blocks.indexOfFirst { it.type == 4 } + 1).coerceAtLeast(1)
            blocks.add(insert, Block(6, FlacPicture.render(3, cover)))
        }
        // Padding: what's left of the old space (so the sound stays where it is), else 4 KB for next time.
        val kept = blocks.filter { it.type != 1 }
        val used = kept.sumOf { 4L + it.data.size }
        val room = layout.audioStart - layout.start - 4
        val padding = when {
            used == room -> -1L
            used + 4 <= room -> room - used - 4
            else -> 4096L
        }
        val out = ByteArrayOutputStream()
        out.write("fLaC".toByteArray(Charsets.ISO_8859_1))
        val all = if (padding >= 0) kept + Block(1, ByteArray(padding.toInt())) else kept
        all.forEachIndexed { index, block ->
            if (block.data.size > 0xFFFFFF) throw TagException("The picture is too big for a FLAC file.")
            val last = index == all.lastIndex
            out.write((block.type or if (last) 0x80 else 0))
            out.write(block.data.size shr 16)
            out.write(block.data.size shr 8)
            out.write(block.data.size)
            out.write(block.data)
        }
        return listOf(
            Piece.Copy(0, layout.start), // an ID3v2 tag before the FLAC stream stays as it is
            Piece.Bytes(out.toByteArray()),
            Piece.Copy(layout.audioStart, source.size - layout.audioStart),
        )
    }
}
