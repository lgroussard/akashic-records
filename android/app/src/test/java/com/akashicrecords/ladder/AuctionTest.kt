package com.akashicrecords.ladder

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** « La vente aux enchères » against the PC's own engine: encheres-pc.txt (AkashicRecords.Auction.Sim, `fixture`) holds whole
 *  sales played by the same script, with every word said, every bid and the final JSON. */
class AuctionTest {
    private val pc = javaClass.classLoader!!.getResourceAsStream("ladder/encheres-pc.txt")!!.readBytes().toString(Charsets.UTF_8)
        .split('\n').map { it.trim() }.filter { it.isNotEmpty() }

    /** What waits for a special sale, told by its seed only, as the PC's simulator. */
    private fun waiting(seed: Long) = (0 until 3 + (seed % 7).toInt()).map { i -> AuctionSale.Find("p$i", "DCBAS"[(i * 3 + (seed % 5).toInt()) % 5].toString(), if (i % 4 == 3) "" else "Nom $i") }

    private fun script(seed: Long, first: AuctionSale): String {
        var sale = first
        val said = StringBuilder()
        val coins = 200 + (seed % 700).toInt()
        var k = 0
        while (!sale.isOver) {
            if (sale.phase == AuctionSale.SHOW) {
                said.append(sale.title(sale.lot)).append('/').append(sale.rank(sale.lot)).append('/').append((0..2).joinToString("/") { sale.words(it) }).append('/')
                sale.open()
            } else if (sale.phase == AuctionSale.SOLD) sale.goOn()
            else {
                val left = coins - sale.spent
                val choice = (k * 7 + sale.price / 10 + (seed % 5).toInt()) % 6
                if (choice <= 2 && sale.canRaise(left, false)) sale.raise(left, false)
                else if (choice == 3 && sale.canRaise(left, true)) sale.raise(left, true)
                else if (choice == 4) sale.waitOut()
                else sale.leave()
            }
            for (h in sale.happened) said.append("${h.who},${h.what},${h.price};")
            assertTrue(sale.spent <= coins && sale.purses.all { it >= 0 } && !(sale.phase == AuctionSale.BIDDING && sale.holder == AuctionSale.ME))
            sale = sale.copy() // written and read back at every choice
            k++
        }
        return "$seed|$said|${sale.toJson()}"
    }

    @Test
    fun the_same_choices_give_the_same_sales_as_on_the_pc() {
        val (special, usual) = pc.partition { it.startsWith("special|") }
        assertEquals(60 to 30, usual.size to special.size)
        for (line in usual) line.substringBefore('|').toLong().let { assertEquals(line, script(it, AuctionSale.new(it))) }
        for (line in special) line.split('|')[1].toLong().let { assertEquals(line, "special|" + script(it, AuctionSale.special(it, waiting(it)))) }
    }

    /** As the PC's: the scene of each lot only, one title each, found again from the stage. */
    @Test
    fun each_lot_has_a_title_written_after_its_picture() {
        val sale = AuctionSale.new(5)
        val lots = (1..6).map { sale.stage(it) }
        val stages = (1..15).map { LadderPrompts.RunStage("N$it", "One grown adult, x. Scene: Thing $it. Look: a photo", "[]") }
        val asked = LadderPrompts.lotTitlesQuestion(LadderCriteria.join("une fée", listOf("a" to "b"), listOf("35 ans")), lots.map { stages[it - 1].picture })
        assertTrue("« une fée, 35 ans »." in asked && "1. Thing ${lots[0]}\n2. Thing ${lots[1]}\n" in asked && "grown" !in asked && "a photo" !in asked)
        assertNull(LadderPrompts.parseLotTitles("{\"titles\":[\"a\",\"\"]}", 2))
        val titled = LadderPrompts.withLotTitles(stages, lots, LadderPrompts.parseLotTitles("{\"titles\":[\"« T1 »\",\"T2.\",\"T3\",\"T4\",\"T5\",\"T6\"]}", 6)!!)
        assertEquals((1..6).map { "T$it" }, (1..6).map { sale.title(it, LadderPrompts.lotTitle(titled[sale.stage(it) - 1].enemies)) })
        assertEquals(sale.title(1), sale.title(1, LadderPrompts.lotTitle("[]")))
    }

