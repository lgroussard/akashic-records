package com.akashicrecords.data

import org.junit.Assert.assertEquals
import org.junit.Test

/** The address book's search field: same cases as the desktop's Storage smoke test. */
class ContactTest {
    @Test
    fun everyWordTypedIsSomewhereInTheCard() {
        val c = Contact(Name = "Zoé Martin", Address = "3 rue des Écoles\n69007 Lyon", Phone = "06 12 34 56 78", Email = "zoe@exemple.fr", Notes = "Code B12", CreatedAt = "x")
        val yes = listOf("", "zoe", "LYON", "ecoles zoé", "0612", "3456", "06 12", "b12", "exemple")
        val no = listOf("paris", "zoe paris", "0799")
        assertEquals(yes, (yes + no).filter { c.matches(it) })
    }
}
