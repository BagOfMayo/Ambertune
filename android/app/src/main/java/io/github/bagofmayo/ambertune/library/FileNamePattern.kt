package io.github.bagofmayo.ambertune.library

import io.github.bagofmayo.ambertune.library.tags.FileTags
import io.github.bagofmayo.ambertune.library.tags.SongGenres
import java.util.Locale

/**
 * How "Save and rename file" names song files, as on the PC: a pattern like `{artist} - {title}` or
 * `{track}. {title}`, set in Settings. A field a song doesn't have is left out together with the separator before it
 * ("{artist} - {title}" with no artist gives just the title), and brackets around it go too ("{title} ({year})"
 * without a year gives the title). Names are made safe for Windows too, so the files can go to the PC.
 */
object FileNamePattern {
    const val DEFAULT = "{artist} - {title}"

    /** The fields a pattern can use, as written between braces. */
    val FIELDS = listOf("artist", "title", "album", "albumartist", "track", "disc", "year", "genre")

    /** Why a pattern can't be used. */
    sealed interface Problem {
        data object Empty : Problem
        data object CloseWithoutOpen : Problem
        data object OpenWithoutClose : Problem
        data class UnknownField(val field: String) : Problem
        data object NoTitle : Problem
        data class BadCharacters(val characters: String) : Problem
    }

    private const val OPENERS = "([{"
    private const val CLOSERS = ")]}"

    /** The pattern to use: [pattern] when it's valid, otherwise the default. */
    fun orDefault(pattern: String?): String = if (pattern != null && validate(pattern) == null) pattern.trim() else DEFAULT

    /** What's wrong with [pattern], or null when it can be used. */
    fun validate(pattern: String?): Problem? {
        if (pattern.isNullOrBlank()) return Problem.Empty
        val parsed = parse(pattern.trim())
        parsed.problem?.let { return it }
        if ("title" !in parsed.fields) return Problem.NoTitle
        val invalid = parsed.literals.joinToString("").filter { it in "\\/:*?\"<>|" }.toSet()
        return if (invalid.isNotEmpty()) Problem.BadCharacters(invalid.joinToString(" ")) else null
    }

    /** The file name (without extension) for a song's info, or null without a title. */
    fun apply(pattern: String?, tags: FileTags): String? {
        clean(tags.title) ?: return null
        val parsed = parse(orDefault(pattern))
        val literals = parsed.literals
        val fields = parsed.fields
        val values = fields.map { value(it, tags) }
        val name = StringBuilder()
        var first = true
        for (i in fields.indices) {
            // A literal belongs half to the field before it (its closing brackets), half to the one after it.
            val opening = withoutLeadingClosers(literals[i])
            val closing = leadingClosers(literals[i + 1])
            val value = values[i] ?: continue
            if (first) {
                name.append(if (i == 0) opening else withoutTrailingOpeners(literals[0]) + trailingOpeners(opening))
                first = false
            } else {
                name.append(opening)
            }
            name.append(value).append(closing)
        }
        name.append(withoutLeadingClosers(literals.last()))
        return safeName(name.toString())
    }

    private fun value(field: String, tags: FileTags): String? = when (field) {
        "artist" -> clean(tags.artist)
        "title" -> clean(tags.title)
        "album" -> clean(tags.album)
        "albumartist" -> clean(tags.albumArtist) ?: clean(tags.artist)
        "track" -> if (tags.track > 0) String.format(Locale.ROOT, "%02d", tags.track) else null
        "disc" -> if (tags.disc > 0) tags.disc.toString() else null
        "year" -> if (tags.year > 0) tags.year.toString() else null
        "genre" -> clean(SongGenres.first(tags.genre))
        else -> null
    }

    private fun clean(value: String?) = value?.trim()?.takeIf { it.isNotEmpty() }

    private class Parsed(val literals: List<String>, val fields: List<String>, val problem: Problem?)

    // "{artist} - {title}" → literals ["", " - ", ""] and fields ["artist", "title"]: always one more literal than fields.
    private fun parse(pattern: String): Parsed {
        val literals = ArrayList<String>()
        val fields = ArrayList<String>()
        val literal = StringBuilder()
        var i = 0
        while (i < pattern.length) {
            val c = pattern[i]
            if (c == '}') return Parsed(literals, fields, Problem.CloseWithoutOpen)
            if (c != '{') {
                literal.append(c)
                i++
                continue
            }
            val end = pattern.indexOf('}', i + 1)
            if (end < 0) return Parsed(literals, fields, Problem.OpenWithoutClose)
            val field = pattern.substring(i + 1, end).trim().lowercase(Locale.ROOT).replace(" ", "")
            if (field !in FIELDS) return Parsed(literals, fields, Problem.UnknownField(pattern.substring(i + 1, end)))
            literals += literal.toString()
            literal.clear()
            fields += field
            i = end + 1
        }
        literals += literal.toString()
        return Parsed(literals, fields, null)
    }

    private fun leadingClosers(text: String) = text.takeWhile { it in CLOSERS }
    private fun withoutLeadingClosers(text: String) = text.substring(leadingClosers(text).length)
    private fun trailingOpeners(text: String) = text.takeLastWhile { it in OPENERS }
    private fun withoutTrailingOpeners(text: String) = text.substring(0, text.length - trailingOpeners(text).length)

    private const val MAX_NAME_LENGTH = 120
    private val reserved = setOf("CON", "PRN", "AUX", "NUL") + (1..9).flatMap { listOf("COM$it", "LPT$it") }

    /** A file name Windows accepts too (as the PC's SongFiles.SafeName): ":" "/" "\" "|" become "-", '"' becomes "'". */
    fun safeName(name: String, fallback: String = "Song"): String {
        val chars = name.map { c ->
            when {
                c == ':' || c == '/' || c == '\\' || c == '|' -> '-'
                c == '"' -> '\''
                c.isISOControl() || c in "<>*?" -> ' '
                else -> c
            }
        }.joinToString("")
        var cleaned = chars.split(' ').filter { it.isNotEmpty() }.joinToString(" ")
        if (cleaned.length > MAX_NAME_LENGTH) cleaned = cleaned.substring(0, MAX_NAME_LENGTH)
        cleaned = cleaned.trim().trimEnd('.', ' ')
        if (cleaned.isEmpty()) return fallback
        val upper = cleaned.uppercase(Locale.ROOT)
        return if (upper in reserved || upper.substringBefore('.') in reserved) "$cleaned (song)" else cleaned
    }
}
