package com.akashicrecords.calendar

import androidx.compose.ui.graphics.Color
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Birthday
import com.akashicrecords.data.CalendarEvent
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.YearMonth

// Port of the desktop CalendarService: the three things worth showing on a calendar, merged into
// one agenda — birthdays (recurring MM-DD), calendar events (dated, optionally yearly, optionally
// multi-day) and project deadlines. The screen and the reminder worker read the same agenda.
// Phone only, a fourth one: the tickets that have a time (a train leaving, doors opening).

enum class AgendaSource { Birthday, Event, Deadline, Ticket }

// Ordinals match the desktop CalendarEventKind enum (stored as Int in CalendarEvent.Kind).
enum class EventKind(val label: String, val color: Color, val defaultLeadMinutes: Int) {
    Sortie("Sortie", Color(0xFFE0823C), 120),
    Plan("Plan", Color(0xFF4ADE80), 1440),
    Voyage("Voyage", Color(0xFF38BDF8), 10080), // 1 week before
    Rendezvous("Rendez-vous", Color(0xFFC084FC), 60),
    Autre("Autre", Color(0xFF94A3B8), 1440);

    companion object {
        fun of(ordinal: Int) = entries.getOrElse(ordinal) { Autre }
    }
}

val BirthdayColor = Color(0xFFF06CA8)
val DeadlineColor = Color(0xFFF2C14E)
val TicketColor = Color(0xFF2DD4BF)

// Desktop lead-time defaults (AppConfig): birthdays on the day (09:00), deadlines 2 days before.
const val BIRTHDAY_LEAD_MINUTES = 0
const val DEADLINE_LEAD_MINUTES = 2880
// A ticket with a time: one hour before it leaves.
const val TICKET_LEAD_MINUTES = 60
// A timed event announced a day or more ahead (a trip, a week before) reminds once more this close to its hour.
const val NEAR_LEAD_MINUTES = 60

data class AgendaItem(
    val date: LocalDate,
    val title: String,
    val subtitle: String,
    val source: AgendaSource,
    val refId: Int,
    val kind: EventKind? = null,
    val hour: Int? = null,
    val minute: Int? = null,
    val isSpanContinuation: Boolean = false,
) {
    val color: Color
        get() = when (source) {
            AgendaSource.Birthday -> BirthdayColor
            AgendaSource.Deadline -> DeadlineColor
            AgendaSource.Event -> (kind ?: EventKind.Autre).color
            AgendaSource.Ticket -> TicketColor
        }

    val timeText: String get() = hour?.let { "%02d:%02d".format(it, minute ?: 0) } ?: ""

    // Same key as the desktop (Source:RefId:yyyy-MM-dd): one reminder per occurrence.
    val notificationKey: String get() = "$source:$refId:$date"

    // What Reminders remembers as "already notified": the occurrence and the time its reminder was
    // due [at], so an event moved to another hour after its reminder went out can ring again. The
    // date stays last: old keys are pruned on it.
    fun notifiedKey(at: LocalDateTime): String = "$source:$refId:$at:$date"

    // When the reminder should fire: lead minutes back from the clock time, or from 09:00 for
    // all-day items, the lead of its kind as set on this phone ([leads], « Rappels »). Null = no reminder for this item.
    fun reminderTime(leads: ReminderLeads = ReminderLeads.DEFAULT): LocalDateTime? {
        if (isSpanContinuation) return null // a multi-day event pings once, on its first day
        val lead = when (source) {
            AgendaSource.Birthday -> leads.birthday
            AgendaSource.Deadline -> leads.deadline
            AgendaSource.Event -> leads.of(kind)
            AgendaSource.Ticket -> leads.ticket
        }
        if (lead < 0) return null
        val reference = date.atTime(hour ?: 9, if (hour != null) minute ?: 0 else 0)
        return reference.minusMinutes(lead.toLong())
    }

    // Every moment this item reminds at: reminderTime(), and for a timed event whose reminder comes a day or more
    // ahead, once more close to its hour — "Voyage, dans une semaine" says nothing on the day it starts.
    fun reminderTimes(leads: ReminderLeads = ReminderLeads.DEFAULT): List<LocalDateTime> {
        val first = reminderTime(leads) ?: return emptyList()
        val h = hour
        if (source != AgendaSource.Event || h == null) return listOf(first)
        val start = date.atTime(h, minute ?: 0)
        return if (first <= start.minusDays(1)) listOf(first, start.minusMinutes(NEAR_LEAD_MINUTES.toLong())) else listOf(first)
    }
}

// The earliest reminder of [items] still to come after [now]: the moment the reminder alarm is
// armed for. Those already due are handled (notified or marked) by the check that precedes.
fun nextReminderAt(items: List<AgendaItem>, now: LocalDateTime, leads: ReminderLeads = ReminderLeads.DEFAULT): LocalDateTime? =
    items.flatMap { it.reminderTimes(leads) }.filter { it > now }.minOrNull()

