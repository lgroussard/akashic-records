package com.akashicrecords.games.learn

import com.akashicrecords.data.LearnCard
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate
import kotlin.random.Random

class LearnEngineTest {
    private val today = LocalDate.of(2026, 12, 9)
    private val now = "2026-12-09T10:00:00.0000000"

    private fun card(key: String, due: String?, reps: Int = 0, lapses: Int = 0, interval: Double = 0.0, lastSeen: String? = null) =
        LearnCard(Game = "mots", ItemKey = key, Due = due, Reps = reps, Lapses = lapses, IntervalDays = interval, LastSeen = lastSeen, UpdatedAt = now)

    @Test
    fun rightAnswersSpreadOut() {
        var c = LearnScheduler.review(null, "mots", "a", true, today, now)
        assertEquals("2026-12-10", c.Due)
        assertEquals(1, c.Reps)
        c = LearnScheduler.review(c, "mots", "a", true, LocalDate.of(2026, 12, 10), now)
        assertEquals("2026-12-13", c.Due)
        val ease = c.Ease
        c = LearnScheduler.review(c, "mots", "a", true, LocalDate.of(2026, 12, 13), now)
        assertEquals(3.0 * ease, c.IntervalDays, 1e-9)
        assertTrue(c.Ease <= LearnScheduler.MAX_EASE)
    }

    @Test
    fun wrongAnswerComesBackTodayAndLowersEase() {
        val start = card("a", "2026-12-09", reps = 3, interval = 10.0).copy(Ease = 2.5)
        val c = LearnScheduler.review(start, "mots", "a", false, today, now)
        assertEquals("2026-12-09", c.Due)
        assertEquals(0, c.Reps)
        assertEquals(1, c.Lapses)
        assertEquals(2.3, c.Ease, 1e-9)
        var e = c
        repeat(10) { e = LearnScheduler.review(e, "mots", "a", false, today, now) }
        assertEquals(LearnScheduler.MIN_EASE, e.Ease, 1e-9)
    }

    @Test
    fun practiceAheadDoesNotMoveTheSchedule() {
        val start = card("a", "2026-12-20", reps = 2, interval = 3.0)
        val c = LearnScheduler.review(start, "mots", "a", true, today, now)
        assertEquals("2026-12-20", c.Due)
        assertEquals(2, c.Reps)
        assertEquals(now, c.LastSeen)
    }

    @Test
    fun intervalIsCapped() {
        val start = card("a", "2026-12-09", reps = 5, interval = 300.0).copy(Ease = 3.0)
        assertEquals(LearnScheduler.MAX_INTERVAL, LearnScheduler.review(start, "mots", "a", true, today, now).IntervalDays, 1e-9)
    }

    @Test
    fun urgencyOrdersDueMissedNewAndLater() {
        assertEquals(1, LearnScheduler.urgency(null, today))
        assertEquals(2, LearnScheduler.urgency(card("a", "2026-12-01"), today))
        assertEquals(3, LearnScheduler.urgency(card("a", "2026-12-09", lapses = 2), today))
        assertEquals(0, LearnScheduler.urgency(card("a", "2026-12-30"), today))
    }

    @Test
    fun pickerTakesDueFirstThenNewThenNothing() {
        val keys = listOf("due", "new", "later")
        val cards = mapOf("due" to card("due", "2026-12-08", lapses = 1), "later" to card("later", "2027-01-01", reps = 2))
        assertEquals("due", LearnPicker.next(keys, cards, today, random = Random(1))!!.key)
        val p = LearnPicker.next(keys, cards, today, recent = listOf("due"), random = Random(1))!!
        assertEquals("new", p.key)
        assertTrue(p.isNew)
        assertNull(LearnPicker.next(listOf("later"), cards, today))
    }

    @Test
    fun masteredItemsAreNotDueAgainByDefault() {
        val mastered = card("mastered", "2026-12-09", reps = 2)
        assertNull(LearnPicker.next(listOf("mastered"), mapOf("mastered" to mastered), today, newPerDay = 0))
        assertEquals(0, LearnPicker.leftToday(listOf("mastered"), mapOf("mastered" to mastered), today, newPerDay = 0))
        assertEquals("mastered", LearnPicker.next(
            listOf("mastered"), mapOf("mastered" to mastered), today, newPerDay = 0, repeatCorrect = true,
        )!!.key)

        val missed = card("missed", "2026-12-09", lapses = 1)
        assertEquals("missed", LearnPicker.next(listOf("missed"), mapOf("missed" to missed), today, newPerDay = 0)!!.key)
    }

