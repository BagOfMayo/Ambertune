package io.github.bagofmayo.ambertune.library

import android.content.ContentValues
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment

/** Find duplicates, Tidy up's capitals and folders, and hidden songs: the PC's rules (its tests, ported). */
@RunWith(RobolectricTestRunner::class)
class TidyAndDuplicatesTest {
    private fun song(file: String, title: String, artist: String, seconds: Int = 180, size: Long = 7_200_000, album: String? = null, year: Int = 0, added: Long = 1, hash: String = "") =
        Song("content://t/$file", file, title, artist, album ?: Song.UNKNOWN_ALBUM, year = year, durationMs = seconds * 1000L, size = size, added = added, audioHash = hash)

    // ---- Find duplicates

    @Test
    fun identicalCopiesSoundTheSameSoTheBiggerFileIsNotTheBetterOne() {
        val covered = song("covered.mp3", "S", "A", seconds = 9, size = 400_000, hash = "h")
        val tagged = song("tagged.mp3", "S", "A", seconds = 9, size = 150_000, album = "Album", hash = "h")
        val group = DuplicateFinder.find(listOf(covered, tagged)).single()
        assertEquals(DuplicateKind.Identical, group.kind)
        assertSame(tagged, group.suggested)
        assertEquals(133, group.soundBitrate(covered))
        assertEquals(133, group.soundBitrate(tagged))
    }

    @Test
    fun identicalCopiesAreFoundByTheirSoundWhateverTheirTags() {
        val a = song("a.mp3", "Lanterns", "Neon Harbor", hash = "h1")
        val b = song("Copy of a.mp3", "Totally different", "Someone else", hash = "h1")
        val c = song("c.mp3", "Other", "Band", hash = "h2")
        val group = DuplicateFinder.find(listOf(a, b, c)).single()
        assertEquals(DuplicateKind.Identical, group.kind)
        assertEquals(2, group.copies.size)
    }

    @Test
    fun likelyCopiesHaveTheSameTitleAndArtistAndAboutTheSameLength() {
        val songs = listOf(
            song("1.mp3", "Lanterns", "Neon Harbor", 200),
            song("2.m4a", "Lanterns (Official Music Video)", "neon harbor", 202),
            song("3.mp3", "LANTERNS [Lyrics]", "Neon Harbor feat. Guest", 199),
            song("4.mp3", "Lanterns (Live)", "Neon Harbor", 201),
            song("5.mp3", "Lanterns", "Neon Harbor", 260),
            song("6.mp3", "Intro", Song.UNKNOWN_ARTIST, 60),
            song("7.mp3", "Intro", Song.UNKNOWN_ARTIST, 60),
        )
        val group = DuplicateFinder.find(songs).single()
        assertEquals(DuplicateKind.Likely, group.kind)
        assertEquals(listOf("1.mp3", "2.m4a", "3.mp3"), group.copies.map { it.path }.sorted())
    }

    @Test
    fun aSongIsInOneGroupAtMostAndAMixedGroupSaysWhichCopiesSoundTheSame() {
        val a = song("a.mp3", "Song", "Artist", 180, hash = "same")
        val b = song("b.mp3", "Song", "Artist", 180, hash = "same")
        val c = song("c.mp3", "Song (Audio)", "Artist", 182, hash = "other")
        val group = DuplicateFinder.find(listOf(a, b, c)).single()
        assertEquals(DuplicateKind.Likely, group.kind)
        assertTrue(group.soundsIdenticalToAnother(a))
        assertTrue(group.soundsIdenticalToAnother(b))
        assertFalse(group.soundsIdenticalToAnother(c))
    }

