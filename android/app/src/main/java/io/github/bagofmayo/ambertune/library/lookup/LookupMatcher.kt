package io.github.bagofmayo.ambertune.library.lookup

import io.github.bagofmayo.ambertune.library.tags.SongGenres
import org.json.JSONArray
import org.json.JSONObject
import java.text.Normalizer
import java.util.Locale

// The parts of MusicBrainz's JSON answers that Ambertune reads (https://musicbrainz.org/doc/MusicBrainz_API), as the
// desktop app reads them. A search lists a medium's matching tracks under "track"; a release lists all under "tracks".

internal class MbCredit(val name: String, val joinPhrase: String?)
internal class MbGenre(val name: String, val count: Int)
internal class MbGroup(val id: String, val primaryType: String?, val secondaryTypes: List<String>, val firstReleaseDate: String?, val genres: List<MbGenre>)
internal class MbTrack(val title: String, val position: Int?, val length: Int?, val credit: List<MbCredit>?, val recording: MbRecording?)
internal class MbMedium(val position: Int, val format: String?, val trackCount: Int, val trackOffset: Int?, val track: List<MbTrack>?, val tracks: List<MbTrack>?)
internal class MbRelease(
    val id: String, val score: Int, val title: String, val status: String?, val date: String?, val country: String?,
    val credit: List<MbCredit>?, val group: MbGroup?, val trackCount: Int, val media: List<MbMedium>?, val genres: List<MbGenre>, val front: Boolean,
)
internal class MbRecording(val id: String, val score: Int, val title: String, val length: Int?, val credit: List<MbCredit>?, val releases: List<MbRelease>?, val genres: List<MbGenre>)

internal object MbJson {
    private fun JSONObject.text(key: String): String? = if (isNull(key)) null else optString(key, "").takeIf { has(key) }
    private fun JSONObject.int(key: String): Int? = if (!has(key) || isNull(key)) null else opt(key).let { (it as? Number)?.toInt() ?: it.toString().toIntOrNull() }
    private fun <T> JSONObject.list(key: String, item: (JSONObject) -> T): List<T>? {
        val array = optJSONArray(key) ?: return null
        return (0 until array.length()).mapNotNull { array.optJSONObject(it)?.let(item) }
    }

    private fun credits(o: JSONObject) = o.list("artist-credit") { MbCredit(it.text("name").orEmpty(), it.text("joinphrase")) }
    private fun genres(o: JSONObject) = o.list("genres") { MbGenre(it.text("name").orEmpty(), it.int("count") ?: 0) }.orEmpty()

    private fun group(o: JSONObject?): MbGroup? = o?.let {
        val secondary = it.optJSONArray("secondary-types")?.let { a -> (0 until a.length()).map { i -> a.optString(i) } }.orEmpty()
        MbGroup(it.text("id").orEmpty(), it.text("primary-type"), secondary, it.text("first-release-date"), genres(it))
    }

    private fun track(o: JSONObject): MbTrack = MbTrack(o.text("title").orEmpty(), o.int("position"), o.int("length"), credits(o), o.optJSONObject("recording")?.let(::recording))

    private fun medium(o: JSONObject): MbMedium = MbMedium(o.int("position") ?: 0, o.text("format"), o.int("track-count") ?: 0, o.int("track-offset"), o.list("track", ::track), o.list("tracks", ::track))

    fun release(o: JSONObject): MbRelease = MbRelease(
        o.text("id").orEmpty(), o.int("score") ?: 0, o.text("title").orEmpty(), o.text("status"), o.text("date"), o.text("country"),
        credits(o), group(o.optJSONObject("release-group")), o.int("track-count") ?: 0, o.list("media", ::medium), genres(o),
        o.optJSONObject("cover-art-archive")?.optBoolean("front", false) == true,
    )

    fun recording(o: JSONObject): MbRecording = MbRecording(o.text("id").orEmpty(), o.int("score") ?: 0, o.text("title").orEmpty(), o.int("length"), credits(o), o.list("releases", ::release), genres(o))

    fun recordings(o: JSONObject) = o.list("recordings", ::recording).orEmpty()
    fun releases(o: JSONObject) = o.list("releases", ::release).orEmpty()

    @Suppress("unused")
    private fun JSONArray.strings() = (0 until length()).map { optString(it) }
}

