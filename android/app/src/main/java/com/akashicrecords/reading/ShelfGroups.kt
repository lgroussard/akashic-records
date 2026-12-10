package com.akashicrecords.reading

import com.akashicrecords.data.Book

/** Read to here (or further) = finished: the last page reached, give or take rounding of the position. */
internal const val READ_DONE = 0.99

/**
 * The shelf in three groups, each in the order given: [reading] (started, not finished), [unread] (never opened, or
 * opened on its first page) and [finished] (« Terminés », on their own shelf instead of mixed with the others).
 */
internal data class ShelfGroups(val reading: List<Book>, val unread: List<Book>, val finished: List<Book>)

internal fun isFinished(b: Book) = b.Progress >= READ_DONE

internal fun shelfGroups(books: List<Book>): ShelfGroups {
    val finished = books.filter(::isFinished)
    val reading = books.filter { it.Progress > 0 && !isFinished(it) }
    val unread = books.filter { it.Progress <= 0 }
    return ShelfGroups(reading, unread, finished)
}

/**
 * Overall progress of a page book (PDF, comic) open at [page] (0-based) of [count]: the last page is the end (1.0),
 * so a book read to its last page reaches « Terminés ». The first page is 0.
 */
internal fun pageProgress(page: Int, count: Int): Double =
    if (count <= 1) 1.0 else (page.toDouble() / (count - 1)).coerceIn(0.0, 1.0)
