package com.akashicrecords.music

import org.junit.Assert.assertEquals
import org.junit.Test

/** The chain's rules; the same cases as the desktop's (Storage.SmokeTest, « suggestions : … »). */
class MusicPickerTest {
    private val now = 1_800_000_000_000L
    private val day = 24L * 3600 * 1000
    private val pool = listOf("Thomas Fersen" to "Les cravates", "Renan Luce" to "Les voisines", "Bénabar" to "Le dîner", "Vianney" to "Je m'en vais")

    private fun ctx(seed: String, run: List<String>, stats: ListenStats = ListenStats()) =
        MusicPicker.Context(seed, run, { _, _ -> false }, { _, _ -> false }, stats, now)

    @Test fun seedArtistNotRightAfterItself() = assertEquals(1, MusicPicker.pick(pool, ctx("Thomas Fersen", listOf("Thomas Fersen"))))

    @Test fun seedArtistBackAfterFourOthers() =
        assertEquals(0, MusicPicker.pick(pool, ctx("Thomas Fersen", listOf("Thomas Fersen", "A", "B", "C", "D"))))

    @Test fun otherArtistWaitsThree() =
        assertEquals(2, MusicPicker.pick(pool, ctx("Thomas Fersen", listOf("Thomas Fersen", "Renan Luce", "A"))))

    @Test fun skippedSongPushedDown() {
        val stats = ListenStats(listOf(Listen("Renan Luce", "Les voisines", now - 3 * day, true)))
        assertEquals(2, MusicPicker.pick(pool, ctx("Thomas Fersen", listOf("Thomas Fersen"), stats)))
    }

    @Test fun heardInLastDayWaits() {
        val stats = ListenStats(listOf(Listen("Renan Luce", "Les voisines", now - 2 * 3600 * 1000, false)))
        assertEquals(2, MusicPicker.pick(pool, ctx("Thomas Fersen", listOf("Thomas Fersen"), stats)))
    }

    @Test fun artistRulesGiveWayWhenNothingElse() =
        assertEquals(0, MusicPicker.pick(listOf("Thomas Fersen" to "Les cravates"), ctx("Thomas Fersen", listOf("Thomas Fersen"))))

    @Test fun fidelityZeroNeverBringsTheArtistBack() {
        val c = MusicPicker.Context("Thomas Fersen", listOf("Thomas Fersen", "A", "B", "C", "D", "E", "F"), { _, _ -> false }, { _, _ -> false }, ListenStats(), now, fidelity = 0)
        assertEquals(1, MusicPicker.pick(pool, c))
    }

    @Test fun fidelityTenEveryOtherSong() {
        val c = MusicPicker.Context("Thomas Fersen", listOf("Thomas Fersen", "A"), { _, _ -> false }, { _, _ -> false }, ListenStats(), now, fidelity = 10)
        assertEquals(0, MusicPicker.pick(pool, c))
        assertEquals("Un titre sur 5", MusicPicker.fidelityLabel(7))
    }

    @Test fun artistNamesCompareLoosely() {
        assertEquals(MusicPicker.artistKey("beatles"), MusicPicker.artistKey("The Beatles"))
        assertEquals("gael faye", MusicPicker.artistKey("Gaël Faye feat. Ben Mazué"))
    }
}
