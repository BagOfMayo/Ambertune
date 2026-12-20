package io.github.bagofmayo.ambertune.library

import android.icu.text.Collator
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.text.Normalizer
import java.util.Locale

/** What a smart playlist's rule looks at (the PC's SmartField, same names: they're stored as text). */
enum class SmartField { Title, Artist, Album, Genre, Year, Rating, Liked, Plays, LastPlayed, Added, Length, FileType, TimePlayed }

/** How a rule compares (which ones a field has: [SmartPlaylists.operatorsFor]). */
enum class SmartOperator { Contains, DoesNotContain, Is, IsNot, StartsWith, AtLeast, AtMost, Between, InTheLast, NotInTheLast }

/** The order of a smart playlist's songs (and which are kept, with a limit). */
enum class SmartOrder {
    Artist, Title, Album, MostPlayed, LeastPlayed, LastPlayed, RecentlyAdded, HighestRated, Newest, Oldest, Longest, Shortest, Random,
    MostTimePlayed, LeastTimePlayed,
}

/** One rule: "Genre is Rock", "Plays at least 5", "Last played in the last 30 days". Values as typed. */
data class SmartRule(
    val field: SmartField = SmartField.Genre,
    val operator: SmartOperator = SmartOperator.Contains,
    val value: String = "",
    /** The second value of "between". */
    val value2: String = "",
)

/**
 * A smart playlist's rules, as on the PC: the songs that match all (or any) of them, in an order, maybe only the
 * first so many. No rules: every song. Stored as the PC's JSON (camelCase, enums as text), in the database and in
 * library files, so a smart playlist made on either side works on the other.
 */
data class SmartRules(
    val matchAll: Boolean = true,
    val rules: List<SmartRule> = emptyList(),
    /** At most this many songs (the first in [order]); null: all. */
    val limit: Int? = null,
    val order: SmartOrder = SmartOrder.Artist,
    /** For [SmartOrder.Random]: the same seed keeps the same order. */
    val seed: Int = 0,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("matchAll", matchAll)
        .put("rules", JSONArray(rules.map { JSONObject().put("field", it.field.name).put("operator", it.operator.name).put("value", it.value).put("value2", it.value2) }))
        .apply { if (limit != null) put("limit", limit) }
        .put("order", order.name)
        .put("seed", seed)

    companion object {
        /** The rules from their JSON; null when there are none or they can't be read. */
        fun fromJson(json: JSONObject?): SmartRules? {
            if (json == null) return null
            return try {
                val rules = json.optJSONArray("rules")?.let { a ->
                    (0 until a.length()).mapNotNull { i ->
                        val r = a.optJSONObject(i) ?: return@mapNotNull null
                        SmartRule(
                            enumOf(r.optString("field"), SmartField.Title),
                            enumOf(r.optString("operator"), SmartOperator.Contains),
                            r.optString("value"),
                            r.optString("value2"),
                        )
                    }
                }.orEmpty()
                SmartRules(
                    matchAll = json.optBoolean("matchAll", true),
                    rules = rules,
                    limit = if (json.has("limit") && !json.isNull("limit")) json.optInt("limit") else null,
                    order = enumOf(json.optString("order"), SmartOrder.Artist),
                    seed = json.optInt("seed"),
                )
            } catch (_: JSONException) {
                null
            }
        }

        fun fromJson(text: String?): SmartRules? =
            if (text.isNullOrBlank()) null else runCatching { fromJson(JSONObject(text)) }.getOrNull()

        private inline fun <reified T : Enum<T>> enumOf(name: String, fallback: T): T = enumValues<T>().firstOrNull { it.name == name } ?: fallback
    }
}

/** A song's plays, for smart playlists: how many, when the last one was (0: never), and its time played in all. */
data class SongStats(val plays: Int = 0, val lastPlayed: Long = 0, val listenedMs: Long = 0)

/**
 * Picks a smart playlist's songs, as the PC's SmartPlaylistEngine: those that match its rules (all or any), in its
 * order, the first so many. Rules that aren't filled in are left out, as if they weren't there.
 */
object SmartPlaylists {
    enum class FieldKind { Text, Number, Rating, Length, Days, YesNo, FileType }

