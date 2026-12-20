package io.github.bagofmayo.ambertune.library.tags

/**
 * Reads and writes song files' own tags, as the desktop app does (TagLib#): ID3v2 for MP3 and AAC (an old ID3v1 tag at
 * the end kept in step), Vorbis comments and picture blocks for FLAC, iTunes-style items for M4A, an ID3 chunk for
 * WAV. Ogg and Opus files are read only, as on the PC.
 */
object SongFiles {
    enum class Kind { Mpeg, Flac, Mp4, Wav, Ogg }

    fun kindOf(fileName: String): Kind? = when (fileName.substringAfterLast('.', "").lowercase()) {
        "mp3", "aac", "mp2" -> Kind.Mpeg
        "flac" -> Kind.Flac
        "m4a", "m4b", "mp4", "alac" -> Kind.Mp4
        "wav" -> Kind.Wav
        "ogg", "oga", "opus" -> Kind.Ogg
        else -> null
    }

    /** Ambertune can change this file's tags (not Ogg or Opus, as on the PC). */
    fun canWrite(fileName: String): Boolean = kindOf(fileName).let { it != null && it != Kind.Ogg }

    /** The file's tags. Throws [TagException] when the file can't be read as its kind. */
    fun read(source: TagSource, fileName: String): FileTags = when (kindOf(fileName)) {
        Kind.Mpeg -> readMpeg(source)
        Kind.Flac -> Flac.read(source)
        Kind.Mp4 -> Mp4.read(source)
        Kind.Wav -> Riff.read(source)
        Kind.Ogg -> Ogg.read(source)
        null -> throw TagException("Not a song file Ambertune knows.")
    }

    /**
     * The file with [changes] made in its tags and [cover] (when given) as its front cover, as pieces to write out.
     * Other tags and pictures are kept. Throws [TagException].
     */
    fun write(source: TagSource, fileName: String, changes: TagChanges?, cover: ByteArray?): List<Piece> = when (kindOf(fileName)) {
        Kind.Mpeg -> writeMpeg(source, changes, cover)
        Kind.Flac -> Flac.write(source, changes, cover)
        Kind.Mp4 -> Mp4.write(source, changes, cover)
        Kind.Wav -> Riff.write(source, changes, cover)
        Kind.Ogg, null -> throw TagException("This kind of file can't hold tags.")
    }

    private fun id3At(source: TagSource): Id3Tag? {
        val length = Id3Tag.lengthAt(source.read(0, 10))
        if (length == 0 || length > source.size || length > 256 shl 20) return null
        return try {
            Id3Tag.parse(source.readFully(0, length))
        } catch (_: TagException) {
            null
        }
    }

    private fun readMpeg(source: TagSource): FileTags {
        val tags = id3At(source)?.toFileTags() ?: FileTags()
        val v1 = Id3v1.at(source) ?: return tags
        // As TagLib#'s combined tag: each field from ID3v2 when it has it, else from ID3v1.
        return tags.copy(
            title = tags.title ?: v1.title,
            artist = tags.artist ?: v1.artist,
            album = tags.album ?: v1.album,
            year = tags.year.takeIf { it > 0 } ?: v1.year,
            track = tags.track.takeIf { it > 0 } ?: v1.track,
            genre = tags.genre ?: v1.genre,
        )
    }

    private fun writeMpeg(source: TagSource, changes: TagChanges?, cover: ByteArray?): List<Piece> {
        val oldLength = Id3Tag.lengthAt(source.read(0, 10)).takeIf { it <= source.size } ?: 0
        val tag = id3At(source) ?: Id3Tag.empty(3)
        if (changes != null && changes.hasFieldChanges) tag.apply(changes)
        if (cover != null) tag.setCover(cover)
        val bytes = tag.render(fitInto = if (tag.footer) 0 else oldLength)
        val v1 = Id3v1.at(source)?.takeIf { changes != null && changes.hasFieldChanges }
        val audioEnd = if (v1 != null) source.size - 128 else source.size
        return listOfNotNull(
            Piece.Bytes(bytes),
            Piece.Copy(oldLength.toLong(), audioEnd - oldLength),
            v1?.let {
                it.apply(changes!!)
                Piece.Bytes(it.render())
            },
        )
    }
}