/** A search result to choose from: a song on a release (song searches) or a release (album searches). */
data class LookupCandidate(
    val releaseId: String,
    val releaseGroupId: String?,
    val recordingId: String? = null,
    val title: String,
    val artist: String,
    val album: String,
    val year: Int,
    /** "Album", "Single", "EP", "Compilation", "Live"… (null when unknown). */
    val kind: String?,
    val status: String?,
    val country: String?,
    val format: String?,
    val trackCount: Int,
    val lengthMs: Long? = null,
    val disc: Int = 0,
    val trackNumber: Int = 0,
    val rank: Double,
)

/** An album (a release) as MusicBrainz has it. [year] is when the music first came out. */
data class AlbumInfo(
    val releaseId: String,
    val releaseGroupId: String?,
    val title: String,
    val albumArtist: String,
    val year: Int,
    val releaseYear: Int,
    val genre: String?,
    val hasFrontCover: Boolean,
    val discCount: Int,
    val tracks: List<AlbumTrack>,
)

data class AlbumTrack(val disc: Int, val number: Int, val title: String, val artist: String, val lengthMs: Long?, val recordingId: String?, val genre: String?)

/** A song being looked up, with what it says about itself now. */
data class SongToMatch(val title: String, val artist: String?, val trackNumber: Int, val discNumber: Int, val lengthMs: Long, val fileName: String)

/** What a song's fields would become (null: stays as it is). [noAlbum]: from a single, so album and track are emptied. */
data class SongProposal(
    val title: String,
    val artist: String,
    val album: String,
    val albumArtist: String,
    val trackNumber: Int,
    val discNumber: Int?,
    val year: Int?,
    val genre: String?,
    val noAlbum: Boolean = false,
) {
    fun asSingle() = copy(album = "", albumArtist = "", trackNumber = 0, discNumber = null, noAlbum = true)
}

/**
 * Ranks what MusicBrainz found and matches songs to an album's tracks, as the desktop app's LookupMatcher: the
 * original album or single first, weighing the length, the kind of release and its status.
 */
object LookupMatcher {
    private const val MAX_CANDIDATES = 30
    private const val MATCH_THRESHOLD = 0.6
    private val acronyms = setOf("r&b", "edm", "idm", "ebm", "uk", "us", "dnb")

    internal fun rankSongs(recordings: List<MbRecording>, title: String, artist: String?, lengthMs: Long?): List<LookupCandidate> {
        val candidates = ArrayList<LookupCandidate>()
        for (recording in recordings) {
            val credit = credit(recording.credit)
            val songScore = recording.score / 100.0 * 0.5 + similarity(title, recording.title) * 1.5 +
                (if (artist.isNullOrBlank()) 0.5 else similarity(artist, credit)) + lengthScore(lengthMs, recording.length)
            val releases = recording.releases.orEmpty()
                .groupBy { r -> r.group?.id?.takeIf { it.isNotEmpty() } ?: r.id }
                .values.map { group -> group.sortedWith(compareByDescending<MbRelease> { statusScore(it) }.thenBy { dateKey(it.date) }).first() }
            for (release in releases) {
                val (medium, track) = firstTrack(release)
                val trackTitle = track?.title?.takeIf { it.isNotEmpty() } ?: recording.title
                candidates += LookupCandidate(
                    releaseId = release.id, releaseGroupId = release.group?.id, recordingId = recording.id, title = trackTitle, artist = credit,
                    album = release.title, year = yearOf(release.date), kind = kind(release.group), status = release.status, country = release.country,
                    format = format(release.media), trackCount = release.trackCount, lengthMs = recording.length?.takeIf { it > 0 }?.toLong(),
                    disc = medium?.position ?: 0, trackNumber = if (track == null) 0 else (medium!!.trackOffset ?: 0) + 1,
                    rank = songScore + releaseScore(release) + versionScore(title, trackTitle),
                )
            }
        }
        return candidates.sortedWith(compareByDescending<LookupCandidate> { it.rank }.thenBy { if (it.year == 0) Int.MAX_VALUE else it.year }).take(MAX_CANDIDATES)
    }

