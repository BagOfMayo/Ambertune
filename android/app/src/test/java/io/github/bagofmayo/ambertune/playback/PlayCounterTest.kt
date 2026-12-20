package io.github.bagofmayo.ambertune.playback

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** When a song counts as played: the desktop app's rule (PlayHistoryService). */
class PlayCounterTest {
    @Test
    fun aSongCountsAfterHalfItsLengthOrFourMinutes() {
        assertEquals(90_000, PlayCounter.neededFor(180_000))
        assertEquals(240_000, PlayCounter.neededFor(20 * 60_000))
        assertEquals(30_000, PlayCounter.neededFor(0)) // length not known
    }

    @Test
    fun itCountsOnceAndAgainWhenPlayedAgain() {
        val counter = PlayCounter()
        counter.begin("song", 180_000, now = 1)
        repeat(89) { assertFalse(counter.listen(1000)) }
        assertTrue(counter.listen(1000)) // 90 s: a play
        assertFalse(counter.listen(60_000)) // still the same play
        assertEquals(150_000, counter.listenedMs)
        counter.begin("song", 180_000, now = 2) // repeat: a new play
        assertFalse(counter.counted)
        assertTrue(counter.listen(90_000))
    }

    @Test
    fun aListenPickedUpAfterAClosedAppIsntCountedTwice() {
        val counter = PlayCounter()
        counter.resume("song", 180_000, startedAt = 5, listenedMs = 100_000, playId = 7)
        assertTrue(counter.counted)
        assertFalse(counter.listen(10_000))
        assertEquals(110_000, counter.listenedMs)

        counter.resume("song", 180_000, startedAt = 5, listenedMs = 60_000, playId = -1)
        assertFalse(counter.counted)
        assertTrue(counter.listen(30_000)) // 90 s in all, over two sittings
        assertFalse(PlayCounter().listen(1000)) // nothing playing
    }

    @Test
    fun whatIsSavedOfAListen_StartsAtNothing_AndAResumedOneHoldsWhatWasSaved() {
        val counter = PlayCounter()
        counter.begin("a", 200_000, 1_000)
        assertEquals(0, counter.savedMs)
        counter.savedMs = 30_000
        counter.begin("b", 200_000, 2_000)
        assertEquals(0, counter.savedMs) // a new listen
        counter.resume("b", 200_000, 2_000, 120_000, playId = 7)
        assertEquals(120_000, counter.savedMs) // a counted play: its time was saved
        counter.resume("b", 200_000, 2_000, 40_000, playId = -1, shortSaved = 30_000)
        assertEquals(30_000, counter.savedMs) // short listening saved so far
    }

    @Test
    fun aLiveListen_AddsWhatWasHeardSinceTheNumbersWereWorkedOut() {
        val then = io.github.bagofmayo.ambertune.library.LiveListen("a", 1_000, 0, listenedMs = 40_000, savedMs = 30_000)
        // The same listen: what wasn't saved then (10 s), and what was heard since (5 s).
        assertEquals(15_000, then.copy(listenedMs = 45_000).since(then))
        // Saved meanwhile (the numbers aren't read again yet): still the same.
        assertEquals(15_000, then.copy(listenedMs = 45_000, savedMs = 45_000).since(then))
        // Another listen (or none then): all of it.
        assertEquals(8_000, then.copy(startedAt = 9_000, listenedMs = 8_000, savedMs = 0).since(then))
        assertEquals(8_000, then.copy(listenedMs = 8_000).since(null))
        assertTrue(then.sameListen(then.copy(listenedMs = 99)))
        assertFalse(then.sameListen(then.copy(uri = "b")))
    }
}
