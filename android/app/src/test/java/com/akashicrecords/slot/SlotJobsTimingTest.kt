package com.akashicrecords.slot

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** A "jobs/" request is left to a PC opened on the profile for a while before the phone sends it to the box. */
class SlotJobsTimingTest {
    private val format = java.text.SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss", java.util.Locale.ROOT)
    private val now = format.parse("2026-12-10T12:00:00")!!.time

    @Test
    fun recentRequestStaysForTheProfile() {
        assertFalse(SlotJobs.readyForBox("2026-12-10T11:55:00", now))
        assertFalse(SlotJobs.readyForBox("2026-12-10T12:00:00", now))
    }

    @Test
    fun olderRequestGoesToTheBox() {
        assertTrue(SlotJobs.readyForBox("2026-12-10T11:50:00", now))
        assertTrue(SlotJobs.readyForBox("2026-12-09T23:00:00", now))
    }

    @Test
    fun unreadableDateCountsAsOld() {
        assertTrue(SlotJobs.readyForBox("", now))
        assertTrue(SlotJobs.readyForBox("hier", now))
    }
}
