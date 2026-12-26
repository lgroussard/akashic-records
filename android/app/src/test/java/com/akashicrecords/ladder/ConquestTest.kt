package com.akashicrecords.ladder

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** « La conquête » against the PC's own engine: conquete-pc.txt holds what ConquestBoard gave for the same scripted moves
 *  (position, cells won, hits, pieces, and the exact place of every blob), and a run's JSON. */
class ConquestTest {
    private val pc = javaClass.classLoader!!.getResourceAsStream("ladder/conquete-pc.txt")!!.readBytes().toString(Charsets.UTF_8)
        .split('\n').map { it.trim() }.filter { it.isNotEmpty() }

    @Test
    fun the_same_moves_give_the_same_boards_as_on_the_pc() {
        val lines = pc.filter { !it.startsWith("run|") }
        assertEquals(15, lines.size)
        for (line in lines) {
            val board = line.substringBefore('|').toInt()
            val seed = line.split('|')[1].toLong()
            val b = ConquestBoard(board, seed)
            var hits = 0
            var pieces = 0
            var k = 0
            var t = 0
            while (t < 20000 && b.percent < 75) {
                k++
                val d = 1 + (k * 7 + k / 3 + k / 11) % 4
                repeat(4 + (k * 13) % 47) {
                    t++
                    when (b.tick(d)) { ConquestBoard.Event.HIT -> hits++; ConquestBoard.Event.PIECE -> pieces++; else -> {} }
                }
            }
            assertEquals(line, "$board|$seed|${b.x},${b.y}|${b.takenCells}|${b.biggestCells}|$hits|$pieces|$t|" +
                b.blobs.joinToString(",") { "${it.x.toRawBits()}:${it.y.toRawBits()}" })
            // The outlines hold exactly the cells still hidden.
            val area = b.outlines().sumOf { l -> l.indices.sumOf { i -> l[i].first * l[(i + 1) % l.size].second - l[(i + 1) % l.size].first * l[i].second } } / 2
            assertEquals(ConquestBoard.INNER * ConquestBoard.INNER - b.takenCells, area)
        }
    }

    @Test
    fun a_run_goes_on_and_is_written_as_on_the_pc() {
        val run = ConquestRun.new(12345678901234567890UL.toLong())
        run.winBoard(81, 22)
        val older = ConquestRun.fromJson(run.toJson())!!
        run.goOn()
        run.loseLife()
        assertEquals(pc.first { it.startsWith("run|") }, "run|" + run.toJson() + "|" + run.coins)
        assertEquals(run.toJson(), ConquestRun.fromJson(run.toJson())!!.toJson())
        assertTrue(ConquestRun.isAhead(run, older))
        assertFalse(ConquestRun.isAhead(older, run))
        assertEquals("DCBAS", (1..5).joinToString("") { ConquestRun.rank(it) })
        assertEquals((1..5).map { LadderPrompts.RANKS[LadderPrompts.rankOf(ConquestRun.stage(it))].letter }, (1..5).map { ConquestRun.rank(it) })
        assertEquals(listOf("conquest", "177", "[1]", "[]"), run.toJson().let { listOf(GameState.kind(it), "${GameState.coins(it)}", "${GameState.won(it)}", "${GameState.gone(it)}") })
        assertEquals("" to listOf("a"), GameState.kind("{\"v\":2}") to GameState.gone("{\"kind\":\"x\",\"gone\":[\"a\"]}"))
        assertNull(RogueRun.fromJson(run.toJson()))
        assertNull(ConquestRun.fromJson("{\"v\":2}"))
        run.loseLife(); run.loseLife()
        assertTrue(run.isOver && run.coins == 177 && run.nextPicture(emptyList()) == 0)
    }
}
