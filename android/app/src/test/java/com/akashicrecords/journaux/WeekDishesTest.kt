package com.akashicrecords.journaux

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.time.LocalDate

/** The cases the PC passes too (tests/week-dishes.tsv at the repository root): both sides pick the same dishes. */
class WeekDishesTest {

    private class R(val title: String, val ingredients: String, val category: String, val last: LocalDate?)

    @Test
    fun sameDishesAsThePc() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "tests/week-dishes.tsv") }.first { it.exists() }
        val lines = file.readLines(Charsets.UTF_8).filter { it.isNotBlank() && !it.startsWith("#") }.map { it.split('\t') }
        val recipes = lines.filter { it[0] == "R" }.map { R(it[1], it[2], it[3], it[4].takeIf { d -> d.isNotEmpty() }?.let(LocalDate::parse)) }
        val weeks = lines.filter { it[0] == "W" }
        assertTrue(weeks.size >= 5)
        for (w in weeks) {
            val monday = LocalDate.parse(w[1])
            val picks = WeekDishes.pick(
                recipes, { it.title }, { it.ingredients }, { it.category },
                { r -> r.last?.takeIf { it.isBefore(monday) } }, monday, w[2].toInt(),
            )
            val got = picks.joinToString(";") { it.title + if (it.title == "Moujaddara") " (${it.ingredients})" else "" }
            assertEquals("semaine du ${w[1]}, décalage ${w[2]}", w[3], got)
        }
    }
}
