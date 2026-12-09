package com.akashicrecords.journaux

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

// A sync landing while a journal page is open (Tier 1 #3 of the 2026-12-09 review): the page takes the database's copy
// only when nothing is being typed; what is being typed is never reverted.
class JournalRefreshTest {
    private val saved = EntryFields("Lundi", "Il pleut.", "pluie")

    @Test
    fun idlePageTakesWhatTheSyncBrought() {
        val merged = EntryFields("Lundi", "Il pleut. Écrit sur le PC.", "pluie")
        assertEquals(merged, refreshedFields(onPage = saved, lastSaved = saved, inDb = merged))
    }

    @Test
    fun pageBeingWrittenKeepsItsText() {
        val typing = EntryFields("Lundi", "Il pleut. Je sors", "pluie")
        val merged = EntryFields("Lundi", "Il pleut. Écrit sur le PC.", "pluie")
        assertNull(refreshedFields(onPage = typing, lastSaved = saved, inDb = merged))
    }

    @Test
    fun nothingChangedNothingToDo() {
        assertNull(refreshedFields(onPage = saved, lastSaved = saved, inDb = saved))
    }

    @Test
    fun entryDeletedElsewhereEmptiesAnIdlePage() {
        val empty = EntryFields("", "", "")
        assertEquals(empty, refreshedFields(onPage = saved, lastSaved = saved, inDb = empty))
    }
}
