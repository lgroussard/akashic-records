package com.akashicrecords.calendar

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import java.time.LocalDate
import java.time.LocalDateTime

// « Plus tard (1 h) »: the snoozed notification saved as one line, read back, and when the alarm must wake for it.
class ReminderPingTest {

    private val now = LocalDateTime.of(2026, 12, 9, 10, 0)
    private fun ping(id: Int, due: LocalDateTime?) =
        ReminderPing(id, ReminderPing.Kind.Ticket, "Train\tNantes", "Aujourd'hui à 11:00\n· voie 4", LocalDate.of(2026, 12, 9), "Billets", due)

    @Test
    fun aLineReadsBackAsTheSamePingWithoutTabsOrNewlines() {
        val back = ReminderPing.decode(ping(42, now.plusHours(1)).encode())!!
        assertEquals(42, back.id)
        assertEquals(ReminderPing.Kind.Ticket, back.kind)
        assertEquals("Train Nantes", back.title)
        assertEquals("Aujourd'hui à 11:00 · voie 4", back.text)
        assertEquals("Billets", back.section)
        assertEquals(now.plusHours(1), back.dueAt)
        assertNull(ReminderPing.decode("cassé"))
    }

    @Test
    fun dueOnesComeBackAndTheOthersWaitForTheAlarm() {
        val lines = listOf(ping(1, now.minusMinutes(1)).encode(), ping(2, now.plusMinutes(30)).encode(), "illisible")
        val (due, waiting) = ReminderPing.splitDue(lines, now)
        assertEquals(listOf(1), due.map { it.id })
        assertEquals(listOf(2), waiting.map { it.id })
        assertEquals(now.plusMinutes(30), ReminderPing.nextWake(now.plusHours(2), waiting))
        assertEquals(now.plusMinutes(20), ReminderPing.nextWake(now.plusMinutes(20), waiting))
        assertNull(ReminderPing.nextWake(null, emptyList()))
    }

    @Test
    fun aSnoozedPingWhoseItemIsGoneIsDropped() {
        // Item 1 still on its day; item 2 deleted (or moved to another day: its key, which holds the day, changed).
        val due = listOf(ping(1, now.minusMinutes(1)), ping(2, now.minusMinutes(1)))
        val asked = mutableListOf<LocalDate>()
        val kept = kotlinx.coroutines.runBlocking { Reminders.stillThere(due) { day -> asked += day; setOf(1) } }
        assertEquals(listOf(1), kept.map { it.id })
        assertEquals(listOf(LocalDate.of(2026, 12, 9)), asked) // the day read once
    }
}
