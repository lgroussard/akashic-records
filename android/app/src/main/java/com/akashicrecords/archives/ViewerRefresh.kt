package com.akashicrecords.archives

import com.akashicrecords.data.Photo

/**
 * Something arrived from another device while the viewer is open: its list takes the rows as they are now ([fresh],
 * by id, binned rows left out). A photo deleted elsewhere is skipped: the viewer stays on the photo it showed, or, when
 * that one is gone, on the one that took its place. Returns the new list and page (the list may be empty: the viewer
 * then closes).
 */
internal fun refreshViewerList(list: List<Photo>, page: Int, fresh: Map<Int, Photo>): Pair<List<Photo>, Int> {
    val shownId = list.getOrNull(page.coerceIn(0, (list.size - 1).coerceAtLeast(0)))?.Id
    val next = list.mapNotNull { fresh[it.Id] }
    if (next.isEmpty()) return next to 0
    val same = next.indexOfFirst { it.Id == shownId }
    if (same >= 0) return next to same
    // The photo shown is gone: the one after it (the photos before it that went too are counted out).
    val before = list.take(page.coerceAtLeast(0)).count { fresh.containsKey(it.Id) }
    return next to before.coerceAtMost(next.lastIndex)
}
