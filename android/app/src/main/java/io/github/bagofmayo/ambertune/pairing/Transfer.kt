package io.github.bagofmayo.ambertune.pairing

import io.github.bagofmayo.ambertune.library.AudioHash
import io.github.bagofmayo.ambertune.library.LibraryPackage
import io.github.bagofmayo.ambertune.library.RestoreOptions
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.io.RandomAccessFile
import java.util.Locale

/**
 * What a send between the phone and the PC brings over, chosen before sending (the same on the PC,
 * Ambertune.Core.Pairing.TransferOptions). It's a restore of the other side's library, straight from it: [replace]
 * makes the chosen parts the same as on the sending side (so what was removed there goes here too), otherwise
 * sending only adds.
 */
data class TransferOptions(
    /** Song files the other side doesn't have (by place in the music folder, or by the same sound elsewhere). */
    val songs: Boolean = true,
    val playlists: Boolean = true,
    /** Liked songs. */
    val likes: Boolean = true,
    /** Liked albums and album pictures. */
    val albums: Boolean = true,
    /** Artist, genre and year pictures. */
    val pictures: Boolean = true,
    /** Play history, merged (a play on both sides counts once). */
    val plays: Boolean = true,
    /** Songs' own sound settings. */
    val songSounds: Boolean = true,
    val replace: Boolean = false,
) {
    val anything get() = songs || playlists || likes || albums || pictures || plays || songSounds

    fun toJson(): JSONObject = JSONObject().put("songs", songs).put("playlists", playlists).put("likes", likes).put("albums", albums)
        .put("pictures", pictures).put("plays", plays).put("songSounds", songSounds).put("replace", replace)

    fun toRestore() = RestoreOptions(
        playlists = playlists, likes = likes || albums, plays = plays, pictures = pictures || albums, replace = replace,
        songSounds = songSounds, albums = albums, likedSongs = likes, otherPictures = pictures,
    )

    companion object {
        fun from(json: JSONObject?) = TransferOptions(
            songs = json?.optBoolean("songs", true) ?: true,
            playlists = json?.optBoolean("playlists", true) ?: true,
            likes = json?.optBoolean("likes", true) ?: true,
            albums = json?.optBoolean("albums", true) ?: true,
            pictures = json?.optBoolean("pictures", true) ?: true,
            plays = json?.optBoolean("plays", true) ?: true,
            songSounds = json?.optBoolean("songSounds", true) ?: true,
            replace = json?.optBoolean("replace", false) ?: false,
        )
    }
}

/** A song on this phone, for a send: its place in the music folder, fingerprint, size and address. */
data class TransferSong(val path: String, val hash: String, val size: Long, val uri: String)

/** How a send is going. */
sealed interface TransferProgress {
    data object Connecting : TransferProgress

    data class Moving(val done: Long, val total: Long, val files: Int, val filesDone: Int, val current: String?) : TransferProgress

    /**
     * The PC is adding what came to its library (sending), or the phone is (getting): [stage], [done] of [total] of it
     * (0 of 0: no way to tell how far).
     */
    data class Finishing(val onPc: Boolean, val stage: FinishStage = FinishStage.Adding, val done: Long = 0, val total: Long = 0) : TransferProgress
}

/** What adding the songs and library that came is busy with. */
enum class FinishStage {
    Adding,

    /** The songs into the music folder. */
    Copying,

    /** Reading the new songs' tags. */
    Reading,

    /** Fingerprinting songs, to find moved ones by their sound. */
    Matching,
}

/** How a send ended. */
sealed interface TransferOutcome {
    /** Sent: the PC's restore result (as Ambertune.Core.Backup.RestoreResult, camelCase). */
    data class Sent(val result: JSONObject) : TransferOutcome

    /** Got: the library file and the song files, in the staging folder (place in the music folder → file). */
    data class Got(val library: File, val songs: Map<String, File>) : TransferOutcome

    data object Unreachable : TransferOutcome

    data object NotThatPc : TransferOutcome

    /** The PC doesn't know this phone any more. */
    data object Forgotten : TransferOutcome

    /** The PC said no: "busy", "no-folder", "no-library", "cancelled" (stopped on the PC), "library", "failed". */
    data class Refused(val reason: String) : TransferOutcome

    /** Stopped on the phone. */
    data object Cancelled : TransferOutcome

    /** The connection was lost on the way (sending again picks up where it got to). */
    data object Lost : TransferOutcome
}

/**
 * The wire format of a send (docs/phone-transfer.md; Ambertune.Core.Pairing.TransferFrames on the PC): a line of
 * JSON (a header), sometimes followed by exactly "size" bytes.
 */
