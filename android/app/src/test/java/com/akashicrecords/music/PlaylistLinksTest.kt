package com.akashicrecords.music

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/** The cases the desktop passes too (tests/playlist-links.tsv at the repository root). */
class PlaylistLinksTest {

    @Test
    fun sameAnswersAsTheDesktop() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "tests/playlist-links.tsv") }.first { it.exists() }
        val cases = file.readLines(Charsets.UTF_8).filter { it.isNotBlank() && !it.startsWith("#") }
        assertTrue(cases.size >= 8)
        for (line in cases) {
            val p = line.split('\t')
            assertEquals("kind of ${p[0]}", p[1], PlaylistLinks.kindOf(p[0]).name.lowercase())
            assertEquals("video in ${p[0]}", p[2], if (PlaylistLinks.hasVideo(p[0])) "1" else "0")
            assertEquals("without list: ${p[0]}", p[3], PlaylistLinks.videoOnly(p[0]))
        }
    }
}
