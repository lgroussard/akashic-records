package com.akashicrecords.collections

import com.akashicrecords.data.WatchlistItem
import org.junit.Assert.assertEquals
import org.junit.Test

class WatchedTest {
    private val film = WatchlistItem(Id = 7, Title = "Paprika", Category = 1, Priority = 3, CoverImagePath = "covers/paprika.jpg", AddedAt = "2026-10-01T10:00:00")

    @Test
    fun theWorkKeepsTitleCategoryAndPoster() {
        val a = watchedArtwork(film, 1, "2026-12-09T21:00:00")
        assertEquals("Paprika", a.Title)
        assertEquals(1, a.Category) // Film d'animation
        assertEquals(1, a.Tier)
        assertEquals("covers/paprika.jpg", a.CoverImagePath)
        assertEquals(0, a.WatchPriority)
        assertEquals("2026-12-09T21:00:00", a.CreatedAt)
        assertEquals(0, watchedArtwork(film.copy(Category = 0), 0, "x").Category)
    }

    @Test
    fun message() {
        assertEquals("« Paprika » rangé dans Films d'animation (tier A)", watchedMessage(film, 1))
        assertEquals("« Paprika » rangé dans Films (tier S)", watchedMessage(film.copy(Category = 0), 0))
    }
}