object TransferFrames {
    fun write(out: OutputStream, header: JSONObject, body: ByteArray? = null) {
        if (body != null) header.put("size", body.size)
        out.write((header.toString() + "\n").toByteArray(Charsets.UTF_8))
        if (body != null) out.write(body)
        out.flush()
    }

    /** The next header, or null when the other side closed the connection. */
    fun read(input: InputStream): JSONObject? {
        val bytes = ByteArrayOutputStream()
        while (bytes.size() < 16 * 1024) {
            val b = input.read()
            if (b < 0) return null
            if (b == '\n'.code) return runCatching { JSONObject(bytes.toString(Charsets.UTF_8.name())) }.getOrElse { throw IOException("Not a message") }
            bytes.write(b)
        }
        throw IOException("Message too long")
    }

    fun readBytes(input: InputStream, size: Long, max: Long): ByteArray {
        if (size < 0 || size > max) throw IOException("Too big")
        val bytes = ByteArray(size.toInt())
        var at = 0
        while (at < bytes.size) {
            val read = input.read(bytes, at, bytes.size - at)
            if (read < 0) throw EOFException()
            at += read
        }
        return bytes
    }

    /** Copies exactly [size] bytes. */
    fun copy(from: InputStream, to: OutputStream, size: Long, copied: (Int) -> Unit = {}) {
        val buffer = ByteArray(1 shl 16)
        var left = size
        while (left > 0) {
            val read = from.read(buffer, 0, minOf(buffer.size.toLong(), left).toInt())
            if (read < 0) throw EOFException()
            to.write(buffer, 0, read)
            left -= read
            copied(read)
        }
    }

    fun songList(songs: List<TransferSong>, partial: Map<String, Long>): ByteArray {
        val list = JSONArray()
        for (song in songs) list.put(JSONObject().put("path", song.path).put("size", song.size).apply { if (song.hash.isNotEmpty()) put("hash", song.hash) })
        val parts = JSONArray()
        for ((path, have) in partial) parts.put(JSONObject().put("path", path).put("have", have))
        return JSONObject().put("hashVersion", AudioHash.VERSION).put("songs", list).put("partial", parts).toString().toByteArray(Charsets.UTF_8)
    }

    /** The other side's songs (place, fingerprint), and what it has of songs that were cut off (place, lower case → bytes). */
    data class SongList(val hashVersion: Int, val songs: List<Pair<String, String?>>, val partial: Map<String, Long>)

    fun readSongList(body: ByteArray): SongList {
        val root = JSONObject(String(body, Charsets.UTF_8))
        val songs = ArrayList<Pair<String, String?>>()
        root.optJSONArray("songs")?.let { a ->
            for (i in 0 until a.length()) {
                val o = a.optJSONObject(i) ?: continue
                val path = o.optString("path").ifEmpty { continue }
                songs += path to o.optString("hash").ifEmpty { null }
            }
        }
        val partial = HashMap<String, Long>()
        root.optJSONArray("partial")?.let { a ->
            for (i in 0 until a.length()) {
                val o = a.optJSONObject(i) ?: continue
                partial[o.optString("path").lowercase(Locale.ROOT)] = o.optLong("have")
            }
        }
        return SongList(root.optInt("hashVersion"), songs, partial)
    }

    /** The songs in [mine] the other side doesn't have: not at the same place, nor the same sound elsewhere. */
    fun missing(mine: List<TransferSong>, theirs: SongList): List<TransferSong> {
        val paths = theirs.songs.mapTo(HashSet()) { it.first.lowercase(Locale.ROOT) }
        val hashes = if (theirs.hashVersion == AudioHash.VERSION) theirs.songs.mapNotNullTo(HashSet()) { it.second } else emptySet()
        return mine.filter { it.path.lowercase(Locale.ROOT) !in paths && (it.hash.isEmpty() || it.hash !in hashes) }
    }
}

/** Stops a send from another thread (its connection is closed). */
class TransferHandle {
    @Volatile
    internal var socket: java.net.Socket? = null

    @Volatile
    var cancelled = false
        private set

    fun cancel() {
        cancelled = true
        runCatching { socket?.close() }
    }
}

/**
 * Sends between this phone and a paired PC (blocking: call it off the main thread). The phone always starts it;
 * song files come over one by one, so a send that's cut off picks up where it got to (the PC keeps what came, the
 * phone keeps what came in [staging]).
 */
