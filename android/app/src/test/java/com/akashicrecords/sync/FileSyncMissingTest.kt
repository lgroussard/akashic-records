package com.akashicrecords.sync

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

/** Files listed but missing on the hub (same rules as the desktop smoke test « Fichiers manquants sur le hub »). */
class FileSyncMissingTest {
    private val a = "a".repeat(64)
    private val b = "b".repeat(64)
    private val c = "c".repeat(64)
    private val now = 1_800_000_000L
    private val day = FileSync.MISSING_RETRY_MS / 1000

    @Test
    fun whatTheHubLacksIsNotAskedForAndMarked() {
        val wanted = listOf("media/a.jpg" to a, "media/b.jpg" to b)
        val plan = FileSync.planMissing(wanted, emptyMap(), setOf(b), now)
        assertEquals(setOf("media/b.jpg"), plan.skip)
        assertEquals(mapOf("media/b.jpg" to b), plan.mark)
        assertEquals(emptySet<String>(), plan.unmark)
    }

    @Test
    fun aMarkStaysWhileTheHubStillLacksItAndIsAskedForOnceItHasIt() {
        val marks = mapOf("media/b.jpg" to (b to now - 60))
        val still = FileSync.planMissing(listOf("media/b.jpg" to b), marks, setOf(b), now)
        assertEquals(setOf("media/b.jpg"), still.skip)
        assertEquals("already marked: the first time it was seen missing is kept", emptyMap<String, String>(), still.mark)
        val back = FileSync.planMissing(listOf("media/b.jpg" to b), marks, emptySet(), now)
        assertEquals("sent again by its device: asked for at once", emptySet<String>(), back.skip)
    }

    @Test
    fun anOlderHubGetsEachMissingFileAskedForOnceADay() {
        val marks = mapOf("media/b.jpg" to (b to now - 60), "media/c.jpg" to (c to now - day - 1))
        val plan = FileSync.planMissing(listOf("media/b.jpg" to b, "media/c.jpg" to c, "media/a.jpg" to a), marks, null, now)
        assertEquals(setOf("media/b.jpg"), plan.skip)
        assertEquals(emptyMap<String, String>(), plan.mark)
    }

    @Test
    fun aChangedListingOrAFileNoLongerWantedDropsItsMark() {
        val marks = mapOf("media/b.jpg" to (b to now - 60), "media/gone.jpg" to (c to now - 60))
        val plan = FileSync.planMissing(listOf("media/b.jpg" to a), marks, null, now)
        assertEquals("another content under that path: a new file, asked for at once", emptySet<String>(), plan.skip)
        assertEquals(setOf("media/b.jpg", "media/gone.jpg"), plan.unmark)
    }

    @Test
    fun theSettingsSayItPlainly() {
        val r = FileSyncReport()
        assertNull(r.missingLine)
        r.missingOnHub = 3
        assertEquals("3 fichiers manquent sur le serveur : ils reviendront si un autre appareil les a encore.", r.missingLine)
    }

    /** A file that failed lately goes after the others (same order as the desktop's FileSync.FetchOrder). */
    @Test
    fun aFailedFileWaitsAtTheBack() {
        val paths = listOf("music/x.mp3", "media/a.jpg", "media/b.jpg")
        val t = 1_800_000_000_000L
        assertEquals(listOf("media/a.jpg", "media/b.jpg", "music/x.mp3"), FileSync.fetchOrder(paths, emptyMap(), t))
        assertEquals(listOf("media/b.jpg", "music/x.mp3", "media/a.jpg"), FileSync.fetchOrder(paths, mapOf("media/a.jpg" to t + 60_000), t))
        assertEquals("its time come, it takes its place again", listOf("media/a.jpg", "media/b.jpg", "music/x.mp3"), FileSync.fetchOrder(paths, mapOf("media/a.jpg" to t - 1), t))
    }
}
