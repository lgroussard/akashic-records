package com.akashicrecords.ladder

import org.json.JSONArray
import org.junit.Assert.assertEquals
import org.junit.Test

/** The place the player chooses for a game's pictures: the same text and the same questions as the PC's (PlaceChecks.cs, ladder/lieu-pc.txt). */
class PlaceTest {
    @Test
    fun the_place_is_kept_asked_and_said_as_on_the_pc() {
        val pc = javaClass.classLoader!!.getResourceAsStream("ladder/lieu-pc.txt")!!.readBytes().toString(Charsets.UTF_8).trim().lines().map { JSONArray("[$it]").getString(0) }
        val bare = LadderCriteria.join("une gardienne", listOf("a" to "b"), listOf("35 ans"))
        val text = LadderCriteria.withPlace(bare, "un \"vieux\" phare,\nmurs → ronds")
        val simple = LadderCriteria.withPlace("x", "un phare")
        val stages = "\"stages\":[" + (1..15).joinToString(",") { "{\"name\":\"N$it\",\"picture\":\"Thing $it.\"}" } + "]}"
        val english = LadderPrompts.parseRunStages("{\"place\":\"an old lighthouse.\",\"scene\":\"a photo\",$stages", 0, 0, simple)!!
        val mine = listOf(
            text, LadderPrompts.runStagesQuestion(text, 0), LadderPrompts.runStagesQuestion(text, 12), LadderPrompts.runStagesQuestion(simple, 5),
            LadderPrompts.storyStagesQuestion(text, LadderPrompts.RunStory("a quiet bar", listOf("one", "two.", "three"))), LadderCriteria.line(text), english[3].picture, LadderPrompts.MOODS.joinToString("|"),
            pc[8], pc[8].split("|").joinToString("|") { LadderPrompts.stageName(it, simple) },
        )
        assertEquals(pc.size, mine.size)
        for (i in mine.indices) assertEquals(pc[i], mine[i])
        assertEquals("un \"vieux\" phare, murs - ronds", LadderCriteria.placeOf(text))
        assertEquals(bare, LadderCriteria.withPlace(text, " "))
        assertEquals("une gardienne", LadderCriteria.split(text).first)
        assertEquals("Thing 15. Place: un phare, " + LadderPrompts.MOODS[0], LadderPrompts.parseRunStages("{$stages", 0, 0, simple)!![14].picture)
        assertEquals("un phare", LadderCriteria.placeOf(LadderPrompts.withNamed(LadderCriteria.withPlace("Tracer au repos", "un phare"), "{\"names\":[\"Tracer from Overwatch\"]}")))
        assertEquals(LadderCriteria.placeOf(text), LadderCriteria.placeOf(MuseumPeople.withCharacter(text, "Tracer d'Overwatch")))
        assertEquals(false, "lighthouse" in LadderPrompts.lotTitlesQuestion(simple, listOf(english[0].picture)))
    }
}
