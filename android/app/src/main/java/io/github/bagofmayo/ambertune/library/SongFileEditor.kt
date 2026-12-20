package io.github.bagofmayo.ambertune.library

import android.content.ContentResolver
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.DocumentsContract
import io.github.bagofmayo.ambertune.library.tags.Piece
import io.github.bagofmayo.ambertune.library.tags.SongFiles
import io.github.bagofmayo.ambertune.library.tags.TagChanges
import io.github.bagofmayo.ambertune.library.tags.TagException
import io.github.bagofmayo.ambertune.library.tags.TagSource
import io.github.bagofmayo.ambertune.library.tags.writeTo
import java.io.ByteArrayOutputStream
import java.io.FileInputStream
import java.io.IOException

/**
 * Changes song files in the music folder: their tags, their cover and their name. As on the PC, a change is made in a
 * new copy next to the file ("….ambertune-tmp"), which is read back and then takes the file's place, so a change
 * that's cut short never leaves a damaged song.
 */
class SongFileEditor(private val resolver: ContentResolver, private val tree: Uri) {
    /** The file after the change: its address (new when it was renamed), place in the folder, size and date. */
    data class Written(val uri: String, val path: String, val size: Long, val modified: Long)

    /** Throws [IOException] (a [TagException] when the file can't hold tags or is damaged). */
    fun change(song: Song, changes: TagChanges?, cover: ByteArray?, newName: String?): Written {
        val uri = Uri.parse(song.uri)
        val name = song.path.substringAfterLast('/')
        val extension = name.substringAfterLast('.', "")
        val parent = parentOf(uri)
        val wanted = newName?.let { uniqueName(parent, "$it.$extension", name) } ?: name
        val folder = song.path.substringBeforeLast('/', "")
        fun pathOf(fileName: String) = if (folder.isEmpty()) fileName else "$folder/$fileName"

        val tagsChange = changes != null && changes.hasFieldChanges || cover != null
        if (!tagsChange) {
            if (wanted == name) return describe(uri, song.path)
            val renamed = DocumentsContract.renameDocument(resolver, uri, wanted) ?: throw IOException("The file couldn't be renamed.")
            return describe(renamed, pathOf(wanted))
        }
        if (!SongFiles.canWrite(name)) throw TagException("This kind of file can't hold tags.")

        // The new file, next to the old one.
        val temp = DocumentsContract.createDocument(resolver, parent, "application/octet-stream", "$name.ambertune-tmp")
            ?: throw IOException("Ambertune couldn't make a file in the song's folder.")
        try {
            val expected = resolver.openFileDescriptor(uri, "r")!!.use { input ->
                FileInputStream(input.fileDescriptor).channel.use { channel ->
                    val source = TagSource(channel)
                    val pieces: List<Piece> = SongFiles.write(source, name, changes, cover)
                    resolver.openOutputStream(temp, "wt")!!.use { out -> pieces.writeTo(source, out) }
                }
            }
            // Read it back before it takes the song's place.
            resolver.openFileDescriptor(temp, "r")!!.use { check ->
                FileInputStream(check.fileDescriptor).channel.use { channel ->
                    if (channel.size() != expected) throw IOException("The new file came out the wrong size.")
                    SongFiles.read(TagSource(channel), name)
                }
            }
        } catch (e: Exception) {
            runCatching { DocumentsContract.deleteDocument(resolver, temp) }
            throw e as? IOException ?: IOException(e.message, e)
        }

        // Swap: the song steps aside, the new file takes its name, then the old one goes.
        val aside = try {
            DocumentsContract.renameDocument(resolver, uri, "$name.ambertune-old")
        } catch (e: Exception) {
            null
        }
        if (aside == null) {
            // A folder that can't rename files: copy the new file over the song instead.
            try {
                resolver.openInputStream(temp)!!.use { input -> resolver.openOutputStream(uri, "wt")!!.use { input.copyTo(it) } }
            } finally {
                runCatching { DocumentsContract.deleteDocument(resolver, temp) }
            }
            if (wanted == name) return describe(uri, song.path)
            val renamed = DocumentsContract.renameDocument(resolver, uri, wanted) ?: uri
            return describe(renamed, pathOf(wanted))
        }
        val placed = try {
            DocumentsContract.renameDocument(resolver, temp, wanted) ?: throw IOException("The new file couldn't take the song's place.")
        } catch (e: Exception) {
            runCatching { DocumentsContract.renameDocument(resolver, aside, name) }
            runCatching { DocumentsContract.deleteDocument(resolver, temp) }
            throw e as? IOException ?: IOException(e.message, e)
        }
        runCatching { DocumentsContract.deleteDocument(resolver, aside) }
        return describe(placed, pathOf(wanted))
    }