    @Test
    fun theSuggestedCopyIsLosslessThenQualityThenInfoThenLikedThenInPlaylistsThenTheOldest() {
        fun suggest(vararg copies: Song, likes: Set<String> = emptySet()) =
            DuplicateFinder.find(copies.mapIndexed { i, c -> c.copy(audioHash = "h$i") }, likes = likes, playlistCounts = mapOf("content://t/inlist.mp3" to 2)).single().suggested.path

        assertEquals("song.flac", suggest(song("song.mp3", "S", "A", size = 7_200_000), song("song.flac", "S", "A", size = 1_000)))
        assertEquals("320.mp3", suggest(song("128.mp3", "S", "A", size = 2_880_000), song("320.mp3", "S", "A", size = 7_200_000)))
        assertEquals("tagged.mp3", suggest(song("bare.mp3", "S", "A"), song("tagged.mp3", "S", "A", album = "Album", year = 2001)))
        // 320 against about 290 kbps: the same quality as far as a file's size can tell, so the song info decides.
        assertEquals("tagged.mp3", suggest(song("bare.mp3", "S", "A", size = 7_200_000), song("tagged.mp3", "S", "A", size = 6_500_000, album = "Album")))
        assertEquals("liked.mp3", suggest(song("plain.mp3", "S", "A"), song("liked.mp3", "S", "A"), likes = setOf("content://t/liked.mp3")))
        assertEquals("inlist.mp3", suggest(song("plain.mp3", "S", "A"), song("inlist.mp3", "S", "A")))
        assertEquals("old.mp3", suggest(song("new.mp3", "S", "A", added = 9), song("old.mp3", "S", "A", added = 2)))
    }

    @Test
    fun aGroupKeptWholeIsNotOfferedAgainUntilAnotherCopyComes() {
        val a = song("a.mp3", "S", "A")
        val b = song("b.mp3", "S", "A")
        val kept = setOf(DuplicateFinder.signatureOf(listOf(b.uri, a.uri)))
        assertTrue(DuplicateFinder.find(listOf(a, b), kept).isEmpty())
        assertEquals(1, DuplicateFinder.find(listOf(a, b, song("c.mp3", "S", "A")), kept).size)
    }

    @Test
    fun titleKeyLeavesOutVideoExtrasAndPunctuation() {
        assertEquals("lanterns", DuplicateFinder.titleKey("Lanterns (Official Video)"))
        assertEquals("lanterns", DuplicateFinder.titleKey("Lanterns [HD]"))
        assertEquals("lanterns remastered", DuplicateFinder.titleKey("Lanterns - Remastered"))
        assertEquals("lanterns live at wembley", DuplicateFinder.titleKey("Lanterns (Live at Wembley)"))
        assertEquals("ąžuolų aidas", DuplicateFinder.titleKey("  Ąžuolų   aidas! "))
    }

    // ---- Capitals

    @Test
    fun titleCase() {
        for ((text, expected) in listOf(
            "THE SOUND OF SILENCE" to "The Sound of Silence",
            "don't stop me now" to "Don't Stop Me Now",
            "hip-hop hooray (live at the BBC)" to "Hip-Hop Hooray (Live at the BBC)",
            "ROCKY II - EYE OF THE TIGER" to "Rocky II - Eye of the Tiger",
            "SONG FOR DJ SHADOW FEAT. MC REN" to "Song for DJ Shadow feat. MC Ren",
            "WHAT IS IT FOR" to "What Is It For",
            "the  end" to "The End",
            "2PAC CALIFORNIA LOVE" to "2PAC California Love",
        )) assertEquals(text, expected, Capitalization.toTitleCase(text))
    }

    @Test
    fun suggestFixesCapitalsAndSmallLettersButLeavesMixedCaseAndShortCapitalNames() {
        assertEquals("Ocean Drive" to CaseReason.AllCaps, Capitalization.suggest("OCEAN DRIVE", isName = false))
        assertEquals("Daft Punk" to CaseReason.AllLower, Capitalization.suggest("daft punk", isName = true))
        assertEquals("Ocean Drive" to CaseReason.Spaces, Capitalization.suggest("Ocean  Drive ", isName = false))
        assertNull(Capitalization.suggest("iPhone Song", isName = false))
        assertNull(Capitalization.suggest("ABBA", isName = true))
        assertNull(Capitalization.suggest("AC/DC", isName = true))
        assertTrue(Capitalization.suggest("METALLICA", isName = true) != null)
        assertNull(Capitalization.suggest("OK", isName = false))
        assertNull(Capitalization.suggest("deadmau5", isName = true))
        assertNull(Capitalization.suggest("", isName = true))
    }

