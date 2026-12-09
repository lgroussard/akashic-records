package com.akashicrecords.ladder

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test
import java.time.Instant

/** How the phone tells, from the PC's offer, that the PC is off while a game job waits. */
class LadderJobsTest {
    private val now = Instant.parse("2026-12-09T12:00:00Z").toEpochMilli()

    @Test
    fun a_fresh_offer_means_the_pc_is_on() {
        assertNull(LadderJobs.awayMinutes("2026-12-09T11:50:00Z", now))
        assertNull(LadderJobs.awayMinutes("2026-12-09T11:45:00Z", now))
    }

    @Test
    fun an_old_offer_says_since_when() {
        assertEquals(16L, LadderJobs.awayMinutes("2026-12-09T11:44:00Z", now))
        assertEquals(180L, LadderJobs.awayMinutes("2026-12-09T09:00:00Z", now))
        assertEquals(LadderJobs.AWAY_UNKNOWN, LadderJobs.awayMinutes("", now))
        assertEquals("16 min", LadderJobs.awayText(16))
        assertEquals("3 h", LadderJobs.awayText(180))
        assertEquals("2 j", LadderJobs.awayText(3 * 24 * 60 - 1))
    }

    @Test
    fun a_tap_on_the_zoomed_fight_picture_hits_where_it_lands() {
        // Not zoomed: the touch itself.
        assertEquals(0.25f to 0.75f, FightZoom.toPicture(100f, 300f, 400f, 400f, 1f, 0f, 0f))
        // ×2 about the centre: the view's corner is the picture's quarter point; the centre stays the centre.
        assertEquals(0.25f to 0.25f, FightZoom.toPicture(0f, 0f, 400f, 400f, 2f, 0f, 0f))
        assertEquals(0.5f to 0.5f, FightZoom.toPicture(200f, 200f, 400f, 400f, 2f, 0f, 0f))
        // Moved right by 200 at ×2: the left edge of the view shows the picture's left edge.
        assertEquals(0f to 0.5f, FightZoom.toPicture(0f, 200f, 400f, 400f, 2f, 200f, 0f))
        assertEquals(200f, FightZoom.clamp(500f, 400f, 2f))
        assertEquals(0f, FightZoom.clamp(50f, 400f, 1f))
    }
}