    @Test
    fun what_the_player_does_not_get_goes_to_the_collectors() {
        var sale = AuctionSale.special(3, waiting(4), 1000)
        sale.open()
        while (sale.phase == AuctionSale.BIDDING) sale.raise(100000, true)
        sale = sale.copy()
        assertEquals(listOf(sale.finds[0].path) to emptyList<Int>(), GameState.found(sale.toJson()) to GameState.won(sale.toJson()))
        assertEquals(0, sale.nextPicture(emptyList()))
        assertTrue(GameSeries.ids(sale.toJson()).isEmpty() && !GameSeries.open(sale.toJson(), 0))
        sale.stop()
        assertTrue(sale.isOver && sale.results.size == 3)
        val held = AuctionSale.heldIn(listOf(AuctionSale.new(8).toJson(), sale.toJson()))
        assertEquals((1..2).filter { sale.results[it].buyer >= 0 }.map { sale.finds[it].path }.sorted(), held.map { it.path })
        assertTrue(held.isNotEmpty() && AuctionSale.heldIn(listOf(sale.toJson(), AuctionRansom.toJson(held[0].path, 30))).none { it.path == held[0].path })
        assertEquals("mardi vers 3 h" to "demain à 18 h 05", AuctionTexts.at(3, 2, 3, 40, true) to AuctionTexts.at(1, 2, 18, 5, false))
    }

    @Test
    fun the_lots_lost_in_an_ordinary_sale_are_with_their_buyer_or_wait() {
        var lent = 0
        var early = 0
        var unsold = 0
        for (n in 1..300) {
            val s = AuctionSale.new(n * 104729L, listOf("prêtée" to "C"))
            var guard = 0
            while (!s.isOver && guard++ < 400) when (s.phase) {
                AuctionSale.SHOW -> if (n % 3 == 0 && s.lot == 4) s.stop() else s.open()
                AuctionSale.SOLD -> s.goOn()
                else -> s.leave()
            }
            val left = s.left({ if (it == 1) "" else "lot$it" }, { if (it == 3) "Écrit" else "" })
            val want = (2..6).filter { it != s.lentLot && !s.hasWon(it) }
            assertEquals(want.map { AuctionSale.HeldPicture("lot$it", s.rank(it), s.title(it, if (it == 3) "Écrit" else ""), if (it <= s.results.size) s.results[it - 1].buyer else AuctionSale.NOBODY) }, left)
            val kept = left.filter { it.who >= 0 }
            assertEquals(kept.map { it.path }.sorted(), AuctionSale.heldIn(listOf(s.toJson()), left).map { it.path })
            if (kept.isNotEmpty()) assertTrue(AuctionSale.heldIn(listOf(AuctionRansom.toJson(kept[0].path, 30)), left).none { it.path == kept[0].path })
            if (s.lentLot > 0) lent++
            if (s.results.size == 3) early++
            unsold += left.count { it.who == AuctionSale.NOBODY }
        }
        assertTrue(lent > 0 && early == 100 && unsold > 0)
        assertTrue(AuctionSale.special(3, waiting(4), 1000).left({ "x" }, { "" }).isEmpty())
    }

    @Test
    fun a_sale_and_a_resale_say_what_every_game_says() {
        val sale = AuctionSale.new(5)
        val older = sale.copy()
        sale.raise(1000, false)
        assertEquals(0, sale.moves)
        sale.open()
        sale.raise(0, false)
        assertEquals(1, sale.moves)
        sale.stop()
        assertFalse(sale.isOver)
        assertTrue(AuctionSale.isAhead(sale, older) && !AuctionSale.isAhead(older, sale))
        while (sale.phase == AuctionSale.BIDDING) sale.raise(100000, true)
        assertTrue(sale.hasWon(1) && sale.isPlayed(sale.stage(1)) && !sale.isPlayed(sale.stage(2)))
        assertEquals(listOf(sale.stage(1)), GameState.won(sale.toJson()))
        assertEquals(-sale.spent, GameState.coins(sale.toJson()))
        assertEquals("auction", GameState.kind(sale.toJson()))
        assertNull(ConquestRun.fromJson(sale.toJson()))
        assertNull(RogueRun.fromJson(sale.toJson()))
        assertNull(AuctionSale.fromJson(ConquestRun.new(1).toJson()))
        val sold = AuctionResale.toJson("media\\ladder\\a.jpg", AuctionResale.price("S"))
        assertEquals(Triple("resale", 160, listOf("media\\ladder\\a.jpg")), Triple(GameState.kind(sold), GameState.coins(sold), GameState.gone(sold)))
    }
}
