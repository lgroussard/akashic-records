package com.akashicrecords.collections

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import java.io.File

/** The cases the PC passes too (tests/collections-rules.tsv at the repository root), then the phone-only ones. */
class CollectionsRulesTest {
    @Test
    fun sharedCases() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "tests/collections-rules.tsv") }.first { it.exists() }
        var count = 0
        file.readLines(Charsets.UTF_8).filter { it.isNotEmpty() && !it.startsWith("#") }.forEach { line ->
            val p = line.split('\t')
            val (got, expected) = when (p[0]) {
                "axisorder" -> {
                    val axes = p[1].split('|').filter { it.isNotEmpty() }.map { it.split(':') }
                    AxisOrder.usedFirst(axes, { it[0] }, { it[1] == "1" }).joinToString("|") { it[0] } to p[2]
                }
                "filmshift" -> FilmPickShift.shiftFor(p[1].ifEmpty { null }, p[2].toInt(), p[3]).toString() to p[4]
                else -> FilmPickShift.kinds(p[1] == "1", p[2] == "1").joinToString("|") { if (it == 0) "Film" else "Animation" } to p[3]
            }
            assertEquals(line, expected, got)
            count++
        }
        assert(count >= 9)
    }

    @Test
    fun priorityChipGoesRoundTheThree() {
        // « À voir un jour » no longer jumps to « Absolument » (the old two-way toggle).
        assertEquals(2, nextPriority(1))
        assertEquals(3, nextPriority(2))
        assertEquals(1, nextPriority(3))
        assertEquals("Un jour", priorityLabel(1))
        assertEquals("Envie", priorityLabel(2))
        assertEquals("Absolument", priorityLabel(3))
    }

    @Test
    fun duplicateWarning() {
        assertNull(watchDuplicate("Persepolis", listOf("Caramel"), listOf("Akira")))
        assertEquals(true, watchDuplicate("  persépolis ", listOf("Persepolis"), emptyList())?.contains("liste À voir"))
        assertEquals(true, watchDuplicate("AKIRA", emptyList(), listOf("Akira"))?.contains("Collections"))
    }
}
