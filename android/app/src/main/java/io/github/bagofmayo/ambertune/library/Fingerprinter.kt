package io.github.bagofmayo.ambertune.library

import android.content.ContentResolver
import android.net.Uri
import android.os.Process
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.withContext
import java.io.FileInputStream
import java.io.IOException
import java.nio.channels.FileChannel
import java.util.concurrent.Executors
import kotlin.coroutines.coroutineContext

/**
 * Works out each song's sound fingerprint ([AudioHash]) once and stores it in the library database, as the PC does:
 * on one thread at the lowest priority, a short pause between files, so playing and scrolling never wait for it. A
 * song whose file changes gets a new one; tag edits leave it as it is. Files are only read.
 */
class Fingerprinter(
    private val database: LibraryDatabase,
    /** Opens a song file for reading, or null when it can't be opened now. */
    private val open: (uri: String) -> OpenedFile?,
    private val dispatcher: CoroutineDispatcher = backgroundDispatcher,
    private val pauseMs: Long = 20,
) {
    /** An opened song file: its size, and the channel to read it through (closed by [close]). */
    class OpenedFile(val size: Long, val channel: FileChannel, private val onClose: () -> Unit) : AutoCloseable {
        override fun close() = onClose()
    }

    /** (songs with a fingerprint, all songs), for Settings. */
    private val _progress = MutableStateFlow(0 to 0)
    val progress: StateFlow<Pair<Int, Int>> = _progress.asStateFlow()

    // Songs that couldn't be read, with the file state then: tried again once that changes (or the app restarts).
    private val failed = HashMap<String, Pair<Long, Long>>()

    /** Fingerprints every song that has none yet (one pass), [pauseMs] apart. Returns how many were stored. */
    suspend fun run(pauseMs: Long = this.pauseMs): Int = withContext(dispatcher) {
        var stored = 0
        _progress.value = database.audioHashProgress()
        for (work in database.songsWithoutAudioHash()) {
            coroutineContext.ensureActive()
            if (failed[work.uri] == (work.size to work.modified)) continue
            val hash = hash(work)
            if (hash == null) {
                failed[work.uri] = work.size to work.modified
                continue
            }
            failed.remove(work.uri)
            if (database.setAudioHash(work, hash)) {
                stored++
                _progress.value = _progress.value.let { (done, all) -> (done + 1).coerceAtMost(all) to all }
            }
            if (pauseMs > 0) delay(pauseMs)
        }
        _progress.value = database.audioHashProgress()
        stored
    }

    // The fingerprint, or null when the file can't be read now or isn't the one the library knows (a scan reads it
    // again first; then it's fingerprinted).
    private suspend fun hash(work: LibraryDatabase.FingerprintWork): String? {
        val context = coroutineContext
        return try {
            open(work.uri)?.use { file ->
                if (file.size != work.size) return null
                val hash = AudioHash.compute(file.channel) { context.isActive }
                if (file.channel.size() == work.size) hash else null
            }
        } catch (_: IOException) {
            null
        } catch (_: SecurityException) {
            null
        } catch (_: IllegalArgumentException) {
            null
        }
    }

    companion object {
        /** One thread at background priority (low CPU and disk priority on Android). */
        val backgroundDispatcher: CoroutineDispatcher by lazy {
            Executors.newSingleThreadExecutor { task ->
                Thread({
                    Process.setThreadPriority(Process.THREAD_PRIORITY_BACKGROUND + Process.THREAD_PRIORITY_LESS_FAVORABLE)
                    task.run()
                }, "Sound fingerprints").apply { isDaemon = true }
            }.asCoroutineDispatcher()
        }

        /** Opens a song file through Android's content addresses (the music folder's files). */
        fun contentOpener(resolver: ContentResolver): (String) -> OpenedFile? = { uri ->
            resolver.openFileDescriptor(Uri.parse(uri), "r")?.let { descriptor ->
                val stream = FileInputStream(descriptor.fileDescriptor)
                OpenedFile(descriptor.statSize, stream.channel) {
                    stream.close()
                    descriptor.close()
                }
            }
        }
    }
}
