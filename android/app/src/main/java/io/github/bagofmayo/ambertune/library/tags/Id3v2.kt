package io.github.bagofmayo.ambertune.library.tags

import java.io.ByteArrayOutputStream
import java.util.zip.Inflater

/**
 * One ID3v2 frame. [data] is the frame's content with per-frame unsynchronisation and data length indicators undone;
 * an [opaque] frame (compressed, encrypted or grouped) keeps its bytes and flags exactly as they were.
 */
internal class Id3Frame(val id: String, val flags: Int, var data: ByteArray, val opaque: Boolean = false)

/**
 * An ID3v2 tag (versions 2.2, 2.3 and 2.4), read and written the way the desktop app's TagLib# does: text in UTF-16
 * for 2.3 and UTF-8 for 2.4, known genres by their number, lyrics in USLT ("eng"), ratings in Windows' POPM frame,
 * the cover as an APIC front cover. A 2.2 tag is written back as 2.3.
 */
internal class Id3Tag(var version: Int, val frames: MutableList<Id3Frame>, val footer: Boolean, val size: Int) {

    // ---- reading ----

    private fun first(id: String) = frames.firstOrNull { it.id == id && !it.opaque }

    /** A text frame's values ("A\u0000B" → [A, B]), trimmed, blanks left out. */
    fun texts(id: String): List<String> {
        val frame = first(id) ?: return emptyList()
        if (frame.data.isEmpty()) return emptyList()
        return Id3Text.strings(frame.data.u8(0), frame.data, 1).mapNotNull { TagChanges.clean(it) }
    }

    fun text(id: String): String? = texts(id).firstOrNull()

    /** Names as TagLib# gives them (2.3 splits "A/B"), joined by "/" as the PC's TagReader joins them. */
    fun names(id: String): String? {
        val values = texts(id).flatMap { if (version < 4) it.split('/') else listOf(it) }.mapNotNull { TagChanges.clean(it) }
        return if (values.isEmpty()) null else values.joinToString("/")
    }

    fun number(id: String): Int = text(id)?.substringBefore('/')?.trim()?.toIntOrNull()?.coerceAtLeast(0) ?: 0

    fun year(): Int {
        val text = (if (version >= 4) text("TDRC") ?: text("TYER") else text("TYER") ?: text("TDRC")) ?: return 0
        return Regex("""^\d{4}""").find(text)?.value?.toInt() ?: 0
    }

    /** The genres as TagLib# reads them: "(17)(13)", "Synthwave;17;7", "17\u000013", "Rock/Pop". */
    fun genres(): List<String> {
        val out = ArrayList<String>()
        for (value in texts("TCON")) {
            var rest = value
            if (version < 4) {
                // Leading "(n)" references, "((" being a real "(".
                while (rest.startsWith("(") && !rest.startsWith("((")) {
                    val end = rest.indexOf(')')
                    if (end < 0) break
                    out += rest.substring(1, end)
                    rest = rest.substring(end + 1)
                }
                if (rest.startsWith("((")) rest = rest.substring(1)
            }
            val pieces = if (version < 4) rest.split('/', ';') else rest.split(';')
            out += pieces
        }
        val seen = HashSet<String>()
        return out.map { SongGenres.fromId3Number(it.trim()) }.filter { it.isNotBlank() }.filter { seen.add(it) }
    }

    fun rating(): Int {
        val popm = frames.filter { it.id == "POPM" && !it.opaque }.mapNotNull { Popm.parse(it.data) }
        val frame = popm.firstOrNull { it.user == SongRating.WINDOWS_POPM_USER } ?: popm.firstOrNull { it.rating > 0 } ?: return 0
        return SongRating.fromPopm(frame.rating)
    }

    /** USLT lyrics (when they have times, or there are no time-stamped SYLT ones), else SYLT ones as LRC lines. */
    fun lyrics(): String? {
        val plain = frames.firstOrNull { it.id == "USLT" && !it.opaque }?.let { Uslt.text(it.data) }?.let { SongLyrics.normalize(it) }
        if (plain != null && SongLyrics.hasTimestamps(plain)) return plain
        return synced() ?: plain
    }

