package com.akashicrecords.ladder

import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** « Les échecs à otages »: the rules against known counts, and chess-pc.txt, what the PC's engine and series gave (ChessChecks.cs
 *  writes it): the same moves, the same positions looked at, the same state. */
class ChessTest {
    private val pc = javaClass.classLoader!!.getResourceAsStream("ladder/chess-pc.txt")!!.readBytes().toString(Charsets.UTF_8)
        .split('\n').map { it.trim() }.filter { it.isNotEmpty() }

    private fun perft(b: ChessBoard, depth: Int): Long {
        val moves = IntArray(256)
        val n = b.moves(moves)
        var count = 0L
        for (i in 0 until n) {
            if (!b.make(moves[i])) continue
            count += if (depth == 1) 1 else perft(b, depth - 1)
            b.unmake()
        }
        return count
    }

    private fun played(moves: String, fen: String = ChessBoard.START_FEN) = ChessBoard(fen).apply { moves.split(' ').forEach { make(parse(it)) } }

    private fun pictures(): List<CollectedPicture> {
        val game = LadderGame(Subject = "", ToolTheme = "", Currency = "", State = "", IsCurrent = false, CreatedAt = "", UpdatedAt = "")
        return (0 until 12).map { i ->
            CollectedPicture(game, LadderShot(GameId = 0, Round = 0, Stage = 1, ImagePath = "media\\ladder\\%02d.jpg".format(i), CreatedAt = ""), "DCBA"[i % 4].toString())
        }
    }

    private fun playOut(run: ChessRun, level: Int, mine: Int, collection: List<CollectedPicture>) {
        run.start(level)
        while (run.playing) {
            if (run.playerToMove) run.playerMove(ChessEngine(run.board).best(mine, run.moveSeed))
            else run.computerMove(ChessEngine(run.board).best(level, run.moveSeed), collection)
        }
    }

    @Test
    fun legal_moves_are_counted_as_known() {
        for ((fen, counts) in listOf(
            ChessBoard.START_FEN to listOf(20L, 400, 8902, 197281),
            "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1" to listOf(48L, 2039, 97862),
            "8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1" to listOf(14L, 191, 2812, 43238),
            "r3k2r/Pppp1ppp/1b3nbN/nP6/BBP1P3/q4N2/Pp1P2PP/R2Q1RK1 w kq - 0 1" to listOf(6L, 264, 9467, 422333),
            "rnbq1k1r/pp1Pbppp/2p5/8/2B5/8/PPP1NnPP/RNBQK2R w KQ - 1 8" to listOf(44L, 1486, 62379),
            "r4rk1/1pp1qppp/p1np1n2/2b1p1B1/2B1P1b1/P1NP1N2/1PP1QPPP/R4RK1 w - - 0 10" to listOf(46L, 2079, 89890),
        )) {
            val b = ChessBoard(fen)
            val key = b.key
            assertEquals(fen, counts, (1..counts.size).map { perft(b, it) })
            assertEquals(key, b.key)
        }
        assertEquals(ChessBoard("rnbqkbnr/pp2pppp/8/2ppP3/8/8/PPPP1PPP/RNBQKBNR w KQkq d6 0 3").key, played("e2e4 c7c5 e4e5 d7d5").key)
    }

