package com.akashicrecords.archives

import com.akashicrecords.data.Photo
import org.junit.Assert.assertEquals
import org.junit.Test

class LinkedPhotosTest {

    private fun photo(id: Int, from: Int?, imported: String) =
        Photo(Id = id, ImagePath = "media/archive/p$id.jpg", Title = "", Description = "", TakenDate = null, Tags = "",
            IsFavorite = false, AlbumId = null, ImportedAt = imported, VersionOfId = from)

    private val all = listOf(
        photo(1, null, "2026-08-15T10:00:00"),
        photo(2, 1, "2026-12-03T09:00:00"), // kept apart from 1
        photo(3, 1, "2026-12-02T09:00:00"), // ×4 of 1
        photo(4, 2, "2026-12-03T10:00:00"), // ×4 of the kept-apart copy
        photo(5, null, "2026-09-01T10:00:00"), // unrelated
        photo(6, 99, "2026-09-02T10:00:00"), // its original was deleted elsewhere (stale link)
    )

    @Test
    fun bothWaysOldestFirst() {
        assertEquals(listOf(3, 2, 4), linkedPhotos(all, 1).map { it.Id })
        assertEquals(listOf(1, 3, 2), linkedPhotos(all, 4).map { it.Id })
    }

    @Test
    fun aloneOrStaleLinkShowsNothing() {
        assertEquals(emptyList<Int>(), linkedPhotos(all, 5).map { it.Id })
        assertEquals(emptyList<Int>(), linkedPhotos(all, 6).map { it.Id })
    }
}
