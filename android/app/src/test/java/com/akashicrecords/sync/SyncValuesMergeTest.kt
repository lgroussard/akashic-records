package com.akashicrecords.sync

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The merge rules shared with the desktop engine (SyncEngine.Merge in src/AkashicRecords.Sync). */
class SyncValuesMergeTest {

    @Test
    fun creationTimeKeepsTheOlderWithoutConflict() {
        val local = mapOf<String, Any?>("AddedAt" to "2026-11-22T09:00:00", "Title" to "x")
        val payload = mapOf<String, Any?>("AddedAt" to "2026-11-20T09:00:00.0000000+01:00", "Title" to "x")
        val m = SyncValues.merge(local, payload, null)
        assertEquals("2026-11-20T09:00:00.0000000+01:00", m.take["AddedAt"])
        assertTrue(m.setAside.isEmpty())
        // The other side computes the same pick.
        val back = SyncValues.merge(payload, local, null)
        assertTrue(back.take.isEmpty() && back.setAside.isEmpty())
    }

    @Test
    fun otherTimestampsKeepTheNewer() {
        val ancestor = mapOf<String, Any?>("UpdatedAt" to "2026-11-01 10:00:00")
        val m = SyncValues.merge(mapOf("UpdatedAt" to "2026-11-02 10:00:00"), mapOf("UpdatedAt" to "2026-11-03T08:00:00"), ancestor)
        assertEquals("2026-11-03T08:00:00", m.take["UpdatedAt"])
        assertTrue(m.setAside.isEmpty())
    }

    @Test
    fun groupedFieldsMoveTogether() {
        val groups = listOf(listOf("Text", "RichContent"))
        val ancestor = mapOf<String, Any?>("Text" to "a", "RichContent" to "<a/>")
        // Only they changed the group: both fields taken.
        val theirs = SyncValues.merge(mapOf("Text" to "a", "RichContent" to "<a/>"), mapOf("Text" to "b", "RichContent" to "<b/>"), ancestor, groups = groups)
        assertEquals(mapOf("RichContent" to "<b/>", "Text" to "b"), theirs.take)
        // Each side changed one field of the group: no mix, ours stays whole, theirs set aside once.
        val both = SyncValues.merge(mapOf("Text" to "ours", "RichContent" to "<a/>"), mapOf("Text" to "a", "RichContent" to "<theirs/>"), ancestor, groups = groups)
        assertTrue(both.take.isEmpty())
        assertEquals(1, both.setAside.size)
        // No ancestor: the longer text wins and takes its formatting with it.
        val none = SyncValues.merge(mapOf("Text" to "court", "RichContent" to "<c/>"), mapOf("Text" to "bien plus long", "RichContent" to "<l/>"), null, groups = groups)
        assertEquals(mapOf("RichContent" to "<l/>", "Text" to "bien plus long"), none.take)
        assertTrue(none.setAside.single().lostIsOurs)
    }
}
