package com.akashicrecords.papers

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.LocalDate

class PaperFiltersTest {
    private fun doc(title: String, category: String = "Autre", note: String = "", expires: String? = null, deleted: Boolean = false) =
        PaperDoc(title, title, category, note, expires, "f", ".pdf", 1, "", "", deleted)

    @Test fun searchFoldsAccentsAndLooksAtEveryField() {
        val d = doc("Carte d'identité", "Identité", "renouveler à la mairie")
        assertTrue(PaperFilters.matches(d, "IDENTITE"))
        assertTrue(PaperFilters.matches(d, "mairie carte"))
        assertTrue(PaperFilters.matches(d, "  "))
        assertFalse(PaperFilters.matches(d, "passeport"))
        assertTrue(PaperFilters.matches(doc("Mutuelle", "Santé"), "sante"))
    }

    @Test fun reminderCountsTheNextThreeMonthsAndThePast() {
        val today = LocalDate.of(2026, 12, 9)
        val docs = listOf(
            doc("a", expires = "2026-12-09"), doc("b", expires = "2027-03-09"), doc("c", expires = "2027-03-10"),
            doc("d", expires = "2026-01-01"), doc("e"), doc("f", expires = "2027-01-01", deleted = true), doc("g", expires = "pas une date"),
        )
        assertEquals("2 documents arrivent à échéance dans les 3 mois · 1 document a expiré", PaperFilters.reminder(docs, today))
        assertEquals("1 document arrive à échéance dans les 3 mois", PaperFilters.reminder(listOf(docs[1]), today))
        assertNull(PaperFilters.reminder(listOf(doc("e"), docs[2]), today))
    }
}
