package io.github.bagofmayo.ambertune.library

import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.nio.charset.Charset
import java.nio.charset.CodingErrorAction
import java.util.Locale

/** A line of an .m3u file: the song's path as written, and what #EXTINF said about it. */
data class M3uEntry(val path: String, val description: String? = null, val lengthSeconds: Double? = null)

data class M3uFile(val name: String, val entries: List<M3uEntry>, val skipped: Int)

/**
 * .m3u playlists, as the PC writes and reads them (M3uPlaylist.cs): an extended M3U in UTF-8 with #PLAYLIST and an
 * #EXTINF line per song. The phone writes each song's place in the music folder ("Artist/Album/01 Song.mp3"), so the
 * PC finds the songs when the file is saved in the music folder, and by file name or "Artist - Title" elsewhere.
 * Reading, songs are found by their place (a PC's full path ends with it), else by file name, else by "Artist - Title".
 */
object M3uPlaylist {
    fun isPlaylistFile(name: String) = name.lowercase(Locale.ROOT).let { it.endsWith(".m3u") || it.endsWith(".m3u8") }

    /** The file's text for a playlist: each song's place, after its #EXTINF line ([songs]: place and song, null when it's away). */
    fun write(name: String, songs: List<Pair<String, Song?>>): String {
        val text = StringBuilder("#EXTM3U\r\n#PLAYLIST:").append(oneLine(name)).append("\r\n")
        for ((path, song) in songs) {
            if (song != null) {
                val seconds = if (song.durationMs > 0) Math.round(song.durationMs / 1000.0) else -1
                text.append("#EXTINF:").append(seconds).append(',').append(oneLine("${song.artist} - ${song.title}")).append("\r\n")
            }
            text.append(path).append("\r\n")
        }
        return text.toString()
    }

    /** Reads an .m3u file's bytes ([fileName] names the playlist unless the file has #PLAYLIST). */
    fun read(bytes: ByteArray, fileName: String): M3uFile = parse(decode(bytes, fileName), fileName)

    fun parse(text: String, fileName: String): M3uFile {
        var name = fileName.substringAfterLast('/').substringBeforeLast('.')
        val entries = ArrayList<M3uEntry>()
        var skipped = 0
        var description: String? = null
        var length: Double? = null
        for (raw in text.split('\n')) {
            val line = raw.trim().trimStart('\uFEFF')
            if (line.isEmpty()) continue
            if (line.startsWith("#")) {
                if (line.startsWith("#EXTINF:", ignoreCase = true)) {
                    val rest = line.substring(8)
                    val comma = rest.indexOf(',')
                    val number = (if (comma < 0) rest else rest.substring(0, comma)).trim().split(' ')[0]
                    length = number.toDoubleOrNull()?.takeIf { it > 0 }
                    description = if (comma < 0) null else rest.substring(comma + 1).trim().ifEmpty { null }
                } else if (line.startsWith("#PLAYLIST:", ignoreCase = true) && line.substring(10).isNotBlank()) {
                    name = line.substring(10).trim()
                }
                continue
            }
            if (line.contains("://") && !line.startsWith("file:", ignoreCase = true)) {
                skipped++ // a web address
            } else {
                val path = if (line.startsWith("file:", ignoreCase = true)) java.net.URLDecoder.decode(line.substringAfter("file:").trimStart('/'), "UTF-8") else line
                entries += M3uEntry(path.replace('\\', '/'), description, length)
            }
            description = null
            length = null
        }
        return M3uFile(name, entries, skipped)
    }

    /** The library's song for a line, or null. */
    fun match(entry: M3uEntry, songs: List<Song>): Song? {
        val wanted = entry.path.lowercase(Locale.ROOT).trimStart('/')
        // Its place in the music folder, or a full path (the PC's) that ends with it.
        songs.firstOrNull { it.path.lowercase(Locale.ROOT) == wanted }?.let { return it }
        songs.filter { val p = it.path.lowercase(Locale.ROOT); wanted.endsWith("/$p") }.maxByOrNull { it.path.length }?.let { return it }
        val fileName = wanted.substringAfterLast('/')
        val sameName = songs.filter { it.path.substringAfterLast('/').lowercase(Locale.ROOT) == fileName }
        if (sameName.isNotEmpty()) return closest(sameName, entry.lengthSeconds)
        for (description in listOf(entry.description, entry.path.substringAfterLast('/').substringBeforeLast('.'))) {
            if (description.isNullOrBlank()) continue
            val key = simplify(description)
            val byInfo = songs.filter { simplify("${it.artist} - ${it.title}") == key }
            if (byInfo.isNotEmpty()) return closest(byInfo, entry.lengthSeconds)
        }
        return null
    }

    private fun closest(songs: List<Song>, seconds: Double?): Song =
        if (seconds == null) songs[0] else songs.minBy { Math.abs(it.durationMs / 1000.0 - seconds) }

    private fun simplify(text: String) = text.lowercase(Locale.ROOT).replace('–', '-').split(' ').filter { it.isNotEmpty() }.joinToString(" ")

    private fun oneLine(text: String) = text.replace('\r', ' ').replace('\n', ' ').trim()

    // .m3u8 is UTF-8; a plain .m3u too when it reads as UTF-8, else it's an older one in Windows' Western code page.
    private fun decode(bytes: ByteArray, fileName: String): String {
        val utf8 = Charsets.UTF_8.newDecoder().onMalformedInput(CodingErrorAction.REPORT).onUnmappableCharacter(CodingErrorAction.REPORT)
        return try {
            utf8.decode(ByteBuffer.wrap(bytes)).toString().trimStart('\uFEFF')
        } catch (_: CharacterCodingException) {
            if (fileName.lowercase(Locale.ROOT).endsWith(".m3u8")) String(bytes, Charsets.UTF_8) else String(bytes, Charset.forName("windows-1252"))
        }
    }
}