    private fun synced(): String? {
        val best = frames.filter { it.id == "SYLT" && !it.opaque }.mapNotNull { Sylt.parse(it.data) }
            .filter { it.type == 1 && it.format == 2 && it.lines.isNotEmpty() }
            .maxByOrNull { it.lines.size } ?: return null
        val lrc = StringBuilder()
        for ((time, text) in best.lines.sortedBy { it.first }) {
            lrc.append(SongLyrics.formatTime(time)).append(text.trim('\r', '\n', ' ')).append('\n')
        }
        return SongLyrics.normalize(lrc.toString())
    }

    fun cover(): ByteArray? {
        val pictures = frames.filter { it.id == "APIC" && !it.opaque }.mapNotNull { Apic.parse(it.data) }
        return (pictures.firstOrNull { it.type == 3 && it.data.isNotEmpty() } ?: pictures.firstOrNull { it.data.isNotEmpty() })?.data
    }

    fun toFileTags() = FileTags(
        title = text("TIT2"),
        artist = names("TPE1"),
        album = text("TALB"),
        albumArtist = names("TPE2"),
        track = number("TRCK").coerceAtMost(9999),
        disc = number("TPOS").coerceAtMost(999),
        year = year(),
        genre = SongGenres.join(genres()),
        rating = rating(),
        lyrics = lyrics(),
        cover = cover(),
    )

    // ---- writing ----

    private fun encoding() = if (version >= 4) 3 else 1

    private fun textFrame(id: String, values: List<String>) = Id3Frame(id, 0, Id3Text.frame(encoding(), values))

    private fun set(id: String, frame: Id3Frame?) {
        val at = frames.indexOfFirst { it.id == id }
        frames.removeAll { it.id == id }
        if (frame != null) frames.add(if (at < 0) frames.size else at.coerceAtMost(frames.size), frame)
    }

    private fun setText(id: String, value: String?) = set(id, value?.let { textFrame(id, listOf(it)) })

    /** Makes [changes] in the tag. */
    fun apply(changes: TagChanges) {
        changes.title?.let { setText("TIT2", TagChanges.clean(it)) }
        changes.artist?.let { setText("TPE1", TagChanges.clean(it)) }
        changes.albumArtist?.let { setText("TPE2", TagChanges.clean(it)) }
        changes.album?.let { setText("TALB", TagChanges.clean(it)) }
        changes.track?.let { setNumber("TRCK", it.coerceIn(0, 9999), pad = true) }
        changes.disc?.let { setNumber("TPOS", it.coerceIn(0, 999), pad = false) }
        changes.year?.let { year ->
            val value = year.coerceIn(0, 9999).takeIf { it > 0 }?.toString()
            if (version >= 4) {
                setText("TDRC", value)
                set("TYER", null)
            } else {
                setText("TYER", value)
                set("TDRC", null)
            }
        }
        changes.genre?.let { setGenres(SongGenres.split(it)) }
        changes.lyrics?.let { lyrics ->
            val text = SongLyrics.normalize(lyrics)
            set("USLT", text?.let { Id3Frame("USLT", 0, Uslt.render(encoding(), it)) })
            set("SYLT", null)
        }
        changes.rating?.let { setRating(it.coerceIn(0, 5)) }
    }

    // "03", "03/12": a total already there is kept.
    private fun setNumber(id: String, value: Int, pad: Boolean) {
        val total = text(id)?.substringAfter('/', "")?.trim()?.toIntOrNull() ?: 0
        if (value == 0 && total == 0) {
            set(id, null)
            return
        }
        val number = if (pad) String.format(java.util.Locale.ROOT, "%02d", value) else value.toString()
        setText(id, if (total > 0) "$number/$total" else number)
    }