    internal fun rankAlbums(releases: List<MbRelease>, album: String, artist: String?, songCount: Int): List<LookupCandidate> {
        val candidates = releases.map { release ->
            val credit = credit(release.credit)
            val tracks = if (release.trackCount > 0) release.trackCount else release.media?.sumOf { it.trackCount } ?: 0
            LookupCandidate(
                releaseId = release.id, releaseGroupId = release.group?.id, title = release.title, artist = credit, album = release.title,
                year = yearOf(release.date), kind = kind(release.group), status = release.status, country = release.country,
                format = format(release.media), trackCount = tracks,
                rank = release.score / 100.0 * 0.5 + similarity(album, release.title) * 1.5 +
                    (if (artist.isNullOrBlank()) 0.5 else similarity(artist, credit)) + countScore(songCount, tracks) + releaseScore(release),
            )
        }
        val seen = HashSet<String>()
        return candidates.sortedWith(compareByDescending<LookupCandidate> { it.rank }.thenBy { if (it.year == 0) Int.MAX_VALUE else it.year })
            .filter { seen.add("${fold(it.album)}|${fold(it.artist)}|${it.year}|${it.country}|${it.format}|${it.trackCount}|${it.status}") }
            .take(MAX_CANDIDATES)
    }

    internal fun toAlbum(release: MbRelease): AlbumInfo {
        val albumArtist = credit(release.credit)
        val media = release.media.orEmpty().filter { !(it.tracks ?: it.track).isNullOrEmpty() }.sortedBy { it.position }
        val tracks = ArrayList<AlbumTrack>()
        media.forEachIndexed { d, medium ->
            val disc = if (medium.position > 0) medium.position else d + 1
            val list = (medium.tracks ?: medium.track)!!
            list.forEachIndexed { i, track ->
                val number = track.position?.takeIf { it > 0 } ?: ((medium.trackOffset ?: 0) + i + 1)
                val length = track.length ?: track.recording?.length
                val artist = credit(track.credit ?: track.recording?.credit)
                tracks += AlbumTrack(
                    disc, number, track.title.ifEmpty { track.recording?.title.orEmpty() }, artist.ifEmpty { albumArtist },
                    length?.takeIf { it > 0 }?.toLong(), track.recording?.id, topGenre(track.recording?.genres),
                )
            }
        }
        val firstYear = yearOf(release.group?.firstReleaseDate)
        val releaseYear = yearOf(release.date)
        val genre = topGenre(release.group?.genres) ?: topGenre(release.genres)
            ?: tracks.mapNotNull { it.genre }.groupingBy { it }.eachCount().entries.maxByOrNull { it.value }?.key
        return AlbumInfo(
            release.id, release.group?.id, release.title, albumArtist,
            if (firstYear > 0 && (releaseYear == 0 || firstYear <= releaseYear)) firstYear else releaseYear,
            releaseYear, genre, release.front, media.size, tracks,
        )
    }

    /** Which track of [album] each song is (null: none fits well enough, so the song stays as it is). */
    fun matchSongs(songs: List<SongToMatch>, album: AlbumInfo, chosen: LookupCandidate? = null): List<AlbumTrack?> {
        val result = arrayOfNulls<AlbumTrack>(songs.size)
        if (songs.size == 1 && chosen != null) {
            val onRelease = album.tracks.filter { chosen.recordingId != null && it.recordingId == chosen.recordingId }
            val atPlace = album.tracks.firstOrNull { it.disc == chosen.disc && it.number == chosen.trackNumber }
            result[0] = if (onRelease.isNotEmpty()) onRelease.firstOrNull { it.disc == chosen.disc && it.number == chosen.trackNumber } ?: onRelease[0] else atPlace
            if (result[0] != null) return result.toList()
        }
        data class Pair3(val score: Double, val song: Int, val track: Int)
        val pairs = ArrayList<Pair3>()
        for (s in songs.indices) for (t in album.tracks.indices) {
            val score = pairScore(songs[s], album.tracks[t], album.discCount)
            if (score >= MATCH_THRESHOLD) pairs += Pair3(score, s, t)
        }
        val taken = HashSet<Int>()
        for (p in pairs.sortedByDescending { it.score }) {
            if (result[p.song] == null && p.track !in taken) {
                result[p.song] = album.tracks[p.track]
                taken += p.track
            }
        }
        return result.toList()
    }

