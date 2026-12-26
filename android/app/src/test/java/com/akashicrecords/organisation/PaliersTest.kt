package com.akashicrecords.organisation

import com.akashicrecords.data.ProjectTask
import com.akashicrecords.data.TransitionStep
import com.akashicrecords.journaux.dateIso
import java.time.LocalDate
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

// The same cases as the desktop's (Storage.SmokeTest): the two devices must decide alike.
class PaliersTest {
    private val today = LocalDate.of(2026, 12, 26)
    private fun iso(daysFromNow: Long) = dateIso(today.plusDays(daysFromNow))
    private fun t(id: Int, stage: Boolean = false, of: Int? = null, done: Boolean = false) = ProjectTask(Id = id, ProjectId = 1, Text = "t$id", IsDone = done, SortOrder = id, IsStage = stage, StageId = of)
    private fun s(id: Int, addedDaysAgo: Long = 30, done: Boolean = false, fact: Boolean = false) =
        TransitionStep(Id = id, TransitionId = 1, Text = "p$id", IsDone = done, SortOrder = id, CreatedAt = iso(-addedDaysAgo), DoneAt = if (done) iso(-21) else null, IsFact = fact)

    @Test fun stages() {
        assertTrue(ProjectStages.of(listOf(t(1), t(2))).isEmpty())
        assertEquals(2, ProjectStages.next(listOf(t(1, done = true), t(2)))?.Id)
        val lines = listOf(t(1, done = true), t(2, stage = true), t(3, stage = true), t(4, of = 3), t(5, of = 99, done = true), t(6, stage = true))
        val stages = ProjectStages.of(lines)
        assertEquals(listOf(1, 5), stages[0].tasks.map { it.Id })
        assertEquals(listOf("fini", "0 sur 1", "pas découpé"), stages.map { it.progress })
        assertEquals("étape 2 sur 3", ProjectStages.where(stages))
        assertEquals(4, ProjectStages.next(lines)?.Id)
        assertEquals(1f / 3, projectShare(lines), 0.001f)
        assertNull(ProjectStages.next(lines.map { if (it.Id == 4) it.copy(IsDone = true) else it }))
    }

    @Test fun sinceWhen() {
        val home = s(1, 90, done = true); val work = s(2, 90)
        assertEquals("depuis 3 semaines", Paliers.forHowLong(Paliers.startedAt(listOf(home, work), work), today))
        assertEquals("depuis septembre", Paliers.heldSince(LocalDate.of(2026, 9, 3), today))
        assertEquals("depuis septembre 2025", Paliers.heldSince(LocalDate.of(2025, 9, 3), today))
        assertEquals("depuis le 1er décembre", Paliers.heldSince(LocalDate.of(2026, 12, 1), today))
    }

    @Test fun theCardNeverNags() {
        val home = s(1, 90, done = true)
        fun ask(day: Long, vararg all: List<TransitionStep>) = Paliers.toAsk(all.toList(), today.plusDays(day))
        assertEquals(2, ask(0, listOf(home, s(2, 90)))?.step?.Id)
        assertNull(ask(0, listOf(s(3, 3))))
        assertNull(ask(0, listOf(s(4, fact = true))))
        assertNull(ask(0, listOf(home)))
        val work = Paliers.asked(s(2, 90), iso(0))
        assertTrue(ask(0, listOf(home, work))!!.alreadyShown)
        val theatre = s(5)
        assertNull(ask(1, listOf(home, work), listOf(theatre)))
        assertNull(ask(6, listOf(home, work), listOf(theatre)))
        assertEquals(5, ask(7, listOf(home, work), listOf(theatre))?.step?.Id)
        assertNull(ask(7, listOf(home, work)))
        assertEquals(2, ask(14, listOf(home, work))?.step?.Id)
        assertNull(ask(60, listOf(home, work), listOf(Paliers.asked(theatre, iso(7))))) // ignored twice: silent
    }

    @Test fun answersAndOffers() {
        fun offer(st: TransitionStep, day: Long) = Paliers.offer(st, today.plusDays(day))
        val once = Paliers.answered(Paliers.asked(s(2), iso(0)), Paliers.NO_LONGER, iso(0))
        assertEquals(false, once.AskOpen)
        assertEquals(Paliers.Offer.None, offer(Paliers.answered(once, Paliers.NO_LONGER, iso(1)), 1))
        val twice = Paliers.answered(once, Paliers.NO_LONGER, iso(14))
        assertEquals(Paliers.Offer.Next, offer(twice, 14))
        assertEquals(Paliers.Offer.None, offer(Paliers.declined(twice, iso(14)), 14))
        val often = Paliers.answered(twice, Paliers.OFTEN, iso(20))
        assertEquals(Paliers.Offer.None, offer(often, 79))
        assertEquals(Paliers.Offer.Split, offer(often, 80))
    }
}
