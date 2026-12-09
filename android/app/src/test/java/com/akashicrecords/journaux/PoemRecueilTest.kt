package com.akashicrecords.journaux

import com.akashicrecords.data.Poem
import com.akashicrecords.data.Recueil
import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.LocalDate

class PoemRecueilTest {
    private fun recueil(id: Int, title: String) = Recueil(Id = id, Title = title, CreatedAt = "2026-01-01T00:00:00", Summary = "")
    private fun poem(id: Int, title: String, at: String) = Poem(
        Id = id, RecueilId = null, Title = title, Text = "", Tags = "", ImagePath = null, CreatedAt = at,
        TextAlignment = "Left", Margin = 0.0, FontSize = 19.0, FontFamily = "Georgia", Bold = false, Italic = true,
        RichContent = "", EditorWidth = 900.0,
    )

    @Test
    fun noAucunTheCatchAllComesFirst() {
        val books = listOf(recueil(3, "Loire"), recueil(9, "Sans classement"), recueil(5, "Sans classement"))
        assertEquals(listOf<Pair<Int?, String>>(5 to "Sans classement", 3 to "Loire", 9 to "Sans classement"), recueilChoices(books))
        assertEquals(5, recueilForNewPoem(books, null))
        assertEquals(3, recueilForNewPoem(books, 3))
    }

    @Test
    fun withoutTheCatchAllSansClassementMeansNoRecueil() {
        val books = listOf(recueil(3, "Loire"))
        assertEquals(listOf<Pair<Int?, String>>(null to "Sans classement", 3 to "Loire"), recueilChoices(books))
        assertEquals("Sans classement", recueilName(books, null))
        assertEquals(null, recueilForNewPoem(books, null))
    }

    @Test
    fun byDateOldestFirst() {
        val poems = listOf(poem(1, "Automne", "2026-10-02T09:00:00.0000000"), poem(2, "Été", "2025-07-01T00:00:00"), poem(3, "Neige", "2026-01-05T00:00:00+01:00"))
        assertEquals(listOf(2, 3, 1), orderPoems(poems, byDate = true).map { it.Id })
        assertEquals(listOf(1, 2, 3), orderPoems(poems, byDate = false).map { it.Id })
    }

    @Test
    fun writtenDayKeepsTheTime() {
        assertEquals("2024-03-15T21:40:00.0000000+01:00", withWrittenDay("2026-12-09T21:40:00.0000000+01:00", LocalDate.of(2024, 3, 15)))
        assertEquals(dateIso(LocalDate.of(2024, 3, 15)), withWrittenDay("", LocalDate.of(2024, 3, 15)))
    }
}
