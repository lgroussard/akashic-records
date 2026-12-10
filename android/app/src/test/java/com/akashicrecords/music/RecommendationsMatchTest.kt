package com.akashicrecords.music

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** Same song rule as the desktop MusicPlayerWindow.SameSong. */
class RecommendationsMatchTest {

    @Test
    fun differentArtistsNeverMatch() {
        assertFalse(Recommendations.matches("Alone", "Alan Walker", "Left Outside Alone", "Anastacia"))
        assertFalse(Recommendations.matches("Alone", "Alan Walker", "Alone", "Heart"))
    }

    @Test
    fun shortTitleInsideALongOneIsNotTheSameSong() {
        assertFalse(Recommendations.matches("Alone", "", "Left Outside Alone", ""))
        // "love" is 4/6 of "lovely": over the desktop's 60 %, so only the artists tell these two apart.
        assertFalse(Recommendations.matches("Love", "Lana Del Rey", "Lovely", "Billie Eilish"))
    }

    @Test
    fun sameSongStillMatches() {
        assertTrue(Recommendations.matches("Alone", "Alan Walker", "Alone", "Alan Walker"))
        assertTrue(Recommendations.matches("adelle-rolling-in-the-deep [abc123]", "", "Rolling in the Deep", "Adele"))
        assertTrue(Recommendations.matches("Black Water Lilies", "AURORA", "Black Water Lilies", "Aurora"))
        assertTrue(Recommendations.matches("Rolling in the Deep", "Adele", "Rolling In The Deep", "Adele & friends"))
    }
}