    // As TagLib#: 2.3 writes "(17)(13)" when every genre has a number, else "Synthwave;17;7"; 2.4 writes each apart.
    private fun setGenres(genres: List<String>) {
        if (genres.isEmpty()) {
            set("TCON", null)
            return
        }
        val numbers = genres.map { SongGenres.id3Number(it) }
        val values = if (version >= 4) {
            listOf(genres.indices.joinToString("\u0000") { if (numbers[it] >= 0) numbers[it].toString() else genres[it] })
        } else if (numbers.all { it >= 0 }) {
            listOf(numbers.joinToString("") { "($it)" })
        } else {
            listOf(genres.indices.joinToString(";") { if (numbers[it] >= 0) numbers[it].toString() else genres[it] })
        }
        set("TCON", textFrame("TCON", values))
    }

    private fun setRating(stars: Int) {
        val popm = frames.filter { it.id == "POPM" && !it.opaque }
        if (stars == 0) {
            frames.removeAll { it.id == "POPM" }
            return
        }
        val value = SongRating.POPM_VALUES[stars]
        // Other players' frames say the same; Windows' own is the one Explorer shows.
        for (frame in popm) {
            val parsed = Popm.parse(frame.data) ?: continue
            frame.data = Popm.render(parsed.user, value, parsed.counter)
        }
        if (popm.none { Popm.parse(it.data)?.user == SongRating.WINDOWS_POPM_USER }) {
            frames += Id3Frame("POPM", 0, Popm.render(SongRating.WINDOWS_POPM_USER, value, ByteArray(0)))
        }
    }

    /** Makes [image] the front cover; other pictures (but untyped ones) are kept. */
    fun setCover(image: ByteArray) {
        val at = frames.indexOfFirst { it.id == "APIC" }
        frames.removeAll { it.id == "APIC" && !it.opaque && Apic.parse(it.data)?.type.let { type -> type == 3 || type == 0 } }
        val frame = Id3Frame("APIC", 0, Apic.render(encoding(), imageMime(image), 3, image))
        frames.add(if (at < 0) frames.size else at.coerceAtMost(frames.size), frame)
    }

    /** The whole tag; it fills [fitInto] bytes when it fits (padding), so the file doesn't move. */
    fun render(fitInto: Int = 0): ByteArray {
        if (version < 3) version = 3
        val body = ByteArrayOutputStream()
        for (frame in frames) {
            val header = ByteArray(10)
            frame.id.toByteArray(Charsets.ISO_8859_1).copyInto(header, 0, 0, 4)
            val size = frame.data.size
            if (version >= 4) Id3Text.syncsafe(size).copyInto(header, 4) else be32(size.toLong()).copyInto(header, 4)
            val flags = if (frame.opaque) frame.flags else frame.flags and (if (version >= 4) 0x7000 else 0xE000) // keep the status flags only
            header[8] = (flags shr 8).toByte()
            header[9] = flags.toByte()
            body.write(header)
            body.write(frame.data)
        }
        val frameBytes = body.toByteArray()
        val padding = when {
            footer -> 0 // a tag with a footer has no padding
            fitInto > 0 && fitInto - 10 >= frameBytes.size -> fitInto - 10 - frameBytes.size
            else -> 1024
        }
        val size = frameBytes.size + padding
        val out = ByteArrayOutputStream()
        out.write(byteArrayOf('I'.code.toByte(), 'D'.code.toByte(), '3'.code.toByte(), version.toByte(), 0, if (footer) 0x10 else 0))
        out.write(Id3Text.syncsafe(size))
        out.write(frameBytes)
        out.write(ByteArray(padding))
        if (footer) {
            out.write(byteArrayOf('3'.code.toByte(), 'D'.code.toByte(), 'I'.code.toByte(), version.toByte(), 0, 0x10))
            out.write(Id3Text.syncsafe(size))
        }
        return out.toByteArray()
    }

