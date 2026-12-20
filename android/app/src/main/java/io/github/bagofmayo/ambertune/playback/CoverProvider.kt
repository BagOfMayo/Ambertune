package io.github.bagofmayo.ambertune.playback

import android.content.ContentProvider
import android.content.ContentValues
import android.database.Cursor
import android.net.Uri
import android.os.ParcelFileDescriptor
import io.github.bagofmayo.ambertune.library.CoverStore
import java.io.File
import java.io.FileNotFoundException

/**
 * Covers for the car (Android Auto draws them itself, so it reads them from here): content://APP.covers/NAME gives the
 * cover NAME, read-only. Nothing else in the app can be read through it.
 */
class CoverProvider : ContentProvider() {
    override fun onCreate() = true

    override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor {
        if (mode != "r") throw SecurityException("Covers are read-only")
        val name = uri.lastPathSegment?.takeIf { NAME.matches(it) } ?: throw FileNotFoundException(uri.toString())
        val context = context!!
        val file = CoverStore(File(context.filesDir, "covers")).bigFile(name)
        if (!file.isFile) throw FileNotFoundException(uri.toString())
        val side = largestSide(context)
        return ParcelFileDescriptor.open(squareOf(file, File(context.cacheDir, "square-covers/$name-$side.jpg"), side), ParcelFileDescriptor.MODE_READ_ONLY)
    }

    override fun getType(uri: Uri) = "image/jpeg"

    override fun query(uri: Uri, projection: Array<out String>?, selection: String?, selectionArgs: Array<out String>?, sortOrder: String?): Cursor? = null

    override fun insert(uri: Uri, values: ContentValues?): Uri? = null

    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<out String>?) = 0

    override fun update(uri: Uri, values: ContentValues?, selection: String?, selectionArgs: Array<out String>?) = 0

    /**
     * The cover as the phone's lock screen, notification and car get it: a square cut from the middle the way the app
     * shows it, no bigger than [most] pixels. Android shrinks a cover bigger than its own limit for media pictures before
     * the lock screen draws it, and a shrink that lands on a part of a pixel leaves a thin brighter line along the
     * edges; a square that already fits isn't touched. Made once per cover and size and kept in the cache; the cover
     * itself when it can't be made.
     */
    private fun squareOf(big: File, square: File, most: Int): File {
        if (square.isFile) return square
        return runCatching {
            val bitmap = android.graphics.BitmapFactory.decodeFile(big.path) ?: return big
            val side = minOf(bitmap.width, bitmap.height)
            val cut = android.graphics.Bitmap.createBitmap(bitmap, (bitmap.width - side) / 2, (bitmap.height - side) / 2, side, side)
            val target = minOf(side, most)
            val sized = if (side == target) cut else android.graphics.Bitmap.createScaledBitmap(cut, target, target, true)
            square.parentFile?.mkdirs()
            val temp = File(square.path + "." + Thread.currentThread().id + ".tmp")
            temp.outputStream().use { sized.compress(android.graphics.Bitmap.CompressFormat.JPEG, 92, it) }
            if (!temp.renameTo(square)) temp.delete()
            if (square.isFile) square else big
        }.getOrDefault(big)
    }

    companion object {
        /** No cover is made bigger than this, whatever the phone allows. */
        private const val SQUARE = 1024

        /**
         * The biggest media picture this phone keeps as it is (its config_mediaMetadataBitmapMaxSize, 320 dp on most
         * phones): anything bigger is shrunk by Android itself.
         */
        fun largestSide(context: android.content.Context): Int {
            val res = android.content.res.Resources.getSystem()
            val id = res.getIdentifier("config_mediaMetadataBitmapMaxSize", "dimen", "android")
            val limit = if (id != 0) runCatching { res.getDimensionPixelSize(id) }.getOrDefault(0) else 0
            val fallback = (320 * context.resources.displayMetrics.density).toInt()
            return minOf(SQUARE, if (limit > 0) limit else fallback).coerceAtLeast(64)
        }

        private val NAME = Regex("[A-Za-z0-9_-]{1,80}")

        fun uriOf(packageName: String, cover: String): Uri? =
            cover.takeIf { NAME.matches(it) }?.let { Uri.parse("content://$packageName.covers/$it") }
    }
}
