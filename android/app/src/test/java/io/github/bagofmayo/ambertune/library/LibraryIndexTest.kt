package io.github.bagofmayo.ambertune.library

import io.github.bagofmayo.ambertune.ui.AlbumSort
import io.github.bagofmayo.ambertune.ui.ArtistSort
import io.github.bagofmayo.ambertune.ui.BrowseOrder
import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

/** Albums and artists, by the desktop app's rules: these are its LibraryIndexTests, case for case where both apps have them. */
// Robolectric: the genres use Android's alphabet (ICU's, as Windows'), which plain JUnit doesn't have.
@org.junit.runner.RunWith(org.robolectric.RobolectricTestRunner::class)
class LibraryIndexTest {
    private var count = 0

    private fun song(
        title: String,
        artist: String,
        album: String = Song.UNKNOWN_ALBUM,
        number: Int = 0,
        folder: String = "Music",
        albumArtist: String = "",
        disc: Int = 0,
        year: Int = 0,
        cover: String = "",
    ) = Song(
        uri = "content://test/${count++}", path = "$folder/$artist - $title.mp3", title = title, artist = artist,
        album = album, albumArtist = albumArtist, track = number, disc = disc, year = year, cover = cover,
    )

    @Test
    fun albumsGroupByAlbumArtistAndTitleInTrackOrder() {
        val index = LibraryIndex.build(
            listOf(
                song("Second", "Queen", "Jazz", 2, year = 1978, cover = "jazz"),
                song("First", "Queen", "Jazz", 1, year = 1978),
                song("Other", "Queen", "News of the World", 1, year = 1977),
            ),
        )
        val jazz = index.albums.single { it.title == "Jazz" }
        assertEquals("Queen", jazz.artist)
        assertEquals(listOf("First", "Second"), jazz.songs.map { it.title })
        assertEquals(1978, jazz.year)
        assertEquals("jazz", jazz.cover)
        assertEquals(2, index.albums.size)
        assertEquals("queen\u001Fjazz", jazz.key) // the same key as on the PC
    }

    @Test
    fun untaggedCompilationWithDistinctTrackNumbersBecomesOneVariousArtistsAlbum() {
        val index = LibraryIndex.build(
            listOf(
                song("One", "Artist A", "Summer Hits", 1, folder = "Music/Hits"),
                song("Two", "Artist B", "Summer Hits", 2, folder = "Music/Hits"),
                song("Three", "Artist C", "Summer Hits", 3, folder = "Music/Hits"),
            ),
        )
        val album = index.albums.single()
        assertEquals(LibraryIndex.VARIOUS_ARTISTS, album.artist)
        assertEquals(3, album.songs.size)
    }

    @Test
    fun sameTitleByDifferentArtistsInOneFolderStaysSeparate() {
        val index = LibraryIndex.build(
            listOf(
                song("Bohemian Rhapsody", "Queen", "Greatest Hits", 1),
                song("Another One Bites the Dust", "Queen", "Greatest Hits", 2),
                song("Dancing Queen", "ABBA", "Greatest Hits", 1),
                song("Waterloo", "ABBA", "Greatest Hits", 2),
                song("No Numbers", "Someone", "Greatest Hits"),
            ),
        )
        assertEquals(listOf("ABBA", "Queen", "Someone"), index.albums.map { it.artist }.sorted())
        assertTrue(index.albums.all { it.title == "Greatest Hits" })
    }

    @Test
    fun albumSplitAcrossDiscFoldersIsMerged() {
        val index = LibraryIndex.build(
            listOf(
                song("Disc Two Opener", "Band", "Double Album", 1, folder = "Music/Band/Double Album/CD2", disc = 2),
                song("Opener", "Band", "Double Album", 1, folder = "Music/Band/Double Album/CD1", disc = 1),
                song("Closer", "Band", "Double Album", 2, folder = "Music/Band/Double Album/CD1", disc = 1),
            ),
        )
        val album = index.albums.single()
        assertEquals(listOf("Opener", "Closer", "Disc Two Opener"), album.songs.map { it.title })
        assertEquals(2, album.discs)
    }

