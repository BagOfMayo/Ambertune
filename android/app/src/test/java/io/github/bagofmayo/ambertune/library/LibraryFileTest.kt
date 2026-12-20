package io.github.bagofmayo.ambertune.library

import android.content.ContentValues
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import java.io.File
import java.io.RandomAccessFile
import java.util.zip.ZipEntry
import java.util.zip.ZipFile
import java.util.zip.ZipOutputStream

/**
 * Sound fingerprints in the library, and .ambertune library files: the phone's own backups read back, a backup the
 * PC made (written with the PC's own format classes) restored, and the PC's restore rules.
 */
@RunWith(RobolectricTestRunner::class)
class LibraryFileTest {
    @get:Rule
    val temp = TemporaryFolder()

    private val context = RuntimeEnvironment.getApplication()
    private val databases = ArrayList<LibraryDatabase>()

    @After
    fun cleanUp() {
        databases.forEach { it.close() }
        context.databaseList().filter { it.startsWith("library-file-test") }.forEach { context.deleteDatabase(it) }
    }

    private fun database(name: String = "library-file-test-${databases.size}.db") = LibraryDatabase(context, name).also { databases += it }

    private fun fixture(name: String) = File(javaClass.classLoader!!.getResource("audiohash/$name")!!.toURI())

    private fun reference(name: String) = File(javaClass.classLoader!!.getResource("desktop-reference/$name")!!.toURI())

    /** A music folder with the given fixtures at the given places, and its songs as a scan would have them. */
    private fun musicFolder(files: Map<String, String>): Pair<File, List<Song>> {
        val root = temp.newFolder()
        for ((path, fixture) in files) File(root, path).apply { parentFile!!.mkdirs() }.writeBytes(fixture(fixture).readBytes())
        val addresses = FileAddresses(root)
        val songs = FileMusicSource(root).list().map { f ->
            Song(f.uri, f.path, f.path.substringAfterLast('/').substringBeforeLast('.'), size = f.size, modified = f.modified, added = 1_700_000_000_000)
        }
        assertEquals(songs.map { it.path }, songs.map { addresses.pathOf(it.uri) })
        return root to songs
    }

    private val fileOpener: (String) -> Fingerprinter.OpenedFile? = { uri ->
        val file = RandomAccessFile(File(android.net.Uri.parse(uri).path!!), "r")
        Fingerprinter.OpenedFile(file.length(), file.channel) { file.close() }
    }

    private fun fingerprinter(db: LibraryDatabase) = Fingerprinter(db, fileOpener, Dispatchers.IO, pauseMs = 0)

    @Test
    fun anOlderLibraryGetsPlaylistIdsAndALibraryId() {
        val name = "library-file-test-old.db"
        context.openOrCreateDatabase(name, 0, null).use { db ->
            db.execSQL(
                "CREATE TABLE songs (uri TEXT PRIMARY KEY NOT NULL, path TEXT NOT NULL, title TEXT NOT NULL, artist TEXT NOT NULL, " +
                    "album TEXT NOT NULL, album_artist TEXT NOT NULL, genre TEXT NOT NULL, year INTEGER NOT NULL, track INTEGER NOT NULL, " +
                    "disc INTEGER NOT NULL, duration_ms INTEGER NOT NULL, size INTEGER NOT NULL, modified INTEGER NOT NULL, " +
                    "added INTEGER NOT NULL, cover TEXT NOT NULL)",
            )
            db.execSQL("CREATE TABLE likes (uri TEXT PRIMARY KEY NOT NULL, liked INTEGER NOT NULL)")
            db.execSQL("CREATE TABLE playlists (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, cover TEXT NOT NULL, created INTEGER NOT NULL)")
            db.execSQL("CREATE TABLE playlist_songs (playlist INTEGER NOT NULL, position INTEGER NOT NULL, uri TEXT NOT NULL, PRIMARY KEY (playlist, position))")
            db.execSQL("CREATE TABLE plays (id INTEGER PRIMARY KEY AUTOINCREMENT, uri TEXT NOT NULL, played INTEGER NOT NULL, listened INTEGER NOT NULL)")
            db.execSQL("CREATE INDEX plays_by_uri ON plays (uri)")
            db.insert("songs", null, ContentValues().apply {
                put("uri", "content://old"); put("path", "Old.mp3"); put("title", "Old"); put("artist", "A"); put("album", "B")
                put("album_artist", ""); put("genre", ""); put("year", 0); put("track", 0); put("disc", 0); put("duration_ms", 1000)
                put("size", 1); put("modified", 1); put("added", 1); put("cover", "")
            })
            db.insert("playlists", null, ContentValues().apply { put("name", "Mix"); put("cover", ""); put("created", 50) })
            db.insert("playlists", null, ContentValues().apply { put("name", "Mix 2"); put("cover", ""); put("created", 60) })
            db.version = 2
        }
        val db = database(name)
        assertEquals(listOf("Old"), db.allSongs().map { it.title })
        assertEquals("", db.allSongs()[0].audioHash)
        val playlists = db.playlists()
        assertEquals(listOf(50L, 60L), playlists.map { it.modified })
        assertTrue(playlists.all { LibraryPackage.isUid(it.uid) })
        assertNotEquals(playlists[0].uid, playlists[1].uid)
        assertTrue(LibraryPackage.isUid(db.libraryId))
    }

