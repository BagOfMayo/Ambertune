package io.github.bagofmayo.ambertune.library.tags

import java.io.ByteArrayOutputStream

/** One MP4 box: a container of boxes, or bytes. `meta` boxes start with 4 version/flags bytes before their boxes. */
internal class Mp4Box(val type: String, var children: MutableList<Mp4Box>?, var payload: ByteArray, val prefix: ByteArray = ByteArray(0), val large: Boolean = false) {
    fun child(type: String) = children?.firstOrNull { it.type == type }

    fun size(): Long = (if (large) 16L else 8L) + prefix.size + (children?.sumOf { it.size() } ?: payload.size.toLong())

    fun render(out: ByteArrayOutputStream) {
        val size = size()
        if (large || size > 0xFFFFFFFFL) {
            out.write(be32(1))
            out.write(type.toByteArray(Charsets.ISO_8859_1))
            out.write(be64(size))
        } else {
            out.write(be32(size))
            out.write(type.toByteArray(Charsets.ISO_8859_1))
        }
        out.write(prefix)
        children?.forEach { it.render(out) } ?: out.write(payload)
    }

    fun bytes(): ByteArray = ByteArrayOutputStream().also { render(it) }.toByteArray()

    companion object {
        private val containers = setOf("moov", "trak", "mdia", "minf", "stbl", "udta", "meta", "ilst", "edts", "dinf")

        fun parse(data: ByteArray, from: Int, to: Int, inIlst: Boolean = false): MutableList<Mp4Box> {
            val boxes = ArrayList<Mp4Box>()
            var at = from
            while (at + 8 <= to) {
                var size = data.be32(at)
                val type = data.ascii(at + 4, 4)
                var header = 8
                if (size == 1L) {
                    if (at + 16 > to) throw TagException("A damaged MP4 box.")
                    size = data.be64(at + 8)
                    header = 16
                } else if (size == 0L) {
                    size = (to - at).toLong()
                }
                if (size < header || at + size > to) throw TagException("A damaged MP4 box.")
                val end = (at + size).toInt()
                val box = when {
                    type == "meta" -> Mp4Box(type, parse(data, at + header + 4, end), ByteArray(0), data.copyOfRange(at + header, at + header + 4), header == 16)
                    type in containers -> Mp4Box(type, parse(data, at + header, end, inIlst = type == "ilst"), ByteArray(0), large = header == 16)
                    inIlst -> Mp4Box(type, parse(data, at + header, end), ByteArray(0), large = header == 16) // an item: its data boxes
                    else -> Mp4Box(type, null, data.copyOfRange(at + header, end), large = header == 16)
                }
                boxes += box
                at = end
            }
            return boxes
        }

        fun leaf(type: String, payload: ByteArray) = Mp4Box(type, null, payload)

        fun item(type: String, vararg children: Mp4Box) = Mp4Box(type, children.toMutableList(), ByteArray(0))

        /** A `data` box: its type (1 = UTF-8 text, 0 = numbers, 13 = JPEG, 14 = PNG), no locale, the value. */
        fun data(kind: Int, value: ByteArray) = leaf("data", be32(kind.toLong()) + ByteArray(4) + value)
    }
}

/**
 * MP4 (M4A) files: the iTunes-style items in moov/udta/meta/ilst, as TagLib# writes them. Space is kept in a `free`
 * box after the items so the next change fits; when the boxes before the sound grow, the sound's chunk offsets move
 * with them.
 */
internal object Mp4 {
    private const val TEXT = 1
    private const val ITUNES = "com.apple.iTunes"

    private class Top(val type: String, val start: Long, val size: Long)

    private fun topLevel(source: TagSource): List<Top> {
        val boxes = ArrayList<Top>()
        var at = 0L
        while (at + 8 <= source.size) {
            val header = source.read(at, 16)
            var size = header.be32(0)
            val type = header.ascii(4, 4)
            if (size == 1L) size = if (header.size >= 16) header.be64(8) else 0 else if (size == 0L) size = source.size - at
            if (size < 8 || at + size > source.size) {
                if (type == "mdat") size = source.size - at else throw TagException("A damaged MP4 file.")
            }
            boxes += Top(type, at, size)
            at += size
        }
        if (boxes.firstOrNull()?.type != "ftyp") throw TagException("Not an MP4 file.")
        return boxes
    }

    private fun moovOf(source: TagSource): Pair<Top, Mp4Box> {
        val top = topLevel(source)
        val moov = top.firstOrNull { it.type == "moov" } ?: throw TagException("An MP4 file without its moov box.")
        if (moov.size > 256L shl 20) throw TagException("The MP4 file's moov box is too big.")
        val bytes = source.readFully(moov.start, moov.size.toInt())
        return moov to Mp4Box.parse(bytes, 0, bytes.size).single()
    }