    // The folder the song is in.
    private fun parentOf(uri: Uri): Uri {
        val path = try {
            DocumentsContract.findDocumentPath(resolver, uri)?.path
        } catch (_: Exception) {
            null
        }
        val parentId = path?.takeIf { it.size >= 2 }?.let { it[it.size - 2] }
            ?: DocumentsContract.getDocumentId(uri).let { id -> if ('/' in id) id.substringBeforeLast('/') else DocumentsContract.getTreeDocumentId(tree) }
        return DocumentsContract.buildDocumentUriUsingTree(tree, parentId)
    }

    private fun childNames(parent: Uri): Set<String> {
        val children = DocumentsContract.buildChildDocumentsUriUsingTree(tree, DocumentsContract.getDocumentId(parent))
        val names = HashSet<String>()
        resolver.query(children, arrayOf(DocumentsContract.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use { c ->
            while (c.moveToNext()) c.getString(0)?.let { names += it.lowercase() }
        }
        return names
    }

    /** [wanted], or "Name (2).mp3" when another file in the folder has that name already (as on the PC). */
    private fun uniqueName(parent: Uri, wanted: String, current: String): String {
        if (wanted.equals(current, ignoreCase = true)) return wanted
        val taken = childNames(parent) - current.lowercase()
        if (wanted.lowercase() !in taken) return wanted
        val base = wanted.substringBeforeLast('.')
        val extension = wanted.substringAfterLast('.')
        var number = 2
        while ("$base ($number).$extension".lowercase() in taken) number++
        return "$base ($number).$extension"
    }

    private fun describe(uri: Uri, path: String): Written {
        var size = 0L
        var modified = 0L
        resolver.query(uri, arrayOf(DocumentsContract.Document.COLUMN_SIZE, DocumentsContract.Document.COLUMN_LAST_MODIFIED), null, null, null)?.use { c ->
            if (c.moveToFirst()) {
                size = c.getLong(0)
                modified = c.getLong(1)
            }
        }
        return Written(uri.toString(), path, size, modified)
    }

    // ---- Moving files (Tidy up › Organise files, as the PC's FileMoveService) ----

    private class Child(val id: String, val name: String, val folder: Boolean)

    private fun children(folderId: String): List<Child> {
        val uri = DocumentsContract.buildChildDocumentsUriUsingTree(tree, folderId)
        val list = ArrayList<Child>()
        resolver.query(
            uri,
            arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME, DocumentsContract.Document.COLUMN_MIME_TYPE),
            null, null, null,
        )?.use { c ->
            while (c.moveToNext()) {
                val id = c.getString(0) ?: continue
                list += Child(id, c.getString(1).orEmpty(), c.getString(2) == DocumentsContract.Document.MIME_TYPE_DIR)
            }
        }
        return list
    }

    /** The folder [names] deep in the music folder (made when it isn't there; one with other capitals is used as it is). */
    private fun folder(names: List<String>): String {
        var id = DocumentsContract.getTreeDocumentId(tree)
        for (name in names) {
            val existing = children(id).firstOrNull { it.folder && it.name.equals(name, ignoreCase = true) }
            id = existing?.id ?: DocumentsContract.getDocumentId(
                DocumentsContract.createDocument(resolver, DocumentsContract.buildDocumentUriUsingTree(tree, id), DocumentsContract.Document.MIME_TYPE_DIR, name)
                    ?: throw IOException("Ambertune couldn't make the folder “$name”."),
            )
        }
        return id
    }

    /**
     * Puts the file [source] into the music folder at [path] ("Artist/Album/01 Song.mp3"), its folders made when they
     * aren't there ("Name (2).mp3" when another file there has the name). It's written next to its place first, as
     * "….ambertune-tmp", so a copy that's cut short never looks like a song.
     */
    fun place(path: String, source: java.io.File): Written {
        val parts = path.split('/').filter { it.isNotEmpty() }
        require(parts.isNotEmpty())
        val folders = parts.dropLast(1)
        val folderId = folder(folders)
        val parent = DocumentsContract.buildDocumentUriUsingTree(tree, folderId)
        val taken = children(folderId).mapTo(HashSet()) { it.name.lowercase() }
        var name = parts.last()
        if (name.lowercase() in taken) {
            val base = name.substringBeforeLast('.')
            val extension = name.substringAfterLast('.')
            var number = 2
            while ("$base ($number).$extension".lowercase() in taken) number++
            name = "$base ($number).$extension"
        }
        val temp = DocumentsContract.createDocument(resolver, parent, "application/octet-stream", "$name.ambertune-tmp")
            ?: throw IOException("Ambertune couldn't make a file in the music folder.")
        try {
            resolver.openOutputStream(temp, "wt")!!.use { out -> source.inputStream().use { it.copyTo(out, 1 shl 16) } }
            val placed = DocumentsContract.renameDocument(resolver, temp, name) ?: throw IOException("The song couldn't be named.")
            return describe(placed, (folders + name).joinToString("/"))
        } catch (e: Exception) {
            runCatching { DocumentsContract.deleteDocument(resolver, temp) }
            throw e as? IOException ?: IOException(e.message, e)
        }
    }

    /**
     * Moves a song into the folder [folders] deep in the music folder (keeping its name, or "Name (2)" when that's
     * taken there), its .lrc lyrics file along with it. Returns the file as it is now.
     */
    fun move(song: Song, folders: List<String>): Written {
        val uri = Uri.parse(song.uri)
        val name = song.path.substringAfterLast('/')
        val from = parentOf(uri)
        val targetId = folder(folders)
        val target = DocumentsContract.buildDocumentUriUsingTree(tree, targetId)
        val lrc = lrcFileFor(song)
        val taken = children(targetId).mapTo(HashSet()) { it.name.lowercase() }
        var current = uri
        var finalName = name
        if (name.lowercase() in taken) {
            val base = name.substringBeforeLast('.')
            val extension = name.substringAfterLast('.')
            var number = 2
            while ("$base ($number).$extension".lowercase() in taken) number++
            finalName = "$base ($number).$extension"
            current = DocumentsContract.renameDocument(resolver, current, finalName) ?: throw IOException("The file couldn't be renamed.")
        }
        val moved = try {
            DocumentsContract.moveDocument(resolver, current, from, target)
        } catch (e: Exception) {
            null
        } ?: run {
            if (current != uri) runCatching { DocumentsContract.renameDocument(resolver, current, name) }
            throw IOException("The file couldn't be moved.")
        }
        if (lrc != null) {
            val lrcName = finalName.substringBeforeLast('.') + ".lrc"
            if (lrcName.lowercase() !in taken) {
                runCatching {
                    var l = lrc
                    if (finalName != name) l = DocumentsContract.renameDocument(resolver, l, lrcName) ?: l
                    DocumentsContract.moveDocument(resolver, l, from, target)
                }
            }
        }
        return describe(moved, (folders + finalName).joinToString("/"))
    }

    /**
     * After songs left [folderPaths] (paths in the music folder): pictures of a folder with no songs left go to where
     * its songs went ([picturesTo]), then folders left empty are removed, up to the music folder (never it).
     */
    fun tidyFolders(folderPaths: Collection<String>, picturesTo: Map<String, List<String>> = emptyMap()) {
        val rootId = DocumentsContract.getTreeDocumentId(tree)
        for (start in folderPaths.filter { it.isNotEmpty() }.distinct().sortedByDescending { it.length }) {
            var path = start
            while (path.isNotEmpty()) {
                val id = findFolder(rootId, path.split('/')) ?: break
                val inside = children(id)
                val target = picturesTo[start]
                if (path == start && target != null && inside.none { !it.folder && AudioFormats.isSupported(it.name) }) {
                    val targetUri = DocumentsContract.buildDocumentUriUsingTree(tree, folder(target))
                    val here = DocumentsContract.buildDocumentUriUsingTree(tree, id)
                    for (picture in inside.filter { !it.folder && it.name.substringAfterLast('.').lowercase() in PICTURES }) {
                        runCatching { DocumentsContract.moveDocument(resolver, DocumentsContract.buildDocumentUriUsingTree(tree, picture.id), here, targetUri) }
                    }
                }
                val left = children(id)
                if (left.any { it.folder || it.name.lowercase() !in JUNK }) break
                for (junk in left) runCatching { DocumentsContract.deleteDocument(resolver, DocumentsContract.buildDocumentUriUsingTree(tree, junk.id)) }
                runCatching { DocumentsContract.deleteDocument(resolver, DocumentsContract.buildDocumentUriUsingTree(tree, id)) }
                path = path.substringBeforeLast('/', "")
            }
        }
    }

    private fun findFolder(rootId: String, names: List<String>): String? {
        var id = rootId
        for (name in names) id = children(id).firstOrNull { it.folder && it.name.equals(name, ignoreCase = true) }?.id ?: return null
        return id
    }

    /** Deletes a song file for good (Find duplicates, where the phone has no trash). */
    fun delete(song: Song) {
        if (!DocumentsContract.deleteDocument(resolver, Uri.parse(song.uri))) throw IOException("The file couldn't be deleted.")
    }

    private companion object {
        val PICTURES = setOf("jpg", "jpeg", "png", "gif", "bmp", "webp")
        val JUNK = setOf("thumbs.db", "desktop.ini", ".ds_store")
    }

    /** The lyrics file next to a song ("Song.mp3" → "Song.lrc"), as on the PC; null when there's none. */
    fun lrcFileFor(song: Song): Uri? {
        val parent = runCatching { parentOf(Uri.parse(song.uri)) }.getOrNull() ?: return null
        val wanted = song.path.substringAfterLast('/').substringBeforeLast('.') + ".lrc"
        val children = DocumentsContract.buildChildDocumentsUriUsingTree(tree, DocumentsContract.getDocumentId(parent))
        resolver.query(children, arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use { c ->
            while (c.moveToNext()) {
                if (c.getString(1).equals(wanted, ignoreCase = true)) return DocumentsContract.buildDocumentUriUsingTree(tree, c.getString(0))
            }
        }
        return null
    }
}

/**
 * Pictures for song files, as the PC prepares them: a JPG or PNG up to 1600 pixels and 1.5 MB is kept as it is;
 * anything else is scaled to 1000 pixels (PNG when it has see-through parts, else JPG at 90%).
 */
object CoverImages {
    private const val MAX_KEPT_SIZE = 1600
    private const val MAX_KEPT_BYTES = 1_500_000
    private const val SCALED_SIZE = 1000

    /** The picture to write, or null when [raw] isn't a picture Android can read. */
    fun prepare(raw: ByteArray): ByteArray? {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(raw, 0, raw.size, bounds)
        val width = bounds.outWidth
        val height = bounds.outHeight
        if (width <= 0 || height <= 0) return null
        val mime = bounds.outMimeType
        if ((mime == "image/jpeg" || mime == "image/png") && maxOf(width, height) <= MAX_KEPT_SIZE && raw.size <= MAX_KEPT_BYTES) return raw
        var sample = 1
        while (maxOf(width, height) / (sample * 2) >= SCALED_SIZE) sample *= 2
        val decoded = BitmapFactory.decodeByteArray(raw, 0, raw.size, BitmapFactory.Options().apply { inSampleSize = sample }) ?: return null
        val longest = maxOf(decoded.width, decoded.height)
        val scaled = if (longest > SCALED_SIZE) {
            val factor = SCALED_SIZE.toFloat() / longest
            Bitmap.createScaledBitmap(decoded, (decoded.width * factor).toInt().coerceAtLeast(1), (decoded.height * factor).toInt().coerceAtLeast(1), true)
        } else {
            decoded
        }
        val out = ByteArrayOutputStream()
        if (scaled.hasAlpha() && hasTransparency(scaled)) scaled.compress(Bitmap.CompressFormat.PNG, 100, out)
        else scaled.compress(Bitmap.CompressFormat.JPEG, 90, out)
        return out.toByteArray()
    }

    private fun hasTransparency(bitmap: Bitmap): Boolean {
        val row = IntArray(bitmap.width)
        for (y in 0 until bitmap.height) {
            bitmap.getPixels(row, 0, bitmap.width, 0, y, bitmap.width, 1)
            if (row.any { it ushr 24 != 0xFF }) return true
        }
        return false
    }
}
