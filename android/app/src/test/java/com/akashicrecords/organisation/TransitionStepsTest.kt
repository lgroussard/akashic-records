package com.akashicrecords.organisation

import com.akashicrecords.data.TransitionStep
import java.time.LocalDate
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class TransitionStepsTest {
    private val step = TransitionStep(Id = 1, TransitionId = 2, Text = "Appeler", IsDone = false, SortOrder = 0)

    @Test fun newStepNotesWhenItWasAdded() {
        val st = TransitionSteps.new(2, "Appeler", 3)
        assertNotNull(st.CreatedAt)
        assertEquals(LocalDate.now().toString(), st.CreatedAt!!.take(10))
        assertNull(st.DoneAt)
    }

    @Test fun tickingRecordsTodayAndUntickingClears() {
        val done = TransitionSteps.toggled(step)
        assertTrue(done.IsDone)
        assertEquals(LocalDate.now(), TransitionSteps.doneDay(done))
        // Same text shape as the desktop's DateTime.ToString("O") without offset.
        assertTrue(Regex("""\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{7}""").matches(done.DoneAt!!))
        val undone = TransitionSteps.toggled(done)
        assertNull(undone.DoneAt)
        assertNull(TransitionSteps.doneLabel(undone))
    }

    @Test fun labelInFrenchAndUnknownStaysHidden() {
        val done = step.copy(IsDone = true, DoneAt = "2026-12-09T14:03:00.0000000")
        assertEquals("fait le 9 déc. 2026", TransitionSteps.doneLabel(done))
        assertNull(TransitionSteps.doneLabel(step.copy(IsDone = true, DoneAt = null)))
        // A desktop value with an offset reads too.
        assertEquals(LocalDate.of(2026, 3, 4), TransitionSteps.doneDay(step.copy(IsDone = true, DoneAt = "2026-03-04T00:00:00.0000000+01:00")))
    }

    @Test fun pickedDayIsStoredAtMidnight() {
        val done = step.copy(IsDone = true, DoneAt = "2026-12-09T14:03:00.0000000")
        assertEquals("2026-03-04T00:00:00.0000000", TransitionSteps.withDoneDay(done, LocalDate.of(2026, 3, 4)).DoneAt)
        assertNull(TransitionSteps.withDoneDay(step, LocalDate.of(2026, 3, 4)).DoneAt)
    }
}
