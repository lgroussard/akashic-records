package com.akashicrecords.ladder

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Instant

/**
 * The PC's roguelike smoke checks (src/AkashicRecords.Storage.SmokeTest, block « Roguelike: the run engine ») and a
 * cross-check against the desktop engine itself: test resource ladder/rogue-pc.txt holds what the PC's
 * RogueRun / RogueFight / LadderPrompts printed for the same inputs (a throwaway console over src/AkashicRecords.Domain,
 * 2026-12-04): fresh runs' JSON, SplitMix64 numbers, number and string texts, two whole scripted runs played tick by
 * tick, a farm caught up while away, weak points cleaned, run stages read. Both devices must give the same text.
 */
class RogueTest {
    private val t0 = LadderTime.fromInstant(Instant.parse("2026-12-04T10:00:00Z"))
    private val hour = 3600L * LadderTime.TICKS_PER_SECOND

    private val pc: Map<String, String> by lazy {
        val text = javaClass.classLoader!!.getResourceAsStream("ladder/rogue-pc.txt")!!.readBytes().toString(Charsets.UTF_8)
        text.split('\n').filter { it.contains('=') }.associate { it.substringBefore('=') to it.substringAfter('=') }
    }

    // ---------------------------------------------------------------- the PC's smoke checks

    @Test
    fun a_run_starts_and_reads_back() {
        val fresh = RogueRun.new(0, 0, 42, emptyList(), t0)
        assertTrue(fresh.phase == RogueRun.FIGHT && fresh.room == 0 && fresh.left == fresh.fightCount && fresh.gold == RogueMath.START_GOLD &&
            fresh.skills[RogueMath.SKILL_POWER_STRIKE] == 1)
        val again = RogueRun.fromJson(fresh.toJson())!!
        assertEquals(fresh.toJson(), again.toJson())
        assertEquals(again.next01(), RogueRun.fromJson(fresh.toJson())!!.next01(), 0.0)
        assertNull("an older game's state is not taken for a run", RogueRun.fromJson(LadderState.new(t0).toJson()))
    }

    @Test
    fun a_scripted_player_climbs_and_never_dies_on_a_farm() {
        var farmDeaths = 0
        fun play(seed: Long): Pair<Boolean, Int> {
            val run = RogueRun.new(0, 0, seed, emptyList(), t0)
            val combat = RogueCombat()
            val events = ArrayList<FightEvent>()
            val rng = java.util.Random(seed)
            var guard = 0
            while (guard < 400 && !run.over) {
                guard++
                if (run.phase == RogueRun.PICK) { run.pickPassive(run.offer[0]); continue }
                if (run.phase == RogueRun.REWARD) { run.pickSkill(run.offer[0]); continue }
                if (run.phase == RogueRun.FARM && run.gaugeLevel != 0) { run.leaveFarm(); continue }
                val fight = RogueFight(run, combat, run.room > 0)
                if (run.isBoss) run.bossSeen()
                val before = run.farmKills
                var t = 0.0
                while (t < 3600 && !fight.finished) {
                    events.clear()
                    fight.tick(0.25, events)
                    if (run.phase == RogueRun.FARM && (run.farmKills > before + 50 || run.gaugeLevel != 0)) break
                    fight.click(fight.zoneOn && rng.nextDouble() < 0.5, events)
                    for (s in intArrayOf(RogueMath.SKILL_POWER_STRIKE, RogueMath.SKILL_FRENZY, RogueMath.SKILL_SHIELD)) fight.useSkill(s, events)
                    if (run.life < run.maxLife * 0.9) fight.useSkill(RogueMath.SKILL_SECOND_WIND, events)
                    var bought = false
                    for (o in listOf(RogueRun.BUY_LIFE, RogueRun.BUY_CLICK) + (RogueMath.alliesOpen(run.floor) - 1 downTo 0)) while (run.buy(o)) bought = true
                    if (bought) fight.refresh()
                    if (events.any { it.kind == FightEvent.DIED } && run.phase == RogueRun.FARM) farmDeaths++
                    t += 0.25
                }
                if (run.phase == RogueRun.FARM) run.leaveFarm()
            }
            return (run.phase == RogueRun.WON) to run.floor
        }
        val games = (1..12L).map { play(it) }
        assertEquals("nobody dies on a farm", 0, farmDeaths)
        assertTrue("floors reached: " + games.joinToString(" ") { if (it.first) "W" else it.second.toString() }, games.count { it.second >= 4 } >= 6)
    }

