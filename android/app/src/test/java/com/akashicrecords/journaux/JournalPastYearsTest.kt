package com.akashicrecords.journaux

import com.akashicrecords.data.JournalEntry
import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.LocalDate

class JournalPastYearsTest {
    private fun entry(d: LocalDate, text: String) = JournalEntry(Title = "", Text = text, EntryDate = dateIso(d), Tags = "")

    @Test
    fun everyPastYearMostRecentFirst() {
        val byDate = entriesByDay(listOf(
            entry(LocalDate.of(2026, 12, 9), "aujourd'hui"),
            entry(LocalDate.of(2025, 12, 9), "un an"),
            entry(LocalDate.of(2022, 12, 9), "quatre ans"),
            entry(LocalDate.of(2023, 12, 9), ""), // empty: not shown
            entry(LocalDate.of(2024, 12, 8), "la veille"),
        ))
        assertEquals(listOf(1 to "un an", 4 to "quatre ans"), sameDayPastYears(byDate, LocalDate.of(2026, 12, 9)).map { it.first to it.second.Text })
        assertEquals("Il y a un an", yearsAgoLabel(1))
        assertEquals("Il y a 4 ans", yearsAgoLabel(4))
    }
}