    @Test
    fun songsWithoutAlbumShareOneUnknownAlbumListedLast() {
        val index = LibraryIndex.build(listOf(song("Loose One", "Artist A"), song("Loose Two", "Artist B"), song("Tagged", "Artist A", "Zebra")))
        assertEquals(listOf("Zebra", Song.UNKNOWN_ALBUM), index.albums.map { it.title })
        val unknown = index.albums.last()
        assertTrue(unknown.isUnknown)
        assertEquals(LibraryIndex.VARIOUS_ARTISTS, unknown.artist)
        assertSame(unknown, index.album(LibraryIndex.UNKNOWN_ALBUM_KEY))
    }

    @Test
    fun artistNamesSplitFeaturedArtistsOnly() {
        val cases = listOf(
            Triple("Artist A feat. Artist B", "Song", listOf("Artist A", "Artist B")),
            Triple("Artist A ft. B & C", "Song", listOf("Artist A", "B", "C")),
            Triple("Artist A", "Song (feat. Guest)", listOf("Artist A", "Guest")),
            Triple("Artist A featuring B", "Song [ft. C]", listOf("Artist A", "B", "C")),
            Triple("Justice", "Neverender (Starring Tame Impala)", listOf("Justice", "Tame Impala")),
            Triple("Justice starring Tame Impala", "Neverender", listOf("Justice", "Tame Impala")),
            Triple("Justice", "Neverender [STARRING Tame Impala & Guest]", listOf("Justice", "Tame Impala", "Guest")),
            Triple("Artist A Ft B", "Song (Featured C)", listOf("Artist A", "B", "C")),
            Triple("Daft Punk", "Lift", listOf("Daft Punk")),
            Triple("AC/DC", "Thunderstruck", listOf("AC/DC")),
            Triple("Simon & Garfunkel", "The Boxer", listOf("Simon & Garfunkel")),
        )
        for ((artist, title, expected) in cases) assertEquals("$artist / $title", expected, LibraryIndex.artistNames(song(title, artist)))
        assertEquals("Justice", LibraryIndex.mainArtist(song("Song", "Justice (Starring Tame Impala)")))
        assertEquals(Song.UNKNOWN_ARTIST, LibraryIndex.mainArtist(song("Song", " ")))
    }

    @Test
    fun artistsIncludeFeaturesAndListTheirOwnAlbumsNewestFirst() {
        val feature = song("Duet", "Star feat. Guest", "Star Album", 3, year = 2020)
        val index = LibraryIndex.build(listOf(song("Old", "Star", "Debut", 1, year = 2010), song("New", "Star", "Star Album", 1, year = 2020), feature))

        val star = index.artistNamed("star")!!
        assertEquals(listOf("Star Album", "Debut"), star.albums.map { it.title })
        assertEquals(3, star.songs.size)
        assertEquals(2, star.albumCount)

        val guest = index.artistNamed("Guest")!!
        assertEquals(listOf(feature), guest.songs)
        assertTrue(guest.albums.isEmpty()) // only featured: not one of their albums...
        val appearance = guest.featuredAlbums.single() // ...but the album they're featured on, with just their song
        assertEquals(Triple("Star Album", "Star", true), Triple(appearance.title, appearance.artist, appearance.source != null))
        assertEquals(listOf(feature), appearance.songs)
        assertEquals("Star Album", index.albumOf(feature.uri)!!.title)
    }