    @Test
    fun the_farm_runs_while_away_and_nothing_else() {
        val farm = RogueRun.new(0, 0, 7, emptyList(), t0)
        farm.owned[0] = 40; farm.phase = RogueRun.FARM; farm.life = farm.maxLife / 2
        val kills = farm.catchUp(t0 + 2 * hour)
        assertTrue(kills > 0 && farm.farmKills == kills && farm.life > farm.maxLife / 2 && farm.asOf == t0 + 2 * hour)
        val paused = RogueRun.new(0, 0, 7, emptyList(), t0)
        paused.catchUp(t0 + 5 * hour)
        assertTrue(paused.left == paused.fightCount && paused.life == paused.maxLife && paused.gold == RogueMath.START_GOLD)
        val next = RogueRun.new(2, 3, 9, listOf(4, 15, 2), t0)
        next.phase = RogueRun.WON
        val after = next.next(t0)
        assertTrue(after.palier == 3 && after.runIndex == 4 && after.reached.take(3) == listOf(4, 15, 2) && after.floor == 1)
    }

    // ---------------------------------------------------------------- the same text as the PC

    @Test
    fun fresh_runs_write_the_pcs_json() {
        assertEquals(pc["A"], RogueRun.new(0, 0, 42, emptyList(), t0).toJson())
        val hint = "  les poignées \"é\" <b>&'+`\n\tü😀\\ \u0001 "
        val b = RogueRun.new(3, 2, java.lang.Long.parseUnsignedLong("DEADBEEFCAFEBABE", 16), listOf(4, 15), t0 + 1234567, hint)
        assertEquals(pc["B"], b.toJson())
        // and read the PC's text back to the same text
        assertEquals(pc["B"], RogueRun.fromJson(pc["B"])!!.toJson())
        assertEquals("les poignées \"é\" <b>&'+`\n\tü😀\\ \u0001", RogueRun.fromJson(pc["B"])!!.hint)
    }

    @Test
    fun random_numbers_and_texts_are_the_pcs() {
        val seq = RogueRun().apply { rng = 42 }
        assertEquals(pc["C"], (0 until 8).joinToString(",") { LadderNumbers.roundTrip(seq.next01()) })
        val seq2 = RogueRun().apply { rng = -1L }
        assertEquals(pc["C2"], (0 until 4).joinToString(",") { LadderNumbers.roundTrip(seq2.next01()) } + "," + seq2.nextInt(7))
        val numbers = doubleArrayOf(1e15, 123456789012345680.0, 1e16, 1.2345e16, 1e17, 1e-5, 0.0001, 1.5e-7, 1000.0, 0.1, 2.0 / 3, 1e21, 1234.5)
        assertEquals(pc["D"], numbers.joinToString("|") { LadderNumbers.roundTrip(it) })
        assertEquals(pc["E"], LadderPrompts.jsonString("  les poignées \"é\" <b>&'+`\n\tü😀\\ \u0001 "))
    }

    @Test
    fun scripted_runs_end_as_on_the_pc() {
        assertEquals(pc["F"], scripted(2026))
        assertEquals(pc["F2"], scripted(7))
    }

    @Test
    fun a_farm_caught_up_ends_as_on_the_pc() {
        val farm = RogueRun.new(0, 0, 7, emptyList(), t0)
        farm.owned[0] = 40; farm.phase = RogueRun.FARM; farm.life = farm.maxLife / 2
        farm.passives.add(25)
        val kills = farm.catchUp(t0 + 2 * hour)
        assertEquals(pc["G"], "$kills " + farm.toJson())
        assertEquals(pc["G2"], LadderNumbers.roundTrip(farm.gaugeRatio) + " " + farm.gaugeLevel + " " + LadderNumbers.roundTrip(RogueMath.gaugeRatio(5, 30, 4, 500.0, 1200.0, 9000.0, 2)))
    }

