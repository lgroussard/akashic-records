package com.akashicrecords.sync

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class AkashicCatalogTest {
    @Test
    fun every_synced_table_has_a_french_name() {
        val missing = AkashicCatalog.tables.map { it.entityType }.filter { it !in AkashicCatalog.frenchNames }
        assertTrue("Tables without a French name: $missing", missing.isEmpty())
    }

    @Test
    fun quick_note_reads_note_rapide() {
        assertEquals("Note rapide", AkashicCatalog.frenchName("QuickNote"))
        assertEquals("Inconnu", AkashicCatalog.frenchName("Inconnu"))
    }
}
