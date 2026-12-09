package com.akashicrecords.reading

import android.view.KeyEvent
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ReaderExtrasTest {
    private fun mark(chapter: Int, p: Double, label: String = "Chapitre") = Bookmark(chapter, p, 0.5, label, "2026-12-09T10:00:00")

    @Test
    fun bookmarksRoundTrip() {
        val list = listOf(mark(0, 0.0, "Début"), mark(3, 0.25, "« Le jardin » — \"quotes\", tabs\tand\nnewlines"), mark(12, 1.0, ""))
        assertEquals(list, Bookmark.decode(Bookmark.encode(list)))
    }

    @Test
    fun decodeNeverThrows() {
        assertEquals(emptyList<Bookmark>(), Bookmark.decode(null))
        assertEquals(emptyList<Bookmark>(), Bookmark.decode(""))
        assertEquals(emptyList<Bookmark>(), Bookmark.decode("not json"))
        assertEquals(emptyList<Bookmark>(), Bookmark.decode("{\"c\":1}"))
        // An entry without a chapter is skipped, the others kept; out-of-range values are brought back in range.
        val decoded = Bookmark.decode("[{\"l\":\"x\"},{\"c\":2,\"p\":7,\"o\":-1,\"l\":\"ok\"},5]")
        assertEquals(listOf(Bookmark(2, 1.0, 0.0, "ok", "")), decoded)
    }

    @Test
    fun isAtComparesPagesOfTheChapter() {
        val m = mark(2, 0.5)
        assertTrue(m.isAt(2, 5, 11))   // 0.5 of 11 pages = page 5
        assertFalse(m.isAt(2, 4, 11))
        assertFalse(m.isAt(1, 5, 11))
        assertTrue(mark(2, 0.0).isAt(2, 0, 1)) // a one-page chapter, or a PDF page
        assertEquals(9, mark(0, 1.0).pageIn(10))
    }

    @Test
    fun toggleAddsInReadingOrderThenRemoves() {
        val a = mark(1, 0.0)
        val c = mark(5, 0.5)
        var list = listOf(c, a)
        val b = mark(3, 0.2)
        list = Bookmark.toggle(list, b, page = 2, pages = 11)
        assertEquals(listOf(a, b, c), list)
        // Again on the same page (a slightly different progression after a reflow): taken away.
        list = Bookmark.toggle(list, mark(3, 0.21), page = 2, pages = 11)
        assertEquals(listOf(a, c), list)
    }

    @Test
    fun volumeKeysMeanPageSteps() {
        assertEquals(1, ReaderKeys.stepFor(KeyEvent.KEYCODE_VOLUME_DOWN))
        assertEquals(-1, ReaderKeys.stepFor(KeyEvent.KEYCODE_VOLUME_UP))
        assertNull(ReaderKeys.stepFor(KeyEvent.KEYCODE_BACK))
    }
}
