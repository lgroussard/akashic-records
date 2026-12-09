package com.akashicrecords.games.vers

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.random.Random

class VersRoundTest {
    private val a = VersPoem(1, "Loire", "Loire\nLe fleuve passe sous le pont\n\nEt la lumière tombe en grains\nOui")
    private val b = VersPoem(2, "Nuit", "La nuit déplie ses grandes ailes\nUn chat traverse la cour vide\nfin")
    private val c = VersPoem(3, "Pluie", "Il pleut sur les toits de Nantes\r\nLes gouttières chantent tout bas")
    private val short = VersPoem(4, "Court", "Un seul vers assez long ici\nnon")
    private val empty = VersPoem(5, "Vide", "")

    @Test
    fun usableLinesSkipShortBlankAndTitle() {
        assertEquals(listOf(1, 3), VersRound.usable(a))
        assertEquals(listOf(0, 1), VersRound.usable(c)) // \r\n split, no \r left
        assertEquals(listOf(0), VersRound.usable(short))
        assertTrue(VersRound.usable(empty).isEmpty())
    }

    @Test
    fun needsThreePoemsWithTwoLines() {
        assertFalse(VersRound.canPlay(listOf(a, b, short, empty)))
        assertTrue(VersRound.canPlay(listOf(a, b, c, short)))
        assertEquals(listOf(a, b, c), VersRound.eligible(listOf(a, short, b, empty, c)))
    }

    @Test
    fun questionHidesAUsableLineWithTwoDistinctDecoysFromOtherPoems() {
        val all = listOf(a, b, c, short)
        repeat(200) { seed ->
            val q = VersRound(Random(seed)).question(a, all)
            assertTrue(q.hidden in VersRound.usable(a))
            assertEquals(3, q.choices.size)
            assertEquals(3, q.choices.map { it.lowercase() }.toSet().size)
            assertTrue(q.answer in q.choices)
            val own = VersRound.lines(a.text).map { it.trim() }
            q.choices.filter { it != q.answer }.forEach { d ->
                assertFalse(d in own)
                assertTrue(d.isNotBlank())
            }
        }
    }

    @Test
    fun decoysPreferSimilarLengthAndNeverDuplicateTheAnswer() {
        val twin = VersPoem(6, "Écho", "Le fleuve passe sous le pont\nUne autre ligne bien longue")
        repeat(100) { seed ->
            val q = VersRound(Random(seed)).question(a, listOf(a, twin, b))
            // The twin's line is the same as one of the poem's: never offered as a decoy (only as the answer).
            val same = q.choices.filter { it == "Le fleuve passe sous le pont" }
            assertTrue(same.isEmpty() || (same.size == 1 && q.answer == same[0]))
            assertEquals(q.choices.size, q.choices.toSet().size)
        }
        // Lengths: two lines close to the answer, many far longer ones; the farthest are never drawn.
        val far = VersPoem(7, "Long", (0 until 10).joinToString("\n") { i -> "mot " + "x".repeat(56 + 4 * i) })
        val near = VersPoem(8, "Près", "Une ligne de longueur proche\nUne autre de longueur voisine")
        repeat(100) { seed ->
            val q = VersRound(Random(seed)).question(b, listOf(b, far, near))
            q.choices.filter { it != q.answer }.forEach { assertTrue(it.length < 4 + 56 + 4 * 4) }
        }
    }

    @Test
    fun roundHasFiveDifferentPoemsAtMost() {
        val many = (1..9).map { VersPoem(it, "T$it", "Première ligne du poème $it\nDeuxième ligne du poème $it") }
        val r = VersRound(Random(7)).round(many, emptyMap())
        assertEquals(5, r.size)
        assertEquals(5, r.map { it.poemId }.toSet().size)
        assertEquals(3, VersRound(Random(7)).round(listOf(a, b, c), emptyMap()).size)
    }

    @Test
    fun missedPoemsComeBackMoreOften() {
        val many = (1..10).map { VersPoem(it, "T$it", "Première ligne du poème $it\nDeuxième ligne du poème $it") }
        val misses = mapOf(3 to 3)
        var hits = 0
        val game = VersRound(Random(42))
        repeat(1000) { if (game.pickPoems(many, misses, 1).single().id == 3) hits++ }
        // Weight 7 of 16 (≈ 44 %) instead of 1 of 10.
        assertTrue("hits=$hits", hits in 350..530)
    }

    @Test
    fun recordAndPrefsRoundTrip() {
        var m = emptyMap<Int, Int>()
        m = VersRound.record(m, 4, right = false)
        m = VersRound.record(m, 4, right = false)
        m = VersRound.record(m, 9, right = false)
        m = VersRound.record(m, 9, right = true)
        repeat(5) { m = VersRound.record(m, 7, right = false) }
        assertEquals(mapOf(4 to 2, 7 to 3), m)
        assertEquals("4:2,7:3", VersRound.formatMisses(m))
        assertEquals(m, VersRound.parseMisses("4:2,7:3"))
        assertEquals(mapOf(1 to 3), VersRound.parseMisses("1:9,x:2,3:0,,5"))
        assertEquals(emptyMap<Int, Int>(), VersRound.parseMisses(null))
    }
}
