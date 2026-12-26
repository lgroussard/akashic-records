package com.akashicrecords.organisation

import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.PersonalProject
import com.akashicrecords.data.ProjectTask
import com.akashicrecords.data.Transition
import com.akashicrecords.data.TransitionStep
import com.akashicrecords.keepEdit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// The fields a project / transition page edits, merged three ways (LiveRow): what was changed here is written, the rest
// of the row stays as it is in the database (a rename or a bin from another device is never written back stale).

internal fun mergeProject(b: PersonalProject, e: PersonalProject, c: PersonalProject) = c.copy(
    Title = keepEdit(b.Title, e.Title, c.Title),
    Description = keepEdit(b.Description, e.Description, c.Description),
    Status = keepEdit(b.Status, e.Status, c.Status),
    Deadline = keepEdit(b.Deadline, e.Deadline, c.Deadline),
)

internal fun mergeTransition(b: Transition, e: Transition, c: Transition) = c.copy(
    Title = keepEdit(b.Title, e.Title, c.Title),
    Description = keepEdit(b.Description, e.Description, c.Description),
    CurrentState = keepEdit(b.CurrentState, e.CurrentState, c.CurrentState),
    DesiredState = keepEdit(b.DesiredState, e.DesiredState, c.DesiredState),
    Notes = keepEdit(b.Notes, e.Notes, c.Notes),
    Resources = keepEdit(b.Resources, e.Resources, c.Resources),
    ReminderText = keepEdit(b.ReminderText, e.ReminderText, c.ReminderText),
    ShowOnDesktop = keepEdit(b.ShowOnDesktop, e.ShowOnDesktop, c.ShowOnDesktop),
)

// Ticking a task or a step: the state wanted is the one opposite to what the line showed when touched, written on the
// row as it is now (only IsDone and DoneAt). A second tap before the list reloads asks the same state again
// and writes nothing; a rename made meanwhile on another device stays.
internal fun taskToWrite(current: ProjectTask, done: Boolean): ProjectTask? =
    if (current.IsDone == done) null else current.copy(IsDone = done, DoneAt = if (done) com.akashicrecords.journaux.nowIso() else null)

internal fun stepToWrite(current: TransitionStep, done: Boolean): TransitionStep? =
    if (current.IsDone == done) null else TransitionSteps.toggled(current)

internal suspend fun setTaskDone(db: AkashicDatabase, shown: ProjectTask, done: Boolean) = withContext(Dispatchers.IO) {
    val current = db.projectTaskDao().forProject(shown.ProjectId).firstOrNull { it.Id == shown.Id } ?: return@withContext
    taskToWrite(current, done)?.let { db.projectTaskDao().update(it) }
}

internal suspend fun setStepDone(db: AkashicDatabase, shown: TransitionStep, done: Boolean) = withContext(Dispatchers.IO) {
    val current = db.transitionStepDao().forTransition(shown.TransitionId).firstOrNull { it.Id == shown.Id } ?: return@withContext
    stepToWrite(current, done)?.let { db.transitionStepDao().update(it); db.transitionStepDao().clearMisses() }
}

/** « fait le … » moved by hand: only DoneAt, on the row as it is now (still done). */
internal suspend fun setStepDay(db: AkashicDatabase, picked: TransitionStep) = withContext(Dispatchers.IO) {
    val current = db.transitionStepDao().forTransition(picked.TransitionId).firstOrNull { it.Id == picked.Id } ?: return@withContext
    if (current.IsDone && current.DoneAt != picked.DoneAt) db.transitionStepDao().update(current.copy(DoneAt = picked.DoneAt))
}

/** Changes one level on the row as it is now (an answer, the card shown or closed, habit / fact), nothing else of it. */
internal suspend fun editStep(db: AkashicDatabase, shown: TransitionStep, change: (TransitionStep) -> TransitionStep) = withContext(Dispatchers.IO) {
    val current = db.transitionStepDao().forTransition(shown.TransitionId).firstOrNull { it.Id == shown.Id } ?: return@withContext
    val next = change(current)
    if (next != current) db.transitionStepDao().update(next)
}

/** « Souvent / Parfois / Plus vraiment », from the card or the page. */
internal suspend fun answerStep(db: AkashicDatabase, shown: TransitionStep, effort: Int) {
    editStep(db, shown) { Paliers.answered(it, effort, com.akashicrecords.journaux.nowIso()) }
    withContext(Dispatchers.IO) { db.transitionStepDao().clearMisses() }
}

/** A task's or a stage's name changed: only Text, on the row as it is now. */
internal suspend fun renameLine(db: AkashicDatabase, shown: ProjectTask, text: String) = withContext(Dispatchers.IO) {
    val current = db.projectTaskDao().forProject(shown.ProjectId).firstOrNull { it.Id == shown.Id } ?: return@withContext
    if (text.isNotBlank() && current.Text != text.trim()) db.projectTaskDao().update(current.copy(Text = text.trim()))
}

internal suspend fun renameStep(db: AkashicDatabase, shown: TransitionStep, text: String) =
    editStep(db, shown) { if (text.isBlank()) it else it.copy(Text = text.trim()) }
