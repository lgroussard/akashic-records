package com.akashicrecords.calendar

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.time.LocalDate

// The calendar's add field: the day and time typed in French, the rest as the title.
class QuickAddTest {

    private val today = LocalDate.of(2026, 12, 3) // a Thursday

    private fun parse(text: String) = QuickAdd.parse(text, today)

    @Test
    fun weekdayAbbreviationAndTimeFirst() {
        val p = parse("ven 19h30 dîner")
        assertEquals(LocalDate.of(2026, 12, 4), p.date)
        assertEquals(19, p.hour)
        assertEquals(30, p.minute)
        assertEquals("Dîner", p.title)
    }

    @Test
    fun tomorrowAtEight() {
        val p = parse("demain 8h")
        assertEquals(today.plusDays(1), p.date)
        assertEquals(8, p.hour)
        assertEquals(0, p.minute)
        assertEquals("", p.title)
    }

    @Test
    fun numericDateWithoutYear() {
        val p = parse("12/12 anniversaire Léa")
        assertEquals(LocalDate.of(2026, 12, 12), p.date)
        assertNull(p.hour)
        assertEquals("Anniversaire Léa", p.title)
    }

    @Test
    fun aPassedDateIsNextYears() {
        assertEquals(LocalDate.of(2027, 3, 1), parse("1/3 dentiste").date)
        assertEquals(LocalDate.of(2027, 3, 1), parse("1.3.2027 dentiste").date)
        assertEquals(LocalDate.of(2026, 1, 5), parse("5/1/26 rappel").date)
    }

    @Test
    fun weekdayAloneIncludesToday() {
        assertEquals(LocalDate.of(2026, 12, 7), parse("lundi").date)
        assertEquals(today, parse("jeudi piscine").date)
        assertEquals(today.plusWeeks(1), parse("jeudi prochain piscine").date)
        assertEquals("Piscine", parse("jeudi prochain piscine").title)
    }

    @Test
    fun spelledDates() {
        val p = parse("Concert le 1er mai 2027 à 20h")
        assertEquals(LocalDate.of(2027, 5, 1), p.date)
        assertEquals(20, p.hour)
        assertEquals("Concert", p.title)
        assertEquals(LocalDate.of(2026, 12, 24), parse("réveillon 24 décembre").date)
        assertEquals(LocalDate.of(2027, 8, 15), parse("15 Août fête").date)
    }

    @Test
    fun otherTimeForms() {
        assertEquals(12 to 0, parse("déjeuner midi").let { it.hour to it.minute })
        assertEquals(18 to 45, parse("train 18:45").let { it.hour to it.minute })
        assertEquals(8 to 0, parse("réveil 8 h").let { it.hour to it.minute })
        assertEquals("Réveil", parse("réveil 8 h").title)
        assertEquals("Café", parse("café vers 10h").title)
    }

    @Test
    fun shortWeekdaysThatAreWordsStayWords() {
        val p = parse("pique-nique au bord de la mer")
        assertNull(p.date)
        assertFalse(p.understood)
        assertEquals("Pique-nique au bord de la mer", p.title)
        // …but count next to a time.
        assertEquals(LocalDate.of(2026, 12, 9), parse("piscine mer 18h").date)
        assertEquals("Piscine", parse("piscine mer 18h").title)
    }

    @Test
    fun nothingToUnderstand() {
        val p = parse("appeler maman")
        assertNull(p.date)
        assertNull(p.hour)
        assertEquals("Appeler maman", p.title)
        assertNull(parse("25h réunion").hour) // not a time
        assertNull(parse("32/12 fête").date)  // not a date
    }

    /** The cases the PC passes too (tests/calendar-quick-add.tsv at the repository root). */
    @Test
    fun sameAnswersAsThePc() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "tests/calendar-quick-add.tsv") }.first { it.exists() }
        val cases = file.readLines(Charsets.UTF_8).filter { it.isNotBlank() && !it.startsWith("#") }.map { it.split('\t') }
        assertTrue(cases.size >= 20)
        for (p in cases) {
            val parsed = QuickAdd.parse(p[1], LocalDate.parse(p[0]))
            val got = listOf(
                parsed.title, parsed.date?.toString() ?: "",
                parsed.hour?.let { "%02d:%02d".format(it, parsed.minute ?: 0) } ?: "", QuickAdd.describe(parsed),
                QuickAdd.guessKind(p[1])?.label ?: "",
            ).joinToString(" | ")
            val expected = (2..6).joinToString(" | ") { p.getOrElse(it) { "" } }
            assertEquals("« ${p[1]} »", expected, got)
        }
    }
}