    @Test
    fun findGroupsSongsByTextAndANameSpelledTwoWaysTakesTheWellWrittenSpelling() {
        var n = 0
        fun t(title: String, artist: String, album: String = Song.UNKNOWN_ALBUM) = Song("content://t/${n++}", "${n}.mp3", title, artist, album)
        val fixes = Capitalization.find(
            listOf(
                t("ONE MORE TIME", "Daft Punk", "Discovery"),
                t("Aerodynamic", "Daft Punk", "Discovery"),
                t("Digital Love", "daft punk", "DISCOVERY"),
                t("INTRO", "Nova", "First"),
                t("INTRO", "Nova", "First"),
                t("Fine Title", Song.UNKNOWN_ARTIST, Song.UNKNOWN_ALBUM),
            ),
        )
        val artist = fixes.single { it.field == CaseField.Artist }
        assertEquals(listOf("daft punk", "Daft Punk", CaseReason.SpelledTwoWays, 1), listOf(artist.from, artist.to, artist.reason, artist.songs.size))
        val album = fixes.single { it.field == CaseField.Album }
        assertEquals("DISCOVERY" to "Discovery", album.from to album.to)
        val intro = fixes.single { it.from == "INTRO" }
        assertEquals(listOf("Intro", 2, CaseReason.AllCaps), listOf(intro.to, intro.songs.size, intro.reason))
        assertTrue(fixes.any { it.field == CaseField.Title && it.from == "ONE MORE TIME" && it.to == "One More Time" })
        assertFalse(fixes.any { it.from == Song.UNKNOWN_ARTIST || it.from == Song.UNKNOWN_ALBUM || it.from == "Fine Title" })

        val both = Capitalization.find(listOf(t("a", "NOVA BAND"), t("b", "NOVA BAND"), t("c", "nova band"))).filter { it.field == CaseField.Artist }
        assertEquals(listOf("NOVA BAND → Nova Band", "nova band → Nova Band"), both.map { "${it.from} → ${it.to}" }.sorted())
    }

    // ---- Organise files

    @Test
    fun organisePutsSongsInArtistAndAlbumFoldersAndSkipsTheOnesInPlace() {
        val inPlace = song("Kai Rivers/Waves/surf.mp3", "Surf", "Kai Rivers", album = "Waves")
        val loose = song("Downloads/new/ocean.mp3", "Ocean", "Kai Rivers", album = "Waves")
        val single = song("misc/lonely.mp3", "Lonely", "Nova")
        val compilation = song("x/01.mp3", "Hit", "Someone", album = "Summer Hits")
        val odd = song("y/a.mp3", "A", "AC/DC: Live?", album = "Back")
        val plan = FileOrganizer.plan(
            listOf(
                Triple(inPlace, "Kai Rivers", "Waves"),
                Triple(loose, "Kai Rivers", "Waves"),
                Triple(single, "Nova", null),
                Triple(compilation, "Various Artists", "Summer Hits"),
                Triple(odd, "AC/DC: Live?", "Back"),
            ),
            listOf(inPlace, loose, single, compilation, odd).map { it.path },
        ).associate { it.from to it.to }
        assertEquals(4, plan.size)
        assertEquals("Kai Rivers/Waves/ocean.mp3", plan[loose.path])
        assertEquals("Nova/lonely.mp3", plan[single.path])
        assertEquals("Various Artists/Summer Hits/01.mp3", plan[compilation.path])
        assertFalse(plan[odd.path]!!.substringBeforeLast('/').contains(Regex("[:?]"))) // names safe for folders
    }

    @Test
    fun organiseNeverOverwritesAndUsesAFolderAlreadyThereWithOtherCapitals() {
        val there = "daft punk/Discovery/track.mp3"
        val song = song("x/track.mp3", "One More Time", "Daft Punk", album = "Discovery")
        val move = FileOrganizer.plan(listOf(Triple(song, "Daft Punk", "Discovery")), listOf(there, song.path)).single()
        assertEquals("daft punk/Discovery/track (2).mp3", move.to)
        assertEquals(listOf("daft punk", "Discovery"), move.folders)
    }

    @Test
    fun flattenPutsEverySongRightInTheMusicFolderWithoutOverwriting() {
        val top = song("top.mp3", "Top", "Nova")
        val waves = song("Kai Rivers/Waves/ocean.mp3", "Ocean", "Kai Rivers", album = "Waves")
        val twin = song("Other/ocean.mp3", "Ocean Two", "Other")
        val lonely = song("Nova/lonely.mp3", "Lonely", "Nova")
        val plan = FileOrganizer.planFlat(listOf(top, waves, twin, lonely), listOf(top, waves, twin, lonely).map { it.path })
        val to = plan.associate { it.from to it.to }
        assertEquals(3, plan.size) // the one already in the music folder stays
        assertEquals("ocean.mp3", to[waves.path])
        assertEquals("ocean (2).mp3", to[twin.path])
        assertEquals("lonely.mp3", to[lonely.path])
        assertTrue(plan.all { it.folders.isEmpty() })
    }