    @Test
    fun games_end_as_they_should() {
        assertEquals(ChessBoard.End.MATE, played("f2f3 e7e5 g2g4 d8h4").outcome())
        assertEquals(ChessBoard.End.STALEMATE, ChessBoard("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1").outcome())
        assertEquals(ChessBoard.End.NONE, played("g1f3 g8f6 f3g1 f6g8 g1f3 g8f6 f3g1").outcome())
        assertEquals(ChessBoard.End.REPETITION, played("g1f3 g8f6 f3g1 f6g8 g1f3 g8f6 f3g1 f6g8").outcome())
        assertEquals(ChessBoard.End.FIFTY_MOVES, played("a2b2", "7k/8/8/8/8/8/R7/K7 w - - 99 80").outcome())
        assertEquals(ChessBoard.End.MATE, played("a1a8", "7k/8/6K1/8/8/8/8/R7 w - - 99 80").outcome())
        val material = listOf("7k/8/8/8/8/8/8/K7", "7k/8/8/8/8/8/N7/K7", "7k/8/8/8/8/8/B7/K7", "5b1k/8/8/8/8/8/8/K1B5", "7k/8/8/8/8/8/NN6/K7", "6bk/8/8/8/8/8/8/K1B5", "7k/8/8/8/8/8/P7/K7", "6nk/8/8/8/8/8/N7/K7")
        assertEquals("11110000", material.joinToString("") { if (ChessBoard("$it w - - 0 1").outcome() == ChessBoard.End.MATERIAL) "1" else "0" })
    }

    @Test
    fun the_computer_plays_as_on_the_pc() {
        val lines = pc.filter { it.startsWith("best|") }
        assertEquals(40, lines.size)
        for (line in lines) {
            val (_, fen, level) = line.split('|')
            val engine = ChessEngine(ChessBoard(fen))
            val move = engine.best(level.toInt(), 77)
            assertEquals(line, "best|$fen|$level|${ChessBoard.text(move)}|${engine.nodes}|${engine.score}")
        }
    }

    @Test
    fun a_series_goes_and_is_written_as_on_the_pc() {
        val lines = pc.filter { it.startsWith("run|") }
        assertEquals(3, lines.size)
        val run = ChessRun.new(12345)
        for (line in lines) {
            val (_, level, mine) = line.split('|')
            playOut(run, level.toInt(), mine.toInt(), pictures())
            assertEquals(line, "run|$level|$mine|${run.open().joinToString("") { if (it) "1" else "0" }}|${run.toJson()}")
            assertEquals(run.toJson(), ChessRun.fromJson(run.toJson())!!.toJson())
            run.leave()
        }
    }

    @Test
    fun a_hostage_comes_back_once_its_level_is_beaten() {
        val run = ChessRun.new(4)
        assertEquals(listOf(1, 2, 3, 0, 0), listOf(run.nextPicture(emptyList()), run.nextPicture(listOf(1)), run.nextPicture(listOf(1, 5)), run.nextPicture((1..5).map { ChessRun.stage(it) }), run.nextPicture(emptyList(), current = false)))
        run.start(2)
        val older = ChessRun.fromJson(run.toJson())!!
        var taken: CollectedPicture? = null
        for (m in "b1c3 e7e6 c3b5 a7a6 g1f3 a6b5".split(' '))
            if (run.playerToMove) run.playerMove(run.board.parse(m)) else taken = run.computerMove(run.board.parse(m), pictures())
        assertEquals("C", taken!!.rank)
        assertEquals(listOf(taken.shot.ImagePath), GameState.gone(run.toJson()))
        assertTrue(ChessRun.isAhead(run, older))
        assertFalse(ChessRun.isAhead(older, run))
        run.giveUp()
        assertEquals(listOf(ChessRun.LOSS, ChessRun.BY_GIVING_UP), listOf(run.result, run.reason))
        playOut(run, 2, 5, emptyList())
        assertTrue(run.result == ChessRun.WIN && run.freed == 1 && GameState.gone(run.toJson()).isEmpty() && GameState.won(run.toJson()) == listOf(5))
        assertTrue(run.nextPicture(emptyList(), current = false) == 2 && run.notePictures(listOf(5)) && run.nextPicture(emptyList(), current = false) == 0)
        assertNull(ChessRun.fromJson("{\"kind\":\"conquest\"}"))
    }

    @Test
    fun a_search_given_up_ends_at_once() {
        val engine = ChessEngine(ChessBoard()).apply { cancelled = true }
        engine.best(5, 1)
        assertTrue(engine.nodes <= 2)
    }
}
