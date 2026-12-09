package com.akashicrecords.calendar

import java.time.LocalDate
import java.time.LocalDateTime

// One reminder notification, as shown: kept whole so « Plus tard (1 h) » can show it again an hour later exactly as it
// was (even once its item has left the agenda window), from a line saved in the reminder preferences.
data class ReminderPing(
    val id: Int,
    val kind: Kind,
    val title: String,
    val text: String,
    val date: LocalDate,
    val section: String,
    // When a snoozed ping comes back; null for one shown now.
    val dueAt: LocalDateTime? = null,
) {
    enum class Kind { Event, Birthday, Ticket }

    fun encode(): String =
        listOf(id.toString(), kind.name, clean(title), clean(text), date.toString(), clean(section), dueAt?.toString() ?: "")
            .joinToString(SEP)

    companion object {
        private const val SEP = "\t"
        const val SNOOZE_MINUTES = 60L

        private fun clean(s: String) = s.replace('\t', ' ').replace('\n', ' ').replace('\r', ' ')

        fun decode(line: String): ReminderPing? = runCatching {
            val p = line.split(SEP)
            if (p.size < 7) return null
            ReminderPing(
                id = p[0].toInt(),
                kind = Kind.valueOf(p[1]),
                title = p[2],
                text = p[3],
                date = LocalDate.parse(p[4]),
                section = p[5],
                dueAt = p[6].takeIf { it.isNotEmpty() }?.let(LocalDateTime::parse),
            )
        }.getOrNull()

        /** The snoozed pings due by [now] (to show again), and the ones still waiting. Unreadable lines drop out. */
        fun splitDue(lines: Collection<String>, now: LocalDateTime): Pair<List<ReminderPing>, List<ReminderPing>> {
            val pings = lines.mapNotNull(::decode).filter { it.dueAt != null }
            return pings.partition { it.dueAt!! <= now }
        }

        /** When the alarm must next wake: the next reminder or the next snoozed ping, whichever comes first. */
        fun nextWake(nextReminder: LocalDateTime?, waiting: List<ReminderPing>): LocalDateTime? =
            (listOfNotNull(nextReminder) + waiting.mapNotNull { it.dueAt }).minOrNull()
    }
}
