package com.akashicrecords.collections

import com.akashicrecords.data.WatchlistItem
import java.time.LocalDate
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Test

// « Ce soir »: the phone and the PC pick the same film on the same evening. The SAME fixture and answers are in the
// PC's src/AkashicRecords.Storage.SmokeTest/Program.cs (« Ce soir » block) — change both together.
class TonightPickTest {
    // Local row ids on purpose different from any order: they must not matter.
    private val fixture = listOf(
        WatchlistItem(Id = 41, Title = "Persepolis", Category = 0, Priority = 2, CoverImagePath = null, AddedAt = "2026-11-12T09:00:00"),
        WatchlistItem(Id = 7, Title = "Le Voyage de Chihiro", Category = 0, Priority = 3, CoverImagePath = null, AddedAt = "2026-10-01T20:15:00.0000000+02:00"),
        WatchlistItem(Id = 3, Title = "Caramel", Category = 0, Priority = 1, CoverImagePath = null, AddedAt = "2026-11-30T22:41:07.1234567+01:00"),
        WatchlistItem(Id = 12, Title = "Amélie", Category = 0, Priority = 1, CoverImagePath = null, AddedAt = "2026-10-01T20:15:00.0000000+02:00"),
        WatchlistItem(Id = 1, Title = "Wadjda", Category = 0, Priority = 0, CoverImagePath = null, AddedAt = "2026-09-30T18:00:00.0000000+02:00"),
    )

    private val cases = listOf(
        Triple("2026-12-03", 0, "Persepolis"), Triple("2026-12-04", 0, "Le Voyage de Chihiro"),
        Triple("2026-12-25", 0, "Le Voyage de Chihiro"), Triple("2027-01-01", 0, "Persepolis"),
        Triple("2026-06-15", 0, "Persepolis"), Triple("2026-12-05", 0, "Le Voyage de Chihiro"),
        Triple("2026-12-06", 0, "Persepolis"), Triple("2026-12-07", 0, "Le Voyage de Chihiro"),
        Triple("2026-12-08", 0, "Amélie"), Triple("2026-12-09", 0, "Le Voyage de Chihiro"),
        Triple("1970-01-01", 0, "Caramel"),
        Triple("2026-12-03", 1, "Caramel"), Triple("2026-12-03", 2, "Wadjda"), Triple("2026-12-03", -1, "Le Voyage de Chihiro"),
    )

    @Test
    fun samePicksAsThePc() {
        for ((day, shift, expected) in cases) {
            val date = LocalDate.parse(day)
            assertEquals("$day shift $shift", expected, TonightPick.pick(fixture, date, shift)?.Title)
            assertEquals("$day shift $shift, list reversed", expected, TonightPick.pick(fixture.reversed(), date, shift)?.Title)
        }
    }

    @Test
    fun emptyAndSingle() {
        assertNull(TonightPick.pick(emptyList(), LocalDate.parse("2026-12-03")))
        val one = fixture[2]
        assertSame(one, TonightPick.pick(listOf(one), LocalDate.parse("2026-12-03")))
    }
}
