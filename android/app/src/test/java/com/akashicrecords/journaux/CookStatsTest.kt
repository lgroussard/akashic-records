package com.akashicrecords.journaux

import com.akashicrecords.data.CookLog
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import java.time.LocalDate

class CookStatsTest {
    private val today = LocalDate.of(2026, 12, 9)
    private fun log(recipe: Int, at: String) = CookLog(RecipeId = recipe, CookedAt = at, Minutes = 30, CreatedAt = at)

    private val logs = listOf(
        log(1, "2026-11-02T19:00:00.0000000+01:00"),
        log(1, "2026-11-14T20:15:00.0000000+01:00"),
        log(1, "2026-12-08T12:00:00.0000000+01:00"), // in the week of Monday 7 December
        log(2, "2025-03-01T12:00:00"),
    )

    @Test
    fun cardLine() {
        val s = CookStats.summaries(logs)
        assertEquals("Cuisinée 3× · 8 déc.", CookStats.cardLine(s[1], today))
        assertEquals("Cuisinée 1× · 1 mars 2025", CookStats.cardLine(s[2], today))
        assertEquals("Jamais testée", CookStats.cardLine(s[3], today))
    }

    @Test
    fun pageLineMatchesTheCard() {
        val s = CookStats.summaries(logs.filter { it.CookedAt < "2026-12" })
        assertEquals("Cuisinée 2 fois · la dernière : 14 nov.", CookStats.pageLine(s[1], today))
        assertEquals("Cuisinée 2× · 14 nov.", CookStats.cardLine(s[1], today))
        assertEquals("Jamais testée", CookStats.pageLine(null, today))
    }

    @Test
    fun lastCookedStrictlyBeforeMonday() {
        val monday = LocalDate.of(2026, 12, 7)
        val last = CookStats.lastBefore(logs, monday)
        assertEquals(LocalDate.of(2026, 11, 14), last[1]) // the 8 December is this week: not counted
        assertEquals(LocalDate.of(2025, 3, 1), last[2])
        assertNull(last[3])
        assertEquals(LocalDate.of(2026, 12, 8), CookStats.lastBefore(logs, LocalDate.of(2026, 12, 14))[1])
    }

    @Test
    fun shiftLastsTheWeekOnly() {
        val monday = LocalDate.of(2026, 12, 7)
        assertEquals(0, WeekShift.current(null, 0, monday))
        assertEquals(2, WeekShift.current("2026-12-07", 2, monday))
        assertEquals(0, WeekShift.current("2026-11-30", 5, monday)) // last week's « Autres idées »: back to the shared pick
        assertEquals("2026-12-07" to 1, WeekShift.next("2026-11-30", 5, monday))
        assertEquals("2026-12-07" to 3, WeekShift.next("2026-12-07", 2, monday))
    }

    @Test
    fun widgetWalksThroughThePairs() {
        assertEquals(0 to 0, WeekShift.widgetStep(0, 0))
        assertEquals(0 to 1, WeekShift.widgetStep(0, 1))
        assertEquals(1 to 0, WeekShift.widgetStep(0, 2))
        assertEquals(3 to 1, WeekShift.widgetStep(2, 3))
    }

    @Test
    fun cookRequestCodes() {
        assertEquals(42, cookRequest(OPEN_COOK + 42))
        assertNull(cookRequest(42))
        assertNull(cookRequest(OPEN_SHOPPING))
        assertNull(cookRequest(null))
    }
}
