package com.akashicrecords.ladder

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant
import kotlin.math.abs

/**
 * The PC's Ladder smoke checks (src/AkashicRecords.Storage.SmokeTest, « ladder: … ») with the same numbers, plus the
 * PC's own JSON for the same play (written by the desktop's LadderState.ToJson): the two devices give the same text.
 */
class LadderMathTest {
    private val t0 = LadderTime.fromInstant(Instant.parse("2026-12-03T10:00:00Z"))
    private fun seconds(s: Double) = Math.round(s * LadderTime.TICKS_PER_SECOND)

    @Test
    fun costs_and_outputs() {
        assertTrue(LadderMath.cost(0, 0) == 15.0 && LadderMath.cost(1, 0) == 150.0 && abs(LadderMath.cost(0, 1) - 17.25) < 1e-9)
        assertTrue(LadderMath.output(0) == 0.5 && LadderMath.output(2) == 50.0)
    }

    @Test
    fun new_game_waits_until_ready() {
        val fresh = LadderState.new(t0)
        assertFalse(LadderMath.ready(fresh, 15, true, 5, 4))
        assertFalse(LadderMath.ready(fresh, 15, false, 5, 5))
        assertFalse(LadderMath.ready(fresh, 14, true, 5, 5))
        assertTrue(LadderMath.ready(fresh, 15, true, 5, 5))
        val playing = LadderState.new(t0).also { LadderMath.advance(it, 0, 10.0) }
        assertTrue(LadderMath.ready(playing, 0, false, 0, 0))
        val later = t0 + seconds(3 * 3600.0)
        LadderMath.wait(fresh, later)
        LadderMath.catchUp(fresh, 5, later)
        assertEquals(0.0, fresh.balance, 0.0)
    }

    @Test
    fun base_income_and_time_played() {
        val idle = LadderState.new(t0)
        LadderMath.advance(idle, 0, 10.0)
        assertEquals(10.0, idle.balance, 1e-9)
        assertEquals(t0 + seconds(10.0), idle.asOf)
    }

    @Test
    fun auto_buy_the_second_it_is_affordable() {
        val one = LadderState.new(t0)
        val bought = LadderMath.advance(one, 5, 20.0)
        assertEquals(1, bought)
        assertEquals(1, one.ownedOf(0))
        assertEquals(20 - 15 + 5 * 0.5, one.balance, 1e-9)
        assertEquals("{\"v\":1,\"asOf\":\"2026-12-03T10:00:20.0000000Z\",\"balance\":7.5,\"earned\":22.5,\"roundEarned\":22.5,\"round\":0,\"memoire\":0,\"clicks\":0,\"owned\":[1]}", one.toJson())
    }

    @Test
    fun a_long_jump_equals_many_ticks() {
        val whole = LadderState.new(t0)
        LadderMath.advance(whole, 5, 3600.0)
        val steps = LadderState.new(t0)
        repeat(18000) { LadderMath.advance(steps, 5, 0.2) }
        assertEquals(whole.owned, steps.owned)
        assertTrue(abs(whole.earned - steps.earned) / whole.earned < 1e-9)
        val (_, cheapest) = LadderMath.cheapest(whole, 5)
        assertTrue((0 until 5).all { LadderMath.cost(it, whole.ownedOf(it)) >= cheapest })
        // The PC's text for the same hour.
        assertEquals(
            "{\"v\":1,\"asOf\":\"2026-12-03T11:00:00.0000000Z\",\"balance\":4984664.936172879,\"earned\":217158154.75212494,\"roundEarned\":217158154.75212494,\"round\":0,\"memoire\":0,\"clicks\":0,\"owned\":[93,76,60,43,27]}",
            whole.toJson(),
        )
    }

    @Test
    fun offline_counts_24_hours_at_most() {
        val away = LadderState.new(t0)
        val later = t0 + 3 * 86_400 * LadderTime.TICKS_PER_SECOND
        assertEquals(LadderMath.OFFLINE_CAP, LadderMath.catchUp(away, 5, later), 1e-6)
        assertEquals(later, away.asOf)
        val day = LadderState.new(t0)
        LadderMath.catchUp(day, 10, later)
        assertEquals(
            "{\"v\":1,\"asOf\":\"2026-12-06T10:00:00.0000000Z\",\"balance\":25305107425355.676,\"earned\":2106278725693136,\"roundEarned\":2106278725693136,\"round\":0,\"memoire\":0,\"clicks\":0,\"owned\":[203,186,170,153,137,121,104,88,71,55]}",
            day.toJson(),
        )
    }

