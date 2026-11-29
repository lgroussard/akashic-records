package com.akashicrecords.slot

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The intake's rules that need no Android (same as the PC's SlotIntake.cs). */
class IntakeRulesTest {
    @Test
    fun keysAndEditVersions() {
        assertEquals("media/archive/x.jpg", IntakeRules.key("Media\\Archive\\X.jpg"))
        assertEquals("media/archive/x.jpg", IntakeRules.rootOf("media/archive/x.jpg.edit-1a2b3c4d.from-0badcafe.jpg"))
        assertEquals("media/archive/x.jpg", IntakeRules.rootOf("media/archive/x.jpg"))
        assertTrue(IntakeRules.isVersion("x.jpg", "x.jpg"))
        assertTrue(IntakeRules.isVersion("X.JPG.edit-1a2b3c4d.jpg", "x.jpg"))
        assertFalse(IntakeRules.isVersion("x.jpg2", "x.jpg"))
        assertFalse(IntakeRules.isVersion("y.jpg.edit-1a2b3c4d.jpg", "x.jpg"))
        assertEquals("a!_b!%c!!", IntakeRules.like("a_b%c!"))
    }

    @Test
    fun pathsNeverLeaveTheDataRoot() {
        assertEquals(listOf("media", "archive", "x.jpg"), IntakeRules.parts("media\\archive\\x.jpg"))
        assertNull(IntakeRules.parts("..\\x.jpg"))
        assertNull(IntakeRules.parts("/data/x.jpg"))
        assertNull(IntakeRules.parts("C:\\x.jpg"))
        assertNull(IntakeRules.parts("media//x.jpg"))
    }

    @Test
    fun newPathKeepsFolderKindAndExtension() {
        assertEquals("media\\archive\\abc.jpg", IntakeRules.newRelative("media\\archive\\x.jpg.edit-1a2b3c4d.jpg", "archive", "abc"))
        assertEquals("media\\photos\\abc.heic", IntakeRules.newRelative("media/photos/IMG.HEIC", "photos", "abc"))
        assertEquals("media\\photos\\abc.jpg", IntakeRules.newRelative("media/photos/noext", "photos", "abc"))
    }

    @Test
    fun purgeRequestHoldsOnlyWhatTheHubNeeds() {
        val h = "a".repeat(64)
        val json = IntakeRules.purgeJson(listOf(PurgeItem("Photo", "s1", null), PurgeItem(null, null, h)))
        assertEquals(2, json.length())
        val first = json.getJSONObject(0)
        assertEquals(setOf("entity", "sync_id", "hash"), first.keys().asSequence().toSet())
        assertEquals("Photo", first.getString("entity"))
        assertEquals("s1", first.getString("sync_id"))
        assertTrue(first.isNull("hash"))
        assertTrue(json.getJSONObject(1).isNull("entity"))
        assertEquals(h, json.getJSONObject(1).getString("hash"))
        assertTrue(IntakeRules.isHash(h))
        assertFalse(IntakeRules.isHash("A".repeat(64)))
    }

    @Test
    fun firstLineSkipsBlankLines() {
        assertEquals("Bonjour", IntakeRules.firstLine("\n  \n  Bonjour  \nsuite"))
        assertEquals("", IntakeRules.firstLine(""))
    }
}
