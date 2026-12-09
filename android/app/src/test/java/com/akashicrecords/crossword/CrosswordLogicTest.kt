package com.akashicrecords.crossword

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate
import kotlin.random.Random

class CrosswordLogicTest {
    // C A T      1 across CAT, 3 across BEE, 1 down CAB, 2 down TOE.
    // A # O
    // B E E
    private val p = Puzzle.build("t", listOf("CAT", "A#O", "BEE")) { n, a, ans -> "def $n $a $ans" }

    private fun grid(vararg rows: String): MutableList<Char> = rows.joinToString("").map { if (it == ' ') '.' else it }.toMutableList()

    @Test
    fun buildsTheExpectedClues() {
        assertEquals(listOf("CAT", "BEE", "CAB", "TOE"), CrosswordLogic.ordered(p).map { it.answer })
        assertEquals(listOf(1, 3, 1, 2), CrosswordLogic.ordered(p).map { it.number })
    }

    @Test
    fun typingSkipsFilledSquares() {
        val letters = grid("CA ", " # ", "   ")
        val next = CrosswordLogic.afterType(p, letters, Cursor(0, 0, true), wasFilled = false)
        assertEquals(Cursor(0, 2, true), next)
    }

    @Test
    fun theEndOfAWordJumpsToTheNextUnfinishedClue() {
        val letters = grid("CAT", " # ", "   ")
        assertEquals(Cursor(2, 0, true), CrosswordLogic.afterType(p, letters, Cursor(0, 2, true), wasFilled = false))
        // BEE done too: the next unfinished is 1 down (CAB), at its first empty square.
        val more = grid("CAT", " # ", "BEE")
        assertEquals(Cursor(1, 0, false), CrosswordLogic.afterType(p, more, Cursor(2, 2, true), wasFilled = false))
    }

    @Test
    fun aHoleEarlierInTheWordIsFilledFirst() {
        val letters = grid(" AT", " # ", "   ")
        assertEquals(Cursor(0, 0, true), CrosswordLogic.afterType(p, letters, Cursor(0, 2, true), wasFilled = false))
    }

    @Test
    fun aCorrectionInsideAFullWordStepsToTheNextSquare() {
        val letters = grid("CAT", " # ", "   ")
        assertEquals(Cursor(0, 1, true), CrosswordLogic.afterType(p, letters, Cursor(0, 0, true), wasFilled = true))
    }

    @Test
    fun aFullGridStaysPut() {
        val letters = grid("CAT", "A#O", "BEE")
        assertEquals(Cursor(0, 2, true), CrosswordLogic.afterType(p, letters, Cursor(0, 2, true), wasFilled = false))
        assertNull(CrosswordLogic.nextUnfinished(p, letters, CrosswordLogic.ordered(p)[0]))
    }

    @Test
    fun eraseClearsTheSquareThenGoesBackAcrossWords() {
        val letters = grid("CAT", " # ", "B  ")
        // A letter here: cleared, the cursor stays.
        assertEquals(Cursor(2, 0, true) to 6, CrosswordLogic.erase(p, letters, Cursor(2, 0, true)))
        // Empty square inside a word: back one square, cleared.
        assertEquals(Cursor(2, 0, true) to 6, CrosswordLogic.erase(p, letters, Cursor(2, 1, true)))
        // Empty first square of BEE: back to CAT's last square.
        letters[6] = '.'
        assertEquals(Cursor(0, 2, true) to 2, CrosswordLogic.erase(p, letters, Cursor(2, 0, true)))
        // Back onto an empty square: moves, nothing to clear.
        val empty = grid("   ", " # ", "   ")
        assertEquals(Cursor(0, 1, true) to null, CrosswordLogic.erase(p, empty, Cursor(0, 2, true)))
    }