    companion object {
        /** The length of the ID3v2 tag that starts [header] (10+ bytes), header and footer included; 0 when it isn't one. */
        fun lengthAt(header: ByteArray): Int {
            if (header.size < 10 || header.ascii(0, 3) != "ID3") return 0
            val version = header.u8(3)
            if (version !in 2..4 || header.u8(4) == 0xFF) return 0
            if ((6..9).any { header.u8(it) >= 0x80 }) return 0
            val size = Id3Text.unsyncsafe(header, 6)
            val footer = version == 4 && header.u8(5) and 0x10 != 0
            return 10 + size + if (footer) 10 else 0
        }

        /** A new, empty tag of [version]. */
        fun empty(version: Int) = Id3Tag(version, ArrayList(), footer = false, size = 0)

        /** Reads the tag in [bytes] (header first). Frames it can't read are kept as they are. */
        fun parse(bytes: ByteArray): Id3Tag {
            if (lengthAt(bytes) == 0 || lengthAt(bytes) > bytes.size) throw TagException("Not an ID3v2 tag.")
            val version = bytes.u8(3)
            val flags = bytes.u8(5)
            val size = Id3Text.unsyncsafe(bytes, 6)
            var data = bytes.copyOfRange(10, 10 + size)
            if (version < 4 && flags and 0x80 != 0) data = Id3Text.resync(data)
            var at = 0
            if (flags and 0x40 != 0 && version >= 3) {
                at = if (version == 3) 4 + data.be32(0).toInt() else Id3Text.unsyncsafe(data, 0)
            }
            val frames = ArrayList<Id3Frame>()
            val headerSize = if (version == 2) 6 else 10
            while (at + headerSize <= data.size) {
                if (data.u8(at) == 0) break // padding
                val id = data.ascii(at, if (version == 2) 3 else 4)
                if (!id.all { it in 'A'..'Z' || it in '0'..'9' }) break
                val frameSize = when (version) {
                    2 -> (data.u8(at + 3) shl 16) or (data.u8(at + 4) shl 8) or data.u8(at + 5)
                    3 -> data.be32(at + 4).toInt()
                    // Some 2.4 taggers wrote plain sizes: trust the plain one when the syncsafe one doesn't fit.
                    else -> Id3Text.unsyncsafe(data, at + 4).let { safe -> if ((4..7).any { data.u8(at + it) >= 0x80 }) data.be32(at + 4).toInt() else safe }
                }
                if (frameSize < 0 || at + headerSize + frameSize > data.size) break
                val content = data.copyOfRange(at + headerSize, at + headerSize + frameSize)
                val frameFlags = if (version == 2) 0 else data.be16(at + 8)
                at += headerSize + frameSize
                if (version == 2) {
                    v22(id, content)?.let { frames += it }
                    continue
                }
                frames += frame(version, id, frameFlags, content, tagUnsync = version >= 4 && flags and 0x80 != 0)
            }
            return Id3Tag(version, frames, footer = version == 4 && flags and 0x10 != 0, size = lengthAt(bytes))
        }

        private fun frame(version: Int, id: String, flags: Int, content: ByteArray, tagUnsync: Boolean): Id3Frame {
            if (version == 3) {
                val compressed = flags and 0x80 != 0
                val encrypted = flags and 0x40 != 0
                val grouped = flags and 0x20 != 0
                if (encrypted || grouped) return Id3Frame(id, flags, content, opaque = true)
                if (compressed) return inflate(content, 4)?.let { Id3Frame(id, 0, it) } ?: Id3Frame(id, flags, content, opaque = true)
                return Id3Frame(id, flags, content)
            }
            val grouped = flags and 0x40 != 0
            val compressed = flags and 0x08 != 0
            val encrypted = flags and 0x04 != 0
            val unsync = flags and 0x02 != 0 || tagUnsync
            val lengthIndicator = flags and 0x01 != 0
            if (grouped || encrypted) return Id3Frame(id, flags, content, opaque = true)
            var body = if (lengthIndicator && content.size >= 4) content.copyOfRange(4, content.size) else content
            if (unsync) body = Id3Text.resync(body)
            if (compressed) return inflate(body, 0)?.let { Id3Frame(id, 0, it) } ?: Id3Frame(id, flags, content, opaque = true)
            return Id3Frame(id, flags and 0x7000, body)
        }

        private fun inflate(bytes: ByteArray, skip: Int): ByteArray? = try {
            val inflater = Inflater()
            inflater.setInput(bytes, skip, bytes.size - skip)
            val out = ByteArrayOutputStream()
            val buffer = ByteArray(8192)
            while (!inflater.finished()) {
                val count = inflater.inflate(buffer)
                if (count == 0 && (inflater.needsInput() || inflater.needsDictionary())) break
                out.write(buffer, 0, count)
            }
            inflater.end()
            out.toByteArray()
        } catch (_: Exception) {
            null
        }

        private val v22Ids = mapOf(
            "TT1" to "TIT1", "TT2" to "TIT2", "TT3" to "TIT3", "TP1" to "TPE1", "TP2" to "TPE2", "TP3" to "TPE3", "TP4" to "TPE4",
            "TAL" to "TALB", "TRK" to "TRCK", "TPA" to "TPOS", "TYE" to "TYER", "TCO" to "TCON", "TCM" to "TCOM", "TXT" to "TEXT",
            "TLA" to "TLAN", "TLE" to "TLEN", "TBP" to "TBPM", "TCR" to "TCOP", "TEN" to "TENC", "TXX" to "TXXX", "TDA" to "TDAT",
            "TIM" to "TIME", "TOR" to "TORY", "TRD" to "TRDA", "TSS" to "TSSE", "TKE" to "TKEY", "TMT" to "TMED", "TOT" to "TOAL",
            "TOA" to "TOPE", "TOL" to "TOLY", "TOF" to "TOFN", "TPB" to "TPUB", "TRC" to "TSRC", "TSI" to "TSIZ", "TFT" to "TFLT",
            "COM" to "COMM", "ULT" to "USLT", "SLT" to "SYLT", "POP" to "POPM", "CNT" to "PCNT", "UFI" to "UFID", "WXX" to "WXXX",
        )

        // A 2.2 frame as its 2.3 one (PIC becomes APIC); frames 2.3 has no name for are left out.
        private fun v22(id: String, content: ByteArray): Id3Frame? {
            if (id == "PIC" && content.size >= 5) {
                val format = content.ascii(1, 3).uppercase()
                val mime = if (format == "PNG") "image/png" else "image/jpeg"
                val out = ByteArrayOutputStream()
                out.write(content[0].toInt())
                out.write(mime.toByteArray(Charsets.ISO_8859_1))
                out.write(0)
                out.write(content, 4, content.size - 4)
                return Id3Frame("APIC", 0, out.toByteArray())
            }
            return v22Ids[id]?.let { Id3Frame(it, 0, content) }
        }
    }
}

