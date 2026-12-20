package io.github.bagofmayo.ambertune.library

/**
 * Guesses artist and title from a file name when the file has no tags, e.g. "Artist - Title.mp3",
 * "01 - Artist - Title.mp3", "03. Title.mp3". The same rules as the desktop app's FileNameParser.
 */
object FileNameParser {
    private val separators = listOf(" - ", " – ", " — ")
    private val numberWithSeparator = Regex("""^\s*\d{1,2}\s*[.)\-]\s*""")
    private val paddedNumber = Regex("""^\s*0\d\s+""")
    private val multipleSpaces = Regex("""\s{2,}""")

    // " (Official Video)", " [Lyrics]", " (Official Audio)" ... common in downloaded files.
    private val noiseSuffix = Regex(
        """\s*[(\[](official\s*(music\s*)?(video|audio|lyric\s*video|visuali[sz]er)|lyrics?|audio|hq|hd|4k)[)\]]""",
        RegexOption.IGNORE_CASE,
    )

    /** The artist (null when the name has none) and the title, from a file name with or without its folder. */
    fun parse(fileName: String): Pair<String?, String> {
        val base = fileName.substringAfterLast('/').substringAfterLast('\\')
        val original = if (base.lastIndexOf('.') > 0) base.substring(0, base.lastIndexOf('.')) else base
        var name = multipleSpaces.replace(original.replace('_', ' '), " ").trim()
        name = noiseSuffix.replace(name, " ").trim()

        // Strip a leading track number: "01 - ", "1. ", "03) " or a zero-padded "07 ".
        // Only 1-2 digits, so artists like "311" or "50 Cent" survive.
        var stripped = numberWithSeparator.replaceFirst(name, "")
        if (stripped.length == name.length) stripped = paddedNumber.replaceFirst(name, "")
        if (stripped.isNotEmpty()) name = stripped.trim()

        for (separator in separators) {
            val index = name.indexOf(separator)
            if (index <= 0) continue
            val artist = name.substring(0, index).trim()
            val title = name.substring(index + separator.length).trim()
            if (artist.isNotEmpty() && title.isNotEmpty()) return artist to title
        }

        return null to name.ifEmpty { original }
    }
}
