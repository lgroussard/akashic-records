package com.akashicrecords.calendar

import android.content.Context

/**
 * How long before each kind of thing its reminder rings, on this phone (« Rappels », like the PC's calendar
 * settings — AppConfig CalendarBirthdayLeadMinutes … CalendarLeadMinutesAutre — but kept per device, never synced:
 * the phone and the PC may want different warnings). Minutes back from the item's time, or from 09:00 for a whole
 * day; 0 = at that moment; -1 = no reminder for that kind. Defaults = the desktop's, and the phone's own for tickets.
 */
data class ReminderLeads(
    val birthday: Int = BIRTHDAY_LEAD_MINUTES,
    val deadline: Int = DEADLINE_LEAD_MINUTES,
    val ticket: Int = TICKET_LEAD_MINUTES,
    val events: Map<EventKind, Int> = EventKind.entries.associateWith { it.defaultLeadMinutes },
) {
    fun of(kind: EventKind?): Int = events[kind ?: EventKind.Autre] ?: (kind ?: EventKind.Autre).defaultLeadMinutes

    companion object {
        val DEFAULT = ReminderLeads()
        private const val PREFS = "akashic_reminders" // the reminders' own preferences (with what already rang)

        private fun key(what: String) = "lead_$what"

        fun load(context: Context): ReminderLeads {
            val p = context.applicationContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
            fun read(what: String, default: Int) = p.getInt(key(what), default)
            return ReminderLeads(
                birthday = read("Birthday", BIRTHDAY_LEAD_MINUTES),
                deadline = read("Deadline", DEADLINE_LEAD_MINUTES),
                ticket = read("Ticket", TICKET_LEAD_MINUTES),
                events = EventKind.entries.associateWith { read("Event_${it.name}", it.defaultLeadMinutes) },
            )
        }

        fun save(context: Context, leads: ReminderLeads) {
            val e = context.applicationContext.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
            e.putInt(key("Birthday"), leads.birthday).putInt(key("Deadline"), leads.deadline).putInt(key("Ticket"), leads.ticket)
            leads.events.forEach { (k, v) -> e.putInt(key("Event_${k.name}"), v) }
            e.apply()
        }

        /** The choices offered (minutes), from « Pas de rappel » to a week before. */
        val CHOICES = listOf(-1, 0, 15, 30, 60, 120, 180, 1440, 2880, 10080)

        /** « 2 h avant », « 1 jour avant », « Pas de rappel »…; [allDay] for the kinds without a time (09:00). */
        fun label(minutes: Int, allDay: Boolean = false): String = when {
            minutes < 0 -> "Pas de rappel"
            minutes == 0 -> if (allDay) "Le jour même, 9 h" else "À l'heure même"
            minutes % 10080 == 0 -> plural(minutes / 10080, "semaine") + " avant"
            minutes % 1440 == 0 -> plural(minutes / 1440, "jour") + " avant"
            minutes % 60 == 0 -> "${minutes / 60} h avant"
            minutes > 60 -> "${minutes / 60} h ${minutes % 60} avant"
            else -> "$minutes min avant"
        }

        private fun plural(n: Int, word: String) = if (n == 1) "1 $word" else "$n ${word}s"
    }
}