class PcTransfer(private val client: PcClient) {
    /** Phone → PC: the songs the PC doesn't have, then the library file [writeLibrary] writes; the PC restores it. */
    fun send(
        pc: PairedPc,
        options: TransferOptions,
        songs: List<TransferSong>,
        /** The song's file and its size now (it may have changed since the library read it); null when it's gone. */
        open: (TransferSong) -> Pair<InputStream, Long>?,
        writeLibrary: (OutputStream) -> Unit,
        scratch: File,
        handle: TransferHandle,
        progress: (TransferProgress) -> Unit,
    ): TransferOutcome = run(pc, handle) { c ->
        val out = c.socket.outputStream
        val input = c.socket.inputStream
        TransferFrames.write(out, start("send", pc, options))
        val ready = TransferFrames.read(input) ?: return@run TransferOutcome.Lost
        refusal(ready)?.let { return@run it }
        val theirs = TransferFrames.readSongList(TransferFrames.readBytes(input, ready.optLong("size", -1), MAX_LIST))
        val plan = if (!options.songs) emptyList() else TransferFrames.missing(songs, theirs).mapNotNull { song ->
            val have = theirs.partial[song.path.lowercase(Locale.ROOT)] ?: 0
            when {
                have == song.size && song.size > 0 -> null // the PC has all of it, from a send that was cut off
                have in 1 until song.size -> song to have
                else -> song to 0L
            }
        }
        val total = plan.sumOf { (song, offset) -> song.size - offset }
        TransferFrames.write(out, JSONObject().put("type", "plan").put("files", plan.size).put("bytes", total))
        var done = 0L
        var filesDone = 0
        progress(TransferProgress.Moving(0, total, plan.size, 0, null))
        for ((song, offset) in plan) {
            val name = song.path.substringAfterLast('/')
            val opened = runCatching { open(song) }.getOrNull()
            if (opened == null) {
                done += song.size - offset // gone since the list was made: left out
                continue
            }
            opened.first.buffered(1 shl 16).use { file ->
                val length = opened.second.takeIf { it >= 0 } ?: song.size
                val from = if (offset < length) offset else 0
                TransferFrames.write(out, JSONObject().put("type", "file").put("path", song.path).put("size", length).put("offset", from))
                skipFully(file, from)
                TransferFrames.copy(file, out, length - from) { read ->
                    done += read
                    progress(TransferProgress.Moving(done, total, plan.size, filesDone, name))
                }
            }
            filesDone++
            progress(TransferProgress.Moving(done, total, plan.size, filesDone, null))
        }

        val library = File.createTempFile("send", LibraryPackage.EXTENSION, scratch)
        try {
            library.outputStream().use(writeLibrary)
            TransferFrames.write(out, JSONObject().put("type", "library").put("size", library.length()))
            library.inputStream().use { TransferFrames.copy(it, out, library.length()) }
        } finally {
            library.delete()
        }
        out.flush()
        progress(TransferProgress.Finishing(onPc = true))
        while (true) {
            val answer = TransferFrames.read(input) ?: return@run TransferOutcome.Lost
            when (answer.optString("type")) {
                "working" -> {
                    val total = answer.optLong("total")
                    progress(
                        if (total > 0) TransferProgress.Finishing(true, FinishStage.Copying, answer.optLong("done"), total)
                        else TransferProgress.Finishing(onPc = true),
                    )
                    continue
                }
                "done" -> return@run TransferOutcome.Sent(answer.optJSONObject("result") ?: JSONObject())
                else -> return@run refusal(answer) ?: TransferOutcome.Refused("bad-answer")
            }
        }
        @Suppress("UNREACHABLE_CODE")
        TransferOutcome.Lost
    }

