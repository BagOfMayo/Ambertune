package io.github.bagofmayo.ambertune.library

import io.github.bagofmayo.ambertune.playback.PlayCounter
import io.github.bagofmayo.ambertune.playback.SleepTimer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import java.io.ByteArrayOutputStream
import java.io.File
import java.util.Calendar

/** Short listening (time played that isn't plays), the Stats page's numbers, and the sleep timer's rules. */
@RunWith(RobolectricTestRunner::class)
class StatsAndSleepTest {
    private val context = RuntimeEnvironment.getApplication()
    private val name = "stats-test.db"
    private var db: LibraryDatabase? = null

    @After
    fun cleanUp() {
        db?.close()
        context.deleteDatabase(name)
        SleepTimer.turnOff()
    }

    private fun song(n: Int, artist: String = "Artist $n", album: String = "Album $n", length: Long = 200_000) =
        Song("content://test/$n", "$artist/$album/$n.mp3", "Song $n", artist = artist, album = album, track = 1, durationMs = length)

    @Test
    fun aSkipAfterTenSecondsIsShortListening() {
        val counter = PlayCounter()
        counter.begin("a", 200_000, 0)
        counter.listen(9_000)
        assertEquals(0, counter.shortToSave(ending = true)) // under 10 s: nothing
        counter.listen(2_000)
        assertEquals(0, counter.shortToSave(ending = false)) // saved every 30 s while it goes on
        assertEquals(11_000, counter.shortToSave(ending = true))
        counter.savedShort(11_000)
        counter.listen(30_000)
        assertEquals(30_000, counter.shortToSave(ending = false))
        counter.savedShort(30_000)
        // It becomes a play: no more short listening (what was saved is taken back off by the player).
        assertTrue(counter.listen(60_000))
        assertEquals(0, counter.shortToSave(ending = true))
        assertEquals(41_000, counter.shortSaved)
    }

    @Test
    fun shortListeningIsKeptPerSongAndDay() {
        val database = LibraryDatabase(context, name).also { db = it }
        database.addShortListen("a", 100, 15_000)
        database.addShortListen("a", 100, 20_000)
        database.addShortListen("a", 200, 12_000)
        database.addShortListen("b", 100, 11_000)
        database.addShortListen("b", 100, -11_000) // it became a play: gone
        assertEquals(setOf(ShortListen("a", 100, 35_000), ShortListen("a", 200, 12_000)), database.shortListens().toSet())
        database.deleteAllShortListens()
        assertTrue(database.shortListens().isEmpty())
    }

    @Test
    fun statsRankByPlaysOrTimeAndCountShortListening() {
        val a = song(1, "Queen", "Jazz")
        val b = song(2, "Queen", "Jazz")
        val c = song(3, "ABBA feat. Someone", "Gold")
        val d = song(4, "Nobody", "Rare")
        val songs = listOf(a, b, c, d)
        val index = LibraryIndex.build(songs)
        val byUri = songs.associateBy { it.uri }
        val plays = listOf(
            Play(1, a.uri, 1_000, 100_000), Play(2, a.uri, 2_000, 100_000), Play(3, b.uri, 3_000, 150_000),
            Play(4, c.uri, 4_000, 300_000), Play(5, "content://gone", 5_000, 50_000),
        )
        val short = listOf(ShortListen(a.uri, 0, 20_000), ShortListen(d.uri, 0, 400_000))

        val stats = PlayStats.compute(plays, short, null, byUri, index)
        assertEquals(listOf(a, c, b), stats.songs.map { it.song }) // most plays first; ties by time played
        assertEquals(listOf(2, 1, 1), stats.songs.map { it.plays })
        assertEquals(220_000L, stats.songs[0].listenedMs) // plays + short listening
        assertEquals(4, stats.totalPlays) // a song that's away isn't counted
        assertEquals(100_000 + 100_000 + 150_000 + 300_000 + 20_000 + 400_000L, stats.listenedMs)
        assertEquals(listOf("Queen" to 3, "ABBA" to 1), stats.artists.map { it.name to it.plays }) // featured guests count for the main artist
        assertEquals(listOf("Jazz", "Gold"), stats.albums.map { it.album.title })
        assertEquals(listOf(c, b, a, a), stats.history.map { it.song }) // newest first

        // By time played: a song only ever listened to briefly comes in too.
        val byTime = PlayStats.compute(plays, short, null, byUri, index, byTime = true)
        assertEquals(listOf(d, c, a, b), byTime.songs.map { it.song })
        assertEquals(listOf(1, 2, 3, 4), byTime.songs.map { it.rank })

        // A period: only what's from its start on.
        assertEquals(listOf(c), PlayStats.compute(plays, short, 3_500, byUri, index).songs.map { it.song })
    }