    fun kindOf(field: SmartField): FieldKind = when (field) {
        SmartField.Title, SmartField.Artist, SmartField.Album, SmartField.Genre -> FieldKind.Text
        SmartField.Year, SmartField.Plays -> FieldKind.Number
        SmartField.Rating -> FieldKind.Rating
        SmartField.Length, SmartField.TimePlayed -> FieldKind.Length
        SmartField.LastPlayed, SmartField.Added -> FieldKind.Days
        SmartField.Liked -> FieldKind.YesNo
        SmartField.FileType -> FieldKind.FileType
    }

    /** The ways a field can be compared, the usual one first. */
    fun operatorsFor(field: SmartField): List<SmartOperator> = when (kindOf(field)) {
        FieldKind.Text -> listOf(SmartOperator.Contains, SmartOperator.DoesNotContain, SmartOperator.Is, SmartOperator.IsNot, SmartOperator.StartsWith)
        FieldKind.Number -> listOf(SmartOperator.Is, SmartOperator.IsNot, SmartOperator.AtLeast, SmartOperator.AtMost, SmartOperator.Between)
        FieldKind.Rating -> listOf(SmartOperator.AtLeast, SmartOperator.Is, SmartOperator.AtMost)
        FieldKind.Length -> listOf(SmartOperator.AtLeast, SmartOperator.AtMost, SmartOperator.Between)
        FieldKind.Days -> listOf(SmartOperator.InTheLast, SmartOperator.NotInTheLast)
        FieldKind.YesNo, FieldKind.FileType -> listOf(SmartOperator.Is, SmartOperator.IsNot)
    }

    fun needsValue(rule: SmartRule) = kindOf(rule.field) != FieldKind.YesNo

    fun needsSecondValue(rule: SmartRule) = rule.operator == SmartOperator.Between && needsValue(rule)

    /** The rule is filled in well enough to use. */
    fun isComplete(rule: SmartRule): Boolean {
        if (rule.operator !in operatorsFor(rule.field)) return false
        return when (kindOf(rule.field)) {
            FieldKind.YesNo -> true
            FieldKind.Text, FieldKind.FileType -> rule.value.trim().isNotEmpty()
            else -> valueOk(rule, rule.value) && (!needsSecondValue(rule) || valueOk(rule, rule.value2))
        }
    }

    /** Whether a typed value can be used for the rule's field. */
    fun valueOk(rule: SmartRule, text: String): Boolean = when (kindOf(rule.field)) {
        FieldKind.Text, FieldKind.FileType -> text.trim().isNotEmpty()
        FieldKind.Number -> number(text)?.let { it >= 0 } == true
        FieldKind.Rating -> number(text)?.let { it in 0.0..5.0 } == true
        FieldKind.Length -> length(text) != null
        FieldKind.Days -> number(text)?.let { it > 0 } == true
        FieldKind.YesNo -> true
    }

    /** Plays and time played per song from the play history and short listening. */
    fun statsFrom(plays: List<Play>, shortListens: List<ShortListen> = emptyList()): Map<String, SongStats> {
        val stats = HashMap<String, SongStats>()
        for (play in plays) {
            val s = stats[play.uri] ?: SongStats()
            stats[play.uri] = SongStats(s.plays + 1, maxOf(s.lastPlayed, play.played), s.listenedMs + maxOf(0, play.listenedMs))
        }
        for (listen in shortListens) {
            val s = stats[listen.uri] ?: SongStats()
            stats[listen.uri] = s.copy(listenedMs = s.listenedMs + maxOf(0, listen.listenedMs))
        }
        return stats
    }

    /** Whether the rules look at time played, which changes while a song plays. */
    fun usesTimePlayed(rules: SmartRules) =
        rules.order == SmartOrder.MostTimePlayed || rules.order == SmartOrder.LeastTimePlayed || rules.rules.any { it.field == SmartField.TimePlayed }

