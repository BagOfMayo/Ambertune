package io.github.bagofmayo.ambertune.library

/**
 * Text rules that must give exactly what the PC app's .NET gives, for keys both apps use (album and artist keys):
 * Kotlin's own trim() and lowercase() differ on some letters and spaces. Checked against the PC's results in
 * DesktopKeysTest.
 */
internal object DotNetText {
    /** .NET's char.IsWhiteSpace: space separators, line and paragraph separators, tab to carriage return, and U+0085. */
    fun isWhiteSpace(c: Char): Boolean = when (Character.getType(c).toByte()) {
        Character.SPACE_SEPARATOR, Character.LINE_SEPARATOR, Character.PARAGRAPH_SEPARATOR -> true
        else -> c in '\u0009'..'\u000D' || c == '\u0085'
    }

    /** .NET's string.Trim(). */
    fun trim(text: String): String = text.trim(::isWhiteSpace)

    /** .NET's string.IsNullOrWhiteSpace. */
    fun isBlank(text: String): Boolean = text.all(::isWhiteSpace)

    /**
     * .NET's ToLowerInvariant: each letter's own lower case (Kotlin's lowercase() looks at the letters around it,
     * making a Greek word's last "Σ" a "ς"), and "İ" stays as it is.
     */
    fun lowerInvariant(text: String): String {
        val out = StringBuilder(text.length)
        var i = 0
        while (i < text.length) {
            val codePoint = text.codePointAt(i)
            out.appendCodePoint(if (codePoint == 0x130) codePoint else Character.toLowerCase(codePoint))
            i += Character.charCount(codePoint)
        }
        return out.toString()
    }

    /** Equal for names .NET's StringComparer.OrdinalIgnoreCase finds equal: each letter's own upper case ("ı" stays). */
    fun ignoreCaseKey(text: String): String {
        val out = StringBuilder(text.length)
        var i = 0
        while (i < text.length) {
            val codePoint = text.codePointAt(i)
            out.appendCodePoint(if (codePoint == 0x131) codePoint else Character.toUpperCase(codePoint))
            i += Character.charCount(codePoint)
        }
        return out.toString()
    }

    /** A regex piece for .NET's \s. */
    const val SPACE = """[\t\n\u000B\f\r\u0085\p{Z}]"""

    /** A regex piece for .NET's \b before a letter: no letter, digit, mark or joining punctuation just before. */
    const val WORD_START = """(?<![\p{L}\p{Mn}\p{Nd}\p{Pc}])"""
}