    /** What a song's fields become from its track on [album]. */
    fun propose(album: AlbumInfo, track: AlbumTrack, currentDisc: Int) = SongProposal(
        track.title, track.artist, album.title, album.albumArtist, track.number,
        if (album.discCount > 1) track.disc else if (currentDisc > 1) 1 else null,
        album.year.takeIf { it > 0 }, album.genre ?: track.genre,
    )

    private fun pairScore(song: SongToMatch, track: AlbumTrack, discCount: Int): Double {
        val title = maxOf(similarity(song.title, track.title), fileNameSimilarity(song.fileName, track.title))
        val samePlace = song.trackNumber > 0 && song.trackNumber == track.number && (song.discNumber == 0 || discCount <= 1 || song.discNumber == track.disc)
        var length = 0.0
        if (song.lengthMs > 0 && track.lengthMs != null) {
            val diff = Math.abs(song.lengthMs - track.lengthMs) / 1000.0
            length = when {
                diff <= 2 -> 0.5
                diff <= 5 -> 0.3
                diff <= 15 -> 0.0
                diff <= 30 -> -0.2
                else -> -0.5
            }
        }
        return title + (if (samePlace) 0.6 else 0.0) + length
    }

    private val leadingNumber = Regex("""^\s*(\d{1,2}[-.])?\d{1,3}\s*[-.)_]?\s+""")

    private fun fileNameSimilarity(fileName: String, title: String): Double {
        val base = fileName.substringAfterLast('/').let { if ('.' in it) it.substringBeforeLast('.') else it }
        val name = leadingNumber.replace(base, "")
        val best = similarity(name, title)
        val dash = name.lastIndexOf(" - ")
        return if (dash > 0) maxOf(best, similarity(name.substring(dash + 3), title)) else best
    }

    /** How alike two titles or names are, 0 to 1, minding neither case, accents nor punctuation. */
    fun similarity(a: String?, b: String?): Double {
        val fa = fold(a)
        val fb = fold(b)
        if (fa.isEmpty() || fb.isEmpty()) return 0.0
        if (fa == fb) return 1.0
        val ca = fold(core(a!!))
        val cb = fold(core(b!!))
        if (ca.isNotEmpty() && ca == cb) return 0.9
        val wa = words(ca.ifEmpty { fa })
        val wb = words(cb.ifEmpty { fb })
        val common = wa.count { it in wb }
        return if (common == 0) 0.0 else 2.0 * common / (wa.size + wb.size) * 0.85
    }

    /** Lower case without accents or punctuation, words apart by single spaces ("Don’t Stop!" → "dont stop"). */
    fun fold(text: String?): String {
        if (text.isNullOrBlank()) return ""
        val builder = StringBuilder(text.length)
        for (c in Normalizer.normalize(text, Normalizer.Form.NFD)) {
            if (Character.getType(c) == Character.NON_SPACING_MARK.toInt() || c in "'’‘ʼ`") continue
            if (Character.isLetterOrDigit(c)) builder.append(c.lowercaseChar()) else builder.append(if (c == '&') " and " else " ")
        }
        return builder.split(' ').filter { it.isNotEmpty() }.joinToString(" ")
    }

    private val brackets = Regex("""\s*[(\[][^)\]]*[)\]]""")
    private val versionEnding = Regex("""\s+[-–—]\s+[^-–—]*\b(remaster|remastered|live|version|edit|mix|remix|mono|stereo|demo|bonus|acoustic|instrumental)\b.*$""", RegexOption.IGNORE_CASE)
    private val featuring = Regex("""\s+(feat\.?|ft\.?|featuring)\s+.*$""", RegexOption.IGNORE_CASE)
    private val versionWords = Regex("""\b(remix|mix|edit|version|live|acoustic|instrumental|karaoke|demo|extended|dub|rework|reprise|cover|slowed|sped)\b""")

    /** A title without its "(…)" and "[…]" parts, " - Live…" endings and "feat. …". */
    fun core(text: String): String = featuring.replace(versionEnding.replace(brackets.replace(text, ""), ""), "").trim()

    internal fun credit(credits: List<MbCredit>?): String = credits?.joinToString("") { it.name + (it.joinPhrase ?: "") }?.trim().orEmpty()

