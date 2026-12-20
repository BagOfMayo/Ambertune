package io.github.bagofmayo.ambertune.library

import android.content.Context
import android.net.Uri
import android.os.ParcelFileDescriptor
import java.io.Closeable
import java.io.File
import java.io.FileNotFoundException

/**
 * A library file the user picked, open for reading. A zip is read from its end, so the file is read where it is
 * when Android hands it over as a real file (on the phone's storage, a memory card, Downloads); otherwise (a cloud
 * drive, say) it's copied into the app's cache first, and that copy is deleted when it's closed.
 */
class OpenedPackage private constructor(
    val reader: LibraryPackageReader,
    private val descriptor: ParcelFileDescriptor?,
    private val copy: File?,
) : Closeable {
    override fun close() {
        runCatching { reader.close() }
        runCatching { descriptor?.close() }
        copy?.delete()
    }

    companion object {
        /** Opens [uri]. Throws [BackupException] when it isn't a library file the app can use. */
        fun open(context: Context, uri: Uri): OpenedPackage {
            val resolver = context.contentResolver
            val descriptor = resolver.openFileDescriptor(uri, "r") ?: throw FileNotFoundException(uri.toString())
            val direct = File("/proc/self/fd/${descriptor.fd}")
            if (descriptor.statSize >= 0) {
                try {
                    return OpenedPackage(LibraryPackageReader(direct), descriptor, null)
                } catch (e: BackupException) {
                    if (e.reason != BackupException.Reason.NotABackup || e.cause == null) {
                        descriptor.close()
                        throw e
                    }
                    // Not readable where it is (a zip error): try a copy.
                } catch (_: java.io.IOException) {
                    // Not readable where it is: try a copy.
                }
            }
            descriptor.close()

            val copy = File(context.cacheDir, "restore${LibraryPackage.EXTENSION}")
            try {
                (resolver.openInputStream(uri) ?: throw FileNotFoundException(uri.toString())).use { input ->
                    copy.outputStream().use { input.copyTo(it, 1 shl 16) }
                }
                return OpenedPackage(LibraryPackageReader(copy), null, copy)
            } catch (e: Exception) {
                copy.delete()
                throw e
            }
        }
    }
}

/** A library file on the phone's own storage (one a PC sent), open for reading. */
class OpenedFile(file: File) : Closeable {
    val reader = LibraryPackageReader(file)

    override fun close() = reader.close()
}