object Agenda {
    // All items whose date falls in [from, to] (inclusive), recurring ones materialised per year.
    suspend fun range(db: AkashicDatabase, from: LocalDate, to: LocalDate): List<AgendaItem> {
        val items = ArrayList<AgendaItem>()

        for (b in db.birthdayDao().getAll()) {
            for (date in birthdayDates(b.Month, b.Day, b.BirthYear, from, to)) {
                items += AgendaItem(
                    date = date,
                    title = birthdayTitle(b.Name),
                    subtitle = b.BirthYear?.let { turningAge(it, date.year) } ?: "",
                    source = AgendaSource.Birthday,
                    refId = b.Id,
                )
            }
        }

        for (e in db.calendarEventDao().getAll()) {
            val start = day(e.Date) ?: continue
            val kind = EventKind.of(e.Kind)
            for ((d, first) in eventDays(start, day(e.EndDate), e.RecurringYearly, from, to))
                items += eventItem(e, kind, d, first)
        }

        for (p in db.personalProjectDao().getAll()) {
            if (p.Status == 2) continue // archived
            val date = day(p.Deadline) ?: continue
            if (date < from || date > to) continue
            items += AgendaItem(
                date = date,
                title = p.Title,
                subtitle = if (p.Status == 1) "Échéance (projet terminé)" else "Échéance de projet",
                source = AgendaSource.Deadline,
                refId = p.Id,
            )
        }

        // Tickets that have a time: the departure shows among the day's items (the others stay chips).
        for (t in db.ticketDao().getAll()) {
            val h = t.Hour ?: continue
            val date = day(t.Date) ?: continue
            if (date < from || date > to) continue
            items += AgendaItem(
                date = date,
                title = t.Title,
                subtitle = t.EventTitle,
                source = AgendaSource.Ticket,
                refId = t.Id,
                hour = h,
                minute = t.Minute ?: 0,
            )
        }

        return items.sortedWith(compareBy<AgendaItem>({ it.date }, { it.hour ?: -1 }, { it.title.lowercase() }))
    }

    suspend fun month(db: AkashicDatabase, ym: YearMonth) = range(db, ym.atDay(1), ym.atEndOfMonth())

    private fun eventItem(e: CalendarEvent, kind: EventKind, date: LocalDate, first: Boolean) = AgendaItem(
        date = date,
        title = e.Title,
        subtitle = e.Location,
        source = AgendaSource.Event,
        refId = e.Id,
        kind = kind,
        hour = if (first) e.StartHour else null,
        minute = if (first) e.StartMinute else null,
        isSpanContinuation = !first,
    )

    // Date part of a desktop DateTime.ToString("O") ("2026-09-12T00:00:00.0000000") or a plain date.
    fun day(iso: String?): LocalDate? = iso?.takeIf { it.length >= 10 }?.let { runCatching { LocalDate.parse(it.take(10)) }.getOrNull() }

    // Every anniversary of a birthday inside [from, to]: with a known birth year, the first one is the
    // year after it (as on the desktop); without one, every year shows.
    fun birthdayDates(month: Int, dayOfMonth: Int, birthYear: Int?, from: LocalDate, to: LocalDate): List<LocalDate> {
        val firstYear = maxOf(from.year, birthYear?.plus(1) ?: Int.MIN_VALUE)
        return (firstYear..to.year).map { safeDate(it, month, dayOfMonth) }.filter { it in from..to }
    }

    // The days an event covers inside [from, to], each with "is it the occurrence's first day" (the
    // hour shows there only). Multi-day: every covered day. Yearly: the same length every year from
    // the year it starts, never before; a span may begin the year before the window (30 Dec - 2 Jan).
    fun eventDays(start: LocalDate, endDate: LocalDate?, yearly: Boolean, from: LocalDate, to: LocalDate): List<Pair<LocalDate, Boolean>> {
        if (to < from) return emptyList()
        val spanDays = endDate?.takeIf { it > start }?.let { java.time.temporal.ChronoUnit.DAYS.between(start, it) } ?: 0L
        val starts = if (yearly)
            (maxOf(from.year - 1, start.year)..to.year).map { safeDate(it, start.monthValue, start.dayOfMonth) }
        else listOf(start)
        val out = ArrayList<Pair<LocalDate, Boolean>>()
        for (s in starts) {
            var d = maxOf(s, from)
            val last = minOf(s.plusDays(spanDays), to)
            while (d <= last) {
                out += d to (d == s)
                d = d.plusDays(1)
            }
        }
        return out
    }

    // 29 Feb in a non-leap year lands on 28 Feb: kept visible, never dropped.
    fun safeDate(year: Int, month: Int, dayOfMonth: Int): LocalDate {
        val ym = YearMonth.of(year, month.coerceIn(1, 12))
        return ym.atDay(dayOfMonth.coerceIn(1, ym.lengthOfMonth()))
    }

    private fun turningAge(birthYear: Int, year: Int): String {
        val age = year - birthYear
        return when {
            age <= 0 -> ""
            age == 1 -> "1 an"
            else -> "$age ans"
        }
    }

    // French elision, as on the desktop: "Anniversaire d'Alyssa", "Anniversaire de Louison".
    fun birthdayTitle(name: String): String {
        val n = name.trim()
        if (n.isEmpty()) return "Anniversaire"
        return if (n[0].lowercaseChar() in "aeiouyàâäéèêëïîôöùûüÿh") "Anniversaire d'$n" else "Anniversaire de $n"
    }

    fun birthdayOf(b: Birthday) = birthdayTitle(b.Name)
}
