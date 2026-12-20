package io.github.bagofmayo.ambertune.library

/**
 * Plans tidying the music folder into "Artist/Album/song" folders (songs without an album: "Artist/song"), as the PC's
 * FileOrganizer. File names stay as they are; a name already taken in the new folder gets " (2)". Songs already in
 * place aren't moved. A folder that's there already with other capitals ("daft punk") is used as it is.
 */
object FileOrganizer {
    /** A song to move: where it is, and where it goes ([folders] in the music folder, then [to], its new path). */
    data class Move(val song: Song, val folders: List<String>, val to: String) {
        val from: String get() = song.path
    }

    /**
     * @param songs each song with the artist and album (null: none) its folders are named after.
     * @param existing every song file's path in the music folder now (to find folders and names already taken).
     */
    fun plan(songs: List<Triple<Song, String, String?>>, existing: List<String>): List<Move> {
        // The folders on disk as they're written, by their path in lower case.
        val folders = HashMap<String, String>()
        for (path in existing) {
            val parts = path.split('/').dropLast(1)
            for (i in parts.indices) {
                val folder = parts.subList(0, i + 1).joinToString("/")
                folders.putIfAbsent(folder.lowercase(), folder)
            }
        }
        val taken = existing.mapTo(HashSet()) { it.lowercase() }
        val moves = ArrayList<Move>()
        for ((song, artist, album) in songs.sortedWith(compareBy(String.CASE_INSENSITIVE_ORDER) { it.first.path })) {
            var folder = folder(folders, "", FileNamePattern.safeName(artist, Song.UNKNOWN_ARTIST))
            if (album != null) folder = folder(folders, folder, FileNamePattern.safeName(album, Song.UNKNOWN_ALBUM))
            val name = song.path.substringAfterLast('/')
            var to = "$folder/$name"
            if (to.equals(song.path, ignoreCase = true)) continue // already in place
            val base = name.substringBeforeLast('.')
            val extension = name.substringAfterLast('.', "")
            var number = 2
            while (to.lowercase() in taken) to = "$folder/$base (${number++}).$extension"
            taken += to.lowercase()
            moves += Move(song, folder.split('/'), to)
        }
        return moves
    }

    /**
     * The way back from folders, as the PC's: every song in a folder moves right into the music folder (a change of
     * mind, or another app that doesn't look into folders). File names stay; a name already taken gets " (2)". Songs
     * already right in the music folder aren't moved.
     */
    fun planFlat(songs: List<Song>, existing: List<String>): List<Move> {
        val taken = existing.mapTo(HashSet()) { it.lowercase() }
        val moves = ArrayList<Move>()
        for (song in songs.sortedWith(compareBy(String.CASE_INSENSITIVE_ORDER) { it.path })) {
            if ('/' !in song.path) continue // in the music folder already
            val name = song.path.substringAfterLast('/')
            val base = name.substringBeforeLast('.')
            val extension = name.substringAfterLast('.', "")
            var to = name
            var number = 2
            while (to.lowercase() in taken) to = "$base (${number++}).$extension"
            taken += to.lowercase()
            moves += Move(song, emptyList(), to)
        }
        return moves
    }

    // The subfolder as it's written on disk if it's there, else as the first song named it.
    private fun folder(folders: HashMap<String, String>, parent: String, name: String): String {
        val path = if (parent.isEmpty()) name else "$parent/$name"
        return folders.getOrPut(path.lowercase()) { path }
    }
}
