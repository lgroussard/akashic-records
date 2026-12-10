package com.akashicrecords.reading

import com.akashicrecords.data.Book
import org.junit.Assert.assertEquals
import org.junit.Test

class ShelfGroupsTest {
    private fun book(id: Int, progress: Double) =
        Book(Id = id, Title = "B$id", Author = "", FilePath = "books\$id.epub", CoverPath = null, AddedAt = "", LastReadAt = null, Locator = null, Progress = progress, ArtworkId = null)

    @Test
    fun finishedBooksGetTheirOwnShelfInOrder() {
        val books = listOf(book(1, 0.0), book(2, 1.0), book(3, 0.4), book(4, 0.995), book(5, 0.98), book(6, 0.0))
        val g = shelfGroups(books)
        assertEquals(listOf(3, 5), g.reading.map { it.Id })
        assertEquals(listOf(1, 6), g.unread.map { it.Id })
        assertEquals(listOf(2, 4), g.finished.map { it.Id })
    }

    @Test
    fun everyBookIsInExactlyOneGroup() {
        val books = (0..20).map { book(it, it / 20.0) }
        val g = shelfGroups(books)
        assertEquals(books.map { it.Id }.toSet(), (g.reading + g.unread + g.finished).map { it.Id }.toSet())
        assertEquals(books.size, g.reading.size + g.unread.size + g.finished.size)
    }

    @Test
    fun emptyShelf() {
        val g = shelfGroups(emptyList())
        assertEquals(0, g.reading.size + g.unread.size + g.finished.size)
    }

    @Test
    fun pageBookReadToItsLastPageIsFinished() {
        assertEquals(1.0, pageProgress(9, 10), 0.0)
        assertEquals(0.0, pageProgress(0, 10), 0.0)
        assertEquals(0.5, pageProgress(5, 11), 1e-9)
        assertEquals(1.0, pageProgress(0, 1), 0.0)
        assertEquals(true, isFinished(book(1, pageProgress(199, 200))))
        assertEquals(false, isFinished(book(2, pageProgress(197, 200))))
        assertEquals(listOf(1), shelfGroups(listOf(book(1, pageProgress(19, 20)))).finished.map { it.Id })
    }
}