    private fun ilstOf(moov: Mp4Box): Mp4Box? = (moov.child("udta")?.child("meta") ?: moov.child("meta"))?.child("ilst")

    // ---- reading ----

    private fun datas(item: Mp4Box) = item.children.orEmpty().filter { it.type == "data" && it.payload.size >= 8 }

    private fun texts(ilst: Mp4Box, type: String) = ilst.children.orEmpty().filter { it.type == type }.flatMap { datas(it) }
        .mapNotNull { TagChanges.clean(String(it.payload, 8, it.payload.size - 8, Charsets.UTF_8)) }

    private fun pair(ilst: Mp4Box, type: String): Pair<Int, Int> {
        val data = ilst.child(type)?.let { datas(it).firstOrNull() }?.payload ?: return 0 to 0
        return if (data.size >= 14) data.be16(10) to data.be16(12) else if (data.size >= 12) data.be16(10) to 0 else 0 to 0
    }

    private fun freeform(ilst: Mp4Box, name: String): Mp4Box? = ilst.children.orEmpty().firstOrNull { item ->
        item.type == "----" &&
            item.child("mean")?.payload?.let { String(it, 4, it.size - 4, Charsets.UTF_8) } == ITUNES &&
            item.child("name")?.payload?.let { String(it, 4, it.size - 4, Charsets.UTF_8) }.equals(name, ignoreCase = true)
    }

    fun read(source: TagSource): FileTags {
        val ilst = ilstOf(moovOf(source).second) ?: return FileTags()
        val genres = texts(ilst, "©gen").ifEmpty {
            val number = ilst.child("gnre")?.let { datas(it).firstOrNull() }?.payload?.takeIf { it.size >= 10 }?.be16(8) ?: 0
            listOfNotNull(SongGenres.ID3.getOrNull(number - 1))
        }
        val rating = freeform(ilst, "RATING")?.let { datas(it).firstOrNull() }?.payload?.let { String(it, 8, it.size - 8, Charsets.UTF_8) }
        val covers = ilst.child("covr")?.let { datas(it) }.orEmpty().map { it.payload.copyOfRange(8, it.payload.size) }
        fun names(type: String) = texts(ilst, type).takeIf { it.isNotEmpty() }?.joinToString("/")
        return FileTags(
            title = texts(ilst, "©nam").firstOrNull(),
            artist = names("©ART"),
            album = texts(ilst, "©alb").firstOrNull(),
            albumArtist = names("aART"),
            track = pair(ilst, "trkn").first.coerceAtMost(9999),
            disc = pair(ilst, "disk").first.coerceAtMost(999),
            year = texts(ilst, "©day").firstOrNull()?.let { Regex("""^\d{4}""").find(it)?.value?.toInt() } ?: 0,
            genre = SongGenres.join(genres),
            rating = SongRating.scale(rating),
            lyrics = SongLyrics.normalize(texts(ilst, "©lyr").firstOrNull()),
            cover = covers.firstOrNull { it.isNotEmpty() },
        )
    }

    // ---- writing ----

    private fun set(ilst: Mp4Box, type: String, item: Mp4Box?) {
        val items = ilst.children!!
        val at = items.indexOfFirst { it.type == type }
        items.removeAll { it.type == type }
        if (item != null) items.add(if (at < 0) items.size else at.coerceAtMost(items.size), item)
    }

    private fun setText(ilst: Mp4Box, type: String, value: String?) =
        set(ilst, type, value?.let { Mp4Box.item(type, Mp4Box.data(TEXT, it.toByteArray(Charsets.UTF_8))) })

    private fun setPair(ilst: Mp4Box, type: String, value: Int) {
        val total = pair(ilst, type).second
        if (value == 0 && total == 0) {
            set(ilst, type, null)
            return
        }
        val bytes = byteArrayOf(0, 0, (value shr 8).toByte(), value.toByte(), (total shr 8).toByte(), total.toByte(), 0, 0)
        set(ilst, type, Mp4Box.item(type, Mp4Box.data(0, bytes)))
    }

