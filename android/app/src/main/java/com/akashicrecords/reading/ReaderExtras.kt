package com.akashicrecords.reading

import android.content.Context
import android.content.SharedPreferences
import android.view.KeyEvent
import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.roundToInt

// Reader extras kept out of the database (no schema change): bookmarks per book and the volume-keys setting, in the
// same settings store as the reader's look (« akashic_config », or the profile slot's own store), so they follow
// the settings backup and stay apart in a profile slot.
internal object ReaderPrefs {
    private const val VOLUME_KEYS = "reading_volume_keys"
    private fun bookmarksKey(bookId: Int) = "reading_bookmarks_$bookId"

    private fun prefs(context: Context): SharedPreferences =
        if (com.akashicrecords.slot.ProfileSlot.active) com.akashicrecords.slot.SlotPrefs.get(context)
        else context.applicationContext.getSharedPreferences("akashic_config", Context.MODE_PRIVATE)

    /** Volume down = next page, volume up = previous page, while a book is open. On unless turned off. */
    fun volumeKeys(context: Context): Boolean = prefs(context).getBoolean(VOLUME_KEYS, true)
    fun setVolumeKeys(context: Context, on: Boolean) = prefs(context).edit().putBoolean(VOLUME_KEYS, on).apply()

    fun bookmarks(context: Context, bookId: Int): List<Bookmark> = Bookmark.decode(prefs(context).getString(bookmarksKey(bookId), null))
    fun saveBookmarks(context: Context, bookId: Int, list: List<Bookmark>) = prefs(context).edit().apply {
        if (list.isEmpty()) remove(bookmarksKey(bookId)) else putString(bookmarksKey(bookId), Bookmark.encode(list))
    }.apply()
    /** Removed with the book (its id may be given to another book later). */
    fun forget(context: Context, bookId: Int) = prefs(context).edit().remove(bookmarksKey(bookId)).apply()
}

/**
 * A place in a book: [chapter] (epub chapter, or page of a PDF / comic) and [progression] 0..1 in that chapter (0 for
 * a page), [overall] 0..1 of the whole book when it was set, [label] (chapter title or « Page n »), [createdAt].
 */
internal data class Bookmark(val chapter: Int, val progression: Double, val overall: Double, val label: String, val createdAt: String) {
    /** On the page shown: same chapter, and the same page of it once laid out in [pages] pages. */
    fun isAt(chapter: Int, page: Int, pages: Int): Boolean =
        this.chapter == chapter && pageIn(pages) == page

    fun pageIn(pages: Int): Int = if (pages <= 1) 0 else (progression * (pages - 1)).roundToInt().coerceIn(0, pages - 1)

    companion object {
        fun encode(list: List<Bookmark>): String = JSONArray(list.map {
            JSONObject().put("c", it.chapter).put("p", it.progression).put("o", it.overall).put("l", it.label).put("t", it.createdAt)
        }).toString()

        /** Anything unreadable is skipped (never throws): an odd value only loses the bookmarks it spoils. */
        fun decode(text: String?): List<Bookmark> {
            if (text.isNullOrBlank()) return emptyList()
            val array = runCatching { JSONArray(text) }.getOrNull() ?: return emptyList()
            return (0 until array.length()).mapNotNull { i ->
                val o = array.optJSONObject(i) ?: return@mapNotNull null
                if (!o.has("c")) return@mapNotNull null
                Bookmark(
                    o.optInt("c", 0).coerceAtLeast(0), o.optDouble("p", 0.0).takeIf { !it.isNaN() }?.coerceIn(0.0, 1.0) ?: 0.0,
                    o.optDouble("o", 0.0).takeIf { !it.isNaN() }?.coerceIn(0.0, 1.0) ?: 0.0, o.optString("l", ""), o.optString("t", ""),
                )
            }
        }

        /** Adds [mark] in reading order, or takes away the bookmarks already on that page (a toggle). */
        fun toggle(list: List<Bookmark>, mark: Bookmark, page: Int, pages: Int): List<Bookmark> {
            val here = list.filter { it.isAt(mark.chapter, page, pages) }
            return if (here.isNotEmpty()) list - here.toSet() else sorted(list + mark)
        }

        fun sorted(list: List<Bookmark>): List<Bookmark> = list.sortedWith(compareBy({ it.chapter }, { it.progression }))
    }
}

/**
 * Volume keys turn the pages of the open book. The reader sets [turn] while it is on screen (null otherwise);
 * MainActivity.dispatchKeyEvent asks [handle] first. Both the press and the release are taken, so the volume does not
 * change; a held key turns once.
 */
object ReaderKeys {
    /** +1 = next page, -1 = previous page. */
    internal var turn: ((Int) -> Unit)? = null

    /** The page step a key means: volume down = next (+1), volume up = previous (-1), else null. */
    internal fun stepFor(keyCode: Int): Int? = when (keyCode) {
        KeyEvent.KEYCODE_VOLUME_DOWN -> 1
        KeyEvent.KEYCODE_VOLUME_UP -> -1
        else -> null
    }

    fun handle(event: KeyEvent): Boolean {
        val action = turn ?: return false
        val step = stepFor(event.keyCode) ?: return false
        if (event.action == KeyEvent.ACTION_DOWN && event.repeatCount == 0) action(step)
        return true
    }
}