    @Test
    fun weak_points_and_run_stages_are_read_as_on_the_pc() {
        val boxes = LadderPrompts.parseBoxes("<think>x</think> Here: [{\"label\":\"eye\",\"bbox_2d\":[600,100,500,180]},{\"label\":\"big\",\"bbox_2d\":[0,0,900,800]},{\"label\":\"dup\",\"bbox_2d\":[540,120,560,160]},{\"label\":\"bad\",\"bbox_2d\":[1,2,3]},]")
        assertEquals(pc["H"], LadderPrompts.cleanZones(boxes, listOf(LadderPrompts.Box(980.0, 980.0, 1000.0, 1000.0), LadderPrompts.Box(10.0, 500.0, 30.0, 520.0))))
        assertEquals(pc["H2"], LadderPrompts.cleanZones(emptyList()) + " " + LadderPrompts.cleanZones(listOf(LadderPrompts.Box(100.4, 100.5, 101.0, 102.0))))
        assertEquals(2, LadderPrompts.zones(pc["H"]!!).size)

        val answer = "```json\n{\"scene\":\"Soft painterly style.\",\"stages\":[" + (1..15).joinToString(",") { i ->
            "{\"name\":\"Étape $i\",\"picture\":\"Thing $i.\",\"enemies\":[{\"name\":\"Miette $i\",\"look\":\"a crumb \\\"$i\\\".\"}" +
                (if (i % 2 == 0) ",{\"name\":\"Grain\",\"look\":\"a grain é\"}" else "") + "]}"
        } + "]}\n```"
        assertEquals(pc["I2"], LadderPrompts.jsonString(answer))
        val parsed = LadderPrompts.parseRunStages(answer, 5, 2)
        assertNotNull(parsed)
        assertEquals(pc["I"], parsed!![0].picture + "|" + parsed[0].enemies + "|" + parsed[14].enemies)
        val names = LadderPrompts.enemies(parsed[0].enemies).map { it.first }
        assertTrue(names[0] != names[1] && names.all { n -> LadderPrompts.BESTIARY.any { it.first == n } })
        assertEquals(pc["J"], LadderPrompts.jsonString(LadderPrompts.runStagesQuestion("un \"gâteau\"\nqui grandit", 5)))
        assertEquals(pc["K"], LadderPrompts.jsonString(LadderPrompts.storyStagesQuestion("une \"histoire\"", LadderPrompts.RunStory("a quiet bar", listOf("one", "two.", "three", "four")), 5)))
        val full = LadderCriteria.join("une \"sorcière\"", listOf("pas de sourire" to "souriante", "" to "x", "robe → usée" to "robe\ndorée"))
        val story = LadderPrompts.RunStory("a quiet bar", listOf("one", "two.", "three", "four"))
        assertEquals(pc["L"], listOf(full, LadderPrompts.storyQuestion(full), LadderPrompts.runStagesQuestion(full, 5), LadderPrompts.storyStagesQuestion(full, story, 5))
            .joinToString("") { LadderPrompts.jsonString(it) })
        assertEquals(pc["M"], LadderPrompts.jsonString((0 until 12).flatMap { r -> (1..15).map { s -> LadderPrompts.runPicturePrompt("x.", r, s) } }.joinToString("|")))
        assertEquals("une \"sorcière\"" to listOf("pas de sourire" to "souriante", "robe - usée" to "robe dorée"), LadderCriteria.split(full))
        val who = LadderCriteria.join("une sorcière", listOf("a" to "b"), listOf(LadderCriteria.personOf(listOf("", "35 ans", "", "", "longue tresse"), "cicatrice,\nsourcils \"épais\""), "un homme"))
        assertEquals("35 ans, longue tresse, cicatrice, sourcils \"épais\"", LadderCriteria.people(who)[0])
        assertEquals(listOf("", "35 ans", "", "", "longue tresse", "", "", "", "", "") to "cicatrice, sourcils \"épais\"", LadderCriteria.personParts(LadderCriteria.people(who)[0]))
        val duo = LadderPrompts.parseRunStages("{\"stages\":[" + (1..15).joinToString(",") { "{\"name\":\"N$it\",\"picture\":\"Thing $it.\"}" } + "]}", 0, 0, LadderCriteria.join("x", emptyList(), listOf("a", "b")))!!
        assertEquals(pc["N"], listOf(who, LadderCriteria.PERSON_KINDS.joinToString("|") { it.first + ":" + it.second.joinToString(",") }, LadderPrompts.runStagesQuestion(who, 5), LadderPrompts.storyStagesQuestion(who, story, 5),
            (1..15).joinToString("|") { LadderPrompts.runPicturePrompt(duo[it - 1].picture, 3, it) })
            .joinToString("") { LadderPrompts.jsonString(it) })
        assertEquals(listOf("une femme", "118 ans, 25 ans"), LadderCriteria.people(LadderCriteria.join("x", emptyList(), listOf("17 ans, une femme", "9 ans", "118 ans, 25 ans"))))
        val evolvedAnswer = "{\"stages\":[" + (1..15).joinToString(",") { "{\"name\":\"N$it\",\"picture\":\"Thing $it.\"}" } + "],\"evolution\":[{\"start\":\"s1\",\"faint\":\"s2\",\"halfway\":\"s3\",\"closer\":\"s4\",\"almost\":\"s5\",\"end\":\"s6.\"}]}"
        val evolved = LadderPrompts.parseRunStages(evolvedAnswer, 0, 0, LadderCriteria.join("x", listOf("a" to "b"), listOf("35 ans")))!!
        assertEquals(listOf("s1", "s1", "s1", "s2", "s2", "s2", "s3", "s3", "s3", "s4", "s4", "s4", "s5", "s5", "s6.").mapIndexed { i, w -> "One grown adult, 35 ans. Scene: Thing ${i + 1}. $w" }, evolved.map { it.picture })
        assertEquals(null, LadderPrompts.parseRunStages(evolvedAnswer, 0, 0, LadderCriteria.join("x", listOf("a" to "b", "c" to "d"))))
        // A character named in the sentence, two criteria in one sentence, and the portrait's prompts.
        val named = "{\"scene\":\"a photo.\",\"stages\":[" + (1..15).joinToString(",") { "{\"name\":\"N$it\",\"picture\":\"Thing $it.\"}" } + "]"
        val whoAnswer = "{\"names\":[\"Tracer from Overwatch\",\"Nobody\"]}"
        val namesAsked = LadderPrompts.namesQuestion("tracer \"au\" repos")
        val solo = LadderPrompts.parseRunStages("$named}", 0, 0, LadderPrompts.withNamed("tracer au repos", whoAnswer))!!
        val played = LadderCriteria.personOf(listOf("une femme"), "gants noirs", "Tracer, d'Overwatch")
        val playedIn = LadderCriteria.join("x", emptyList(), listOf(played))
        assertEquals("Tracer d'Overwatch", LadderCriteria.characterOf(LadderCriteria.people(playedIn)[0]))
        assertEquals("gants noirs", LadderCriteria.personParts(played).second)
        assertEquals("", LadderCriteria.characterOf("une femme, x"))
        val scenes = "$named}".replace("Thing 1.\"", "This person waits, this person’s hat.\"")
        assertEquals("Tracer from Overwatch (Tracer d'Overwatch), an adult, instantly recognizable, with the true gender, face and hair of this character, une femme, gants noirs. Scene: Tracer from Overwatch waits, Tracer from Overwatch’s hat. Look: a photo.",
            LadderPrompts.parseRunStages(scenes, 0, 0, playedIn)!![0].picture)
        assertEquals(pc["O"], LadderPrompts.jsonString(namesAsked + played + (1..15).joinToString("|") { LadderPrompts.runPicturePrompt(solo[it - 1].picture, 3, it) }))
        fun states(w: String) = "{\"start\":\"${w}1\",\"faint\":\"${w}2\",\"halfway\":\"${w}3\",\"closer\":\"${w}4\",\"almost\":\"${w}5\",\"end\":\"${w}6\"}"
        val two = LadderPrompts.withNamed(LadderCriteria.join("tracer", listOf("a" to "b", "c" to "d")), whoAnswer)
        val oneByOne = "$named,\"evolution\":[${states("s")},${states("s")}]"
        assertEquals(null, LadderPrompts.parseRunStages("$oneByOne}", 0, 0, two))
        assertEquals("Tracer from Overwatch, an adult, instantly recognizable, with the true gender, face and hair of this character. Scene: Thing 15. both6. Look: a photo.", LadderPrompts.parseRunStages("$oneByOne,\"together\":${states("both")}}", 0, 0, two)!![14].picture)
        assertEquals(pc["J2"],LadderPrompts.jsonString(LadderPrompts.weakSpotQuestion("les yeux")) + LadderPrompts.jsonString(LadderPrompts.weakSpotQuestion(" ")))
    }

