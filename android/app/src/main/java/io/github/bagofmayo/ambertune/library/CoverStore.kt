package io.github.bagofmayo.ambertune.library

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import java.io.File
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap

/**
 * The covers, as picture files in the app's own storage: a big one for pages and the player, and a small one for
 * lists. The name is made from the picture itself, so the twelve songs of an album share one cover. The song files
 * are never changed.
 */
class CoverStore(private val folder: File) {
    /** Saves a cover picture (the bytes of a JPEG, PNG…) and returns its name, or "" when it isn't a picture. */
    fun save(picture: ByteArray): String {
        val name = nameOf(picture)
        // The songs of an album are read at the same time and carry the same cover: one saves it, the others wait.
        synchronized(locks.computeIfAbsent(name) { Any() }) {
            return if (bigFile(name).exists() && smallFile(name).exists()) name else write(name, picture)
        }
    }

    private val locks = ConcurrentHashMap<String, Any>()

    private fun write(name: String, picture: ByteArray): String {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(picture, 0, picture.size, bounds)
        if (bounds.outWidth <= 0 || bounds.outHeight <= 0) return ""
        val options = BitmapFactory.Options().apply {
            inSampleSize = sampleSize(maxOf(bounds.outWidth, bounds.outHeight), BIG)
        }
        val bitmap = BitmapFactory.decodeByteArray(picture, 0, picture.size, options) ?: return ""
        folder.mkdirs()
        write(scaled(bitmap, BIG), bigFile(name))
        write(scaled(bitmap, SMALL), smallFile(name))
        return name
    }

    fun bigFile(name: String) = File(folder, "$name.jpg")

    fun smallFile(name: String) = File(folder, "$name-small.jpg")

    /** Deletes the covers no song uses any more. */
    fun keepOnly(names: Set<String>) {
        folder.listFiles()?.forEach { file ->
            if (file.name.removeSuffix(".jpg").removeSuffix("-small") !in names) file.delete()
        }
    }

    private fun write(bitmap: Bitmap, file: File) {
        val temp = File(file.path + ".tmp")
        temp.outputStream().use { bitmap.compress(Bitmap.CompressFormat.JPEG, 90, it) }
        if (!temp.renameTo(file)) {
            file.delete()
            temp.renameTo(file)
        }
    }

    private fun scaled(bitmap: Bitmap, size: Int): Bitmap {
        val longest = maxOf(bitmap.width, bitmap.height)
        if (longest <= size) return bitmap
        val scale = size.toFloat() / longest
        return Bitmap.createScaledBitmap(
            bitmap, (bitmap.width * scale).toInt().coerceAtLeast(1), (bitmap.height * scale).toInt().coerceAtLeast(1), true,
        )
    }

    private fun sampleSize(longest: Int, wanted: Int): Int {
        var sample = 1
        while (longest / (sample * 2) >= wanted) sample *= 2
        return sample
    }

    companion object {
        /** The big cover's longest side in pixels: sharp across a phone's width. */
        const val BIG = 720

        /** The list cover's longest side in pixels: a 48 dp square on the sharpest phone screens. */
        const val SMALL = 168

        fun nameOf(picture: ByteArray): String =
            MessageDigest.getInstance("SHA-1").digest(picture).take(12).joinToString("") { "%02x".format(it) }
    }
}
