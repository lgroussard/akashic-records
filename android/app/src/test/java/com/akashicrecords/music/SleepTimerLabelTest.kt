package com.akashicrecords.music

import org.junit.Assert.assertEquals
import org.junit.Test

// « ☾ »: what the player's controls row shows, and the menu's choices.
class SleepTimerLabelTest {
    @Test
    fun showsTheMinutesLeftRoundedUp() {
        assertEquals("☾", sleepTimerLabel(null, 0))
        assertEquals("☾ 30 min", sleepTimerLabel(30 * 60_000L, 0))
        assertEquals("☾ 1 min", sleepTimerLabel(1_000L, 0))
        assertEquals("☾ 0 min", sleepTimerLabel(0L, 5_000))
        assertEquals("☾ 13 min", sleepTimerLabel(12 * 60_000L + 1, 0))
    }

    @Test
    fun choicesReadInMinutesThenHours() {
        assertEquals("45 min", sleepChoiceLabel(45))
        assertEquals("1 h", sleepChoiceLabel(60))
        assertEquals("1 h 30", sleepChoiceLabel(90))
    }
}