    @Test
    fun the_plan_makes_pictures_before_play_reaches_them() {
        val run = RogueRun.new(0, 0, 3, emptyList(), t0)
        assertEquals(RoguePlan.Work(RoguePlan.ENEMY, 1, 0), RoguePlan.next(run, emptyList(), true))
        val e0 = LadderPrompts.enemyStage(1, 0)
        val e1 = LadderPrompts.enemyStage(1, 1)
        assertEquals(RoguePlan.Work(RoguePlan.ZONES, 1, 0, e0), RoguePlan.next(run, listOf(RoguePlan.Shot(e0, false)), true))
        val floor1 = listOf(RoguePlan.Shot(e0, true), RoguePlan.Shot(e1, true), RoguePlan.Shot(1, true))
        assertEquals(RoguePlan.Work(RoguePlan.ICON), RoguePlan.next(run, floor1, true))
        assertEquals(RoguePlan.Work(RoguePlan.ENEMY, 2, 0), RoguePlan.next(run, floor1, false))
        // The whole run is made ahead: with floors 1 and 2 ready, floor 3 comes next (then 4… up to 15).
        val floor2 = floor1 + listOf(RoguePlan.Shot(LadderPrompts.enemyStage(2, 0), true), RoguePlan.Shot(LadderPrompts.enemyStage(2, 1), true), RoguePlan.Shot(2, true))
        assertEquals(RoguePlan.Work(RoguePlan.ENEMY, 3, 0), RoguePlan.next(run, floor2, false))
        assertTrue(!RoguePlan.fightReady(run, floor1, 4) && RoguePlan.fightReady(run, floor1, 5) && !RoguePlan.fightReady(run, emptyList(), 5))
        assertEquals(1, RoguePlan.tiersWanted(run))
    }