    fun yearOf(date: String?): Int = date?.takeIf { it.length >= 4 }?.substring(0, 4)?.takeIf { it.all(Char::isDigit) }?.toInt()?.takeIf { it > 0 } ?: 0

    internal fun topGenre(genres: List<MbGenre>?): String? {
        val voted = genres.orEmpty().filter { it.name.isNotBlank() }.sortedByDescending { it.count }
        if (voted.isEmpty()) return null
        val top = maxOf(1, voted[0].count)
        return SongGenres.join(voted.filter { it.count * 2 >= top }.take(3).map { cased(it.name.trim()) })
    }

    private fun cased(name: String): String {
        val text = name.split(' ').joinToString(" ") { if (it.lowercase(Locale.ROOT) in acronyms) it.uppercase(Locale.ROOT) else it }
        return text.substring(0, 1).uppercase(Locale.ROOT) + text.substring(1)
    }

    private fun words(folded: String) = folded.split(' ').filter { it.isNotEmpty() }.toSet()

    private fun lengthScore(lengthMs: Long?, milliseconds: Int?): Double {
        if (lengthMs == null || lengthMs <= 0 || milliseconds == null || milliseconds <= 0) return 0.0
        val diff = Math.abs(lengthMs / 1000.0 - milliseconds / 1000.0)
        return when {
            diff <= 3 -> 1.0
            diff <= 8 -> 0.6
            diff <= 20 -> 0.1
            else -> -0.6
        }
    }

    private fun versionScore(searched: String, found: String): Double {
        val wanted = versionWords.findAll(fold(searched)).map { it.value }.toSet()
        return if (versionWords.findAll(fold(found)).any { it.value !in wanted }) -0.6 else 0.0
    }

    private fun countScore(songs: Int, tracks: Int) = when {
        tracks == 0 -> 0.0
        tracks == songs -> 0.8
        tracks > songs -> maxOf(0.0, 0.4 - (tracks - songs) * 0.04)
        else -> -0.5
    }

    private fun statusScore(release: MbRelease) = when (release.status) {
        "Official" -> 1.0
        null -> 0.5
        "Bootleg" -> -1.0
        else -> 0.0
    }

    private fun releaseScore(release: MbRelease): Double {
        val group = release.group
        var score = statusScore(release) * 0.25 + when (group?.primaryType) {
            "Album" -> 0.4
            "EP" -> 0.25
            "Single" -> 0.2
            else -> 0.0
        }
        for (type in group?.secondaryTypes.orEmpty()) {
            score += when (type) {
                "Compilation" -> -0.35
                "Soundtrack" -> -0.1
                "Live", "Remix" -> -0.4
                "DJ-mix", "Interview", "Spokenword", "Audiobook", "Audio drama" -> -0.5
                else -> -0.3
            }
        }
        return score
    }

    private fun dateKey(date: String?) = if (date.isNullOrEmpty()) "9999" else date

    private fun firstTrack(release: MbRelease): Pair<MbMedium?, MbTrack?> {
        for (medium in release.media.orEmpty()) {
            val tracks = medium.track
            if (!tracks.isNullOrEmpty()) return medium to tracks[0]
        }
        return null to null
    }

    private fun kind(group: MbGroup?): String? {
        group?.secondaryTypes?.firstOrNull()?.let {
            return when (it) {
                "Remix" -> "Remixes"
                "DJ-mix" -> "DJ mix"
                "Mixtape/Street" -> "Mixtape"
                else -> it
            }
        }
        return group?.primaryType
    }

    private fun format(media: List<MbMedium>?): String? {
        val parts = ArrayList<String>()
        var last: String? = null
        var count = 0
        fun flush() {
            last?.let { parts += if (count > 1) "$count×$it" else it }
        }
        for (format in media.orEmpty().map { if (it.format == "Digital Media") "Digital" else it.format }) {
            if (format == null) continue
            if (format == last) {
                count++
                continue
            }
            flush()
            last = format
            count = 1
        }
        flush()
        return if (parts.isEmpty()) null else parts.joinToString(" + ")
    }

    // Used by the window: what a release is, as a label and in a sentence.
    fun kindTitle(kind: String?) = if (kind.isNullOrBlank()) null else kind
    fun isSingle(kind: String?) = kind.equals("Single", ignoreCase = true)
}