    /**
     * PC → phone: tells the PC which songs the phone has ([songs], hidden ones too) and what it has of songs from a
     * send that was cut off ([staging]); takes the songs it doesn't have into [staging] and the library file.
     */
    fun get(
        pc: PairedPc,
        options: TransferOptions,
        songs: List<TransferSong>,
        staging: File,
        handle: TransferHandle,
        progress: (TransferProgress) -> Unit,
    ): TransferOutcome = run(pc, handle) { c ->
        val out = c.socket.outputStream
        val input = c.socket.inputStream
        val music = File(staging, "music")
        val partial = music.walkTopDown().filter { it.isFile }.associate { it.relativeTo(music).invariantSeparatorsPath to it.length() }
        TransferFrames.write(out, start("get", pc, options), TransferFrames.songList(songs, partial))
        val plan = TransferFrames.read(input) ?: return@run TransferOutcome.Lost
        refusal(plan)?.let { return@run it }
        val files = plan.optInt("files")
        val total = plan.optLong("bytes")
        var done = 0L
        var filesDone = 0
        progress(TransferProgress.Moving(0, total, files, 0, null))
        while (true) {
            val header = TransferFrames.read(input) ?: return@run TransferOutcome.Lost
            val size = header.optLong("size", -1)
            when (header.optString("type")) {
                "file" -> {
                    val path = header.optString("path")
                    val offset = header.optLong("offset")
                    val safe = LibraryPackage.safePath(path) ?: throw IOException("A song that can't go into the music folder")
                    if (size < 0 || size > MAX_SONG || offset < 0 || offset > size) throw IOException("A song of the wrong size")
                    val file = File(music, safe)
                    file.parentFile?.mkdirs()
                    RandomAccessFile(file, "rw").use { raf ->
                        if (offset > raf.length()) throw IOException("A song picks up after its end")
                        raf.setLength(offset)
                        raf.seek(offset)
                        val name = safe.substringAfterLast('/')
                        TransferFrames.copy(input, RandomAccessOutput(raf), size - offset) { read ->
                            done += read
                            progress(TransferProgress.Moving(done, total, files, filesDone, name))
                        }
                    }
                    header.optString("modified").takeIf { it.isNotEmpty() }?.let(LibraryPackage::parseTime)?.let(file::setLastModified)
                    filesDone++
                    progress(TransferProgress.Moving(done, total, files, filesDone, null))
                }
                "library" -> {
                    staging.mkdirs() // (no songs came: it isn't there yet)
                    val library = File(staging, "library${LibraryPackage.EXTENSION}")
                    if (size < 0 || size > MAX_LIBRARY) throw IOException("The library file is too big")
                    library.outputStream().use { TransferFrames.copy(input, it, size) }
                    val end = TransferFrames.read(input)
                    if (end?.optString("type") != "end") return@run TransferOutcome.Lost
                    val got = music.walkTopDown().filter { it.isFile }.associateBy { it.relativeTo(music).invariantSeparatorsPath }
                    return@run TransferOutcome.Got(library, got)
                }
                else -> return@run refusal(header) ?: TransferOutcome.Refused("bad-answer")
            }
        }
        @Suppress("UNREACHABLE_CODE")
        TransferOutcome.Lost
    }

    private fun start(type: String, pc: PairedPc, options: TransferOptions) = JSONObject()
        .put("type", type).put("version", PairingProtocol.VERSION).put("phoneId", client.id).put("token", pc.token).put("options", options.toJson())

    private fun refusal(answer: JSONObject): TransferOutcome? = when {
        answer.optString("type") != "error" -> null
        answer.optString("reason") == "unknown" -> TransferOutcome.Forgotten
        else -> TransferOutcome.Refused(answer.optString("reason"))
    }

    private inline fun run(pc: PairedPc, handle: TransferHandle, work: (PcClient.Connection) -> TransferOutcome): TransferOutcome {
        if (handle.cancelled) return TransferOutcome.Cancelled
        val connected = client.connect(pc)
        if (connected.exceptionOrNull() is PcClient.NotThatPc) return TransferOutcome.NotThatPc
        val connection = connected.getOrNull() ?: return TransferOutcome.Unreachable
        handle.socket = connection.socket
        return connection.use { c ->
            try {
                c.socket.soTimeout = 60_000
                if (handle.cancelled) TransferOutcome.Cancelled else work(c)
            } catch (e: IOException) {
                if (handle.cancelled) TransferOutcome.Cancelled else TransferOutcome.Lost.also { io.github.bagofmayo.ambertune.AppLog.info("A send stopped: $e") }
            } catch (e: org.json.JSONException) {
                TransferOutcome.Refused("bad-answer")
            } finally {
                handle.socket = null
            }
        }
    }

    private class RandomAccessOutput(private val file: RandomAccessFile) : OutputStream() {
        override fun write(b: Int) = file.write(b)

        override fun write(b: ByteArray, off: Int, len: Int) = file.write(b, off, len)
    }

    private fun skipFully(input: InputStream, count: Long) {
        var left = count
        while (left > 0) {
            val skipped = input.skip(left)
            if (skipped <= 0) {
                if (input.read() < 0) throw EOFException()
                left--
            } else {
                left -= skipped
            }
        }
    }

    companion object {
        const val MAX_LIST = 64L shl 20
        const val MAX_LIBRARY = 2L shl 30
        const val MAX_SONG = 8L shl 30
    }
}