    // The PC console's Scripted(seed): a fixed player (no randomness of its own) through whole fights.
    private fun scripted(seed: Long): String {
        val run = RogueRun.new(0, 0, seed, emptyList(), t0)
        val combat = RogueCombat()
        val events = ArrayList<FightEvent>()
        val log = StringBuilder()
        var step = 0
        var guard = 0
        while (guard < 300 && !run.over) {
            val g = guard++
            if (run.phase == RogueRun.PICK) {
                if (run.rerolls > 0 && run.floor % 2 == 0) run.reroll()
                run.pickPassive(run.offer[g % run.offer.size])
                continue
            }
            if (run.phase == RogueRun.REWARD) { run.pickSkill(run.offer[run.offer.size - 1]); continue }
            if (run.phase == RogueRun.FARM && run.gaugeLevel != 0) { run.leaveFarm(); continue }
            val fight = RogueFight(run, combat, run.room > 0)
            if (run.isBoss) run.bossSeen()
            val before = run.farmKills
            var n = 0
            var k = 0
            while (k < 7200 && !fight.finished) {
                k++
                events.clear()
                fight.tick(0.25, events)
                if (run.phase == RogueRun.FARM && (run.farmKills > before + 20 || run.gaugeLevel != 0)) break
                step++
                if (step % 2 == 0 || step % 5 == 0) fight.click(fight.zoneOn && step % 3 != 0, events)
                for (s in intArrayOf(RogueMath.SKILL_POWER_STRIKE, RogueMath.SKILL_FRENZY, RogueMath.SKILL_SHIELD)) fight.useSkill(s, events)
                if (run.life < run.maxLife * 0.9) fight.useSkill(RogueMath.SKILL_SECOND_WIND, events)
                var bought = false
                for (o in listOf(RogueRun.BUY_LIFE, RogueRun.BUY_CLICK, RogueRun.BUY_CRIT) + (RogueMath.alliesOpen(run.floor) - 1 downTo 0))
                    if (run.buy(o)) bought = true
                if (bought) fight.refresh()
                for (e in events) n += e.kind + 1
            }
            if (run.phase == RogueRun.FARM) run.leaveFarm()
            log.append(run.floor).append('.').append(run.room).append('.').append(run.phase).append(':').append(n).append(':')
                .append(LadderNumbers.roundTrip(run.gold)).append(':').append(LadderNumbers.roundTrip(run.life)).append(' ')
        }
        return log.toString().trimEnd() + " || " + run.toJson()
    }
}
