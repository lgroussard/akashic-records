package com.akashicrecords

import com.akashicrecords.calendar.EventKind
import com.akashicrecords.calendar.asEdited
import com.akashicrecords.calendar.eventRow
import com.akashicrecords.calendar.mergeEvent
import com.akashicrecords.collections.mergeArtwork
import com.akashicrecords.collections.workDuplicate
import com.akashicrecords.data.Artwork
import com.akashicrecords.data.CalendarEvent
import com.akashicrecords.data.PersonalProject
import com.akashicrecords.data.ProjectTask
import com.akashicrecords.data.TransitionStep
import com.akashicrecords.organisation.mergeProject
import com.akashicrecords.organisation.stepToWrite
import com.akashicrecords.organisation.taskToWrite
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Test
import java.time.LocalDate

// Rows open on the phone while another device changes them (sync): only what was edited here is written back.
class SyncedRowsTest {
    private val work = Artwork(Id = 3, Title = "Paprika", Category = 1, Tier = 2, CreatedAt = "2026-01-01T00:00:00", CoverImagePath = null, WatchPriority = 0)

    @Test
    fun aFicheSaveKeepsTheTierCoverAndBinSetElsewhere() {
        val base = work
        val edited = base.copy(Title = "Paprika (2006)")
        val current = base.copy(Tier = 0, CoverImagePath = "covers/p.jpg", DeletedAt = "2026-12-10T10:00:00")
        val written = mergeArtwork(base, edited, current)
        assertEquals("Paprika (2006)", written.Title)
        assertEquals(0, written.Tier)
        assertEquals("covers/p.jpg", written.CoverImagePath)
        assertEquals("2026-12-10T10:00:00", written.DeletedAt)
        // A field edited on both sides: the one typed here wins.
        assertEquals(4, mergeArtwork(base, base.copy(Tier = 4), current).Tier)
    }

    @Test
    fun liveRowFollowsArrivalsAndKeepsWhatIsBeingTyped() {
        val row = LiveRow(::mergeArtwork)
        row.take(work)
        row.value = row.value!!.copy(Title = "Paprika (2006)") // typed, not saved yet
        row.take(work.copy(Tier = 0)) // the PC changed the tier meanwhile
        assertEquals("Paprika (2006)", row.value!!.Title)
        assertEquals(0, row.value!!.Tier)
        // The save: only the title goes, on the row as it is now (a cover arrived since).
        val before = row.base!!
        val now = work.copy(Tier = 0, CoverImagePath = "covers/p.jpg")
        val written = row.toWrite(before, row.value!!, now)
        assertEquals(now.copy(Title = "Paprika (2006)"), written)
        row.written(before, written)
        assertEquals(written, row.value)
        assertEquals(written, row.base)
        // A cover stored directly: shown, not counted as an edit.
        row.external { it.copy(CoverImagePath = "covers/q.jpg") }
        assertEquals(row.base, row.value)
    }

    @Test
    fun aProjectSaveKeepsARenameFromThePc() {
        val base = PersonalProject(Id = 1, Title = "Cuisine", Description = "", Status = 0, Deadline = null, CreatedAt = "x")
        val written = mergeProject(base, base.copy(Status = 1), base.copy(Title = "Cuisine libanaise"))
        assertEquals("Cuisine libanaise", written.Title)
        assertEquals(1, written.Status)
    }

    @Test
    fun tickingWritesOnlyIsDoneAndADoubleTapWritesOnce() {
        val shown = ProjectTask(Id = 5, ProjectId = 1, Text = "Taboulé", IsDone = false, SortOrder = 0)
        val current = shown.copy(Text = "Taboulé (renommé sur le PC)")
        val first = taskToWrite(current, !shown.IsDone)
        assertEquals(current.copy(IsDone = true, DoneAt = first?.DoneAt), first)
        org.junit.Assert.assertNotNull(first?.DoneAt)
        // The second tap saw the same line (not yet reloaded): it asks « done » again, nothing more is written.
        assertNull(taskToWrite(first!!, !shown.IsDone))
        val step = TransitionStep(Id = 2, TransitionId = 1, Text = "Pas", IsDone = false, SortOrder = 0)
        val done = stepToWrite(step, true)
        assertNotNull(done?.DoneAt)
        assertNull(stepToWrite(done!!, true))
    }

    @Test
    fun anEventSaveWritesOnlyTheFieldsChangedInTheEditor() {
        // The row as the PC writes it (its own time shape), then moved to another day on the PC while the editor was open.
        val base = CalendarEvent(Id = 9, Title = "Dîner", Kind = 0, Date = "2026-12-12T00:00:00.0000000", EndDate = null, StartHour = 20, StartMinute = 0, RecurringYearly = false, Location = "", Notes = "", CreatedAt = "c")
        val current = base.copy(Date = "2026-12-13T00:00:00.0000000")
        val day = LocalDate.of(2026, 12, 12)
        val edited = eventRow(9, "c", "Dîner chez Sam", EventKind.of(0), day, null, 20, 0, false, "", " ")
        val written = mergeEvent(asEdited(base, day), edited, current)
        assertEquals("Dîner chez Sam", written.Title)
        assertEquals("2026-12-13T00:00:00.0000000", written.Date) // the PC's move stays
        assertEquals(base.copy(Title = "Dîner chez Sam", Date = current.Date), written)
    }

    @Test
    fun addingAWorkAlreadyThereAsksFirst() {
        assertEquals("Une œuvre « paprika » existe déjà. L'ajouter quand même ?", workDuplicate(" paprika ", listOf("Paprika")))
        assertNull(workDuplicate("Perfect Blue", listOf("Paprika")))
    }
}
