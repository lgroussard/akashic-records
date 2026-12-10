package com.akashicrecords.archives

import com.akashicrecords.data.Photo
import org.junit.Assert.assertEquals
import org.junit.Test

/** The viewer when something arrives from another device (refreshViewerList): it stays open, deleted photos skipped. */
class ViewerRefreshTest {
    private fun photo(id: Int, title: String = "") =
        Photo(Id = id, ImagePath = "media/archive/p$id.jpg", Title = title, Description = "", TakenDate = null, Tags = "",
            IsFavorite = false, AlbumId = null, ImportedAt = "2026-12-01T10:00:00")

    private val list = (1..5).map { photo(it) }

    @Test
    fun staysOnThePhotoShownWhenOthersGo() {
        val fresh = list.filter { it.Id != 1 && it.Id != 5 }.associateBy { it.Id }
        val (next, page) = refreshViewerList(list, 2, fresh)
        assertEquals(listOf(2, 3, 4), next.map { it.Id })
        assertEquals(3, next[page].Id)
    }

    @Test
    fun thePhotoShownDeletedElsewhereGivesWayToTheNext() {
        val fresh = list.filter { it.Id != 2 && it.Id != 3 }.associateBy { it.Id }
        val (next, page) = refreshViewerList(list, 2, fresh)
        assertEquals(4, next[page].Id)
        val (last, lastPage) = refreshViewerList(list, 4, list.filter { it.Id != 5 }.associateBy { it.Id })
        assertEquals(4, last[lastPage].Id)
    }

    @Test
    fun takesTheRowsAsTheyAreNowOrEmpties() {
        val fresh = list.associateBy { it.Id } + (3 to photo(3, "renommée"))
        val (next, page) = refreshViewerList(list, 2, fresh)
        assertEquals("renommée", next[page].Title)
        assertEquals(emptyList<Photo>(), refreshViewerList(list, 0, emptyMap()).first)
    }
}
