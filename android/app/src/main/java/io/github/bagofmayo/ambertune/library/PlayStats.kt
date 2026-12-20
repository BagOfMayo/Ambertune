package io.github.bagofmayo.ambertune.library

import java.text.Collator
import java.util.Calendar

/** The time the Stats page looks at. */
enum class StatsPeriod { Week, Month, Year, AllTime }

/** A song with its plays, rank and time played (Stats page). */
data class SongPlays(val song: Song, val rank: Int, val plays: Int, val lastPlayed: Long, val listenedMs: Long)

/** An artist with their plays (featured guests count for the main artist), how many songs, and time played. */
data class ArtistPlays(val name: String, val artist: ArtistGroup?, val rank: Int, val plays: Int, val songs: Int, val listenedMs: Long)

data class AlbumPlays(val album: AlbumGroup, val rank: Int, val plays: Int, val songs: Int, val listenedMs: Long)

data class HistoryEntry(val song: Song, val played: Long)

/**
 * What was played in a period, as on the PC (PlayStats.cs): the most played songs, artists and albums, and the
 * history, newest first. Only songs in the library now are counted (the plays of a song that's away wait for it).
 */
class PlayStats private constructor(
    /** Most played first (or most listened to, when ranked by time). */
    val songs: List<SongPlays>,
    val artists: List<ArtistPlays>,
    val albums: List<AlbumPlays>,
    /** Newest first. */
    val history: List<HistoryEntry>,
    /** Time played in all: the plays' listening, and short listening. */
    val listenedMs: Long,
) {
    val totalPlays: Int get() = history.size

    companion object {
        val EMPTY = PlayStats(emptyList(), emptyList(), emptyList(), emptyList(), 0)

        /** Where a period starts: the last 7 or 30 days including today, this calendar year; null for all time. */
        fun periodStart(period: StatsPeriod, now: Long): Long? {
            if (period == StatsPeriod.AllTime) return null
            val day = Calendar.getInstance().apply {
                timeInMillis = now
                set(Calendar.HOUR_OF_DAY, 0)
                set(Calendar.MINUTE, 0)
                set(Calendar.SECOND, 0)
                set(Calendar.MILLISECOND, 0)
            }
            when (period) {
                StatsPeriod.Week -> day.add(Calendar.DAY_OF_YEAR, -6)
                StatsPeriod.Month -> day.add(Calendar.DAY_OF_YEAR, -29)
                else -> day.set(Calendar.DAY_OF_YEAR, 1)
            }
            return day.timeInMillis
        }

        /**
         * The stats for the plays from [since] on (all of them when null). Short listening adds to the time played
         * (in all, and of songs played in the period), not to plays; [byTime] ranks by time played (songs only listened
         * to briefly come in too) instead of plays.
         */
        fun compute(
            plays: List<Play>,
            shortListens: List<ShortListen>,
            since: Long?,
            songsByUri: Map<String, Song>,
            index: LibraryIndex,
            byTime: Boolean = false,
        ): PlayStats {
            data class Counts(var plays: Int = 0, var last: Long = 0, var ms: Long = 0)
            val history = ArrayList<HistoryEntry>()
            val bySong = LinkedHashMap<Song, Counts>()
            var total = 0L
            for (play in plays) {
                if (since != null && play.played < since) continue
                val song = songsByUri[play.uri] ?: continue
                history += HistoryEntry(song, play.played)
                total += play.listenedMs
                val counts = bySong.getOrPut(song) { Counts() }
                counts.plays++
                counts.last = maxOf(counts.last, play.played)
                counts.ms += play.listenedMs
            }
            for (listen in shortListens) {
                if (since != null && listen.day < since) continue
                val song = songsByUri[listen.uri] ?: continue
                total += listen.listenedMs
                val counts = bySong[song]
                if (counts != null) counts.ms += listen.listenedMs
                else if (byTime) bySong[song] = Counts(ms = listen.listenedMs) // listened to, never long enough for a play
            }
            history.sortByDescending { it.played }

            val songs = bySong.entries
                .sortedWith(
                    (if (byTime) compareByDescending<Map.Entry<Song, Counts>> { it.value.ms }.thenByDescending { it.value.plays }
                    else compareByDescending<Map.Entry<Song, Counts>> { it.value.plays }.thenByDescending { it.value.ms })
                        .thenByDescending { it.value.last },
                )
                .mapIndexed { i, (song, c) -> SongPlays(song, i + 1, c.plays, c.last, c.ms) }

            val collator = Collator.getInstance().apply { strength = Collator.PRIMARY }
            val artists = songs.groupBy { LibraryIndex.normalize(LibraryIndex.mainArtist(it.song)) }
                .map { (_, group) ->
                    val name = LibraryIndex.mainArtist(group[0].song)
                    ArtistPlays(name, index.artistNamed(name), 0, group.sumOf { it.plays }, group.size, group.sumOf { it.listenedMs })
                }
                .sortedWith(
                    (if (byTime) compareByDescending<ArtistPlays> { it.listenedMs }.thenByDescending { it.plays }
                    else compareByDescending<ArtistPlays> { it.plays }.thenByDescending { it.listenedMs })
                        .thenComparator { a, b -> collator.compare(a.name, b.name) },
                )
                .mapIndexed { i, a -> a.copy(name = a.artist?.name ?: a.name, rank = i + 1) }

            val albums = songs.mapNotNull { s -> index.albumOf(s.song.uri)?.takeIf { !it.isUnknown }?.let { it to s } }
                .groupBy({ it.first }, { it.second })
                .map { (album, group) -> AlbumPlays(album, 0, group.sumOf { it.plays }, group.size, group.sumOf { it.listenedMs }) }
                .sortedWith(
                    (if (byTime) compareByDescending<AlbumPlays> { it.listenedMs }.thenByDescending { it.plays }
                    else compareByDescending<AlbumPlays> { it.plays }.thenByDescending { it.listenedMs })
                        .thenComparator { a, b -> collator.compare(a.album.title, b.album.title) },
                )
                .mapIndexed { i, a -> a.copy(rank = i + 1) }

            return PlayStats(songs, artists, albums, history, total)
        }
    }
}