    @Test
    fun periodsStartAtMidnight() {
        val now = Calendar.getInstance().apply { set(2026, Calendar.DECEMBER, 10, 21, 30, 0) }.timeInMillis
        fun day(ms: Long) = Calendar.getInstance().apply { timeInMillis = ms }.let { listOf(it.get(Calendar.YEAR), it.get(Calendar.MONTH) + 1, it.get(Calendar.DAY_OF_MONTH), it.get(Calendar.HOUR_OF_DAY)) }
        assertEquals(listOf(2026, 12, 4, 0), day(PlayStats.periodStart(StatsPeriod.Week, now)!!))
        assertEquals(listOf(2026, 11, 11, 0), day(PlayStats.periodStart(StatsPeriod.Month, now)!!))
        assertEquals(listOf(2026, 1, 1, 0), day(PlayStats.periodStart(StatsPeriod.Year, now)!!))
        assertEquals(null, PlayStats.periodStart(StatsPeriod.AllTime, now))
    }

    @Test
    fun theSleepTimerFadesTheLastTenSecondsAndRollsTimesOfDayToTomorrow() {
        assertEquals(1f, SleepTimer.volumeFor(60_000))
        assertEquals(1f, SleepTimer.volumeFor(10_000))
        assertEquals(0.5f, SleepTimer.volumeFor(5_000))
        assertEquals(0f, SleepTimer.volumeFor(-5))

        val now = Calendar.getInstance().apply { set(2026, Calendar.DECEMBER, 10, 21, 30, 0); set(Calendar.MILLISECOND, 0) }.timeInMillis
        assertEquals(now + 2 * 3_600_000L, SleepTimer.nextTimeOfDay(23, 30, now)) // later today
        assertEquals(now + 22 * 3_600_000L, SleepTimer.nextTimeOfDay(19, 30, now)) // passed: tomorrow
        SleepTimer.pauseIn(45, now)
        assertEquals(SleepTimer.Plan.At(now + 45 * 60_000L), SleepTimer.plan.value)
        SleepTimer.pauseIn(99_999, now) // at most 23 h 59 min
        assertEquals(SleepTimer.Plan.At(now + SleepTimer.MAX_MINUTES * 60_000L), SleepTimer.plan.value)
        SleepTimer.pauseAtEndOfSong()
        assertEquals(SleepTimer.Plan.EndOfSong, SleepTimer.plan.value)
        SleepTimer.turnOff()
        assertEquals(null, SleepTimer.plan.value)
    }

    @Test
    fun shortListeningTravelsInLibraryFiles() {
        val a = song(1)
        val out = ByteArrayOutputStream()
        LibraryPackageWriter.write(
            out, BackupSnapshot(listOf(a), emptyList(), emptyMap(), emptyList(), listOf(ShortListen(a.uri, 1_765_000_000_000, 25_000))),
            pathOf = { null }, pictureFile = { null }, createdBy = "test", libraryId = "id",
        )
        val file = File.createTempFile("short", ".ambertune").apply { writeBytes(out.toByteArray()) }
        try {
            LibraryPackageReader(file).use { reader ->
                assertEquals(listOf(PackageShortListen(0, 1_765_000_000_000, 25_000)), reader.library().shortListens)
            }
        } finally {
            file.delete()
        }
    }
}
