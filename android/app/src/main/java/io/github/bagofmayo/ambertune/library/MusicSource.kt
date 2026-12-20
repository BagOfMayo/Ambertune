package io.github.bagofmayo.ambertune.library

import android.content.ContentResolver
import android.net.Uri
import android.provider.DocumentsContract
import java.io.File
import java.io.FileNotFoundException

/**
 * The music folder: lists its song files, in every folder inside it too. (Like the desktop app, pictures in the
 * folders aren't used as covers: a song's cover is the one in its file, so both apps show the same covers.)
 */
interface MusicSource {
    /** Looks through the whole folder. Throws [FileNotFoundException] when the folder can't be opened. */
    fun list(): List<MusicFile>
}

/** Collects the song files while a source walks its folders. */
internal class ListingBuilder {
    private val songs = ArrayList<MusicFile>()

    fun add(name: String, path: String, uri: String, size: Long, modified: Long) {
        // Hidden files aren't songs: Android's trash keeps a trashed song as ".trashed-…" in its folder.
        if (!name.startsWith(".") && AudioFormats.isSupported(name)) songs += MusicFile(uri, path, size, modified)
    }

    fun build(): List<MusicFile> = songs
}

/** Folders that are never music: hidden ones (".thumbnails", ".trash") and Android's own. */
internal fun isSkippedFolder(name: String) = name.startsWith(".") || name == "Android"

/**
 * The music folder the user chose in Android's folder picker (the Storage Access Framework). Ambertune gets access
 * to that folder only, without asking for permission to all the phone's music or files.
 */
class SafMusicSource(private val resolver: ContentResolver, private val tree: Uri) : MusicSource {
    override fun list(): List<MusicFile> {
        val builder = ListingBuilder()
        val rootId = DocumentsContract.getTreeDocumentId(tree)
        walk(rootId, "", builder)
        return builder.build()
    }

    private fun walk(documentId: String, prefix: String, builder: ListingBuilder) {
        val children = DocumentsContract.buildChildDocumentsUriUsingTree(tree, documentId)
        val columns = arrayOf(
            DocumentsContract.Document.COLUMN_DOCUMENT_ID,
            DocumentsContract.Document.COLUMN_DISPLAY_NAME,
            DocumentsContract.Document.COLUMN_MIME_TYPE,
            DocumentsContract.Document.COLUMN_SIZE,
            DocumentsContract.Document.COLUMN_LAST_MODIFIED,
        )
        val folders = ArrayList<Pair<String, String>>()
        val cursor = resolver.query(children, columns, null, null, null)
            ?: throw FileNotFoundException("Can't open the music folder")
        cursor.use {
            while (it.moveToNext()) {
                val id = it.getString(0) ?: continue
                val name = it.getString(1) ?: continue
                val path = prefix + name
                if (it.getString(2) == DocumentsContract.Document.MIME_TYPE_DIR) {
                    if (!isSkippedFolder(name)) folders += id to "$path/"
                } else {
                    val uri = DocumentsContract.buildDocumentUriUsingTree(tree, id).toString()
                    builder.add(name, path, uri, if (it.isNull(3)) 0 else it.getLong(3), if (it.isNull(4)) 0 else it.getLong(4))
                }
            }
        }
        for ((id, path) in folders) walk(id, path, builder)
    }
}

/** A music folder on the PC's disk: for the tests, which run on the PC. */
class FileMusicSource(private val root: File) : MusicSource {
    override fun list(): List<MusicFile> {
        if (!root.isDirectory) throw FileNotFoundException(root.path)
        val builder = ListingBuilder()
        walk(root, "", builder)
        return builder.build()
    }

    private fun walk(folder: File, prefix: String, builder: ListingBuilder) {
        val entries = folder.listFiles() ?: return
        for (entry in entries.sortedBy { it.name }) {
            if (entry.isDirectory) {
                if (!isSkippedFolder(entry.name)) walk(entry, prefix + entry.name + "/", builder)
            } else {
                builder.add(entry.name, prefix + entry.name, Uri.fromFile(entry).toString(), entry.length(), entry.lastModified())
            }
        }
    }
}
