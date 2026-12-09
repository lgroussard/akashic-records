package com.akashicrecords.archives

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.time.format.DateTimeFormatter

/** The cases the PC passes too (tests/photo-name-dates.tsv at the repository root). */
class PhotoNameDateTest {
    @Test
    fun sameDatesAsThePc() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "tests/photo-name-dates.tsv") }.first { it.exists() }
        val cases = file.readLines(Charsets.UTF_8).filter { it.isNotBlank() && !it.startsWith("#") }.map { it.split('\t') }
        assertTrue(cases.size >= 10)
        val f = DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss")
        for (p in cases) {
            val got = PhotoNameDate.parse(p[0])?.format(f) ?: ""
            assertEquals("« ${p[0]} »", p.getOrElse(1) { "" }, got)
        }
    }
}
