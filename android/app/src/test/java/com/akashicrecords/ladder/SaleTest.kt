package com.akashicrecords.ladder

import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot
import org.junit.Assert.assertEquals
import org.junit.Test

/** A picture sold is deleted: the ones the run under way still shows are not for sale (as the PC's Kept). */
class SaleTest {
    @Test
    fun a_picture_the_run_still_needs_is_not_sold() {
        val run = RogueRun.new(0, 1, 7L, listOf(15, 6), 0L).apply { floor = 7 }
        fun needed(round: Int, stage: Int, current: Boolean = true) =
            neededByRun(CollectedPicture(LadderGame(1, "x", "", "", run.toJson(), current, "", ""), LadderShot(1, 1, round, stage, "a.jpg", ""), "D"))
        assertEquals(listOf(true, false, false, false), listOf(needed(1, 6), needed(1, 5), needed(0, 15), needed(1, 6, current = false)))
        run.phase = RogueRun.DEAD
        assertEquals(false, needed(1, 6))
    }
}
