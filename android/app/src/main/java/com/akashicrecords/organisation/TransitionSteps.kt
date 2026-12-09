package com.akashicrecords.organisation

import com.akashicrecords.data.TransitionStep
import com.akashicrecords.journaux.datePart
import com.akashicrecords.journaux.dateIso
import com.akashicrecords.journaux.nowIso
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

// Organisation › Transitions: the dates of a step (schema v21), the same rules as the desktop's TransitionStepRepository.
internal object TransitionSteps {
    private val DAY = DateTimeFormatter.ofPattern("d MMM yyyy", Locale.FRENCH)

    // A new step notes the time it was added.
    fun new(transitionId: Int, text: String, sortOrder: Int) =
        TransitionStep(TransitionId = transitionId, Text = text, IsDone = false, SortOrder = sortOrder, CreatedAt = nowIso())

    // Ticking records now; unticking clears the date.
    fun toggled(st: TransitionStep) = if (st.IsDone) st.copy(IsDone = false, DoneAt = null) else st.copy(IsDone = true, DoneAt = nowIso())

    // Another day picked by hand (the day only, at midnight, like the desktop).
    fun withDoneDay(st: TransitionStep, day: LocalDate) = if (st.IsDone) st.copy(DoneAt = dateIso(day)) else st

    // The day it was done, when known (an older step or device may not have it).
    fun doneDay(st: TransitionStep): LocalDate? = if (st.IsDone) st.DoneAt?.let(::datePart) else null

    // « fait le 9 déc. 2026 », or null while not done / unknown.
    fun doneLabel(st: TransitionStep): String? = doneDay(st)?.let { "fait le ${it.format(DAY)}" }
}

// The system date picker on the day a step was done (no later than today); onPicked gets the step with that day.
internal fun pickStepDay(context: android.content.Context, st: TransitionStep, onPicked: (TransitionStep) -> Unit) {
    val d = TransitionSteps.doneDay(st) ?: return
    android.app.DatePickerDialog(context, { _, y, m, day ->
        val picked = LocalDate.of(y, m + 1, day)
        if (picked != d) onPicked(TransitionSteps.withDoneDay(st, picked))
    }, d.year, d.monthValue - 1, d.dayOfMonth).apply {
        setTitle("Fait le")
        datePicker.maxDate = maxOf(System.currentTimeMillis(), d.atStartOfDay(java.time.ZoneId.systemDefault()).toInstant().toEpochMilli())
    }.show()
}