    @Test
    fun songsAreFingerprintedOnceAndAgainWhenTheirFileChanges() = runBlocking {
        val (root, songs) = musicFolder(mapOf("A/one.mp3" to "mp3-id3v2-id3v1.mp3", "B/two.flac" to "flac.flac"))
        val db = database()
        db.update(songs, emptyList())
        val fingerprinter = fingerprinter(db)
        assertEquals(2, fingerprinter.run())
        assertEquals(2 to 2, fingerprinter.progress.value)
        val byPath = db.allSongs().associate { it.path to it.audioHash }
        assertEquals(AudioHash.compute(fixture("mp3-plain.mp3")), byPath["A/one.mp3"]) // the sound only, not the tags
        assertEquals(AudioHash.compute(fixture("flac.flac")), byPath["B/two.flac"])
        assertEquals(0, fingerprinter.run()) // nothing left

        // A scan that saves a song again (its folder renamed: same file) keeps the fingerprint...
        val one = songs.first { it.path == "A/one.mp3" }
        db.update(listOf(one.copy(path = "A2/one.mp3")), emptyList())
        assertEquals(byPath["A/one.mp3"], db.allSongs().first { it.uri == one.uri }.audioHash)
        // ...a changed file (another size) loses it, and gets a new one.
        File(root, "A/one.mp3").writeBytes(fixture("wav.wav").readBytes())
        db.update(listOf(one.copy(size = File(root, "A/one.mp3").length(), modified = 5)), emptyList())
        assertEquals("", db.allSongs().first { it.uri == one.uri }.audioHash)
        assertEquals(1, fingerprinter.run())
        assertEquals(AudioHash.compute(fixture("wav.wav")), db.allSongs().first { it.uri == one.uri }.audioHash)

        // A file that changed since the last scan isn't fingerprinted until the scan has read it again.
        val two = songs.first { it.path == "B/two.flac" }
        db.update(listOf(two.copy(size = two.size + 1, modified = 7)), emptyList()) // the library thinks it's another size
        assertEquals(0, fingerprinter.run())
        assertEquals("", db.allSongs().first { it.uri == two.uri }.audioHash)
    }