    @Test
    fun anArtistsPageSplitsTheirAlbumsTheAlbumsTheyreFeaturedOnAndSongsWithoutAnAlbum() {
        val solo = song("Solo", "Kai", "Sunset", 1, year = 2020)
        val demo = song("Demo", "Kai")
        val harbor = song("Harbor Lights (feat. Kai)", "Neon", "Night Signals", 3, year = 2021)
        val static = song("Static Hearts", "Neon", "Night Signals", 2, year = 2021)
        val rain = song("Summer Rain (Starring Kai)", "Luna")
        val duet = song("Duet", "Velvet feat. Kai", "Mixtape", 1, year = 2019, albumArtist = "Velvet")
        val cut = song("Kai's Cut", "Kai", "Mixtape", 2, year = 2019, albumArtist = "Velvet")
        val all = listOf(solo, demo, harbor, static, rain, duet, cut)
        val index = LibraryIndex.build(all)

        val kai = index.artistNamed("Kai")!!
        assertEquals(listOf("Sunset", "Mixtape", Song.UNKNOWN_ALBUM), kai.albums.map { it.title })
        assertEquals(listOf(duet, cut), kai.albums[1].songs)
        assertTrue(kai.albums.last().isUnknown)
        assertEquals(listOf(demo), kai.albums.last().songs)
        assertEquals(2, kai.albumCount)
        assertEquals(6, kai.songs.size)

        assertEquals(listOf("Night Signals", Song.UNKNOWN_ALBUM), kai.featuredAlbums.map { it.title })
        val night = kai.featuredAlbums[0]
        assertEquals("Neon", night.artist)
        assertEquals(listOf(harbor), night.songs)
        assertSame(index.albumOf(harbor.uri), night.source)
        assertEquals("Luna", kai.featuredAlbums.last().artist)

        // Every tile can be opened again after a rebuild (an opened page stays open).
        val tiles = kai.albums + kai.featuredAlbums
        val rebuilt = LibraryIndex.build(all)
        for (tile in tiles) assertEquals(tile.title, rebuilt.album(tile.key)?.title)
        assertEquals(tiles.size, tiles.map { it.key }.distinct().size)

        assertSame(index.albumOf(static.uri), index.artistNamed("Neon")!!.albums.single())
        val luna = index.artistNamed("Luna")!!
        assertTrue(luna.albums.single().isUnknown)
        assertEquals(0, luna.albumCount)
    }

    @Test
    fun anAlbumCreditedToTheArtistStaysTheirs() {
        val index = LibraryIndex.build(listOf(song("Intro (feat. Kai)", "Someone", "Kai Presents", 1, albumArtist = "Kai")))
        val kai = index.artistNamed("Kai")!!
        assertEquals("Kai Presents", kai.albums.single().title)
        assertTrue(kai.featuredAlbums.isEmpty())
    }

    @Test
    fun anArtistsAlbumHoldsAllTheirSongsWithThatAlbumName() {
        val a = song("A", "Chris Christodoulou", "DLC1", 1, albumArtist = "DLC1")
        val b = song("B", "Chris Christodoulou", "DLC1", 2)
        val c = song("C", "Chris Christodoulou", "DLC1", 3)
        val solo = song("Solo Song", "Chris Christodoulou", "Solo", 1)
        val index = LibraryIndex.build(listOf(a, b, c, solo))

        assertEquals(2, index.albums.count { it.title == "DLC1" })
        val chris = index.artistNamed("Chris Christodoulou")!!
        val dlc = chris.albums.single { it.title == "DLC1" }
        assertEquals(listOf(a, b, c), dlc.songs)
        assertSame(dlc, index.album(dlc.key))
        assertSame(index.albumOf(solo.uri), chris.albums.single { it.title == "Solo" })
    }

    @Test
    fun artistsSortIgnoringTheWithUnknownArtistLast() {
        val index = LibraryIndex.build(
            listOf(song("a", Song.UNKNOWN_ARTIST), song("b", "The Beatles"), song("c", "Adele"), song("d", "Coldplay"), song("e", "beatles tribute")),
        )
        assertEquals(listOf("Adele", "The Beatles", "beatles tribute", "Coldplay", Song.UNKNOWN_ARTIST), index.artists.map { it.name })
        assertTrue(index.artists.last().isUnknown)
    }