    /** The songs for [rules], in order. [likes]: the liked songs. [now]: milliseconds since 1970. */
    fun select(rules: SmartRules, songs: List<Song>, stats: Map<String, SongStats>, likes: Map<String, Long>, now: Long): List<Song> {
        val used = rules.rules.filter(::isComplete)
        val matches = songs.filter { song ->
            val s = stats[song.uri] ?: SongStats()
            used.isEmpty() || if (rules.matchAll) used.all { matches(it, song, s, song.uri in likes, now) } else used.any { matches(it, song, s, song.uri in likes, now) }
        }
        val ordered = order(matches, rules.order, rules.seed, stats)
        return if (rules.limit != null && rules.limit > 0) ordered.take(rules.limit) else ordered
    }

    fun matches(rule: SmartRule, song: Song, stats: SongStats, liked: Boolean, now: Long): Boolean = when (kindOf(rule.field)) {
        FieldKind.Text -> matchesText(
            rule,
            when (rule.field) {
                SmartField.Title -> song.title
                SmartField.Artist -> song.artist
                SmartField.Album -> song.album
                else -> song.genre
            },
            rule.field == SmartField.Genre,
        )
        FieldKind.FileType -> {
            val same = song.path.substringAfterLast('/').substringAfterLast('.', "").equals(rule.value.trim().trimStart('.'), ignoreCase = true)
            if (rule.operator == SmartOperator.IsNot) !same else same
        }
        FieldKind.YesNo -> if (rule.operator == SmartOperator.IsNot) !liked else liked
        FieldKind.Days -> {
            val time = if (rule.field == SmartField.LastPlayed) stats.lastPlayed else song.added
            val days = number(rule.value) ?: 0.0
            val within = time > 0 && now - time <= (days * 86_400_000L).toLong()
            if (rule.operator == SmartOperator.NotInTheLast) !within else within
        }
        FieldKind.Length -> {
            val seconds = if (rule.field == SmartField.TimePlayed) stats.listenedMs / 1000.0 else song.durationMs / 1000.0
            compares(rule.operator, seconds, (length(rule.value) ?: 0L).toDouble(), (length(rule.value2) ?: 0L).toDouble())
        }
        else -> {
            val actual = when (rule.field) {
                SmartField.Year -> song.year.toDouble()
                SmartField.Rating -> song.rating.toDouble()
                else -> stats.plays.toDouble()
            }
            compares(rule.operator, actual, number(rule.value) ?: 0.0, number(rule.value2) ?: 0.0)
        }
    }

    /** A number as typed ("5", "4.5", "4,5"). */
    fun number(text: String?): Double? = text.orEmpty().trim().replace(',', '.').toDoubleOrNull()?.takeIf { it.isFinite() }

    /** A length in seconds as typed: "3:30", "3" or "3.5" (minutes), "1:02:00". */
    fun length(text: String?): Long? {
        val value = text.orEmpty().trim()
        if (value.isEmpty()) return null
        if (':' in value) {
            val parts = value.split(':')
            if (parts.size !in 2..3 || parts.any { p -> p.isEmpty() || !p.all { it in '0'..'9' } }) return null
            val n = parts.map { it.toLongOrNull() ?: return null }
            return if (n.size == 2) n[0] * 60 + n[1] else n[0] * 3600 + n[1] * 60 + n[2]
        }
        val minutes = number(value) ?: return null
        return if (minutes >= 0) Math.round(minutes * 60) else null
    }

    // The PC compares text ignoring case, accents and width: the same here by folding both sides.
    internal fun fold(text: String): String =
        Normalizer.normalize(text, Normalizer.Form.NFKD).replace(MARKS, "").lowercase(Locale.ROOT)

    private val MARKS = Regex("\\p{Mn}+")

    private fun matchesText(rule: SmartRule, text: String, severalValues: Boolean): Boolean {
        val value = fold(rule.value.trim())
        val folded = fold(text)
        return when (rule.operator) {
            SmartOperator.Contains -> value in folded
            SmartOperator.DoesNotContain -> value !in folded
            SmartOperator.StartsWith -> folded.trimStart().startsWith(value)
            else -> {
                // A song can have several genres ("Rock; Pop"): "is Rock" when one of them is.
                val same = if (severalValues) text.split(';', ',').map { it.trim() }.filter { it.isNotEmpty() }.any { fold(it) == value }
                else folded.trim() == value
                if (rule.operator == SmartOperator.IsNot) !same else same
            }
        }
    }