    @Test
    fun aBackupHoldsTheSongsPlaylistsLikesAndPlays() = runBlocking {
        val (root, songs) = musicFolder(mapOf("Band/Album/01 Plain.mp3" to "mp3-plain.mp3", "Other/x.flac" to "flac.flac"))
        val db = database()
        db.update(songs, emptyList())
        fingerprinter(db).run()
        val addresses = FileAddresses(root)
        val plain = songs.first { it.path.endsWith("Plain.mp3") }.uri
        val flac = songs.first { it.path.endsWith("x.flac") }.uri
        val gone = addresses.uriOf("Gone/Gone.mp3") // a playlist still points at a song that's away
        val covers = CoverStore(temp.newFolder())
        val picture = covers.save(onePixelPng())
        val road = db.createPlaylist("Road trip", 1_700_000_000_000)
        db.setPlaylistSongs(road, listOf(flac, gone, plain), modified = 1_700_000_100_000)
        db.setPlaylistCover(road, picture, modified = 1_700_000_200_000)
        db.setLiked(listOf(plain), 1_700_000_300_000)
        db.addPlay(flac, 1_700_000_400_000, 120_000)

        val file = File(temp.root, "phone.ambertune")
        val counts = file.outputStream().use {
            LibraryPackageWriter.write(
                it, BackupSnapshot(db.allSongs(), db.playlists(), db.likes(), db.plays()), addresses::pathOf, { covers.bigFile(it) },
                createdBy = "Ambertune for Android 0.1.0", libraryId = db.libraryId, now = 1_765_000_000_000,
            )
        }
        assertEquals(PackageCounts(songs = 3, playlists = 1, likedSongs = 1, plays = 1), counts)
        // Kept for a look with the PC's own classes (tools/desktop-reference: dotnet run -c Release -- check <file>).
        file.copyTo(File("build/phone-made.ambertune"), overwrite = true)

        // The zip's parts, as the PC writes them: the picture stored as it is, the manifest last.
        ZipFile(file).use { zip ->
            val names = zip.entries().toList().map { it.name }
            assertEquals(listOf("pictures/$picture", "library.json", "manifest.json"), names)
            assertEquals(ZipEntry.STORED, zip.getEntry("pictures/$picture").method)
        }

        LibraryPackageReader(file).use { reader ->
            val manifest = reader.manifest
            assertEquals(LibraryPackage.FORMAT_NAME, manifest.format)
            assertEquals("backup", manifest.kind)
            assertEquals(1_765_000_000_000, manifest.created)
            assertEquals(db.libraryId, manifest.libraryId)
            assertEquals(AudioHash.VERSION, manifest.audioHashVersion)
            assertEquals(counts, manifest.counts)
            val library = reader.library()
            val byId = library.songs.associateBy { it.id }
            assertEquals(listOf("Band/Album/01 Plain.mp3", "Other/x.flac", "Gone/Gone.mp3"), library.songs.map { it.path })
            assertEquals(listOf(false, false, true), library.songs.map { it.missing })
            assertEquals(AudioHash.compute(fixture("mp3-plain.mp3")), byId[0]!!.audioHash)
            assertEquals(1_700_000_000_000, byId[0]!!.added)
            val playlist = library.playlists.single()
            assertEquals(db.playlists().single().uid, playlist.uid)
            assertEquals(1_700_000_200_000, playlist.modified)
            assertEquals(listOf("Other/x.flac", "Gone/Gone.mp3", "Band/Album/01 Plain.mp3"), playlist.songs.map { byId[it]!!.path })
            assertEquals(onePixelPngSaved(covers, picture), reader.picture(playlist.cover!!)!!.size.toLong())
            assertEquals(listOf(PackageLike(0, 1_700_000_300_000)), library.likes)
            assertEquals(listOf(PackagePlay(1, 1_700_000_400_000, 120_000)), library.plays)
        }
    }