    @Test
    fun theTabsOrdersKeepUnknownLast() {
        val songs = listOf(
            song("1", "Zed", "Alpha", 1, year = 1999),
            song("2", "Zed", "Alpha", 2, year = 1999),
            song("3", "Amy", "Beta", 1, year = 2024),
            song("4", "Amy"),
            song("5", "Bo", "Gamma", 1, year = 2010),
        )
        val index = LibraryIndex.build(songs)
        val plays = mapOf(songs[4].uri to 5, songs[0].uri to 2, songs[1].uri to 2, songs[3].uri to 9)
        assertEquals(listOf("Alpha", "Beta", "Gamma", Song.UNKNOWN_ALBUM), BrowseOrder.albums(index.albums, AlbumSort.Title, plays).map { it.title })
        assertEquals(listOf("Beta", "Gamma", "Alpha", Song.UNKNOWN_ALBUM), BrowseOrder.albums(index.albums, AlbumSort.Year, plays).map { it.title })
        assertEquals(listOf("Beta", "Gamma", "Alpha", Song.UNKNOWN_ALBUM), BrowseOrder.albums(index.albums, AlbumSort.Artist, plays).map { it.title })
        // Most played: Gamma 5, Alpha 4, Beta 0; the Unknown Album (9) still last.
        assertEquals(listOf("Gamma", "Alpha", "Beta", Song.UNKNOWN_ALBUM), BrowseOrder.albums(index.albums, AlbumSort.MostPlayed, plays).map { it.title })

        assertEquals(listOf("Amy", "Zed", "Bo"), BrowseOrder.artists(index.artists, ArtistSort.MostSongs, plays).map { it.name })
        assertEquals(listOf("Amy", "Bo", "Zed"), BrowseOrder.artists(index.artists, ArtistSort.Name, plays).map { it.name })
        assertEquals(listOf("Amy", "Bo", "Zed"), BrowseOrder.artists(index.artists, ArtistSort.MostPlayed, plays).map { it.name })
    }

    @Test
    fun theTabsOrdersTurnRoundWithUnknownStillLast() {
        val songs = listOf(
            song("1", "Zed", "Alpha", 1, year = 1999),
            song("2", "Zed", "Alpha", 2, year = 1999),
            song("3", "Amy", "Beta", 1, year = 2024),
            song("4", "Amy"),
            song("5", "Bo", "Gamma", 1, year = 2010),
            song("6", "Cy", "Delta", 1), // no year
        )
        val index = LibraryIndex.build(songs)
        val plays = mapOf(songs[4].uri to 5, songs[0].uri to 2, songs[1].uri to 2, songs[3].uri to 9)
        fun albums(sort: AlbumSort, descending: Boolean) = BrowseOrder.albums(index.albums, sort, plays, descending).map { it.title }
        fun artists(sort: ArtistSort, descending: Boolean) = BrowseOrder.artists(index.artists, sort, plays, descending).map { it.name }
        // Each order starts its own way: A to Z, newest first, most played first.
        assertTrue(!AlbumSort.Title.startsDescending && AlbumSort.Year.startsDescending && AlbumSort.MostPlayed.startsDescending)
        assertTrue(ArtistSort.MostSongs.startsDescending && !ArtistSort.Name.startsDescending)
        assertEquals(listOf("Gamma", "Delta", "Beta", "Alpha", Song.UNKNOWN_ALBUM), albums(AlbumSort.Title, descending = true))
        assertEquals(listOf("Beta", "Gamma", "Alpha", "Delta", Song.UNKNOWN_ALBUM), albums(AlbumSort.Year, descending = true))
        // Oldest first: albums without a year still after those with one.
        assertEquals(listOf("Alpha", "Gamma", "Beta", "Delta", Song.UNKNOWN_ALBUM), albums(AlbumSort.Year, descending = false))
        // Artist Z to A: Zed, Cy, Bo, Amy.
        assertEquals(listOf("Alpha", "Delta", "Gamma", "Beta", Song.UNKNOWN_ALBUM), albums(AlbumSort.Artist, descending = true))
        // Least played first: Beta and Delta 0 (by title), Alpha 4, Gamma 5.
        assertEquals(listOf("Beta", "Delta", "Alpha", "Gamma", Song.UNKNOWN_ALBUM), albums(AlbumSort.MostPlayed, descending = false))
        assertEquals(listOf("Zed", "Cy", "Bo", "Amy"), artists(ArtistSort.Name, descending = true))
        // Fewest songs first: Bo and Cy 1 (by name), Amy and Zed 2.
        assertEquals(listOf("Bo", "Cy", "Amy", "Zed"), artists(ArtistSort.MostSongs, descending = false))
    }
}
