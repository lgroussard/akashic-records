package com.akashicrecords.games.learn

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class WordParserTest {
    private fun pairs(text: String, sep: WordSeparator? = null) = WordParser.parse(text, sep).entries.map { it.word to it.definition }

    @Test
    fun colonDashEqualsLongDashAndTab() {
        assertEquals(listOf("éphémère" to "Qui dure peu"), pairs("éphémère : Qui dure peu"))
        assertEquals(listOf("éphémère" to "Qui dure peu"), pairs("éphémère: Qui dure peu"))
        assertEquals(listOf("éphémère" to "Qui dure peu"), pairs("éphémère - Qui dure peu"))
        assertEquals(listOf("éphémère" to "Qui dure peu"), pairs("éphémère — Qui dure peu"))
        assertEquals(listOf("éphémère" to "Qui dure peu"), pairs("éphémère – Qui dure peu"))
        assertEquals(listOf("éphémère" to "Qui dure peu"), pairs("éphémère = Qui dure peu"))
        assertEquals(listOf("éphémère" to "Qui dure peu"), pairs("éphémère\tQui dure peu"))
        // French spacing (non-breaking space before the colon).
        assertEquals(listOf("éphémère" to "Qui dure peu"), pairs("éphémère : Qui dure peu"))
    }

    @Test
    fun hyphenInsideAWordIsNotASeparator() {
        assertEquals(listOf("arc-en-ciel" to "Bande colorée dans le ciel"), pairs("arc-en-ciel : Bande colorée dans le ciel"))
        assertEquals(listOf("arc-en-ciel" to "Bande colorée dans le ciel"), pairs("arc-en-ciel - Bande colorée dans le ciel"))
        // Alone, a word is kept without definition, « à compléter ».
        val p = WordParser.parse("rendez-vous")
        assertEquals(listOf(ParsedWord("rendez-vous", "", null, WordParser.CHECK_MISSING)), p.entries)
        assertTrue(p.unparsed.isEmpty())
    }

    @Test
    fun bulletsAndNumberingAreTrimmed() {
        val text = """
            • acribie : Soin minutieux
            - ubiquité : Don d'être partout
            * sérendipité : Découverte par hasard
            1. palimpseste : Parchemin réécrit
            2) apophtegme : Parole mémorable
            12 - hapax : Mot employé une seule fois
            a) syzygie : Alignement d'astres
        """.trimIndent()
        assertEquals(
            listOf("acribie", "ubiquité", "sérendipité", "palimpseste", "apophtegme", "hapax", "syzygie"),
            WordParser.parse(text).entries.map { it.word },
        )
    }

    @Test
    fun wordAloneThenDefinitionOnNextLines() {
        val text = """
            Éphémère
            Qui ne dure qu'un jour ;
            par extension, qui dure peu.

            Ubiquité
            Le don d'être partout à la fois : rare.
        """.trimIndent()
        assertEquals(
            listOf("Éphémère" to "Qui ne dure qu'un jour ; par extension, qui dure peu.", "Ubiquité" to "Le don d'être partout à la fois : rare."),
            pairs(text),
        )
    }

    @Test
    fun continuationLinesJoinTheDefinition() {
        val text = "acribie : Soin extrême\napporté à un travail\nubiquité : Don d'être partout"
        assertEquals(listOf("acribie" to "Soin extrême apporté à un travail", "ubiquité" to "Don d'être partout"), pairs(text))
    }

    @Test
    fun exampleLinesGoToTheExample() {
        val e = WordParser.parse("acribie : Soin minutieux\nEx : il relit avec acribie.\nExemple : encore un.").entries.single()
        assertEquals("Soin minutieux", e.definition)
        assertEquals("il relit avec acribie. encore un.", e.example)
    }

    @Test
    fun blankLinesSeparateAndUnparsedLinesAreListed() {
        val text = "Mes mots de novembre\n\nacribie : Soin minutieux\n\nUne phrase très longue sans aucun séparateur qui ne peut pas être un mot.\n\nlone"
        val p = WordParser.parse(text)
        assertEquals(listOf("acribie", "lone"), p.entries.map { it.word })
        assertEquals(listOf("Mes mots de novembre", "Une phrase très longue sans aucun séparateur qui ne peut pas être un mot."), p.unparsed)
    }

    @Test
    fun aLongLeftSideIsNotAWord() {
        val p = WordParser.parse("Voici ce que j'ai appris pendant les vacances : beaucoup de choses")
        assertTrue(p.entries.isEmpty())
        assertEquals(1, p.unparsed.size)
    }

    @Test
    fun quotesAndBoldAroundTheWordGo() {
        assertEquals(listOf("acribie" to "Soin"), pairs("« acribie » : Soin"))
        assertEquals(listOf("acribie" to "Soin"), pairs("**acribie** : Soin"))
        assertEquals(listOf("acribie" to "Soin"), pairs("\"acribie\" - Soin"))
    }

    @Test
    fun timesAndUrlsDoNotSplit() {
        assertEquals(listOf("rendez-vous" to "Rencontre fixée à 10:30 précises"), pairs("rendez-vous : Rencontre fixée à 10:30 précises"))
        val p = WordParser.parse("https://exemple.fr")
        assertTrue(p.entries.isEmpty())
    }

    @Test
    fun mixedSeparatorsAreAmbiguousAndTheChoiceIsApplied() {
        val text = "acribie : Soin - minutieux\nubiquité : Don - rare\nhapax - Mot : unique\nsyzygie - Alignement : astres"
        val p = WordParser.parse(text)
        assertEquals(setOf(WordSeparator.COLON, WordSeparator.DASH), p.ambiguous.toSet())
        val colon = WordParser.parse(text, WordSeparator.COLON).entries
        assertEquals("hapax - Mot", colon[2].word)
        assertEquals("unique", colon[2].definition)
        val dash = WordParser.parse(text, WordSeparator.DASH).entries
        assertEquals("acribie : Soin", dash[0].word)
        assertEquals("minutieux", dash[0].definition)
    }

    @Test
    fun aSingleFormatIsNotAmbiguous() {
        val text = "acribie : Soin - grand\nubiquité : Don\nhapax : Mot unique"
        val p = WordParser.parse(text)
        assertTrue(p.ambiguous.isEmpty())
        assertEquals(WordSeparator.COLON, p.separator)
        assertEquals("Soin - grand", p.entries[0].definition)
    }

    @Test
    fun windowsLineEndingsAndExpressions() {
        assertEquals(listOf("tenir la dragée haute" to "Faire attendre", "ad hoc" to "Fait pour cela"),
            pairs("tenir la dragée haute : Faire attendre\r\n\r\nad hoc = Fait pour cela\r\n"))
    }

    @Test
    fun duplicatesMergeFoldedAndKeepTheFirst() {
        val e = WordParser.mergeDuplicates(listOf(
            ParsedWord("Éphémère", "Qui dure peu"), ParsedWord("ephemere", "Qui dure un jour"), ParsedWord("EPHÉMÈRE", "qui dure peu"),
            ParsedWord("acribie", "Soin"),
        ))
        assertEquals(2, e.size)
        assertEquals("Éphémère", e[0].word)
        assertEquals("Qui dure peu ; Qui dure un jour", e[0].definition)
        val m = WordParser.merge(ParsedWord("a", "x", null), "y", "ex")
        assertEquals("x ; y", m.definition)
        assertEquals("ex", m.example)
        assertNull(WordParser.merge(ParsedWord("a", "x", null), "x", null).example)
    }
}