    @Test
    fun newItemsAreLimitedPerDay() {
        val keys = (1..20).map { "k$it" }
        val seen = (1..3).associate { "k$it" to card("k$it", "2026-12-10", reps = 1, interval = 1.0, lastSeen = now) }
        assertEquals(3, LearnScheduler.introducedToday(seen.values, today))
        assertNull(LearnPicker.next(keys, seen, today, newPerDay = 3))
        assertNotNull(LearnPicker.next(keys, seen, today, newPerDay = 4))
        assertEquals(1, LearnPicker.leftToday(keys, seen, today, newPerDay = 4))
    }

    @Test
    fun repeatCorrectNeverBringsNewItemsPastTheDailyLimit() {
        val keys = (1..20).map { "k$it" }
        val mastered = card("k1", "2026-12-09", reps = 2, interval = 3.0, lastSeen = now)
        val new = LearnPicker.next(keys, mapOf("k1" to mastered), today, newPerDay = 0, repeatCorrect = true)
        assertEquals("k1", new!!.key)
        assertFalse(new.isNew)

        val notDue = card("k1", "2026-12-10", reps = 2, interval = 3.0, lastSeen = now)
        assertNull(LearnPicker.next(keys, mapOf("k1" to notDue), today, newPerDay = 0, repeatCorrect = true))
    }

    @Test
    fun dictionaryCardsWaitForTheEndOfDayMessage() {
        // Few words left: every fourth step.
        assertTrue(LearnPicker.dictionaryTurn(words = 30, left = 5, steps = 3, low = 20))
        assertFalse(LearnPicker.dictionaryTurn(words = 30, left = 5, steps = 2, low = 20))
        // Plenty left: never.
        assertFalse(LearnPicker.dictionaryTurn(words = 300, left = 25, steps = 3, low = 20))
        // Today's words done: the game ends instead of offering extra rounds.
        repeat(8) { assertFalse(LearnPicker.dictionaryTurn(words = 30, left = 0, steps = it, low = 20)) }
        // No words of your own: the dictionary every step.
        assertTrue(LearnPicker.dictionaryTurn(words = 0, left = 0, steps = 0, low = 20))
    }

    @Test
    fun pickerNeverRepeatsTheLastItemWhenThereIsAnother() {
        val keys = listOf("a", "b")
        val cards = keys.associateWith { card(it, "2026-12-01", lapses = 1) }
        repeat(50) { assertEquals("b", LearnPicker.next(keys, cards, today, recent = listOf("a"), random = Random(it))!!.key) }
        // Alone, it may come back.
        assertEquals("a", LearnPicker.next(listOf("a"), cards, today, recent = listOf("a"))!!.key)
    }

    @Test
    fun wrongAnswerMakesTheCardDueAgainToday() {
        val c = LearnScheduler.review(card("a", "2026-12-09", reps = 2, interval = 3.0), "mots", "a", false, today, now)
        assertTrue(LearnScheduler.isDue(c, today))
        assertFalse(LearnScheduler.isNew(c))
    }

    @Test
    fun foldAndWholeWords() {
        assertEquals("ble dur ecrase", Fold.of("  Blé  DUR écrasé "))
        assertTrue(Fold.containsWord("Faire revenir les oignons, puis déglacer au vin.", "déglacer"))
        assertTrue(Fold.containsWord("200 g de pois chiches cuits", "pois chiche"))
        assertTrue(Fold.containsWord("Ajouter le TAHINI", "tahini"))
        assertFalse(Fold.containsWord("des cuminées", "cumin"))
        assertFalse(Fold.containsWord("anything", "al"))
    }

    @Test
    fun decoysAreDistinctNearInLengthAndNeverTheAnswer() {
        val pool = listOf("Éphémère", "ephemere", "durable", "qui dure peu de temps, très peu", "court", "x".repeat(80), "bref", "BREF", "fugace", "passager", "momentané")
        repeat(30) { seed ->
            val d = Decoys.pick("Éphémère", pool, 2, Random(seed))
            assertEquals(2, d.size)
            assertTrue(d.none { Fold.of(it) == "ephemere" })
            assertEquals(2, d.map { Fold.of(it) }.toSet().size)
            assertTrue(d.none { it.length == 80 })
        }
        assertTrue(Decoys.pick("a", listOf("a", "A"), 2).isEmpty())
    }

    @Test
    fun groupedDecoysPreferTheSameCategory() {
        data class W(val t: String, val c: Int)
        val pool = listOf(W("Alien", 0), W("Brazil", 0), W("Dune", 3), W("Akira", 2), W("Heat", 0))
        repeat(20) { seed ->
            val d = Decoys.pickGrouped(W("Heat", 0), pool, 2, { it.t }, { it.c }, Random(seed))
            assertEquals(setOf("Alien", "Brazil"), d.map { it.t }.toSet())
        }
        val few = Decoys.pickGrouped(W("Dune", 3), pool, 2, { it.t }, { it.c }, Random(1))
        assertEquals(2, few.size)
        assertTrue(few.none { it.t == "Dune" })
    }
}
