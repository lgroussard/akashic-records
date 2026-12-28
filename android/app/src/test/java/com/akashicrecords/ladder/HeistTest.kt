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
        val houses = pc.filter { it[0].isDigit() }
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
            b.settle(HomeBase.Tally(games, intArrayOf(1 + games / 9, 0, 0, games / 14, 0), emptyList(), games * 20, games / 12), emptyList(), here, ArrayList(), 5000, 1_760_000_000L + games * 21600L)
            if (games % 9 == 0) b.goToSale(1_760_000_000L + games * 21600L)
            var tries = 0
            while (tries++ < 5 && b.missedSale(1_760_000_000L + games * 21600L, games % 13) != null) { /* the next one */ }
            if (games % 7 == 0) b.buyRoom(5000)
            if (games % 10 == 0) b.enlarge(games / 10 % 4, 5000)
            for (p in here.drop(games % 5).take(6)) b.put(p.shot.ImagePath, games % (b.rooms.size + 1), here)
            if (!b.takeReward(here) && b.asked?.kind == HomeBase.BUYS) here.firstOrNull { b.canGive(it.rank) }?.let { b.give(it.shot.ImagePath, here) }
            if (games % 11 == 0) b.refuse()
            if (games % 8 == 0) b.fill(games / 8 % (b.rooms.size + 1), here)
        }
        while (b.rooms.size < 4) b.buyRoom(5000)
        b.buyHouse(5000)
        b.setTheme(1, "plage, mer", 0)
        b.setTheme(2, "forêt", 0)
        b.setTheme(3, "Châteaux", 0)
        val portraits = all.mapIndexed { i, p -> Portrait(p, mapOf("zoe" to "Zoé"), listOf("Une plage", "Les forêts", "Au château", "Mers calmes")[i / 5]) }
        b.embody("zoe", "Zoé", "  Rit \"tout\"\nle temps. ", b.shownIn(portraits), 9000)
        b.voice("zoe", 1, b.people[0].looks[0].lines.toList(), listOf("un", "deux", "trois", "quatre", "cinq"))
        b.setLine(0, 2, 4, "« Reste là »")
        b.fillAll(all)
        for (games in 60 until 66) b.settle(HomeBase.Tally(games, intArrayOf(8, 0, 0, 5, 0), emptyList(), 1200, 5), emptyList(), all, ArrayList(), 5000, 1_760_000_000L + games * 21600L)
        assertEquals(pc.first { it.startsWith("people ") }, "people " + b.people.mapIndexed { i, p -> p.key + b.whereIs(i) + ":" + p.looks.joinToString(",") { it.room.toString() } }.joinToString(" ") +
            "|" + b.forms(b.people[0], b.whereIs(0), b.shownIn(portraits)).joinToString(" ") { it?.shot?.ImagePath.orEmpty() })
        assertEquals(pc.last(), b.toJson())
        assertEquals(b.toJson(), HomeBase.fromJson(b.toJson())!!.toJson())
    }

    @Test
    fun the_same_sales_to_come_as_on_the_pc() {
        val plan = HomeBase.new(8, HomeBase.Tally(0, IntArray(5), emptyList()))
        assertTrue(plan.upcoming(3).isEmpty())
        plan.missedSale(1_760_000_000, 1)
        assertEquals(pc.first { it.startsWith("plan ") }, "plan " + plan.upcoming(20).joinToString(" ") { "${it.opens}/${it.closes}/${it.lots}" })
    }

    @Test
    fun the_same_break_in_at_a_collectors_as_on_the_pc() {
        val there = pc.first { it.startsWith("raid ") }.removePrefix("raid ")
        val raid = Raid.fromJson(there)!!
        assertTrue(raid.house.out && raid.house.taken.isNotEmpty())
        assertEquals(raid.house.taken.map { raid.paths[it] }, GameState.found(there))
        assertEquals(there, raid.toJson())
        val held = (0 until 12).map { i -> AuctionSale.HeldPicture("h" + i.toString().padStart(2, '0'), "DCBASS"[i % 6].toString(), "", if (i % 3 == 0) 2 else 1) }
        val fresh = Raid.new(77, Raid.loot(held, 1))
        assertEquals(raid.paths to raid.house.places.toList(), fresh.paths to fresh.house.places.toList())
        assertTrue(Raid.isAhead(raid, fresh) && !Raid.isAhead(fresh, raid))
    }

    @Test
    fun the_same_crates_and_the_same_words_as_on_the_pc() {
        val none = HomeBase.Tally(0, IntArray(5), emptyList())
        val b = HomeBase.new(5, none)
        b.open()
        b.settle(none, emptyList(), pictures(50), ArrayList())
        b.buyRoom(5000)
        val all = pictures(75)
        b.fill(1, all)
        val crates = b.crates(all).sorted()
        val put = b.put(crates[0], 1, all)
        assertEquals(pc.first { it.startsWith("crates ") }, "crates ${b.capacity}|${crates.joinToString(",")}|${b.rooms[0].joinToString(",")}|" + if (put) "True" else "False")
        val words = pc.filter { it.startsWith("words ") }
        assertEquals(8, words.size)
        for (line in words) {
            val p = line.removePrefix("words ").split('|')
            assertEquals(line, "words ${p[0]}|${MuseumPeople.words(p[0]).joinToString(",")}|${MuseumPeople.keyOf(p[0])}|${MuseumPeople.theme(p[0])}")
        }
        val told = MuseumPeople.withCharacter("Une sorcière\n• triste → gaie", "Tracer d'Overwatch")
        assertEquals(mapOf("tracer" to "Tracer d'Overwatch"), MuseumPeople.whoIn(told))
        assertEquals(listOf("a", "b", "c", "d", "e"), MuseumPeople.parseLines("Voici : {\"lines\":[\"« a »\",\"b\",\"c\",\"d\",\"e\"]}"))
        assertEquals(null, MuseumPeople.parseLines("{\"lines\":[\"a\"]}"))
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
