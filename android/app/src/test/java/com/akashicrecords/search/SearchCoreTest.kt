package com.akashicrecords.search

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

/** The cases the PC passes too (tests/search-core.tsv at the repository root). */
class SearchCoreTest {
    @Test
    fun sameAnswersAsThePc() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "tests/search-core.tsv") }.first { it.exists() }
        val cases = file.readLines(Charsets.UTF_8).filter { it.isNotBlank() && !it.startsWith("#") }.map { it.split('\t') }
        assertTrue(cases.size >= 15)
        fun esc(s: String) = s.replace("\\n", "\n")
        for (p in cases) {
            val (got, expected) = when (p[0]) {
                "fold" -> SearchCore.fold(p[1]) to p[2]
                "rank" -> {
                    val q = SearchCore.fold(p[1])
                    val body = p[3].split('|').map(::esc).toTypedArray()
                    val rank = SearchCore.rank(q, esc(p[2]), *body)
                    "${rank?.toString() ?: ""} | ${if (rank == null) esc(p[2]) else SearchCore.snippet(q, esc(p[2]), *body)}" to "${p[4]} | ${p[5]}"
                }
                "order" -> {
                    val items = p[1].split('|').map { it.split(':') }.map { Triple(it[1].toInt(), it[0], it[0]) }
                    SearchCore.order(items, 50).joinToString("|") to p[2]
                }
                else -> SearchCore.noteTitle(esc(p[1])) to p[2]
            }
            assertEquals("${p[0]} « ${p[1]} »", expected, got)
        }
    }
}