    @Test
    fun aPcBackupIsRestored() = runBlocking {
        // The phone has Plain at the same place, and the PC's "Old Name/Song.flac" renamed.
        val (root, songs) = musicFolder(mapOf("band/album/01 plain.mp3" to "mp3-plain.mp3", "New Name/Song (renamed).flac" to "flac.flac"))
        val db = database()
        db.update(songs, emptyList())
        val addresses = FileAddresses(root)
        val covers = CoverStore(temp.newFolder())
        val plain = songs.first { it.path.endsWith("plain.mp3") }.uri
        val flac = songs.first { it.path.endsWith(".flac") }.uri
        var fingerprinted = false

        val result = LibraryPackageReader(reference("pc-backup.ambertune")).use { reader ->
            assertEquals("Ambertune 0.1.0", reader.manifest.createdBy)
            assertEquals(1, reader.manifest.counts.songFiles)
            LibraryRestore(db, covers, addresses).restore(reader, RestoreOptions(), db.allSongs()) {
                fingerprinted = true
                fingerprinter(db).run()
                db.allSongs()
            }
        }
        // The renamed song could only be found by its sound: its fingerprint was worked out first.
        assertTrue(fingerprinted)
        // Restored: Road trip, the smart playlist (with its rules) and Calm, in the backup's order; the album like and
        // the artist's picture.
        assertEquals(RestoreResult(playlists = 3, likes = 2, plays = 3, missingSongs = 2, likedAlbums = 1, pictures = 1, songSounds = 1), result)
        assertEquals(listOf("Road trip", "Smart one", "Calm"), db.playlists().map { it.name })
        val playlists = db.playlists().associateBy { it.name }
        val smart = playlists.getValue("Smart one").smart!!
        assertEquals(SmartRules(false, listOf(SmartRule(SmartField.Genre, SmartOperator.Is, "Rock"), SmartRule(SmartField.Plays, SmartOperator.AtLeast, "2")), 25, SmartOrder.MostPlayed, 1234), smart)
        assertEquals(LibraryPackage.parseTime("2025-05-05T05:05:06Z"), playlists.getValue("Road trip").liked)
        assertEquals(mapOf("band\u001Falbum" to LibraryPackage.parseTime("2025-07-07T00:00:00Z")), db.albumLikes())
        val picture = db.pictures().single()
        assertEquals(PictureKind.Artist to "band", picture.kind to picture.key)
        assertTrue(covers.bigFile(picture.cover).isFile)
        val road = playlists.getValue("Road trip")
        assertEquals("4d3b1c2a-1111-4222-8333-944455556666", road.uid)
        assertTrue(LibraryPackage.isUid(playlists.getValue("Calm").uid)) // "not-a-guid" got a real one
        // In the PC's order: the renamed song, Plain, then the songs that aren't here (at where they'd be). The one
        // outside the PC's music folder and the one with an unsafe path are left out.
        assertEquals(
            listOf(flac, plain, addresses.uriOf("Band/Album/02 Only On PC.mp3"), addresses.uriOf("Gone/Gone.mp3")),
            road.uris,
        )
        assertEquals(LibraryPackage.parseTime("2025-05-05T05:05:05.5555555Z"), road.created)
        assertEquals(LibraryPackage.parseTime("2025-06-06T06:06:06Z"), road.modified)
        assertTrue(road.cover.isNotEmpty() && covers.bigFile(road.cover).isFile)
        assertEquals(
            mapOf(plain to LibraryPackage.parseTime("2025-07-07T07:07:07.7777777Z"), addresses.uriOf("Band/Album/02 Only On PC.mp3") to LibraryPackage.parseTime("2025-07-08T00:00:00Z")),
            db.likes(),
        )
        assertEquals(listOf(plain, flac, addresses.uriOf("Band/Album/02 Only On PC.mp3")), db.plays().map { it.uri })
        assertEquals(200_000L, db.plays()[0].listenedMs)
        // The PC's short listening (time played that isn't plays) comes along, on its day.
        assertEquals(listOf(ShortListen(plain, LibraryPackage.parseTime("2025-08-08T00:00:00Z")!!, 5_000)), db.shortListens())
        // Date added: the earlier of the two (Plain's is earlier on the PC; the FLAC's later, so it stays).
        val added = db.allSongs().associate { it.uri to it.added }
        assertEquals(LibraryPackage.parseTime("2020-01-02T03:04:05.1234567Z"), added[plain])
        assertEquals(1_700_000_000_000, added[flac])
    }

