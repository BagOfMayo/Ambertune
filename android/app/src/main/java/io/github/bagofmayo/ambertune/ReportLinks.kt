package io.github.bagofmayo.ambertune

import io.github.bagofmayo.ambertune.library.lookup.MusicBrainzClient
import java.net.URLEncoder

/**
 * Where people tell us about Ambertune (as on the PC): a new problem report (a GitHub issue, with the details filled
 * in for them to look over before they send it) and feedback (the repository's Discussions). Both need a free GitHub
 * account.
 */
object ReportLinks {
    const val REPOSITORY = MusicBrainzClient.CONTACT
    const val FEEDBACK = "$REPOSITORY/discussions"

    /** Longer links are cut by some browsers and refused by GitHub: the oldest warnings go first. */
    const val MOST_LENGTH = 7000
    private const val TITLE = "Problem: "

    /** A new issue, its text asking what happened and holding [details] folded away. */
    fun newProblem(details: String): String {
        val lines = details.replace("\r\n", "\n").trimEnd('\n').split('\n').toMutableList()
        // The warnings and errors come after "Latest warnings and errors (N):"; the lines before say which versions.
        val first = lines.indexOfFirst { it.startsWith("Latest warnings and errors") } + 1
        var cut = false
        while (true) {
            val url = link(lines, cut)
            if (url.length <= MOST_LENGTH || first <= 0 || first >= lines.size) return url
            lines.removeAt(first)
            cut = true
        }
    }

    private fun link(details: List<String>, cut: Boolean): String {
        val body = listOf(
            "**What happened?**", "", "",
            "**What were you doing when it went wrong?**", "", "",
            "**What did you expect to happen?**", "", "",
            "<details><summary>Problem details</summary>", "",
            "```",
            details.joinToString("\n") + if (cut) "\n(older warnings and errors left out)" else "",
            "```",
            "</details>",
        ).joinToString("\n")
        return "$REPOSITORY/issues/new?title=${encode(TITLE)}&body=${encode(body)}"
    }

    private fun encode(text: String) = URLEncoder.encode(text, "UTF-8").replace("+", "%20")
}
