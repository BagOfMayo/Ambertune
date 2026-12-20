package io.github.bagofmayo.ambertune.library

/**
 * Which files are songs. The same list as the desktop app's, minus the formats Android phones can't play
 * (.wma, .aif, .aiff), plus .ogg and .opus, which Android plays well.
 */
object AudioFormats {
    val extensions: Set<String> = setOf("mp3", "m4a", "aac", "flac", "wav", "ogg", "oga", "opus")

    /** True for a song file. Like the desktop app, macOS's "._" companion files are skipped. */
    fun isSupported(fileName: String): Boolean {
        if (fileName.startsWith("._")) return false
        val dot = fileName.lastIndexOf('.')
        return dot > 0 && fileName.substring(dot + 1).lowercase() in extensions
    }
}
