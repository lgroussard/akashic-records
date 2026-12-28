package com.akashicrecords.ladder

import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The break-in and the base, against heist-pc.txt, what the PC's rules gave (HeistChecks.cs writes it). */
class HeistTest {
    private val pc = javaClass.classLoader!!.getResourceAsStream("ladder/heist-pc.txt")!!.readBytes().toString(Charsets.UTF_8)
        .split('\n').map { it.trim() }.filter { it.isNotEmpty() }

    private fun pictures(n: Int): List<CollectedPicture> {
        val game = LadderGame(Subject = "", ToolTheme = "", Currency = "", State = "", IsCurrent = false, CreatedAt = "", UpdatedAt = "")
        return (0 until n).map { CollectedPicture(game, LadderShot(GameId = 0, Round = 0, Stage = 1, ImagePath = "media\\ladder\\%02d.jpg".format(it), CreatedAt = ""), "DCBAS"[it % 5].toString()) }
    }

    @Test
    fun the_same_houses_and_the_same_rounds_as_on_the_pc() {
        val houses = pc.filter { !it.startsWith("{") }
        assertEquals(30, houses.size)
        for (line in houses) {
            val p = line.split('|')
            val h = Heist(p[0].toInt(), p[1].toLong(), listOf(0, 0, 1, 2, 3, 5))
            assertEquals(p[2], h.awake.toString())
            assertEquals(p[3], h.places.joinToString(","))
            assertEquals(p[4], h.guards.joinToString(" ") { it.piece.toString() + ":" + it.route.joinToString(",") })
            for (c in p[5]) h.move(c - '0')
            assertEquals(p[6], h.at.toString())
            assertEquals(p[7], if (h.caught) "1" else "0")
            assertEquals(p[8], h.taken.joinToString(","))
            assertEquals(p[9], h.danger().joinToString("") { if (it) "1" else "0" })
        }
    }

    @Test
    fun the_same_base_as_on_the_pc() {
        val all = pictures(20)
        val b = HomeBase.new(77, HomeBase.Tally(3, intArrayOf(1, 0, 0, 0, 0), emptyList()))
        b.open()
        for (i in listOf(0, 4, 7, 9)) b.put(all[i].shot.ImagePath, HomeBase.HALL, all)
        b.put(all[14].shot.ImagePath, HomeBase.IN_SAFE, all)
        b.buyTrap(all[1].shot.ImagePath, "C", 5000)
        b.buyWalls(5000)
        for (who in 0 until 4) b.hire(who, 5000)
        for (games in 4 until 60) {
            val here = all.filter { p -> b.stolen.none { it.path == p.shot.ImagePath } && p.shot.ImagePath !in b.given }
            b.settle(HomeBase.Tally(games, intArrayOf(1 + games / 9, 0, 0, games / 14, 0), emptyList(), games * 20, games / 12), emptyList(), here, ArrayList(), 5000)
            if (games % 7 == 0) b.buyRoom(5000)
            if (games % 10 == 0) b.enlarge(games / 10 % 4, 5000)
            for (p in here.drop(games % 5).take(6)) b.put(p.shot.ImagePath, games % (b.rooms.size + 1), here)
            if (!b.takeReward(here) && b.asked?.kind == HomeBase.BUYS) here.firstOrNull { b.canGive(it.rank) }?.let { b.give(it.shot.ImagePath, here) }
            if (games % 11 == 0) b.refuse()
            if (games % 8 == 0) b.fill(games / 8 % (b.rooms.size + 1), here)
        }
        assertEquals(pc.last(), b.toJson())
        assertEquals(b.toJson(), HomeBase.fromJson(b.toJson())!!.toJson())
    }

    @Test
    fun the_safe_holds_at_chess_except_for_a_trapped_picture() {
        val all = pictures(20)
        val cs = all.filter { it.rank == "C" }.map { it.shot.ImagePath }
        fun taken(traps: List<String>, safe: List<String>): String? {
            val run = ChessRun.new(4)
            run.start(2)
            var got: String? = null
            for (m in "b1c3 e7e6 c3b5 a7a6 g1f3 a6b5".split(' '))
                if (run.playerToMove) run.playerMove(run.board.parse(m)) else got = run.computerMove(run.board.parse(m), all, traps, safe)?.shot?.ImagePath ?: got
            return got
        }
        assertTrue(cs.size > 1 && taken(emptyList(), emptyList()) != null)
        assertEquals(null, taken(emptyList(), cs))
        for (open in cs) assertEquals(open, taken(emptyList(), cs - open))
        assertEquals(cs[1], taken(listOf(cs[1]), cs))
    }

    @Test
    fun a_trap_opens_the_house_and_everything_is_read_back() {
        val all = pictures(20)
        val bait = all[16].shot.ImagePath // a C
        val run = ChessRun.new(4)
        run.start(2)
        for (m in "b1c3 e7e6 c3b5 a7a6 g1f3 a6b5".split(' '))
            if (run.playerToMove) run.playerMove(run.board.parse(m)) else run.computerMove(run.board.parse(m), all, listOf(bait))
        assertEquals(listOf(ChessRun.OpenDoor(2, bait)), run.doors)
        run.giveUp()
        run.enter(listOf(bait))
        assertEquals(listOf(0, 1, 2, 3, 5), run.house!!.loot.toList())
        run.robMove(Heist.WAIT)
        assertEquals(run.toJson(), ChessRun.fromJson(run.toJson())!!.toJson())
        assertEquals(0, run.robLeave()!!.size)
        run.robClose()
        assertTrue(run.phase == ChessRun.MENU && run.ransom(bait, 50) && run.bank == -50 && run.hostages.isEmpty())
    }
}