    private fun compares(op: SmartOperator, actual: Double, value: Double, value2: Double) = when (op) {
        SmartOperator.Is -> Math.abs(actual - value) < 0.5
        SmartOperator.IsNot -> Math.abs(actual - value) >= 0.5
        SmartOperator.AtLeast -> actual >= value - 1e-9
        SmartOperator.AtMost -> actual <= value + 1e-9
        SmartOperator.Between -> actual >= minOf(value, value2) - 1e-9 && actual <= maxOf(value, value2) + 1e-9
        else -> false
    }

    private fun order(songs: List<Song>, order: SmartOrder, seed: Int, stats: Map<String, SongStats>): List<Song> {
        val names = Collator.getInstance().apply { strength = Collator.SECONDARY } // case ignored, as the PC's
        fun s(song: Song) = stats[song.uri] ?: SongStats()
        // Artist, album, disc, track: the Songs page's order; it also breaks the other orders' ties.
        val byArtist = Comparator<Song> { a, b -> names.compare(a.artist, b.artist) }
            .then { a, b -> names.compare(a.album, b.album) }
            .thenBy { it.disc }.thenBy { it.track }
            .then { a, b -> names.compare(a.title, b.title) }
        val comparator: Comparator<Song> = when (order) {
            SmartOrder.Title -> Comparator<Song> { a, b -> names.compare(a.title, b.title) }.then { a, b -> names.compare(a.artist, b.artist) }
            SmartOrder.Album -> Comparator<Song> { a, b -> names.compare(a.album, b.album) }.thenBy { it.disc }.thenBy { it.track }
                .then { a, b -> names.compare(a.title, b.title) }
            SmartOrder.MostPlayed -> compareByDescending<Song> { s(it).plays }.thenByDescending { s(it).lastPlayed }.then(byArtist)
            SmartOrder.LeastPlayed -> compareBy<Song> { s(it).plays }.thenBy { s(it).lastPlayed }.then(byArtist)
            SmartOrder.LastPlayed -> compareByDescending<Song> { s(it).lastPlayed }.then(byArtist)
            SmartOrder.MostTimePlayed -> compareByDescending<Song> { s(it).listenedMs }.thenByDescending { s(it).plays }.then(byArtist)
            SmartOrder.LeastTimePlayed -> compareBy<Song> { s(it).listenedMs }.thenBy { s(it).plays }.then(byArtist)
            SmartOrder.RecentlyAdded -> compareByDescending<Song> { it.added }.then(byArtist)
            SmartOrder.HighestRated -> compareByDescending<Song> { it.rating }.thenByDescending { s(it).plays }.then(byArtist)
            SmartOrder.Newest -> compareBy<Song> { it.year <= 0 }.thenByDescending { it.year }.then(byArtist)
            SmartOrder.Oldest -> compareBy<Song> { it.year <= 0 }.thenBy { it.year }.then(byArtist)
            SmartOrder.Longest -> compareByDescending<Song> { it.durationMs }.then(byArtist)
            SmartOrder.Shortest -> compareBy<Song> { it.durationMs }.then(byArtist)
            // The same order every time for the same seed: a song keeps its place as songs come and go.
            SmartOrder.Random -> compareBy<Song> { stableHash(seed, it.path) }.thenBy { it.path.lowercase(Locale.ROOT) }
            SmartOrder.Artist -> byArtist
        }
        return songs.sortedWith(comparator)
    }

    // FNV-1a over the seed and the lower-case path, as on the PC (so the same seed gives the same order there).
    internal fun stableHash(seed: Int, path: String): Long {
        var hash = (2166136261L xor (seed.toLong() and 0xFFFFFFFFL)) and 0xFFFFFFFFL
        hash = (hash * 16777619L) and 0xFFFFFFFFL
        for (c in DotNetText.lowerInvariant(path)) {
            hash = hash xor c.code.toLong()
            hash = (hash * 16777619L) and 0xFFFFFFFFL
        }
        return hash
    }
}
