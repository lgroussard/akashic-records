package com.akashicrecords.ladder

import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderStage
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** A whole game asked from the PC at once: series-job.json is the request this side builds and the PC's SeriesChecks.cs carries out. */
class GameSeriesTest {
    private val request = JSONObject(javaClass.classLoader!!.getResourceAsStream("ladder/series-job.json")!!.readBytes().toString(Charsets.UTF_8))

    // The same whatever the order of the names.
    private fun plain(v: Any?): Any? = when (v) {
        is JSONObject -> v.keys().asSequence().associateWith { plain(v.get(it)) }
        is JSONArray -> (0 until v.length()).map { plain(v.get(it)) }
        is Number -> v.toDouble()
        else -> v
    }

    @Test
    fun the_request_is_the_one_the_pc_reads() {
        val stages = (1..15).map { LadderStage(Id = it, GameId = 1, Position = it, Name = "Étape $it", Picture = "A lighthouse number $it", Enemies = "[]") }
        val game = LadderGame(Id = 1, Subject = "Mirabelle au phare", ToolTheme = "", Currency = "", State = request.getString("state"), IsCurrent = true, CreatedAt = "2026-12-28T11:00:00", UpdatedAt = "")
        val layers = JSONArray().put(JSONObject().put("box", "a".repeat(64)).put("key", "AAAA").put("strength", 0.8))
        val mine = GameSeries.job(game, "2026-12-28T10:00:00Z", 0, stages.reversed(), listOf(1, 5), emptyList(), listOf(GameSeries.Style("Mirabelle", "mrbl", "warm light", layers)))
        assertEquals(plain(request), plain(JSONObject(mine.toString())))
        assertEquals("a run's sentences half written are asked whole", 0, GameSeries.job(game, "", 0, stages.take(3), emptyList(), emptyList(), emptyList()).getJSONArray("stages").length())
    }

    @Test
    fun the_pieces_a_game_can_leave_in_the_box() {
        assertEquals(listOf("s1", "s5", "s8", "s12", "s15"), GameSeries.ids(request.getString("state")))
        assertEquals(listOf("s1", "s5", "s8", "s12", "s15"), GameSeries.ids(ChessRun.new(4).toJson()))
        assertEquals(6, GameSeries.ids(AuctionSale.new(7).toJson()).distinct().size)
        val run = GameSeries.ids(RogueRun.new(0, 0, 5, emptyList(), LadderTime.now()).toJson())
        assertEquals(45 + RogueMath.ALLY_COUNT, run.distinct().size)
        assertTrue("s102" in run && "s131" in run && "i14" in run)
    }

    @Test
    fun a_game_over_wants_nothing_more() {
        val conquest = ConquestRun.new(3)
        assertTrue(GameSeries.open(conquest.toJson(), 0))
        conquest.stop()
        assertFalse(GameSeries.open(conquest.toJson(), 0))
        assertTrue(GameSeries.open(ChessRun.new(4).toJson(), 0))
        assertFalse(GameSeries.open("{}", 0))
    }

    @Test
    fun the_progress_is_read() {
        val state = GameSeries.State(JSONObject("""{"error":null,"at":"2026-12-28T10:05:00Z","finished":false,"failed":null,"next":"Image du tableau 3","left":4,
            "stages":[{"name":"a","picture":"A lamp ","enemies":""}],"tiers":[{"tier":1,"tools":[{"name":"Lampe","icon":"a lamp"}]}],"currency":"Or",
            "pieces":[{"id":"s102","zones":"[[1,2,3,4]]"},{"id":"i7","name":"Lampe"}],"skipped":[]}"""))
        assertEquals("Image du tableau 3, encore 4 à faire", state.text)
        assertNull(state.failed)
        assertEquals(listOf(102 to -1, -1 to 7), state.pieces.map { it.stage to it.tool })
        assertEquals("[[1,2,3,4]]", state.pieces[0].zones)
        assertEquals(1 to listOf("Lampe" to "a lamp"), state.tiers.single())
        val same = LadderStage(GameId = 1, Position = 1, Name = "a", Picture = "A lamp")
        assertTrue(state.sameStages(listOf(same)))
        assertFalse("another device wrote its own", state.sameStages(listOf(same.copy(Picture = "A boat"))))
    }
}