    @Test
    fun addingAgainChangesNothingAndReplacingMakesItExactlyTheBackup() = runBlocking {
        val (root, songs) = musicFolder(mapOf("Band/Album/01 Plain.mp3" to "mp3-plain.mp3", "Mine.wav" to "wav.wav"))
        val db = database()
        db.update(songs, emptyList())
        fingerprinter(db).run()
        val addresses = FileAddresses(root)
        val covers = CoverStore(temp.newFolder())
        val plain = songs.first { it.path.endsWith("Plain.mp3") }.uri
        val mine = songs.first { it.path == "Mine.wav" }.uri
        // Already here: a "Road trip" (another id: matched by name) with a song of its own, a like and a play.
        val here = db.createPlaylist("road TRIP", 5)
        db.setPlaylistSongs(here, listOf(mine))
        val other = db.createPlaylist("Only here", 6)
        db.setLiked(listOf(mine), 7)
        db.addPlay(mine, 8, 9)
        val day = LibraryPackage.parseTime("2025-08-08T00:00:00Z")!!
        db.addShortListen(plain, day, 2_000) // less than the backup's 5 s on that day

        fun restore(options: RestoreOptions) = LibraryPackageReader(reference("pc-backup.ambertune")).use {
            runBlocking { LibraryRestore(db, covers, addresses).restore(it, options, db.allSongs()) }
        }

        restore(RestoreOptions())
        val merged = db.playlists().first { it.id == here }
        assertEquals("road TRIP", merged.name) // kept as it was, with the backup's songs after its own
        assertEquals(mine, merged.uris.first())
        assertEquals(5, merged.uris.size)
        val counts = Triple(db.playlists().size, db.likes().size, db.plays().size)
        assertEquals(Triple(4, 3, 4), counts)

        // The same backup added again: nothing new.
        val again = restore(RestoreOptions())
        assertEquals(0 to 0, again.likes to again.plays)
        assertEquals(counts, Triple(db.playlists().size, db.likes().size, db.plays().size))
        assertEquals(5, db.playlists().first { it.id == here }.uris.size)
        // A day already here keeps the larger time, as on the PC: never added up twice.
        assertEquals(listOf(ShortListen(plain, day, 5_000)), db.shortListens())

        // Replacing: exactly as in the backup. The matched playlist keeps its place here; one only here goes.
        restore(RestoreOptions(replace = true))
        val playlists = db.playlists()
        assertEquals(setOf("Road trip", "Smart one", "Calm"), playlists.map { it.name }.toSet())
        assertTrue(playlists.none { it.id == other })
        assertEquals(4, playlists.first { it.id == here }.uris.size)
        assertFalse(mine in playlists.first { it.id == here }.uris)
        assertEquals(2, db.likes().size)
        assertFalse(mine in db.likes())
        assertEquals(3, db.plays().size)
        assertEquals(listOf(ShortListen(plain, day, 5_000)), db.shortListens())

        // Only the chosen parts: likes left alone.
        db.setLiked(listOf(mine), 10)
        restore(RestoreOptions(playlists = false, likes = false, plays = true, replace = true))
        assertTrue(mine in db.likes())
    }

    @Test
    fun filesThatArentBackupsAreRefused() {
        fun refused(make: (File) -> Unit): BackupException.Reason {
            val file = File(temp.root, "x${System.nanoTime()}.ambertune").also(make)
            try {
                LibraryPackageReader(file).close()
                fail("read")
            } catch (e: BackupException) {
                return e.reason
            }
            error("unreachable")
        }
        fun zip(vararg entries: Pair<String, String>): (File) -> Unit = { file ->
            ZipOutputStream(file.outputStream()).use { zip ->
                for ((name, text) in entries) {
                    zip.putNextEntry(ZipEntry(name))
                    zip.write(text.toByteArray())
                    zip.closeEntry()
                }
            }
        }
        assertEquals(BackupException.Reason.NotABackup, refused { it.writeBytes(fixture("mp3-plain.mp3").readBytes()) })
        assertEquals(BackupException.Reason.NotABackup, refused(zip("hello.txt" to "hi")))
        assertEquals(BackupException.Reason.NotABackup, refused(zip("manifest.json" to """{"format":"Something else","version":1}""")))
        assertEquals(BackupException.Reason.Newer, refused(zip("manifest.json" to """{"format":"Ambertune library","version":2}""")))
        // A damaged library.json is reported when it's read.
        val damaged = File(temp.root, "damaged.ambertune").also(zip("manifest.json" to """{"format":"Ambertune library","version":1}""", "library.json" to "{ nope"))
        LibraryPackageReader(damaged).use { reader ->
            try {
                reader.library()
                fail("read")
            } catch (e: BackupException) {
                assertEquals(BackupException.Reason.Damaged, e.reason)
            }
        }
    }

