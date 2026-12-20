package io.github.bagofmayo.ambertune

import android.content.Context
import android.os.Build
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * Ambertune's log, as on the PC: what goes wrong (warnings, errors, and a crash's cause) is written to a file in the
 * app's own folder, for "Report a problem". It never leaves the phone unless the user copies or shares it.
 */
object AppLog {
    private const val MAX_BYTES = 512 * 1024
    private var file: File? = null
    private val time = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.ROOT)

    /** The log file (null before [init]). */
    val logFile: File? get() = file

    /** Opens the log (once per process); a crash is written to it before Android ends the app. */
    @Synchronized
    fun init(context: Context) {
        if (file != null) return
        val folder = File(context.applicationContext.filesDir, "logs").apply { mkdirs() }
        file = File(folder, "ambertune.log")
        val previous = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { thread, e ->
            runCatching { write("ERROR", "Ambertune stopped (${thread.name})", e) }
            previous?.uncaughtException(thread, e)
        }
    }

    fun info(message: String) = write("INFO", message, null)

    fun warn(message: String, e: Throwable? = null) = write("WARN", message, e)

    fun error(message: String, e: Throwable? = null) = write("ERROR", message, e)

    @Synchronized
    private fun write(level: String, message: String, e: Throwable?) {
        android.util.Log.println(if (level == "ERROR") android.util.Log.ERROR else if (level == "WARN") android.util.Log.WARN else android.util.Log.INFO, "Ambertune", message + (e?.let { ": $it" } ?: ""))
        val log = file ?: return
        runCatching {
            if (log.length() > MAX_BYTES) log.renameTo(File(log.parentFile, "ambertune.old.log").also { it.delete() })
            val text = buildString {
                append(time.format(Date())).append(' ').append(level).append(' ').append(message)
                if (e != null) {
                    append(": ").append(e.javaClass.simpleName).append(": ").append(e.message.orEmpty())
                    if (level == "ERROR") e.stackTrace.take(12).forEach { append("\n    at ").append(it) }
                }
                append('\n')
            }
            log.appendText(text)
        }
    }

    /** The latest warnings and errors (newest last), each one line. */
    fun latestProblems(count: Int): List<String> {
        val log = file ?: return emptyList()
        val lines = runCatching { log.readLines() }.getOrDefault(emptyList())
        return lines.filter { it.length > 20 && (it.substring(20).startsWith("WARN ") || it.substring(20).startsWith("ERROR ")) }.takeLast(count)
    }

    /**
     * The details to paste into a problem report, as on the PC: versions, the phone, and the latest warnings and
     * errors from the log.
     */
    fun details(context: Context, recent: Int = 20): String {
        val version = runCatching { context.packageManager.getPackageInfo(context.packageName, 0).versionName }.getOrNull() ?: "unknown"
        return buildString {
            appendLine("Ambertune problem details")
            appendLine("Ambertune for Android: $version")
            appendLine("Android: ${Build.VERSION.RELEASE} (API ${Build.VERSION.SDK_INT})")
            appendLine("Phone: ${Build.MANUFACTURER} ${Build.MODEL}")
            appendLine("Language: ${Locale.getDefault().toLanguageTag()}")
            appendLine("Copied: ${SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.ROOT).format(Date())}")
            appendLine()
            val problems = latestProblems(recent)
            if (problems.isEmpty()) {
                appendLine("No warnings or errors in the log.")
            } else {
                appendLine("Latest warnings and errors (${problems.size}):")
                problems.forEach { appendLine(it) }
            }
        }
    }
}