    @Test
    fun a_clock_behind_the_state_plays_nothing() {
        val ahead = LadderState.new(t0 + 3600 * LadderTime.TICKS_PER_SECOND)
        assertEquals(0.0, LadderMath.catchUp(ahead, 5, t0), 0.0)
        assertEquals(0.0, ahead.balance, 0.0)
    }

    @Test
    fun two_devices_same_state_same_time_same_result() {
        val whole = LadderState.new(t0)
        LadderMath.advance(whole, 5, 3600.0)
        val json = whole.toJson()
        val pc = LadderState.fromJson(json, t0)
        val phone = LadderState.fromJson(json, t0)
        LadderMath.catchUp(pc, 5, whole.asOf + 1800 * LadderTime.TICKS_PER_SECOND)
        LadderMath.catchUp(phone, 5, whole.asOf + 1800 * LadderTime.TICKS_PER_SECOND)
        assertEquals(pc.toJson(), phone.toJson())
        assertEquals(json, LadderState.fromJson(json, t0).toJson())
        // And the PC's text for the same half hour.
        assertEquals(
            "{\"v\":1,\"asOf\":\"2026-12-03T11:30:00.0000000Z\",\"balance\":6616904.99183952,\"earned\":542319238.8915446,\"roundEarned\":542319238.8915446,\"round\":0,\"memoire\":0,\"clicks\":0,\"owned\":[99,83,66,50,34]}",
            pc.toJson(),
        )
    }

    @Test
    fun memoire_and_odd_seconds_as_on_the_pc() {
        val s = LadderState.new(t0)
        s.memoire = 7
        s.round = 1
        LadderMath.advance(s, 10, 86400 * 0.5 + 0.123)
        assertEquals(
            "{\"v\":1,\"asOf\":\"2026-12-03T22:00:00.1230000Z\",\"balance\":9142784120825.887,\"earned\":987396307863515.4,\"roundEarned\":987396307863515.4,\"round\":1,\"memoire\":7,\"clicks\":0,\"owned\":[197,181,165,148,132,115,99,82,66,49]}",
            s.toJson(),
        )
    }

    @Test
    fun an_unreadable_state_starts_afresh() {
        assertEquals(0.0, LadderState.fromJson("{broken", t0).balance, 0.0)
        assertEquals(t0, LadderState.fromJson(null, t0).asOf)
    }

    @Test
    fun stages_rounds_and_pictures() {
        val stage = LadderState.new(t0)
        assertEquals(1, LadderMath.stageReached(stage))
        stage.roundEarned = LadderMath.threshold(0, 5)
        assertEquals(5, LadderMath.stageReached(stage))
        assertTrue(LadderMath.threshold(1, 5) == LadderMath.threshold(0, 5) * LadderMath.ROUND_STEP)
        assertEquals(2, LadderMath.shownStage(stage, setOf(1, 2, 4, 5)))
        assertEquals(3, LadderMath.nextPictureToMake(stage, setOf(1, 2, 4, 5)))
        stage.roundEarned = LadderMath.threshold(0, LadderMath.STAGES) * 1.21
        stage.balance = 1234.0
        assertFalse(LadderMath.roundComplete(stage, false))
        assertTrue(LadderMath.roundComplete(stage, true))
        val gain = LadderMath.closeRound(stage)
        assertEquals(11L, gain)
        assertTrue(stage.memoire == 11L && stage.round == 1 && stage.roundEarned == 0.0 && stage.balance == 1234.0)
        assertEquals(1.22, LadderMath.multiplier(stage), 1e-9)
        assertEquals(2, LadderMath.tiersWanted(stage))
    }

    @Test
    fun a_click() {
        val clicked = LadderState.new(t0)
        assertEquals(1.05, LadderMath.click(clicked, 0), 0.0)
        assertEquals(1L, clicked.clicks)
    }