    @Test
    fun unsafePathsAreNeverUsed() {
        assertEquals("A/B/c.mp3", LibraryPackage.safePath("A/B/c.mp3"))
        assertEquals("A/B/c.mp3", LibraryPackage.safePath("A\\B\\c.mp3"))
        for (bad in listOf("../c.mp3", "A/../../c.mp3", "./c.mp3", "A//c.mp3", "/abs/c.mp3", "C:\\Music\\c.mp3", "A/c.mp3.", "A /c.mp3", "A/c?.mp3", "")) {
            assertNull(bad, LibraryPackage.safePath(bad))
        }
    }

    private fun onePixelPng(): ByteArray = android.util.Base64.decode(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==", android.util.Base64.DEFAULT,
    )

    @Test
    fun songsOwnSoundSettingsGoIntoABackupAndComeBack() = runBlocking {
        val (root, songs) = musicFolder(mapOf("A/one.mp3" to "mp3-plain.mp3", "B/two.flac" to "flac.flac"))
        val db = database()
        db.update(songs, emptyList())
        fingerprinter(db).run()
        val addresses = FileAddresses(root)
        val one = songs.first { it.path == "A/one.mp3" }.uri
        val two = songs.first { it.path == "B/two.flac" }.uri
        val rock = io.github.bagofmayo.ambertune.playback.SoundSettings(true, listOf(4.0, 3.0, 1.0, 0.0, -1.0, 0.0, 1.0, 2.0, 3.0, 3.5), false)
        val mono = io.github.bagofmayo.ambertune.playback.SoundSettings(mono = true)
        db.setSongSound(one, rock)
        db.setSongSound(two, mono)
        db.setHidden(listOf(two), 5) // a hidden song's settings stay out of a backup

        val file = File(temp.root, "sounds.ambertune")
        val counts = file.outputStream().use {
            LibraryPackageWriter.write(
                it, BackupSnapshot(db.allSongs(), db.playlists(), db.likes(), db.plays(), hidden = db.hiddenSongs().keys, songSounds = db.songSounds()),
                addresses::pathOf, { null }, createdBy = "test", libraryId = db.libraryId, now = 1,
            )
        }
        assertEquals(1, counts.songSounds)
        LibraryPackageReader(file).use { reader ->
            assertEquals(1, reader.manifest.counts.songSounds)
            val (id, sound) = reader.library().songSounds.single()
            assertEquals("A/one.mp3", reader.library().songs.first { it.id == id }.path)
            assertEquals(rock, sound)
        }

        // Added to a library where the song has its own already: it keeps them. Replacing: the backup's.
        val other = database()
        other.update(songs, emptyList())
        fingerprinter(other).run()
        other.setSongSound(one, mono)
        val covers = CoverStore(temp.newFolder())
        fun restore(options: RestoreOptions) = LibraryPackageReader(file).use { runBlocking { LibraryRestore(other, covers, addresses).restore(it, options, other.allSongs()) } }
        assertEquals(0, restore(RestoreOptions()).songSounds)
        assertEquals(mono, other.songSounds()[one])
        assertEquals(1, restore(RestoreOptions(replace = true)).songSounds)
        assertEquals(mapOf(one to rock), other.songSounds())
    }

    private fun onePixelPngSaved(covers: CoverStore, name: String) = covers.bigFile(name).length()
}