/** ID3 text: encodings 0 (Latin-1), 1 (UTF-16 with a byte order mark), 2 (UTF-16BE) and 3 (UTF-8). */
internal object Id3Text {
    fun unsyncsafe(bytes: ByteArray, at: Int) =
        ((bytes.u8(at) and 0x7F) shl 21) or ((bytes.u8(at + 1) and 0x7F) shl 14) or ((bytes.u8(at + 2) and 0x7F) shl 7) or (bytes.u8(at + 3) and 0x7F)

    fun syncsafe(value: Int) = byteArrayOf((value shr 21 and 0x7F).toByte(), (value shr 14 and 0x7F).toByte(), (value shr 7 and 0x7F).toByte(), (value and 0x7F).toByte())

    /** Undoes unsynchronisation: FF 00 → FF. */
    fun resync(bytes: ByteArray): ByteArray {
        val out = ByteArrayOutputStream(bytes.size)
        var i = 0
        while (i < bytes.size) {
            out.write(bytes[i].toInt())
            if (bytes.u8(i) == 0xFF && i + 1 < bytes.size && bytes[i + 1].toInt() == 0) i++
            i++
        }
        return out.toByteArray()
    }

    private fun width(encoding: Int) = if (encoding == 1 || encoding == 2) 2 else 1

    /** Where the string starting at [from] ends (its terminator), or the end of [bytes]. */
    fun end(encoding: Int, bytes: ByteArray, from: Int): Int {
        val step = width(encoding)
        var i = from
        while (i + step - 1 < bytes.size) {
            if (bytes[i].toInt() == 0 && (step == 1 || bytes[i + 1].toInt() == 0)) return i
            i += step
        }
        return bytes.size
    }

