package io.github.bagofmayo.ambertune

/**
 * The open-source works Ambertune uses and their licences, read from notices/THIRD-PARTY-NOTICES.txt (shared with the
 * PC app; packed into the app's assets): each work after a line of dashes, its name, then "Used in:", "Copyright:",
 * "Licence:", "Website:" and maybe "Note:" lines; the licence texts after "LICENCE TEXTS", each after "=== " and its
 * name. The same reader as the PC's (Ambertune.Core.ThirdPartyNotices).
 */
object ThirdPartyNotices {
    const val ASSET = "THIRD-PARTY-NOTICES.txt"
    const val ANDROID = "Ambertune for Android"

    data class Work(val name: String, val usedIn: String, val copyright: String, val licence: String, val website: String, val note: String?)

    class Notices(val works: List<Work>, val licences: Map<String, String>) {
        /** The works the phone app uses. */
        val forAndroid: List<Work> get() = works.filter { ANDROID in it.usedIn }

        /** A work's licence as shown under it: its copyright line, then the licence text. */
        fun licenceFor(work: Work): String = work.copyright + "\n\n" + (licences[work.licence] ?: work.licence)
    }

    /**
     * The same words with each paragraph's lines joined, for a narrow screen: the texts are wrapped at 80 characters
     * (and their headings centred with spaces), which breaks up oddly when the screen wraps them again.
     */
    fun reflow(text: String): String =
        text.split(Regex("\\n\\s*\\n")).joinToString("\n\n") { paragraph ->
            paragraph.lines().map { it.trim() }.filter { it.isNotEmpty() }.joinToString(" ")
        }

    fun parse(text: String): Notices {
        val lines = text.replace("\r\n", "\n").split('\n')
        val works = ArrayList<Work>()
        var i = 0
        while (i < lines.size && lines[i].trim() != "LICENCE TEXTS") {
            if (lines[i].startsWith("-----") && i + 1 < lines.size) {
                val name = lines[++i].trim()
                val fields = HashMap<String, String>()
                while (++i < lines.size && lines[i].isNotEmpty() && !lines[i].startsWith("-----")) {
                    val colon = lines[i].indexOf(": ")
                    if (colon > 0) fields[lines[i].substring(0, colon)] = lines[i].substring(colon + 2).trim()
                }
                works += Work(name, fields["Used in"].orEmpty(), fields["Copyright"].orEmpty(), fields["Licence"].orEmpty(), fields["Website"].orEmpty(), fields["Note"])
                continue
            }
            i++
        }
        val licences = LinkedHashMap<String, String>()
        var current: String? = null
        val body = ArrayList<String>()
        fun finish() {
            current?.let { licences[it] = body.joinToString("\n").trim('\n', ' ') }
        }
        while (i < lines.size) {
            if (lines[i].startsWith("=== ")) {
                finish()
                current = lines[i].substring(4).trim()
                body.clear()
            } else if (current != null) {
                body += lines[i]
            }
            i++
        }
        finish()
        return Notices(works, licences)
    }
}