    private fun apply(ilst: Mp4Box, changes: TagChanges) {
        changes.title?.let { setText(ilst, "©nam", TagChanges.clean(it)) }
        changes.artist?.let { setText(ilst, "©ART", TagChanges.clean(it)) }
        changes.albumArtist?.let { setText(ilst, "aART", TagChanges.clean(it)) }
        changes.album?.let { setText(ilst, "©alb", TagChanges.clean(it)) }
        changes.track?.let { setPair(ilst, "trkn", it.coerceIn(0, 9999)) }
        changes.disc?.let { setPair(ilst, "disk", it.coerceIn(0, 999)) }
        changes.year?.let { setText(ilst, "©day", it.coerceIn(0, 9999).takeIf { year -> year > 0 }?.toString()) }
        changes.genre?.let {
            setText(ilst, "©gen", SongGenres.join(SongGenres.split(it))) // TagLib# keeps several genres as "A; B"
            set(ilst, "gnre", null)
        }
        changes.lyrics?.let { setText(ilst, "©lyr", SongLyrics.normalize(it)) }
        changes.rating?.let { stars ->
            val items = ilst.children!!
            val old = freeform(ilst, "RATING")
            val at = if (old == null) items.size else items.indexOf(old)
            if (old != null) items.remove(old)
            if (stars > 0) {
                val flags = byteArrayOf(0, 0, 0, 1) // as TagLib# writes mean and name
                val item = Mp4Box.item(
                    "----",
                    Mp4Box.leaf("mean", flags + ITUNES.toByteArray(Charsets.UTF_8)),
                    Mp4Box.leaf("name", flags + "RATING".toByteArray(Charsets.UTF_8)),
                    Mp4Box.data(TEXT, stars.coerceIn(1, 5).toString().toByteArray(Charsets.UTF_8)),
                )
                items.add(at.coerceAtMost(items.size), item)
            }
        }
    }

    private fun imageKind(image: ByteArray) = when (imageMime(image)) {
        "image/png" -> 14
        "image/bmp" -> 27
        "image/gif" -> 12
        else -> 13
    }

    fun write(source: TagSource, changes: TagChanges?, cover: ByteArray?): List<Piece> {
        val (top, moov) = moovOf(source)
        val udta = moov.child("udta") ?: Mp4Box("udta", ArrayList(), ByteArray(0)).also { moov.children!!.add(it) }
        val meta = udta.child("meta") ?: Mp4Box("meta", ArrayList(), ByteArray(0), ByteArray(4)).also {
            // The handler that says the items are iTunes-style metadata.
            it.children!!.add(Mp4Box.leaf("hdlr", ByteArray(8) + "mdirappl".toByteArray(Charsets.ISO_8859_1) + ByteArray(9)))
            udta.children!!.add(it)
        }
        val ilst = meta.child("ilst") ?: Mp4Box("ilst", ArrayList(), ByteArray(0)).also {
            val hdlr = meta.children!!.indexOfFirst { box -> box.type == "hdlr" }
            meta.children!!.add(hdlr + 1, it)
        }
        if (changes != null && changes.hasFieldChanges) apply(ilst, changes)
        if (cover != null) set(ilst, "covr", Mp4Box.item("covr", Mp4Box.data(imageKind(cover), cover)))

        // Room after the items: a free box that takes up what's left of the old size, else 2 KB for next time.
        meta.children!!.removeAll { it.type == "free" }
        val bare = moov.size()
        val oldSize = top.size
        val free = when {
            bare == oldSize -> null
            bare + 8 <= oldSize -> oldSize - bare
            else -> 2048L
        }
        if (free != null) meta.children!!.add(meta.children!!.indexOf(ilst) + 1, Mp4Box.leaf("free", ByteArray((free - 8).toInt())))
        val delta = moov.size() - oldSize
        if (delta != 0L) {
            if (topLevel(source).any { it.type == "moof" }) throw TagException("Fragmented MP4 files can't be changed.")
            moveChunks(moov, top.start, delta)
        }
        return listOf(
            Piece.Copy(0, top.start),
            Piece.Bytes(moov.bytes()),
            Piece.Copy(top.start + top.size, source.size - top.start - top.size),
        )
    }

    // The sound's chunk offsets (stco, co64) after the moov box move by [delta].
    private fun moveChunks(box: Mp4Box, moovStart: Long, delta: Long) {
        box.children?.forEach { moveChunks(it, moovStart, delta) }
        if (box.type != "stco" && box.type != "co64") return
        val data = box.payload
        val count = data.be32(4).toInt()
        val wide = box.type == "co64"
        for (i in 0 until count) {
            val at = 8 + i * (if (wide) 8 else 4)
            if (at + (if (wide) 8 else 4) > data.size) break
            val offset = if (wide) data.be64(at) else data.be32(at)
            if (offset <= moovStart) continue
            val moved = offset + delta
            if (wide) be64(moved).copyInto(data, at) else {
                if (moved > 0xFFFFFFFFL) throw TagException("The MP4 file is too big to change.")
                be32(moved).copyInto(data, at)
            }
        }
    }
}
