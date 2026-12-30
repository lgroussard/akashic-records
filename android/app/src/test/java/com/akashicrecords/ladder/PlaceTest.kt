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
        val trunk = "le \"tronc\",\nson écorce → brune"
        val tree = LadderCriteria.withFixed(LadderCriteria.withPlace(LadderCriteria.join("un arbre", listOf("peu de feuilles" to "très feuillu")), "un pré"), trunk)
        val evolves = "\"evolution\":[{\"start\":\"s1\",\"faint\":\"s2\",\"halfway\":\"s3\",\"closer\":\"s4\",\"almost\":\"s5\",\"end\":\"s6\"}],"
        val grown = LadderPrompts.parseRunStages("{\"place\":\"a meadow\",$evolves$stages", 0, 0, LadderPrompts.withFixedSaid(tree, "{\"fixed\":\"a dark brown trunk.\"}"))!!
        val plain = "One grown adult, x. Scene: Thing. Look: " + LadderPrompts.PLAIN_LOOK
        val mine = listOf(
            text, LadderPrompts.runStagesQuestion(text, 0), LadderPrompts.runStagesQuestion(text, 12), LadderPrompts.runStagesQuestion(simple, 5),
            LadderPrompts.storyStagesQuestion(text, LadderPrompts.RunStory("a quiet bar", listOf("one", "two.", "three")), 5), LadderCriteria.line(text), english[3].picture, LadderPrompts.MOODS.joinToString("|"),
            pc[8], pc[8].split("|").joinToString("|") { LadderPrompts.stageName(it, simple) },
            tree, LadderPrompts.fixedQuestion(tree), LadderPrompts.someoneQuestion("un \"arbre\""), LadderPrompts.runStagesQuestion(tree, 3), LadderPrompts.storyStagesQuestion(tree, LadderPrompts.RunStory("a quiet bar", listOf("one", "two.", "three")), 9), LadderCriteria.line(tree), grown[7].picture,
            (1..15).joinToString("|") { LadderPrompts.runPicturePrompt(plain, 3, it) }, LadderPrompts.runStagesQuestion("une sorcière", 3, true), LadderPrompts.runStagesQuestion(tree, 3, false),
            LadderPrompts.storyStagesQuestion("une sorcière", LadderPrompts.RunStory("a quiet bar", listOf("one", "two.", "three")), 9, true), (0 until 16).flatMap { t -> (1..15).map { LadderPrompts.postureOf(t, it) } }.joinToString("|"),
        )
        assertEquals(pc.size, mine.size)
        for (i in mine.indices) assertEquals(pc[i], mine[i])
        assertEquals("un \"vieux\" phare, murs - ronds", LadderCriteria.placeOf(text))
        assertEquals(bare, LadderCriteria.withPlace(text, " "))
        assertEquals(listOf("names", "someone", "fixed", null), listOf(emptyList(), listOf("names"), listOf("names", "someone"), listOf("names", "someone", "fixed")).map { LadderPrompts.firstQuestion(tree, it)?.first })
        assertEquals(null, LadderPrompts.firstQuestion(text, emptyList()))
        assertEquals(listOf(true, false, null, null), listOf("{\"someone\":true}", "{\"someone\":false}", "{\"names\":[]}", "rien").map { LadderPrompts.hasSomeone(it) })
        assertEquals("un arbre", LadderCriteria.split(tree).first)
        assertEquals("", LadderCriteria.fixedOf(LadderCriteria.withFixed(tree, "")))
        assertEquals(LadderCriteria.fixedOf(tree), LadderCriteria.fixedOf(MuseumPeople.withCharacter(tree, "Tracer d'Overwatch")))
        assertEquals("ses gants", LadderCriteria.fixedOf(LadderPrompts.withNamed(LadderCriteria.withFixed("Tracer au repos", "ses gants"), "{\"names\":[\"Tracer from Overwatch\"]}")))
        assertEquals("un arbre" to "le 'tronc', son écorce - brune", LadderCriteria.split(tree).first to LadderPrompts.parseRunStages("{$evolves$stages", 0, 0, tree)!![4].picture.substringAfter("Exact details: ").substringBefore(". Place"))
        assertEquals(false, "trunk" in LadderPrompts.lotTitlesQuestion(tree, listOf(grown[0].picture)))
        assertEquals(true, "epic" in LadderPrompts.runPicturePrompt(plain, 3, 15, true) && "phone" !in LadderPrompts.runPicturePrompt("Thing. Look: oil painting", 3, 15))
        assertEquals("une gardienne", LadderCriteria.split(text).first)
        assertEquals("Thing 15. Place: un phare, " + LadderPrompts.MOODS[0], LadderPrompts.parseRunStages("{$stages", 0, 0, simple)!![14].picture)
        assertEquals("un phare", LadderCriteria.placeOf(LadderPrompts.withNamed(LadderCriteria.withPlace("Tracer au repos", "un phare"), "{\"names\":[\"Tracer from Overwatch\"]}")))
        assertEquals(LadderCriteria.placeOf(text), LadderCriteria.placeOf(MuseumPeople.withCharacter(text, "Tracer d'Overwatch")))
        assertEquals(false, "lighthouse" in LadderPrompts.lotTitlesQuestion(simple, listOf(english[0].picture)))
    }
}