    // ---- Hidden songs and kept groups in the library

    private val context = RuntimeEnvironment.getApplication()
    private val name = "tidy-test.db"

    @After
    fun cleanUp() {
        context.deleteDatabase(name)
    }

    @Test
    fun hiddenSongsAndKeptGroupsAreRememberedAndARemovedCopysThingsMoveToTheKeptOne() {
        LibraryDatabase(context, name).use { db ->
            val keep = song("keep.mp3", "S", "A")
            val copy = song("copy.mp3", "S", "A")
            val other = song("other.mp3", "O", "A")
            db.update(listOf(keep, copy, other), emptyList())
            db.setHidden(listOf(other.uri), 5)
            assertEquals(mapOf(other.uri to 5L), db.hiddenSongs())
            db.moveSong(other.uri, "content://t/moved.mp3")
            assertEquals(setOf("content://t/moved.mp3"), db.hiddenSongs().keys) // the mark follows a renamed file
            db.setHidden(listOf("content://t/moved.mp3"), null)
            assertTrue(db.hiddenSongs().isEmpty())

            db.addKeptDuplicate("a\nb", 7)
            assertEquals(mapOf("a\nb" to 7L), db.keptDuplicates())
            assertEquals(1, db.clearKeptDuplicates())

            db.setLiked(listOf(copy.uri), 3)
            val both = db.createPlaylist("Both", 1)
            db.setPlaylistSongs(both, listOf(keep.uri, copy.uri))
            val withCopy = db.createPlaylist("With a copy", 1)
            db.setPlaylistSongs(withCopy, listOf(other.uri, copy.uri))
            db.writableDatabase.insert("plays", null, ContentValues().apply { put("uri", copy.uri); put("played", 1L); put("listened", 1000L) })

            db.mergeSong(copy.uri, keep.uri)

            assertEquals(setOf(keep.uri), db.likes().keys)
            val lists = db.playlists().associateBy { it.name }
            assertEquals(listOf(keep.uri), lists.getValue("Both").uris) // each song once
            assertEquals(listOf(other.uri, keep.uri), lists.getValue("With a copy").uris) // took the copy's place
            assertEquals(listOf(keep.uri), db.plays().map { it.uri })
        }
    }

    // ---- Songs, album likes and pictures that left the library: forgotten 30 days after (as on the PC)

    @Test
    fun whatsKeptAboutSongsThatLeftIsForgottenAfter30DaysAndKeptIfTheyComeBack() {
        LibraryDatabase(context, name).use { db ->
            val here = song("here.mp3", "Here", "Nova", album = "Night")
            val gone = song("gone.mp3", "Gone", "Nova")
            val back = song("back.mp3", "Back", "Nova")
            db.update(listOf(here, gone, back), emptyList())
            db.setLiked(listOf(here.uri, gone.uri, back.uri), 1)
            db.addPlay(gone.uri, 1, 1000)
            db.setHidden(listOf(gone.uri), 1)
            val list = db.createPlaylist("Mix", 1)
            db.setPlaylistSongs(list, listOf(gone.uri, here.uri))
            db.setAlbumLiked("here album", 1)
            db.setAlbumLiked("gone album", 1)
            db.setPicture(PictureKind.Artist, "gone artist", "pic")
            db.setPicture(PictureKind.Album, "here album", "pic2")
            val keys = setOf("here album", "nova")
            val day = 24L * 60 * 60 * 1000
            val start = 1_000_000_000_000L

            db.update(emptyList(), listOf(gone.uri, back.uri)) // both leave (deleted, or another music folder)
            assertFalse(db.forgetGone(keys, start).any) // the clock starts
            assertFalse(db.forgetGone(keys, start + 29 * day).any)
            db.update(listOf(back), emptyList()) // back in time: keeps its like
            val report = db.forgetGone(keys, start + 31 * day)

            assertEquals(listOf(gone.uri), report.songs)
            assertEquals(1, report.albumLikes)
            assertEquals(1, report.pictures)
            assertEquals(setOf(here.uri, back.uri), db.likes().keys)
            assertTrue(db.plays().isEmpty())
            assertTrue(db.hiddenSongs().isEmpty())
            assertEquals(listOf(here.uri), db.playlists().single().uris)
            assertEquals(setOf("here album"), db.albumLikes().keys)
            assertEquals(listOf("here album"), db.pictures().map { it.key })
            assertFalse(db.forgetGone(keys, start + 90 * day).any) // nothing left waiting
        }
    }
}
