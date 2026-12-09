package com.akashicrecords.music

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/** The cases the desktop passes too (tests/music-titles.tsv at the repository root): both sides must tidy alike. */
class MusicTitlesTest {

    @Test
    fun sameAnswersAsTheDesktop() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "tests/music-titles.tsv") }.first { it.exists() }
        val cases = file.readLines(Charsets.UTF_8).filter { it.isNotBlank() && !it.startsWith("#") }
        assertTrue(cases.size >= 20)
        for (line in cases) {
            val p = line.split('\t')
            val known = p[4].split(';').filter { it.isNotEmpty() }
            val (title, artist) = MusicTitles.tidy(p[0], p[1], p[2], known, p[3] == "1")
            assertEquals("title of « ${p[0]} »", p[5], title)
            assertEquals("artist of « ${p[0]} »", p[6], artist)
        }
    }
}
