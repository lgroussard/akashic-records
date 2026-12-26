package com.akashicrecords.references

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.random.Random

/** « Séance de croquis »: which pictures come, and the time of each. Same cases as the PC (Storage.SmokeTest). */
class SketchRulesTest {
    private val seen = mapOf(1 to "2026-12-20T10:00:00", 2 to "2026-12-01T10:00:00", 3 to "2026-12-20T18:00:00", 4 to "2026-11-05T09:00:00")

    private fun pick(count: Int, seed: Int, ids: List<Int> = (1..6).toList()) = SketchDraw.pick(ids, { seen[it] }, count, Random(seed))

    @Test
    fun neverSeenFirstThenLongestAgo() = repeat(50) { seed ->
        assertEquals(setOf(5, 6), pick(2, seed).toSet())
        assertEquals(setOf(5, 6, 4), pick(3, seed).toSet())
        assertEquals(setOf(5, 6, 4, 2), pick(4, seed).toSet())
    }

    @Test
    fun chanceDecidesWithinADayAndForTheOrder() {
        // 1 and 3 were seen the same day, at different times: either may come.
        assertEquals(setOf(1, 3), (0 until 60).map { s -> (pick(5, s).toSet() - setOf(5, 6, 4, 2)).single() }.toSet())
        assertEquals(setOf(listOf(5, 6), listOf(6, 5)), (0 until 60).map { pick(2, it) }.toSet())
    }

    @Test
    fun neverTwiceAndNoMoreThanThereAre() {
        assertEquals((1..6).toList(), pick(50, 1).sorted())
        assertTrue(pick(0, 1).isEmpty())
        assertTrue(pick(10, 1, emptyList()).isEmpty())
    }

    @Test
    fun texts() {
        assertEquals("10 images de 2 min : 20 minutes", SketchDraw.planText(10, 120))
        assertEquals("1 image de 30 s : 30 secondes", SketchDraw.planText(1, 30))
        assertEquals("2 images de 30 s : 1 minute", SketchDraw.planText(2, 30))
        assertEquals("5 images de 30 s : 2 min 30 s", SketchDraw.planText(5, 30))
        assertEquals("4 images dans ces tableaux : la séance en montrera 4, sans répétition.", SketchDraw.poolText(4, 10))
        assertEquals("Aucune image dans ces tableaux.", SketchDraw.poolText(0, 10))
        assertTrue(SketchDraw.poolText(43, 10).startsWith("43 images dans ces tableaux. Celles"))
    }

    @Test
    fun theTimeRunsPausesAndStartsAgain() {
        var now = 5_000L
        val t = SketchTimer(120) { now }
        assertEquals("2:00", t.text)
        now += 48_000
        assertEquals("1:12", t.text)
        assertEquals(0.4f, t.fraction, 0.001f)
        t.pause()
        now += 600_000
        assertEquals("1:12", t.text) // a pause takes nothing
        t.pause()
        assertEquals(48_000, t.elapsed)
        t.resume(); t.resume()
        now += 71_500
        assertEquals("0:01", t.text)
        assertFalse(t.done)
        now += 10_000
        assertTrue(t.done)
        assertEquals("0:00", t.text)
        assertEquals(1f, t.fraction, 0f)
        t.restart()
        assertEquals("2:00", t.text)
        now += 1_000
        assertEquals(1_000, t.elapsed)
        t.pause(); t.restart()
        now += 1_000
        assertTrue(t.paused && t.elapsed == 0L) // still paused on the next picture
    }

    @Test
    fun aScreenMadeAgainKeepsTheTimeGone() {
        var now = 0L
        val t = SketchTimer(30, spent = 12_000) { now }
        assertEquals("0:18", t.text)
        now += 18_000
        assertTrue(t.done)
    }
}
