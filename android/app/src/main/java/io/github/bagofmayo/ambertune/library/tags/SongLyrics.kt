package io.github.bagofmayo.ambertune.library.tags

import java.util.Locale

/** One line of lyrics, with the moment (ms) it's sung when the lyrics are time-stamped. */
data class LyricLine(val timeMs: Long?, val text: String)

/**
 * A song's lyrics, as the desktop app's SongLyrics: plain text, or time-stamped lines that follow the song, written
 * the LRC way ("[01:23.45]And then…"; a line may have several times). "[offset:+250]" moves them all (milliseconds,
 * + = earlier); other "[ar: …]" header lines and word times ("<01:23.45>") are left out.
 */
class SongLyrics private constructor(
    /** The lyrics as stored (line breaks as "\n"). */
    val text: String,
    /** The lines to show; for time-stamped lyrics in time order, without the times. */
    val lines: List<LyricLine>,
    /** Where the lyrics come from when it's a .lrc file next to the song (its name), else null. */
    val lrcFile: String?,
) {
    private val timed = lines.indices.filter { lines[it].timeMs != null }.toIntArray()

    /** The lines carry times, so the lyrics can follow the song. */
    val isSynced: Boolean get() = timed.isNotEmpty()

    /** The line being sung at [positionMs]: the last one whose time has come; -1 before the first (or without times). */
    fun lineAt(positionMs: Long): Int {
        var low = 0
        var high = timed.size - 1
        var found = -1
        while (low <= high) {
            val middle = (low + high) / 2
            if (lines[timed[middle]].timeMs!! <= positionMs) {
                found = middle
                low = middle + 1
            } else {
                high = middle - 1
            }
        }
        return if (found < 0) -1 else timed[found]
    }

    companion object {
        private val leadingTime = Regex("""^\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?]""")
        private val wordTime = Regex("""<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>""")
        private val header = Regex("""^\[(ar|ti|al|au|by|re|ve|length|offset|la|lang|tool|id|#)\s*:([^\]]*)]$""", RegexOption.IGNORE_CASE)

        /** The lyrics in [text], or null when there are none. */
        fun parse(text: String?, lrcFile: String? = null): SongLyrics? {
            val normalized = normalize(text) ?: return null
            val lines = if (hasTimestamps(normalized)) parseSynced(normalized) else normalized.split('\n').map { LyricLine(null, it.trim()) }
            return if (lines.isEmpty()) null else SongLyrics(normalized, lines, lrcFile)
        }

        /** "\n" line breaks, no blank lines around it, no spaces at line ends; null when empty. */
        fun normalize(text: String?): String? {
            if (text.isNullOrBlank()) return null
            val lines = text.replace("\u0000", "").replace("\r\n", "\n").replace('\r', '\n').split('\n')
                .map { it.trimEnd() }
                .dropWhile { it.isEmpty() }
                .dropLastWhile { it.isEmpty() }
            return if (lines.isEmpty()) null else lines.joinToString("\n")
        }

        /** At least one line starts with a time, like "[01:23.45]". */
        fun hasTimestamps(text: String): Boolean = text.split('\n').any { leadingTime.containsMatchIn(it.trimStart()) && leadingTime.find(it.trimStart())!!.range.first == 0 }

        /** "[01:23.45]" for a time. */
        fun formatTime(ms: Long): String {
            val total = ms.coerceAtLeast(0)
            return String.format(Locale.ROOT, "[%02d:%02d.%02d]", total / 60000, total % 60000 / 1000, total % 1000 / 10)
        }

        private fun parseSynced(text: String): List<LyricLine> {
            var offset = 0L
            data class Entry(val key: Long, val order: Int, val line: LyricLine)
            val entries = ArrayList<Entry>()
            var last = 0L
            var order = 0
            for (raw in text.split('\n')) {
                var line = raw.trim()
                val head = header.matchEntire(line)
                if (head != null) {
                    if (head.groupValues[1].equals("offset", ignoreCase = true)) {
                        head.groupValues[2].trim().removePrefix("+").toIntOrNull()?.let { offset = it.toLong() }
                    }
                    continue
                }
                val times = ArrayList<Long>()
                while (true) {
                    val match = leadingTime.find(line) ?: break
                    if (match.range.first != 0) break
                    times += timeOf(match)
                    line = line.substring(match.value.length).trimStart()
                }
                line = wordTime.replace(line, "").trim()
                if (times.isEmpty()) {
                    // A line without a time stays where it was, after the line before it.
                    if (line.isNotEmpty()) entries += Entry(last, order++, LyricLine(null, line))
                    continue
                }
                for (time in times) entries += Entry(time, order++, LyricLine((time - offset).coerceAtLeast(0), line))
                last = times.max()
            }
            return entries.sortedWith(compareBy<Entry> { it.key }.thenBy { if (it.line.timeMs == null) 1 else 0 }.thenBy { it.order }).map { it.line }
        }

        private fun timeOf(match: MatchResult): Long {
            val minutes = match.groupValues[1].toLong()
            val seconds = match.groupValues[2].toLong()
            val fraction = match.groupValues[3]
            val ms = when (fraction.length) {
                0 -> 0
                1 -> fraction.toLong() * 100
                2 -> fraction.toLong() * 10
                else -> fraction.substring(0, 3).toLong()
            }
            return minutes * 60_000 + seconds * 1000 + ms
        }
    }
}
