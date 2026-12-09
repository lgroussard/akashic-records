package com.akashicrecords.games.learn

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

// The user's real Samsung Notes format (« Mots: » section of a note, lines written fast) and their cleaned list.
class SamsungWordsTest {
    private fun one(line: String) = WordParser.parse("✒️ Poésie:\nMots:\n$line\nPoèmes:\nUn poème : pas un mot").entries.single()

    @Test
    fun onlyTheMotsSectionIsRead() {
        val note = "✒️ Poésie:\nUne idée de poème, à reprendre\nMots:\nTalure: meurtrissure fruit\nCallipyge\nPoèmes:\nLa nuit : un vers\nAube - autre"
        val p = WordParser.parse(note)
        assertTrue(p.section)
        assertEquals(listOf("Talure", "Callipyge"), p.entries.map { it.word })
        assertTrue(p.unparsed.isEmpty())
        // Without « Mots: », everything is read.
        assertTrue(!WordParser.parse("Talure: meurtrissure fruit").section)
    }

    @Test
    fun realLineShapes() {
        assertEquals(ParsedWord("Talure", "meurtrissure fruit"), one("Talure: meurtrissure fruit"))
        assertEquals(ParsedWord("Grigner", "Plisser un tissu"), one("Grigner, plisser un tissu"))
        assertEquals(ParsedWord("Sempervirent", "(adj.) Feuilles tjrs vertes"), one("Sempervirent adj. Feuilles tjrs vertes"))
        assertEquals(ParsedWord("Hypnagogie", "état sommeil/eveil", null, WordParser.CHECK_GUESS), one("Hypnagogie état sommeil/eveil"))
        assertEquals(ParsedWord("Beylisme", "", "Il avait le Beylisme de chercher", WordParser.CHECK_MISSING), one("Beylisme. Il avait le Beylisme de chercher"))
        assertEquals(ParsedWord("Callipyge", "", null, WordParser.CHECK_MISSING), one("Callipyge"))
        assertEquals(ParsedWord("Hyalin", "diaphane"), one("Hyalin/diaphane"))
        assertEquals(ParsedWord("Gokotta", "(suédois)", null, WordParser.CHECK_MISSING), one("Gokotta suédois"))
        assertEquals(ParsedWord("Turbide", "Trouble, agité", "Ces eaux sont turbides."), one("Turbide\tTrouble, agité\tCes eaux sont turbides."))
    }

    @Test
    fun aSentenceUsingTheWordIsNotUnderstood() {
        val p = WordParser.parse("Mots:\nCes eaux sont turbides, animées\nTalure: meurtrissure fruit")
        assertEquals(listOf("Talure"), p.entries.map { it.word })
        assertEquals(listOf("Ces eaux sont turbides, animées"), p.unparsed)
    }

    @Test
    fun consecutiveLinesWithoutSectionAreSeparateWords() {
        val p = WordParser.parse("Talure: meurtrissure fruit\nGrigner, plisser un tissu\nHyalin/diaphane\nCallipyge")
        assertEquals(listOf("Talure", "Grigner", "Hyalin", "Callipyge"), p.entries.map { it.word })
    }

    @Test
    fun needsDefinition() {
        assertTrue(WordParser.needsDefinition(""))
        assertTrue(WordParser.needsDefinition("(suédois)"))
        assertTrue(!WordParser.needsDefinition("(adj.) Maigre"))
    }

    @Test
    fun theCleanedListGives79WordsWithTheirExamples() {
        val text = javaClass.classLoader!!.getResource("learn/mots-samsung.tsv")!!.readText(Charsets.UTF_8)
        val p = WordParser.parse(text)
        assertTrue(p.unparsed.isEmpty())
        assertTrue(p.ambiguous.isEmpty())
        assertEquals(WordSeparator.TAB, p.separator)
        val words = WordParser.mergeDuplicates(p.entries)
        assertEquals(79, words.size)
        val lines = text.lines().filter { it.isNotBlank() }.map { it.split('\t') }
        assertEquals(lines.count { it.size >= 3 && it[2].isNotBlank() }, words.count { it.example != null })
        lines.forEach { f ->
            val w = words.first { it.word == f[0].trim() }
            assertEquals(f[1].trim().replace(Regex("[ \t]+"), " "), w.definition)
            assertEquals(f.getOrNull(2)?.trim()?.ifEmpty { null }, w.example)
            assertNull(w.check)
        }
        assertEquals("Lyssa est une forme hypocoristique d'Alyssa.", words.first { it.word == "Hypocoristique" }.example)
    }
}