    fun decode(encoding: Int, bytes: ByteArray, from: Int, to: Int, littleEndian: BooleanArray = booleanArrayOf(true)): String {
        if (to <= from) return ""
        return when (encoding) {
            0 -> String(bytes, from, to - from, Charsets.ISO_8859_1)
            3 -> String(bytes, from, to - from, Charsets.UTF_8)
            2 -> String(bytes, from, to - from, Charsets.UTF_16BE)
            else -> {
                var start = from
                if (to - from >= 2 && bytes.u8(from) == 0xFF && bytes.u8(from + 1) == 0xFE) {
                    littleEndian[0] = true
                    start += 2
                } else if (to - from >= 2 && bytes.u8(from) == 0xFE && bytes.u8(from + 1) == 0xFF) {
                    littleEndian[0] = false
                    start += 2
                }
                String(bytes, start, to - start, if (littleEndian[0]) Charsets.UTF_16LE else Charsets.UTF_16BE)
            }
        }
    }

    /** The terminated string at [from] and where the next thing starts. */
    fun terminated(encoding: Int, bytes: ByteArray, from: Int): Pair<String, Int> {
        val end = end(encoding, bytes, from)
        return decode(encoding, bytes, from, end) to minOf(bytes.size, end + width(encoding))
    }

    /** The strings in a text frame's content from [from] (several apart by terminators). */
    fun strings(encoding: Int, bytes: ByteArray, from: Int): List<String> {
        val out = ArrayList<String>()
        var at = from
        val endian = booleanArrayOf(true)
        while (at < bytes.size) {
            val end = end(encoding, bytes, at)
            out += decode(encoding, bytes, at, end, endian)
            at = end + width(encoding)
        }
        while (out.isNotEmpty() && out.last().isEmpty()) out.removeAt(out.size - 1)
        return out
    }

    fun encode(encoding: Int, text: String): ByteArray = when (encoding) {
        0 -> text.toByteArray(Charsets.ISO_8859_1)
        3 -> text.toByteArray(Charsets.UTF_8)
        2 -> text.toByteArray(Charsets.UTF_16BE)
        else -> byteArrayOf(0xFF.toByte(), 0xFE.toByte()) + text.toByteArray(Charsets.UTF_16LE)
    }

    fun terminator(encoding: Int) = ByteArray(width(encoding))

    /** A text frame's content: the encoding, then the values apart by terminators (none after the last). */
    fun frame(encoding: Int, values: List<String>): ByteArray {
        val out = ByteArrayOutputStream()
        out.write(encoding)
        values.forEachIndexed { index, value ->
            if (index > 0) out.write(terminator(encoding))
            // UTF-8 values in one string ("17\u000013") are already apart by a NUL.
            out.write(encode(encoding, value))
        }
        return out.toByteArray()
    }
}

/** A POPM (popularimeter) frame: who rated, the rating byte, and the play counter after it. */
internal class Popm(val user: String, val rating: Int, val counter: ByteArray) {
    companion object {
        fun parse(data: ByteArray): Popm? {
            val end = Id3Text.end(0, data, 0)
            if (end >= data.size) return null
            return Popm(String(data, 0, end, Charsets.ISO_8859_1), if (end + 1 < data.size) data.u8(end + 1) else 0, data.copyOfRange(minOf(data.size, end + 2), data.size))
        }

        fun render(user: String, rating: Int, counter: ByteArray) = user.toByteArray(Charsets.ISO_8859_1) + byteArrayOf(0, rating.toByte()) + counter
    }
}

/** USLT (unsynchronised lyrics): encoding, language, description, text. */
internal object Uslt {
    fun text(data: ByteArray): String? {
        if (data.size < 4) return null
        val encoding = data.u8(0)
        val (_, textStart) = Id3Text.terminated(encoding, data, 4)
        return Id3Text.decode(encoding, data, textStart, Id3Text.end(encoding, data, textStart))
    }

    fun render(encoding: Int, text: String): ByteArray {
        val out = ByteArrayOutputStream()
        out.write(encoding)
        out.write("eng".toByteArray(Charsets.ISO_8859_1))
        if (encoding == 1) out.write(byteArrayOf(0xFF.toByte(), 0xFE.toByte())) // an empty description, as TagLib# writes it
        out.write(Id3Text.terminator(encoding))
        out.write(Id3Text.encode(encoding, text))
        return out.toByteArray()
    }
}

