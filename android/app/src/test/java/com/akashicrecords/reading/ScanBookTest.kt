package com.akashicrecords.reading

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

// Made-up pages shaped like an Internet Archive scan: right-hand pages « CHAPTER TITLE 7 », left-hand « 8 BOOK TITLE »,
// footnotes glued at the end, a word cut across two pages.
class ScanBookTest {

    private val pages = listOf(
        "",                                                                      // blank cover page
        "OUVRAGES DU MÊME AUTEUR Un livre, un autre livre.",                     // front matter, no header
        "CHAPITRE PREMIER LE JARDIN Le jardin commence ici avec une phrase complète.", // chapter opening: no running header
        "4 LE LIVRE DES PLANTES une suite du texte sur le jardin et les plantes de la mai",
        "LE JARDIN 5 son qui borde la rivière. Une plante utile *. On la récolte en automne. * Cf. plus bas, une note.",
        "6 LE LIVRE DES PLANTES La récolte se poursuit dans la maison commune.",
        "LE JARDIN 7. Fin du chapitre sur le jardin.",                          // « 7. »: a dot after the number
        "CHAPITRE II LA RIVIÈRE La rivière coule sous le pont de la ville.",
        "8 LE LIVRE DES PLANTES Elle traverse la plaine et rejoint la mer.",
        "LA RIVIÈRE 9 Les pêcheurs y vont le matin.",
        "[ti LE LIVRE DES PLANTES Le soir ils rentrent avec le poisson.",      // the number misread
        "LA RIVIÈRE II Fin du livre.",                                          // « 11 » read « II »
        "LA RIVIÈRE 13 Encore une page.",
    )

    private val parts = ScanBook.build(pages + List(10) { "${12 + it} LE LIVRE DES PLANTES Une page de plus numéro $it." })
    private val all = parts.joinToString("\n") { it.html }

    @Test fun recognisesPagePerFileScans() {
        assertTrue(ScanBook.looksScanned(listOf("EPUB/nav.xhtml") + (0 until 30).map { "EPUB/page_$it.html" }))
        assertFalse(ScanBook.looksScanned(listOf("OEBPS/chap01.xhtml", "OEBPS/chap02.xhtml")))
    }

    @Test fun groupsPagesIntoTheBooksChapters() {
        assertEquals(listOf("Début", "Le jardin", "La rivière"), parts.map { it.title })
        // Each chapter's opening page (no running header) opens its chapter.
        assertTrue(parts[1].html.contains("<h2>CHAPITRE PREMIER LE JARDIN</h2>"))
        assertTrue(parts[2].html.contains("CHAPITRE II LA RIVIÈRE"))
        assertFalse(parts[1].html.contains("CHAPITRE II"))
    }

    @Test fun dropsRunningHeadersAndPageNumbers() {
        assertFalse(all.contains("[ti"))
        assertFalse(all.contains("7. Fin"))
        assertFalse(all.contains("RIVIÈRE II"))
        assertFalse(all.contains("LE LIVRE DES PLANTES"))
        assertFalse(all.contains("LE JARDIN 5"))
        assertFalse(all.contains("LA RIVIÈRE 9"))
        assertTrue(all.contains("Les pêcheurs y vont le matin."))
    }

    @Test fun joinsAWordCutAcrossPages() {
        assertTrue(all.contains("la maison qui borde"))
        assertFalse(all.contains("mai son"))
    }

    @Test fun setsFootnotesApart() {
        assertTrue(all.contains("Une plante utile *. On la récolte en automne.</p><aside class=\"scan-note\">* Cf. plus bas, une note.</aside>"))
    }

    @Test fun textOfDropsTagsAndEntities() {
        assertEquals("Le jardin & la rivière", ScanBook.textOf("<html><body><p>Le <i>jardin</i> &amp; la\n rivière</p></body></html>"))
    }
}