    @Test
    fun resumesOnTheFirstUnfinishedClueOrTheSavedCursor() {
        assertEquals(Cursor(2, 0, true), CrosswordLogic.resume(p, grid("CAT", " # ", "   "), null))
        assertEquals(Cursor(0, 0, true), CrosswordLogic.resume(p, grid("   ", " # ", "   "), null))
        assertEquals(Cursor(1, 2, false), CrosswordLogic.resume(p, grid("   ", " # ", "   "), Cursor(1, 2, false)))
        // A saved direction with no word there flips; a black or outside square falls back.
        assertEquals(Cursor(1, 2, false), CrosswordLogic.resume(p, grid("   ", " # ", "   "), Cursor(1, 2, true)))
        assertEquals(Cursor(0, 0, true), CrosswordLogic.resume(p, grid("   ", " # ", "   "), Cursor(1, 1, true)))
        assertEquals(Cursor(0, 0, true), CrosswordLogic.resume(p, grid("   ", " # ", "   "), Cursor(7, 0, true)))
    }

    @Test
    fun honestStatus() {
        val wrong = grid("CAT", "A#O", "BEA")
        assertTrue(CrosswordLogic.isFull(p, wrong))
        assertFalse(CrosswordLogic.isSolved(p, wrong))
        assertEquals(setOf(8), CrosswordLogic.errors(p, wrong))
        assertEquals("Grille pleine · 1 erreur", CrosswordLogic.statusText(false, PlayMeta(), true, 1, 1f))
        assertEquals("Grille pleine · 3 erreurs", CrosswordLogic.statusText(false, PlayMeta(), true, 3, 1f))
        assertEquals("50 %", CrosswordLogic.statusText(false, PlayMeta(), false, 0, 0.5f))
        assertEquals("✓ terminée", CrosswordLogic.statusText(true, PlayMeta(), true, 0, 1f))
        assertEquals("✓ terminée avec aide", CrosswordLogic.statusText(true, PlayMeta(helps = 2), true, 0, 1f))
        assertEquals("solution affichée", CrosswordLogic.statusText(true, PlayMeta(helps = 1, shown = true), true, 0, 1f))
        assertTrue(CrosswordLogic.isSolved(p, grid("CAT", "A#O", "BEE")))
    }

    @Test
    fun playMetaRoundTripsInsideThePuzzleJson() {
        val json = p.toJson()
        assertEquals(PlayMeta(), PlayMeta.read(json))
        val withMeta = PlayMeta.write(json, PlayMeta(3, true, Cursor(2, 1, true)))
        assertEquals(PlayMeta(3, true, Cursor(2, 1, true)), PlayMeta.read(withMeta))
        assertEquals(p, Puzzle.fromJson(withMeta))
    }

    @Test
    fun gridNumbersNeverRepeatAfterADeletion() {
        assertEquals(1, CrosswordLogic.nextGridNumber(emptyList()))
        assertEquals(6, CrosswordLogic.nextGridNumber(listOf("Grille n°1", "Grille n°5", "Grille du jour · 9 décembre", "Mon import")))
    }

    @Test
    fun clueFilterDropsCluesThatGiveTheAnswerAway() {
        assertFalse(ClueFilter.keep("MAISON", "Petite maisonnette"))
        assertFalse(ClueFilter.keep("ECOLE", "Relatif à l'École"))
        assertFalse(ClueFilter.keep("CREME", "Crémerie : où l'on vend de la crème")) // accents folded
        assertFalse(ClueFilter.keep("ART", "Un art majeur"))
        assertTrue(ClueFilter.keep("ART", "Partie de la culture")) // a short answer must be a whole word
        assertFalse(ClueFilter.keep("ABACA", "Famille des musacées"))
        assertFalse(ClueFilter.keep("SESTERCE", "Ancienne monnaie romaine"))
        assertFalse(ClueFilter.keep("FICUS", "Genre de plantes"))
        assertFalse(ClueFilter.keep("LOIRE", ""))
        assertTrue(ClueFilter.keep("LOIRE", "Fleuve de Nantes"))
    }

