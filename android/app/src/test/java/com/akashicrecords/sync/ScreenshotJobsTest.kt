package com.akashicrecords.sync

import com.akashicrecords.sync.ScreenshotJobs.Item
import com.akashicrecords.sync.ScreenshotJobs.State
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** What is kept of the screenshots sent to the PC, to follow them again after a restart. */
class ScreenshotJobsTest {
    @Test
    fun `a request being read comes back with its key`() {
        val item = Item("ab12", ScreenshotJobs.RECIPE, 3, State.READING, 1_766_000_000_000, category = "Libanais", key = "a2V5")
        assertEquals(listOf(item), ScreenshotJobs.decode(ScreenshotJobs.encode(listOf(item))))
    }

    @Test
    fun `an added recipe and read words come back`() {
        val recipe = Item("1", ScreenshotJobs.RECIPE, 2, State.DONE, 1, recipeId = 42, title = "Moujadara")
        val words = Item("2", ScreenshotJobs.WORDS, 1, State.DONE, 2, text = "Sérendipité\tHasard heureux.\nCallipyge\tAux belles fesses.")
        assertEquals(listOf(recipe, words), ScreenshotJobs.decode(ScreenshotJobs.encode(listOf(recipe, words))))
    }

    @Test
    fun `a request still being sent is not kept`() {
        assertTrue(ScreenshotJobs.decode(ScreenshotJobs.encode(listOf(Item("1", ScreenshotJobs.WORDS, 1, State.SENDING, 1)))).isEmpty())
    }

    @Test
    fun `nothing kept or something unreadable gives an empty list`() {
        for (json in listOf(null, "", "[]", "{", """[{"id":"1","what":"recipe","state":"AUTRE"}]""")) assertTrue(ScreenshotJobs.decode(json).isEmpty())
    }
}
