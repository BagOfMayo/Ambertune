package io.github.bagofmayo.ambertune

import java.net.URLDecoder
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ReportLinksTest {
    private val header = "Ambertune problem details\nAmbertune for Android: 1.0\nAndroid: 16 (API 36)\n\n"

    private fun body(url: String) = URLDecoder.decode(url.substringAfter("&body="), "UTF-8")

    @Test
    fun theDetailsGoIntoANewIssueOnTheRepository() {
        val url = ReportLinks.newProblem(header + "Latest warnings and errors (1):\n2026-12-17 10:00:00.000 [WARN] Could not read a cover")
        assertTrue(url, url.startsWith("https://github.com/BagOfMayo/Ambertune/issues/new?title=Problem%3A%20&body="))
        assertFalse("no + for spaces", url.contains('+'))
        val body = body(url)
        assertTrue(body.contains("**What happened?**"))
        assertTrue(body.contains("Android: 16 (API 36)"))
        assertTrue(body.contains("[WARN] Could not read a cover"))
        assertFalse(body.contains("left out"))
    }

    @Test
    fun aLongLogLosesItsOldestWarningsFirst() {
        val problems = (1..200).joinToString("\n") { "2026-12-17 10:00:00.000 [ERROR] Problem number ${"%03d".format(it)} with a long description of what went wrong" }
        val url = ReportLinks.newProblem(header + "Latest warnings and errors (200):\n" + problems)
        assertTrue(url.length <= ReportLinks.MOST_LENGTH)
        val body = body(url)
        assertTrue(body.contains("Android: 16")) // the versions always stay
        assertTrue(body.contains("Problem number 200")) // the newest stays
        assertFalse(body.contains("Problem number 001"))
        assertTrue(body.contains("(older warnings and errors left out)"))
    }

    @Test
    fun feedbackGoesToTheDiscussions() = assertEquals("https://github.com/BagOfMayo/Ambertune/discussions", ReportLinks.FEEDBACK)
}
