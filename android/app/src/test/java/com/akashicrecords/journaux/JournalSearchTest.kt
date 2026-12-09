package com.akashicrecords.journaux

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/** The cases the PC passes too (tests/journal-search.tsv at the repository root). */
class JournalSearchTest {
    @Test
    fun sameAnswersAsThePc() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "tests/journal-search.tsv") }.first { it.exists() }
        val cases = file.readLines(Charsets.UTF_8).filter { it.isNotBlank() && !it.startsWith("#") }.map { it.split('\t') }
        assertTrue(cases.size >= 10)
        for (p in cases) {
            val (got, expected) = when (p[0]) {
                "tags" -> JournalSearch.parseTags(p[1]).joinToString("|") to p[2]
                "inuse" -> JournalSearch.tagsInUse(p[1].split('|')).joinToString("|") to p[2]
                "suggest" -> JournalSearch.suggestTags(p[1], p[2].split('|')).joinToString("|") to p[3]
                "complete" -> JournalSearch.completeTag(p[1], p[2]) to p[3]
                else -> (if (JournalSearch.matches(p[1], p[2], p[3], p[4], p[5])) "yes" else "no") to p[6]
            }
            assertEquals("${p[0]} « ${p.drop(1).take(5).joinToString(" / ")} »", expected, got)
        }
    }
}
