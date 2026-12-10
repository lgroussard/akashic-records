package com.akashicrecords.games.learn

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import kotlin.random.Random

class LearnContentTest {
    private val terms: List<CookingTerm> by lazy {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "app/src/main/assets/learn/cuisine.tsv") }.plus(
                generateSequence(File("").absoluteFile) { it.parentFile }.map { File(it, "src/main/assets/learn/cuisine.tsv") },
            ).first { it.exists() }
        file.useLines { CookingTerms.parse(it) }
    }

    @Test
    fun cookingFileIsValid() {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }.map { File(it, "src/main/assets/learn/cuisine.tsv") }.firstOrNull { it.exists() }
            ?: generateSequence(File("").absoluteFile) { it.parentFile }.map { File(it, "app/src/main/assets/learn/cuisine.tsv") }.first { it.exists() }
        // Every row has exactly four fields.
        file.readLines().filter { it.isNotBlank() && !it.startsWith("#") }.forEach { line ->
            assertEquals("4 champs : $line", 4, line.split('\t').size)
        }
        assertTrue("expanded offline lexicon, got ${terms.size}", terms.size >= 300)
        assertEquals("unique keys", terms.size, terms.map { it.key }.toSet().size)
        assertEquals("unique terms", terms.size, terms.map { Fold.of(it.term) }.toSet().size)
        terms.forEach { t ->
            assertTrue("empty field in ${t.key}", t.key.isNotBlank() && t.term.isNotBlank() && t.definition.isNotBlank() && t.category.isNotBlank())
            assertTrue("key ${t.key}", t.key.matches(Regex("[a-z0-9_]+")))
            assertTrue("category of ${t.key}: ${t.category}", t.category in CookingTerms.CATEGORIES)
            assertTrue("definition of ${t.key} too short", t.definition.length >= 20)
            // A definition never gives its own term away (definition → term questions).
            assertFalse("${t.key}: the definition contains the term", Fold.containsWord(t.definition, t.term))
        }
        listOf("technique", "ustensile", "plat libanais").forEach { c ->
            assertTrue("curated category $c has entries", terms.count { it.category == c } >= 10)
        }
    }

    @Test
    fun cookingQuestionsAlternateAndPreferTheSameCategory() {
        val t = terms.first { it.key == "deglacer" }
        val q0 = LearnQuestions.cooking(t, terms, 0, null, Random(3))
        assertEquals(t.definition, q0.answer)
        assertEquals(3, q0.choices.size)
        assertTrue(t.definition in q0.choices)
        val q1 = LearnQuestions.cooking(t, terms, 1, RecipeRef(7, "Risotto", ""), Random(3))
        assertEquals(t.term, q1.answer)
        assertEquals(t.definition, q1.body)
        assertEquals(7, q1.linkId)
        val others = q1.choices - t.term
        assertTrue(others.all { o -> terms.first { it.term == o }.category == "technique" })
    }

    @Test
    fun culinaryLexiconIncludesJapaneseCuisineTerms() {
        val normalizedTerms = terms.map { Fold.of(it.term) }.toSet()
        listOf("nori", "udon", "yuzu", "ramen").forEach { term ->
            assertTrue("missing Japanese cooking term: $term", term in normalizedTerms)
        }
    }

    @Test
    fun recipesMatchTermsAccentFolded() {
        val t = terms.first { it.key == "deglacer" }
        val recipes = listOf(RecipeRef(1, "Sauce", "Deglacer au vin blanc"), RecipeRef(2, "Soupe", "Rien à voir"))
        assertEquals(listOf(1), CookingTerms.inRecipes(t, recipes) { it.text }.map { it.id })
        val pc = terms.first { it.key == "pois_chiche" }
        assertEquals(listOf(3), CookingTerms.inRecipes(pc, listOf(RecipeRef(3, "Houmous", "400 g de POIS CHICHES cuits"))) { it.text }.map { it.id })
    }

    @Test
    fun wordQuestionsOfEachKind() {
        val words = listOf(WordItem("k1", "acribie", "Soin minutieux", null), WordItem("k2", "ubiquité", "Don d'être partout", "Il a le don d'ubiquité"),
            WordItem("k3", "hapax", "Mot employé une seule fois", null), WordItem("k4", "syzygie", "Alignement d'astres", null))
        val m = LearnQuestions.word(words[1], words, LearnQuestions.WordKind.MEANING, Random(1))
        assertEquals("Don d'être partout", m.answer)
        assertEquals(3, m.choices.toSet().size)
        assertTrue(m.reveal!!.contains("Ex. : Il a le don"))
        val w = LearnQuestions.word(words[1], words, LearnQuestions.WordKind.WORD, Random(1))
        assertEquals("ubiquité", w.answer)
        assertEquals("Don d'être partout", w.body)
        val r = LearnQuestions.word(words[1], words, LearnQuestions.WordKind.RECALL, Random(1))
        assertTrue(r.isRecall)
        // Rotation by right answers, recall when there are too few words for decoys.
        assertEquals(LearnQuestions.WordKind.MEANING, LearnQuestions.wordKind(0, 10))
        assertEquals(LearnQuestions.WordKind.WORD, LearnQuestions.wordKind(1, 10))
        assertEquals(LearnQuestions.WordKind.RECALL, LearnQuestions.wordKind(2, 10))
        assertEquals(LearnQuestions.WordKind.MEANING, LearnQuestions.wordKind(3, 10))
        assertEquals(LearnQuestions.WordKind.RECALL, LearnQuestions.wordKind(0, 2))
        // Two words only: a choice question falls back to recall.
        assertTrue(LearnQuestions.word(words[0], words.take(1), LearnQuestions.WordKind.MEANING).isRecall)
    }

    @Test
    fun observationQuestionHidesTheTitleAndOffersTheSameCategory() {
        val o = ObservationItem("2026-01-02T10:00:00", "Dans Alien, la lumière froide du vaisseau raconte la solitude mieux que les dialogues.", 1, "Alien", 0, null, "2 janvier 2026")
        val works = listOf(WorkRef(1, "Alien", 0, null), WorkRef(2, "Brazil", 0, "c/2.jpg"), WorkRef(3, "Heat", 0, null), WorkRef(4, "Dune", 3, null))
        val q = LearnQuestions.observation(o, works, Random(2))
        assertNotNull(q)
        assertFalse(q!!.body!!.contains("Alien"))
        assertTrue(q.body!!.startsWith("Dans …, la lumière"))
        assertEquals(setOf("Alien", "Brazil", "Heat"), q.choices.toSet())
        assertEquals(q.choices.indexOf("Brazil").let { q.choiceImages!![it] }, "c/2.jpg")
        assertEquals("Alien · 2 janvier 2026", q.reveal)
        assertNull(LearnQuestions.observation(o, listOf(WorkRef(1, "Alien", 0, null))))
    }

    @Test
    fun maskTitleIgnoresAccentsAndCase() {
        assertEquals("J'ai revu … hier.", LearnQuestions.maskTitle("J'ai revu AMÉLIE hier.", "Amélie"))
        assertEquals("Sans titre ici", LearnQuestions.maskTitle("Sans titre ici", "Up"))
    }

    @Test
    fun dictionaryCardsKeepCleanUncommonWords() {
        val common = setOf("MAISON")
        assertTrue(DictionaryCards.isGood("ABACULE", "Petit élément cubique d'une mosaïque", common))
        assertFalse(DictionaryCards.isGood("MAISON", "Bâtiment où l'on habite tous les jours", common))
        assertFalse(DictionaryCards.isGood("ABC", "Trop court pour une carte de mot", common))
        assertFalse(DictionaryCards.isGood("ABAISSANT", "Qui abaisse", common))
        assertFalse(DictionaryCards.isGood("FORMULE", "Voir l'article précédent pour le sens", common))
        assertFalse(DictionaryCards.isGood("CHANTANT", "Participe présent de chanter, au sens propre", common))
        assertFalse(DictionaryCards.isGood("CHANTEUR", "Personne qui fait le métier de chanteur", common))
        val picked = DictionaryCards.pick(mapOf("ABACULE" to "Petit élément cubique d'une mosaïque", "MAISON" to "Bâtiment où l'on habite tous les jours"),
            common, emptySet(), 5)
        assertEquals(listOf("ABACULE"), picked.map { it.first })
        assertTrue(DictionaryCards.pick(mapOf("ABACULE" to "Petit élément cubique d'une mosaïque"), common, setOf("abacule"), 5).isEmpty())
    }
}
