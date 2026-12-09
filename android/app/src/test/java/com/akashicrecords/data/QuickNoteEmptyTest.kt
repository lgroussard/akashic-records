package com.akashicrecords.data

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** What counts as a note left empty (dropped when its page closes right after « ＋ »). */
class QuickNoteEmptyTest {
    private fun note(text: String, list: Boolean = false, pinned: Boolean = false) =
        QuickNote(Text = text, IsChecklist = list, IsPinned = pinned, CreatedAt = "", UpdatedAt = "")

    @Test
    fun blankTextAndBlankListsAreEmpty() {
        assertTrue(note("").isEmptyNote())
        assertTrue(note("  \n \n").isEmptyNote())
        assertTrue(note("[ ] ", list = true).isEmptyNote())
        assertTrue(note("[ ] \n[x] ", list = true).isEmptyNote())
    }

    @Test
    fun anythingWrittenOrPinnedIsKept() {
        assertFalse(note("Pain").isEmptyNote())
        assertFalse(note("[ ] lait", list = true).isEmptyNote())
        assertFalse(note("[ ] \n[x] œufs", list = true).isEmptyNote())
        assertFalse(note("", pinned = true).isEmptyNote())
    }
}