    @Test
    fun numbers_as_the_pc_shows_and_writes_them() {
        val shown = listOf(0.0, 1.25, 9.99, 10.0, 999.9, 1234.5, 9999.9, 10000.0, 12345.6, 999999.0, 1e6, 123456789.0, 4.56e12, 7.89e18, 1.23e21, 99999.99, 100.55, 1005.0)
            .map { LadderMath.format(it) }
        assertEquals(
            listOf("0", "1,2", "9,9", "10", "999", "1 234", "9 999", "10 k", "12,35 k", "1000 k", "1 M", "123,5 M", "4,56 Bn", "7,89 Tn", "1,23e21", "100 k", "100", "1 005"),
            shown,
        )
        val written = listOf(0.0, 1.0, 1.5, 17.25, 0.1, 1e-5, 0.0001, 1e14, 1e15, 123456789012345.6, 1.2345678901234567e16, 3.0e300, 1.0 / 3, 2.6, 60 * 2.6,
            1e16, 1e17, 1.5e17, 1.234e20, 2106278725693136.5, 1.5e-5, 0.00012345, 1e-7, 1.7976931348623157e308, 123e17)
            .map { LadderNumbers.roundTrip(it) }
        assertEquals(
            listOf("0", "1", "1.5", "17.25", "0.1", "1E-05", "0.0001", "100000000000000", "1000000000000000", "123456789012345.6", "12345678901234568", "3E+300",
                "0.3333333333333333", "2.6", "156", "10000000000000000", "1E+17", "1.5E+17", "1.234E+20", "2106278725693136.5", "1.5E-05", "0.00012345", "1E-07",
                "1.7976931348623157E+308", "1.23E+19"),
            written,
        )
    }

    @Test
    fun time_text_reads_back() {
        val t = t0 + 1_234_567L
        assertEquals("2026-12-03T10:00:00.1234567Z", LadderTime.format(t))
        assertEquals(t, LadderTime.parse("2026-12-03T10:00:00.1234567Z"))
        assertEquals(t0, LadderTime.parse("2026-12-03T11:00:00+01:00"))
        assertEquals(t0, LadderTime.parse("2026-12-03T10:00:00"))
        assertNull(LadderTime.parse("hier"))
    }

    @Test
    fun answers_are_read_as_on_the_pc() {
        val stagesAnswer = "```json\n{\"scene\":\"Studio shot.\",\"stages\":[" + (1..16).joinToString(",") { "{\"name\":\"Étape $it\",\"picture\":\"Thing $it.\"}" } + "]}\n```"
        val parsed = LadderPrompts.parseStages(stagesAnswer)
        assertNotNull(parsed)
        assertEquals(15, parsed!!.size)
        assertEquals("Thing 1. Studio shot.", parsed[0].second)
        assertEquals("Étape 15", parsed[14].first)
        assertNull(LadderPrompts.parseStages("{\"stages\":[{\"name\":\"a\",\"picture\":\"b\"}]}"))
        assertNull(LadderPrompts.parseStages("no json"))
        val toolsAnswer = "Here: {\"currency\":\"Miettes\",\"tools\":[{\"name\":\"Cuillère\",\"icon\":\"a spoon\"},{\"name\":\"cuillère\",\"icon\":\"x\"}," +
            (2..6).joinToString(",") { "{\"name\":\"Outil $it\",\"icon\":\"tool $it\"}" } + ",]}"
        val tools = LadderPrompts.parseTools(toolsAnswer)
        assertNotNull(tools)
        assertEquals(LadderMath.TIER_SIZE, tools!!.first.size)
        assertEquals("Miettes", tools.second)
        assertEquals(1, tools.first.count { it.first.equals("cuillère", ignoreCase = true) })
        // A thinking model's notes before its answer are left out.
        assertNotNull(LadderPrompts.parseTools("<think>{\"tools\":[]}</think>$toolsAnswer"))
    }

    @Test
    fun questions_are_the_pc_words() {
        val q = LadderPrompts.toolsQuestion("cuisine \"chef\"", 1, listOf("Cuillère"), wantCurrency = true)
        assertTrue(q.startsWith("You design the tools of an idle game. Its theme (in French): \"cuisine 'chef'\".\nWrite the next 5 tools of the ladder (tier 2). "))
        assertTrue(q.endsWith("Answer with JSON only, no other text: {\"currency\":\"...\",\"tools\":[{\"name\":\"...\",\"icon\":\"...\"}]}"))
        assertEquals(
            "Transform the subject into this: a big cake. It is the same subject, grown into its next stage. Keep exactly the same framing, background, lighting and art style. Do not add any other subject.",
            LadderPrompts.editPrompt("a big cake."),
        )
        assertEquals(
            "A simple flat game icon: Fouet. One single object, centered, bold clean shapes, soft colours, thick outline, plain light background, no text, no letters.",
            LadderPrompts.iconPrompt("Fouet", ""),
        )
    }
}
