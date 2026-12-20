package io.github.bagofmayo.ambertune.library

import java.util.Locale

/** Which song info a capitalisation fix changes. */
enum class CaseField { Artist, AlbumArtist, Album, Title }

/** Why a text is offered for fixing. */
enum class CaseReason {
    /** ALL IN CAPITALS. */
    AllCaps,

    /** all in small letters. */
    AllLower,

    /** The same name written with different capitals in different songs ("Daft punk" and "Daft Punk"). */
    SpelledTwoWays,

    /** Spaces doubled, or at the start or end. */
    Spaces,
}

/** One fix: a text as some songs have it, and what it becomes. */
data class CaseFix(val field: CaseField, val from: String, val to: String, val songs: List<Song>, val reason: CaseReason)

/**
 * Finds song info written ALL IN CAPITALS, all in small letters or with doubled spaces, and names written with
 * different capitals in different songs, and proposes "Title Case", as the PC's Capitalization: small words such as
 * "of" and "the" stay small inside a text; Roman numerals and a few abbreviations such as DJ stay in capitals.
 * Mixed-case text is left as the artist wrote it.
 */
object Capitalization {
    private val smallWords = setOf(
        "a", "an", "the", "and", "but", "or", "nor", "for", "of", "at", "by", "to", "in", "on", "with", "from", "as",
        "vs", "vs.", "feat", "feat.", "ft", "ft.", "de", "la", "le", "du", "van", "von", "der",
    )
    private val keptUpper = setOf(
        "ii", "iii", "iv", "vi", "vii", "viii", "ix", "xi", "xii", "xiii", "xiv", "xv", "xx",
        "dj", "mc", "uk", "usa", "tv", "ep", "lp", "cd", "dvd", "nyc", "ok", "rnb", "r&b", "edm", "ufo", "bbc",
    )

    private fun words(text: String) = text.split(Regex("\\s+")).filter { it.isNotEmpty() }
    private fun lower(text: String) = DotNetText.lowerInvariant(text)
    private fun upper(text: String) = text.uppercase(Locale.ROOT)

    /** "THE SOUND OF SILENCE" → "The Sound of Silence", "hip-hop (live)" → "Hip-Hop (Live)"; single spaces. */
    fun toTitleCase(text: String): String {
        val words = words(text)
        val result = StringBuilder()
        for (i in words.indices) {
            val word = words[i]
            val first = i == 0 || endsAPart(words[i - 1]) || startsAPart(word)
            val last = i == words.size - 1 || startsAPart(words[i + 1]) && !first
            if (result.isNotEmpty()) result.append(' ')
            result.append(word(word, first, last))
        }
        return result.toString()
    }

    /** A single-spaced copy of the text (no spaces at the start or end). */
    fun spaced(text: String): String = words(text).joinToString(" ")

    /**
     * What the text should become, or null when it's fine. [isName]: an artist, whose name in capitals may be meant
     * (ABBA, MGMT): a one-word name of up to 4 letters in capitals is left alone.
     */
    fun suggest(text: String?, isName: Boolean): Pair<String, CaseReason>? {
        if (text.isNullOrBlank()) return null
        val letters = text.filter { Character.isLetter(it) && it.uppercaseChar() != it.lowercaseChar() }
        val spaced = spaced(text)
        if (letters.length >= 2) {
            val oneWord = ' ' !in spaced
            val allUpper = letters.all(Character::isUpperCase)
            val allLower = letters.all(Character::isLowerCase)
            val shortWord = oneWord && letters.length <= (if (isName) 4 else 3)
            if ((allUpper && !shortWord) || allLower) {
                val fixed = toTitleCase(text)
                if (fixed != text) return fixed to if (allUpper) CaseReason.AllCaps else CaseReason.AllLower
            }
        }
        return if (spaced != text) spaced to CaseReason.Spaces else null
    }

    /** The fixes for these songs: per field, each text that needs one, with the songs that have it. */
    fun find(songs: List<Song>): List<CaseFix> {
        val fixes = ArrayList<CaseFix>()
        for (field in CaseField.entries) {
            val byText = LinkedHashMap<String, MutableList<Song>>()
            for (song in songs) valueOf(song, field)?.let { byText.getOrPut(it) { ArrayList() } += song }
            val isName = field != CaseField.Title
            // Names: the same name with other capitals (or spaces) is one name; titles of different songs may differ.
            val families = if (field == CaseField.Title) byText.keys.map { listOf(it) }
            else byText.keys.groupBy { lower(spaced(it)) }.values.toList()
            for (family in families) {
                if (family.size > 1) {
                    // The spelling most songs use among the well-written ones, else the most used one, fixed.
                    val ranked = family.sortedWith(compareByDescending<String> { byText.getValue(it).size }.thenBy { it })
                    val good = ranked.firstOrNull { suggest(it, isName) == null }
                    val target = good ?: suggest(ranked[0], isName)?.first ?: ranked[0]
                    for (spelling in family.filter { it != target }) {
                        val reason = when {
                            spaced(spelling) == target -> CaseReason.Spaces
                            good != null -> CaseReason.SpelledTwoWays
                            else -> suggest(spelling, isName)?.second ?: CaseReason.SpelledTwoWays
                        }
                        fixes += CaseFix(field, spelling, target, byText.getValue(spelling), reason)
                    }
                } else {
                    suggest(family[0], isName)?.let { (to, reason) -> fixes += CaseFix(field, family[0], to, byText.getValue(family[0]), reason) }
                }
            }
        }
        return fixes
    }

    /** The song's text for the field; null when it has none (or only the "Unknown Artist" placeholder). */
    fun valueOf(song: Song, field: CaseField): String? {
        val text = when (field) {
            CaseField.Artist -> song.artist.takeUnless { it == Song.UNKNOWN_ARTIST }
            CaseField.AlbumArtist -> song.albumArtist
            CaseField.Album -> song.album.takeUnless { it == Song.UNKNOWN_ALBUM }
            CaseField.Title -> song.title
        }
        return text?.takeUnless { it.isBlank() }
    }

    private fun endsAPart(word: String) = word == "-" || word == "–" || word == "—" || word == "/" || word.endsWith(':') || word.endsWith('(') || word.endsWith('[')
    private fun startsAPart(word: String) = word.startsWith('(') || word.startsWith('[') || word == "-" || word == "–" || word == "—"

    private fun word(word: String, first: Boolean, last: Boolean): String {
        if (word.any(Char::isDigit)) return word // 2Pac, MP3, 4EVER: left as they are
        val core = word.trim('(', ')', '[', ']', '"', '\'', ',', '.', '!', '?', ':', ';')
        if (lower(core) in keptUpper) return upper(word)
        val lowered = lower(word)
        if (!first && !last && lower(core.ifEmpty { word }) in smallWords && !word.startsWith('(')) return lowered
        // A capital at the start of each part: "hip-hop" → "Hip-Hop"; not after an apostrophe ("Don't").
        val chars = lowered.toCharArray()
        var startOfPart = true
        for (i in chars.indices) {
            if (Character.isLetter(chars[i])) {
                if (startOfPart) chars[i] = chars[i].uppercaseChar()
                startOfPart = false
            } else if (chars[i] in "-/([\".") {
                startOfPart = true
            }
        }
        return String(chars)
    }
}
