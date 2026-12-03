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
        // The group is set aside whole, under its first field, so « Utiliser celle-ci » can put it all back.
        val aside = both.setAside.single()
        assertEquals("Text", aside.field)
        assertEquals(mapOf("Text" to "a", "RichContent" to "<theirs/>"), SyncNotices.unpack(aside.lost as String, groups[0]))
        assertEquals("ours", SyncNotices.shown(aside.kept as String))
    }

    @Test
    fun aGroupPackedOnThePcReadsOnThePhone() {
        // What the desktop's SyncNotices.Pack writes (System.Text.Json, relaxed escaping).
        val pc = "Le vent\nsouffle\n⁣{\"RichContent\":\"<FlowDocument xmlns=\\\"x\\\">é</FlowDocument>\"}"
        assertEquals(mapOf("Text" to "Le vent\nsouffle", "RichContent" to "<FlowDocument xmlns=\"x\">é</FlowDocument>"), SyncNotices.unpack(pc, listOf("Text", "RichContent")))
        assertEquals("Le vent\nsouffle", SyncNotices.shown(pc))
        assertEquals(mapOf("Text" to "", "RichContent" to null), SyncNotices.unpack(SyncNotices.pack(listOf("Text", "RichContent")) { null }, listOf("Text", "RichContent")))
    }

    @Test
    fun theLatestEditWinsAFieldBothChanged() {
        val ancestor = mapOf<String, Any?>("Notes" to "a")
        val ours = mapOf<String, Any?>("Notes" to "ours")
        val theirs = mapOf<String, Any?>("Notes" to "theirs")
        val t0 = SyncValues.parseUtc("2026-12-03T09:00:00.000Z")!!
        // Theirs edited later: theirs taken, ours set aside (this device's text).
        val later = SyncValues.merge(ours, theirs, ancestor, oursAt = t0, theirsAt = t0 + 60_000)
        assertEquals(mapOf("Notes" to "theirs"), later.take)
        assertEquals(SyncValues.SetAside("Notes", "theirs", "ours", lostIsOurs = true), later.setAside.single())
        // Ours edited later: ours stays, theirs set aside.
        val earlier = SyncValues.merge(ours, theirs, ancestor, oursAt = t0 + 60_000, theirsAt = t0)
        assertTrue(earlier.take.isEmpty())
        assertEquals(SyncValues.SetAside("Notes", "ours", "theirs"), earlier.setAside.single())
        // Same time, or a time missing (an older app): today's rule, ours stays.
        for ((a, b) in listOf(t0 to t0, null to t0, t0 to null)) {
            val m = SyncValues.merge(ours, theirs, ancestor, oursAt = a, theirsAt = b)
            assertTrue("$a $b", m.take.isEmpty() && !m.setAside.single().lostIsOurs)
        }
        // A poem: the whole group follows the latest edit.
        val groups = listOf(listOf("Text", "RichContent"))
        val pa = mapOf<String, Any?>("Text" to "a", "RichContent" to "<a/>")
        val g = SyncValues.merge(mapOf("Text" to "o", "RichContent" to "<o/>"), mapOf("Text" to "t", "RichContent" to "<t/>"), pa, groups = groups, oursAt = t0, theirsAt = t0 + 1)
        assertEquals(mapOf("RichContent" to "<t/>", "Text" to "t"), g.take)
        assertTrue(g.setAside.single().lostIsOurs)
        // The written time reads back the same; anything else is no time.
        assertEquals(t0, SyncValues.parseUtc(SyncValues.isoUtc(t0)))
        assertEquals(null, SyncValues.parseUtc("pas une date"))
    }
}