/** SYLT (time-stamped lyrics): the time format (2 = milliseconds), the content type (1 = lyrics), and (time, text) lines. */
internal class Sylt(val format: Int, val type: Int, val lines: List<Pair<Long, String>>) {
    companion object {
        fun parse(data: ByteArray): Sylt? {
            if (data.size < 6) return null
            val encoding = data.u8(0)
            val format = data.u8(4)
            val type = data.u8(5)
            var at = Id3Text.terminated(encoding, data, 6).second
            val lines = ArrayList<Pair<Long, String>>()
            while (at < data.size) {
                val (text, next) = Id3Text.terminated(encoding, data, at)
                if (next + 4 > data.size) break
                lines += data.be32(next) to text
                at = next + 4
            }
            return Sylt(format, type, lines)
        }
    }
}

/** APIC (attached picture): encoding, MIME type, picture type (3 = front cover), description, the image. */
internal class Apic(val type: Int, val data: ByteArray) {
    companion object {
        fun parse(content: ByteArray): Apic? {
            if (content.size < 4) return null
            val encoding = content.u8(0)
            val mimeEnd = Id3Text.end(0, content, 1)
            if (mimeEnd + 2 > content.size) return null
            val type = content.u8(mimeEnd + 1)
            val (_, dataStart) = Id3Text.terminated(encoding, content, mimeEnd + 2)
            return Apic(type, content.copyOfRange(minOf(dataStart, content.size), content.size))
        }

        fun render(encoding: Int, mime: String, type: Int, image: ByteArray): ByteArray {
            val out = ByteArrayOutputStream()
            out.write(encoding)
            out.write(mime.toByteArray(Charsets.ISO_8859_1))
            out.write(0)
            out.write(type)
            if (encoding == 1) out.write(byteArrayOf(0xFF.toByte(), 0xFE.toByte()))
            out.write(Id3Text.terminator(encoding))
            out.write(image)
            return out.toByteArray()
        }
    }
}

/** The 128-byte ID3v1 tag at the end of some MP3s: TagLib# keeps it in step with the ID3v2 tag. */
internal class Id3v1(private val bytes: ByteArray) {
    private fun field(at: Int, length: Int) = TagChanges.clean(String(bytes, at, length, Charsets.ISO_8859_1).substringBefore('\u0000'))
    private fun put(at: Int, length: Int, text: String) {
        val encoded = text.toByteArray(Charsets.ISO_8859_1)
        for (i in 0 until length) bytes[at + i] = if (i < encoded.size) encoded[i] else 0
    }

    val title get() = field(3, 30)
    val artist get() = field(33, 30)
    val album get() = field(63, 30)
    val year get() = field(93, 4)?.toIntOrNull() ?: 0
    val track get() = if (bytes[125].toInt() == 0 && bytes.u8(126) != 0) bytes.u8(126) else 0
    val genre get() = bytes.u8(127).takeIf { it < SongGenres.ID3.size }?.let { SongGenres.ID3[it] }

    fun apply(changes: TagChanges) {
        changes.title?.let { put(3, 30, TagChanges.clean(it).orEmpty()) }
        changes.artist?.let { put(33, 30, TagChanges.clean(it).orEmpty()) }
        changes.album?.let { put(63, 30, TagChanges.clean(it).orEmpty()) }
        changes.year?.let { put(93, 4, if (it in 1..9999) it.toString() else "") }
        changes.track?.let { track ->
            bytes[125] = 0
            bytes[126] = track.coerceIn(0, 255).toByte()
        }
        changes.genre?.let { genre ->
            val number = SongGenres.split(genre).firstOrNull()?.let { SongGenres.id3Number(it) } ?: -1
            bytes[127] = (if (number >= 0) number else 255).toByte()
        }
    }

    fun render() = bytes

    companion object {
        fun at(source: TagSource): Id3v1? {
            if (source.size < 128) return null
            val bytes = source.read(source.size - 128, 128)
            return if (bytes.size == 128 && bytes.ascii(0, 3) == "TAG") Id3v1(bytes) else null
        }
    }
}
