package io.github.bagofmayo.ambertune.library.lookup

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import org.json.JSONException
import org.json.JSONObject
import java.io.IOException
import java.net.HttpURLConnection
import java.net.SocketTimeoutException
import java.net.URL
import java.net.URLEncoder

/** Why a lookup failed; [message] is a sentence for the user (see [LookupFailure]). */
class LookupException(val reason: LookupFailure, cause: Throwable? = null) : Exception(reason.name, cause)

enum class LookupFailure { NoConnection, NoAnswer, Busy, NotFound, Failed, Unreadable }

/**
 * Asks MusicBrainz (song info) and the Cover Art Archive (covers), only when the user asks, as the desktop app does:
 * one question at a time, at least 1.1 s apart (MusicBrainz answers one a second); a "busy" answer is asked again
 * after a growing pause; answers are remembered while the app runs. Every question names Ambertune and how to reach
 * its maker, as MusicBrainz asks.
 */
class MusicBrainzClient(appVersion: String) {
    companion object {
        /** The project's page, sent with every question (never a personal email). The same as the desktop app's. */
        const val CONTACT = "https://github.com/BagOfMayo/Ambertune"
        private const val MAX_COVER_BYTES = 30_000_000
        private const val MIN_INTERVAL_MS = 1100L
        private const val MAX_ATTEMPTS = 5
    }

