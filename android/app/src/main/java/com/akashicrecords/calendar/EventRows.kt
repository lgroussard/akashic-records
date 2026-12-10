package com.akashicrecords.calendar

import com.akashicrecords.data.CalendarEvent
import com.akashicrecords.journaux.dateIso
import com.akashicrecords.keepEdit
import java.time.LocalDate

/**
 * An event saved from its editor: the fields changed in the editor since [b] (the row as the editor last read it) are
 * written on the row as it is now ([c]); the others keep what another device may have set meanwhile. Id, CreatedAt and
 * DeletedAt always come from [c].
 */
internal fun mergeEvent(b: CalendarEvent, e: CalendarEvent, c: CalendarEvent) = c.copy(
    Title = keepEdit(b.Title, e.Title, c.Title),
    Kind = keepEdit(b.Kind, e.Kind, c.Kind),
    Date = keepEdit(b.Date, e.Date, c.Date),
    EndDate = keepEdit(b.EndDate, e.EndDate, c.EndDate),
    StartHour = keepEdit(b.StartHour, e.StartHour, c.StartHour),
    StartMinute = keepEdit(b.StartMinute, e.StartMinute, c.StartMinute),
    RecurringYearly = keepEdit(b.RecurringYearly, e.RecurringYearly, c.RecurringYearly),
    Location = keepEdit(b.Location, e.Location, c.Location),
    Notes = keepEdit(b.Notes, e.Notes, c.Notes),
)

/** The row the editor writes for what it shows (the same trimming and defaults as on « Enregistrer »). */
internal fun eventRow(
    id: Int, createdAt: String, title: String, kind: EventKind, date: LocalDate, endDate: LocalDate?,
    hour: Int?, minute: Int?, yearly: Boolean, location: String, notes: String,
) = CalendarEvent(
    Id = id,
    Title = title.trim().ifEmpty { kind.label },
    Kind = kind.ordinal,
    Date = dateIso(date),
    EndDate = endDate?.let { dateIso(it) },
    StartHour = hour,
    StartMinute = if (hour != null) minute ?: 0 else null,
    RecurringYearly = yearly,
    Location = location.trim(),
    Notes = notes.trim(),
    CreatedAt = createdAt,
)

/** [b] as the editor shows it, written the way the editor writes: compared with [eventRow], only real edits differ. */
internal fun asEdited(b: CalendarEvent, fallbackDay: LocalDate) = eventRow(
    b.Id, b.CreatedAt, b.Title, EventKind.of(b.Kind), Agenda.day(b.Date) ?: fallbackDay, Agenda.day(b.EndDate),
    b.StartHour, b.StartMinute, b.RecurringYearly, b.Location, b.Notes,
)