    @Test
    fun wordListParseFiltersAndCollectsTheAkashicWords() {
        val map = LinkedHashMap<String, String>()
        val own = HashSet<String>()
        WordList.parse(sequenceOf("# comment", "LOIRE\tFleuve de Nantes", "MAISON\tPetite maison", "Été\tSaison chaude"), map, own)
        WordList.parse(sequenceOf("MAISON\tLieu où l'on habite", "LOIRE\tAutre définition"), map)
        assertEquals(mapOf("LOIRE" to "Fleuve de Nantes", "ETE" to "Saison chaude", "MAISON" to "Lieu où l'on habite"), map)
        assertEquals(setOf("LOIRE", "ETE"), own)
    }

    @Test
    fun mixFavoursTheAkashicWordsThreeForOne() {
        val own = (1..30).map { "OWN$it" }
        val other = (1..300).map { "OTH$it" }
        val order = Generator.mix(own + other, own.toSet(), Random(1))
        assertEquals(330, order.size)
        val first40 = order.take(40)
        assertEquals(30, first40.count { it.startsWith("OWN") })
        assertEquals(10, first40.count { it.startsWith("OTH") })
    }

    private val words = linkedMapOf(
        "LOIRE" to "Fleuve", "NANTES" to "Ville", "ROSE" to "Fleur", "SEL" to "Assaisonne", "TOMATE" to "Rouge", "ESSAI" to "Tentative",
        "RAT" to "Rongeur", "TAS" to "Pile", "ETE" to "Saison", "SOLEIL" to "Astre", "ARBRE" to "Chêne", "LISTE" to "Énumération",
        "TERRE" to "Planète", "LIRE" to "Bouquiner", "SORTIE" to "Issue", "ROTI" to "Viande", "AIL" to "Bulbe", "ILE" to "Terre entourée",
    )

    @Test
    fun theDailyGridIsTheSameForTheSameDay() {
        val day = LocalDate.of(2026, 12, 9)
        val a = CrosswordGames.dailyPuzzle(words, setOf("LOIRE", "NANTES"), day)
        val b = CrosswordGames.dailyPuzzle(words, setOf("LOIRE", "NANTES"), day)
        assertEquals(a.toJson(), b.toJson())
        assertEquals(CrosswordLogic.dailySize(day), a.rows)
        assertTrue(a.clues.isNotEmpty())
        assertEquals(CrosswordLogic.dailySeed(day), CrosswordLogic.dailySeed(LocalDate.parse("2026-12-09")))
        assertTrue(CrosswordLogic.dailySeed(day) != CrosswordLogic.dailySeed(day.plusDays(1)))
        assertTrue(CrosswordLogic.isDailyOf(CrosswordLogic.DAILY_SOURCE, "2026-12-09T08:00:00", day))
        assertFalse(CrosswordLogic.isDailyOf("Générée", "2026-12-09T08:00:00", day))
        assertFalse(CrosswordLogic.isDailyOf(CrosswordLogic.DAILY_SOURCE, "2026-12-08T08:00:00", day))
    }

    @Test
    fun ipuzUsesTheFilesOwnNumbers() {
        val text = """
            {"version":"http://ipuz.org/v2","kind":["http://ipuz.org/crossword#1"],"dimensions":{"width":3,"height":3},
             "puzzle":[[7,0,{"cell":9}],[0,"#",0],[12,0,0]],
             "solution":[["C","A","T"],["A","#","O"],["B","E","E"]],
             "clues":{"Across":[[7,"Félin"],[12,"Abeille anglaise"]],"Down":[["7","Taxi anglais"],{"number":9,"clue":"Doigt de pied anglais"}]}}
        """.trimIndent()
        val puzzle = Ipuz.parse(text, "x")
        val byAnswer = puzzle.clues.associateBy { it.answer }
        assertEquals(7, byAnswer.getValue("CAT").number)
        assertEquals("Félin", byAnswer.getValue("CAT").text)
        assertEquals("Abeille anglaise", byAnswer.getValue("BEE").text)
        assertEquals("Taxi anglais", byAnswer.getValue("CAB").text)
        assertEquals(9, byAnswer.getValue("TOE").number)
        assertEquals("Doigt de pied anglais", byAnswer.getValue("TOE").text)
    }
}