    var musicBrainzAddress = "https://musicbrainz.org/ws/2/"
    var coverArtAddress = "https://coverartarchive.org/"
    private val userAgent = "Ambertune/$appVersion ( $CONTACT )"
    private val turn = Mutex()
    private var lastAsked = 0L
    private val answers = object : LinkedHashMap<String, String>(16, 0.75f, false) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, String>?) = size > 200
    }
    private val covers = object : LinkedHashMap<String, ByteArray?>(16, 0.75f, false) {
        override fun removeEldestEntry(eldest: MutableMap.MutableEntry<String, ByteArray?>?) = size > 20
    }

    /** Called with true while MusicBrainz is busy and the question waits to be asked again. */
    var onBusy: (Boolean) -> Unit = {}

    /** Songs called [title] (by [artist]), each on its albums, best match first. */
    suspend fun findSongs(title: String, artist: String?, lengthMs: Long?): List<LookupCandidate> {
        val titleCore = searchText(title)
        val artistCore = searchText(artist)
        if (titleCore.isEmpty()) return emptyList()
        val exact = "recording:${phrase(titleCore)}" + if (artistCore.isEmpty()) "" else " AND artist:${phrase(artistCore)}"
        var list = MbJson.recordings(get(searchPath("recording", exact)))
        if (list.isEmpty()) {
            val loose = "recording:(${terms(titleCore)})" + if (artistCore.isEmpty()) "" else " AND artist:(${terms(artistCore)})"
            list = MbJson.recordings(get(searchPath("recording", loose)))
        }
        return LookupMatcher.rankSongs(list, title, artist, lengthMs)
    }

    /** Releases called [album] (by [artist]), best match first; editions with [songCount] tracks first. */
    suspend fun findAlbums(album: String, artist: String?, songCount: Int): List<LookupCandidate> {
        val albumCore = searchText(album)
        val artistCore = searchText(artist)
        if (albumCore.isEmpty()) return emptyList()
        val exact = "release:${phrase(albumCore)}" + if (artistCore.isEmpty()) "" else " AND artist:${phrase(artistCore)}"
        var list = MbJson.releases(get(searchPath("release", exact)))
        if (list.isEmpty()) {
            val loose = "release:(${terms(albumCore)})" + if (artistCore.isEmpty()) "" else " AND artist:(${terms(artistCore)})"
            list = MbJson.releases(get(searchPath("release", loose)))
        }
        return LookupMatcher.rankAlbums(list, album, artist, songCount)
    }

    /** A release with its tracks, artists, first year and genre. */
    suspend fun album(releaseId: String): AlbumInfo =
        LookupMatcher.toAlbum(MbJson.release(get("release/${encode(releaseId)}?inc=recordings+artist-credits+release-groups+genres&fmt=json")))

    /** The album's front cover (about 1200 pixels, else 500), or null: the release's own, else its album's. */
    suspend fun frontCover(album: AlbumInfo): ByteArray? {
        synchronized(covers) { if (covers.containsKey(album.releaseId)) return covers[album.releaseId] }
        val paths = ArrayList<String>()
        if (album.hasFrontCover) {
            paths += "release/${encode(album.releaseId)}/front-1200"
            paths += "release/${encode(album.releaseId)}/front-500"
        }
        album.releaseGroupId?.takeIf { it.isNotEmpty() }?.let {
            paths += "release-group/${encode(it)}/front-1200"
            paths += "release-group/${encode(it)}/front-500"
        }
        var cover: ByteArray? = null
        for (path in paths) {
            cover = download(coverArtAddress + path)
            if (cover != null) break
        }
        synchronized(covers) { covers[album.releaseId] = cover }
        return cover
    }

    private fun encode(text: String) = URLEncoder.encode(text, "UTF-8").replace("+", "%20")

    private fun searchPath(entity: String, query: String) = "$entity?query=${encode(query)}&limit=50&fmt=json"

    private fun searchText(text: String?): String {
        if (text.isNullOrBlank()) return ""
        val core = LookupMatcher.core(text)
        return core.ifEmpty { text }.trim()
    }

    internal fun phrase(text: String) = "\"" + text.replace("\\", "\\\\").replace("\"", "\\\"") + "\""

    internal fun terms(text: String) = text.map { if (it in "+-&|!(){}[]^\"~*?:\\/") ' ' else it }.joinToString("").split(' ').filter { it.isNotEmpty() }.joinToString(" ")

    private suspend fun get(path: String): JSONObject {
        val url = musicBrainzAddress + path
        val known = synchronized(answers) { answers[url] }
        val json = known ?: ask(url).also { answer -> synchronized(answers) { answers[url] = answer } }
        return try {
            JSONObject(json)
        } catch (e: JSONException) {
            synchronized(answers) { answers.remove(url) }
            throw LookupException(LookupFailure.Unreadable, e)
        }
    }

    private suspend fun ask(url: String): String = turn.withLock {
        var attempt = 1
        while (true) {
            val wait = MIN_INTERVAL_MS - (System.currentTimeMillis() - lastAsked)
            if (lastAsked != 0L && wait > 0) delay(wait)
            val (code, body, retryAfter) = try {
                withContext(Dispatchers.IO) { request(url) }
            } catch (e: SocketTimeoutException) {
                throw LookupException(LookupFailure.NoAnswer, e)
            } catch (e: IOException) {
                throw LookupException(LookupFailure.NoConnection, e)
            } finally {
                lastAsked = System.currentTimeMillis()
            }
            if (code in 200..299) {
                onBusy(false)
                return@withLock body
            }
            val busy = code == 503 || code == 429
            if (busy && attempt < MAX_ATTEMPTS) {
                onBusy(true)
                val growing = 1000L shl (attempt - 1)
                delay(maxOf(retryAfter * 1000, growing).coerceAtMost(8000))
                attempt++
                continue
            }
            onBusy(false)
            throw LookupException(if (busy) LookupFailure.Busy else if (code == 404) LookupFailure.NotFound else LookupFailure.Failed)
        }
        @Suppress("UNREACHABLE_CODE")
        ""
    }

    private fun request(url: String): Triple<Int, String, Long> {
        val connection = URL(url).openConnection() as HttpURLConnection
        connection.connectTimeout = 15_000
        connection.readTimeout = 30_000
        connection.setRequestProperty("User-Agent", userAgent)
        connection.setRequestProperty("Accept", "application/json")
        try {
            val code = connection.responseCode
            val retry = connection.getHeaderField("Retry-After")?.trim()?.toLongOrNull() ?: 0
            val body = if (code in 200..299) connection.inputStream.use { it.readBytes().toString(Charsets.UTF_8) } else ""
            return Triple(code, body, retry)
        } finally {
            connection.disconnect()
        }
    }

    private suspend fun download(url: String): ByteArray? = withContext(Dispatchers.IO) {
        try {
            var address = url
            repeat(5) {
                val connection = URL(address).openConnection() as HttpURLConnection
                connection.instanceFollowRedirects = false // the archive sends us on to another host
                connection.connectTimeout = 15_000
                connection.readTimeout = 30_000
                connection.setRequestProperty("User-Agent", userAgent)
                try {
                    val code = connection.responseCode
                    if (code in 300..399) {
                        address = URL(URL(address), connection.getHeaderField("Location") ?: return@withContext null).toString()
                        return@repeat
                    }
                    if (code !in 200..299) return@withContext null
                    if (connection.contentLengthLong > MAX_COVER_BYTES) return@withContext null
                    val bytes = connection.inputStream.use { input ->
                        val out = java.io.ByteArrayOutputStream()
                        val buffer = ByteArray(64 * 1024)
                        while (true) {
                            val read = input.read(buffer)
                            if (read < 0) break
                            out.write(buffer, 0, read)
                            if (out.size() > MAX_COVER_BYTES) return@withContext null
                        }
                        out.toByteArray()
                    }
                    return@withContext bytes.takeIf { it.isNotEmpty() }
                } finally {
                    connection.disconnect()
                }
            }
            null
        } catch (_: IOException) {
            null
        }
    }
}
