package com.akashicrecords.calendar

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate

// Which days a birthday or an event shows on: yearly spans keep their length, nothing before its start year.
class AgendaDaysTest {

    private fun d(y: Int, m: Int, day: Int) = LocalDate.of(y, m, day)

    @Test
    fun yearlyMultiDayEventShowsEveryDay() {
        val days = Agenda.eventDays(d(2024, 7, 10), d(2024, 7, 12), yearly = true, from = d(2026, 7, 1), to = d(2026, 7, 31))
        assertEquals(listOf(d(2026, 7, 10) to true, d(2026, 7, 11) to false, d(2026, 7, 12) to false), days)
    }

    @Test
    fun yearlyEventNeverBeforeItsStartYear() {
        assertTrue(Agenda.eventDays(d(2027, 3, 5), null, yearly = true, from = d(2026, 3, 1), to = d(2026, 3, 31)).isEmpty())
        assertEquals(listOf(d(2027, 3, 5) to true), Agenda.eventDays(d(2027, 3, 5), null, true, d(2027, 3, 1), d(2027, 3, 31)))
    }

    @Test
    fun yearlySpanCrossingNewYearShowsInJanuary() {
        val days = Agenda.eventDays(d(2024, 12, 30), d(2025, 1, 2), yearly = true, from = d(2026, 1, 1), to = d(2026, 1, 31))
        assertEquals(listOf(d(2026, 1, 1) to false, d(2026, 1, 2) to false), days)
    }

    @Test
    fun oneOffMultiDayIsClampedToTheWindow() {
        val days = Agenda.eventDays(d(2026, 5, 30), d(2026, 6, 2), yearly = false, from = d(2026, 6, 1), to = d(2026, 6, 30))
        assertEquals(listOf(d(2026, 6, 1) to false, d(2026, 6, 2) to false), days)
    }

    @Test
    fun birthdayNeverBeforeTheBirthYear() {
        assertTrue(Agenda.birthdayDates(4, 2, 2026, d(2026, 4, 1), d(2026, 4, 30)).isEmpty())
        assertTrue(Agenda.birthdayDates(4, 2, 2030, d(2026, 4, 1), d(2026, 4, 30)).isEmpty())
        assertEquals(listOf(d(2027, 4, 2)), Agenda.birthdayDates(4, 2, 2026, d(2027, 4, 1), d(2027, 4, 30)))
    }

    @Test
    fun birthdayWithoutYearShowsEveryYear() {
        assertEquals(listOf(d(2026, 2, 28)), Agenda.birthdayDates(2, 29, null, d(2026, 2, 1), d(2026, 2, 28)))
    }
}
