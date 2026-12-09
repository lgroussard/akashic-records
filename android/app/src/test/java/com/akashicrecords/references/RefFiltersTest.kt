package com.akashicrecords.references

import com.akashicrecords.data.RefImage
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class RefFiltersTest {
    private fun img(id: Int, title: String, author: String = "", source: String = "Partage") =
        RefImage(id, null, "references/$id.jpg", title, author, source, null, null, 10, 10, "", "")

    @Test fun filterFoldsAccentsAndNeedsEveryWord() {
        val a = img(1, "Étude de mains", "Albrecht Dürer", "Wikimedia Commons")
        assertTrue(RefFilters.matches(a, "etude durer"))
        assertTrue(RefFilters.matches(a, "WIKIMEDIA"))
        assertTrue(RefFilters.matches(a, ""))
        assertFalse(RefFilters.matches(a, "mains monet"))
    }

    @Test fun neighboursAtTheEndsAndOutside() {
        val list = listOf(img(1, "a"), img(2, "b"), img(3, "c"))
        assertEquals(1 to 3, RefFilters.neighbours(list, 2).let { it.first?.Id to it.second?.Id })
        assertNull(RefFilters.neighbours(list, 1).first)
        assertNull(RefFilters.neighbours(list, 3).second)
        assertEquals(null to null, RefFilters.neighbours(list, 9))
    }
}
