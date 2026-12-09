package com.akashicrecords.calendar

import java.text.Normalizer
import java.time.DayOfWeek
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

/**
 * What a line typed in the calendar's add field says, in French: « ven 19h30 dîner », « demain 8h », « 12/12
 * anniversaire Léa », « lundi » → the day and the time it names, and the rest as the title.
 *
 * Understood (once each, anywhere in the line):
 *  - times: 19h30, 19h, 8 h, 19:30, midi, minuit (« à » / « vers » before them is dropped);
 *  - days: aujourd'hui, demain, après-demain; a weekday (lundi … dimanche, or lun. … dim. at the start of the line
 *    or next to a time, since « mer », « jeu » or « sam » are words too), today included, « prochain » = after
 *    today; a date 12/12, 12.12, 12/12/2027, « 12 décembre », « 1er mai 2027 » (« le » before it is dropped). A date
 *    without a year that has passed this year is next year's.
 * Anything else stays in the title, as typed (first letter in capitals).
 *
 * The PC has the same rule (Domain/QuickAdd.cs); both pass tests/calendar-quick-add.tsv.
 */
object QuickAdd {
    data class Parsed(val title: String, val date: LocalDate?, val hour: Int?, val minute: Int?) {
        val understood: Boolean get() = date != null || hour != null
    }

    private val WEEKDAYS = mapOf(
        "lundi" to DayOfWeek.MONDAY, "mardi" to DayOfWeek.TUESDAY, "mercredi" to DayOfWeek.WEDNESDAY, "jeudi" to DayOfWeek.THURSDAY,
        "vendredi" to DayOfWeek.FRIDAY, "samedi" to DayOfWeek.SATURDAY, "dimanche" to DayOfWeek.SUNDAY,
    )
    private val WEEKDAY_SHORT = mapOf(
        "lun" to DayOfWeek.MONDAY, "mar" to DayOfWeek.TUESDAY, "mer" to DayOfWeek.WEDNESDAY, "jeu" to DayOfWeek.THURSDAY,
        "ven" to DayOfWeek.FRIDAY, "sam" to DayOfWeek.SATURDAY, "dim" to DayOfWeek.SUNDAY,
    )
    private val MONTHS = mapOf(
        "janvier" to 1, "janv" to 1, "fevrier" to 2, "fevr" to 2, "fev" to 2, "mars" to 3, "avril" to 4, "avr" to 4,
        "mai" to 5, "juin" to 6, "juillet" to 7, "juil" to 7, "aout" to 8, "septembre" to 9, "sept" to 9,
        "octobre" to 10, "oct" to 10, "novembre" to 11, "nov" to 11, "decembre" to 12, "dec" to 12,
    )
    private val TIME_H = Regex("""^(\d{1,2})h(\d{2})?$""")
    private val TIME_COLON = Regex("""^(\d{1,2}):(\d{2})$""")
    private val NUM_DATE = Regex("""^(\d{1,2})[/.](\d{1,2})(?:[/.](\d{2}|\d{4}))?$""")
    private val DAY_NUM = Regex("""^(\d{1,2})(?:er)?$""")

    /** Lower case, no accents, no punctuation around: « Ven. » → « ven », « Août, » → « aout ». */
    private fun norm(word: String): String =
        Normalizer.normalize(word.lowercase(Locale.FRENCH), Normalizer.Form.NFD).replace(Regex("\\p{M}+"), "")
            .replace('’', '\'').trim(',', ';', '.', '!', '?', '(', ')', '«', '»', '"')

    fun parse(text: String, today: LocalDate = LocalDate.now()): Parsed {
        val words = text.trim().split(Regex("\\s+")).filter { it.isNotEmpty() }
        val n = words.map(::norm)
        val used = BooleanArray(words.size)
        var hour: Int? = null
        var minute: Int? = null
        var timeAt = -1

        // The time.
        for (i in words.indices) {
            val w = n[i]
            val m = TIME_H.matchEntire(w) ?: TIME_COLON.matchEntire(w)
            val hm: Pair<Int, Int>? = when {
                m != null -> m.groupValues[1].toInt() to (m.groupValues[2].takeIf { it.isNotEmpty() }?.toInt() ?: 0)
                w == "midi" -> 12 to 0
                w == "minuit" -> 0 to 0
                w.all(Char::isDigit) && w.length in 1..2 && n.getOrNull(i + 1) == "h" -> w.toInt() to 0
                else -> null
            }
            if (hm == null || hm.first > 23 || hm.second > 59) continue
            hour = hm.first; minute = hm.second; timeAt = i
            used[i] = true
            if (m == null && w.all(Char::isDigit)) used[i + 1] = true // « 8 h »
            if (i > 0 && n[i - 1] in setOf("a", "vers")) used[i - 1] = true
            break
        }
        val timeEnd = if (timeAt >= 0 && used.getOrElse(timeAt + 1) { false } && n[timeAt].all(Char::isDigit)) timeAt + 1 else timeAt

        // The day.
        var date: LocalDate? = null
        fun dropLe(i: Int) { if (i > 0 && !used[i - 1] && n[i - 1] == "le") used[i - 1] = true }
        fun nextOf(day: DayOfWeek, strictlyAfter: Boolean): LocalDate {
            var d = if (strictlyAfter) today.plusDays(1) else today
            while (d.dayOfWeek != day) d = d.plusDays(1)
            return d
        }
        fun withYear(day: Int, month: Int, year: String?): LocalDate? {
            val y = year?.let { if (it.length == 2) 2000 + it.toInt() else it.toInt() }
            val d = runCatching { LocalDate.of(y ?: today.year, month, day) }.getOrNull() ?: return null
            return if (y == null && d < today) runCatching { LocalDate.of(today.year + 1, month, day) }.getOrNull() else d
        }
        for (i in words.indices) {
            if (used[i]) continue
            val w = n[i]
            val nearTime = timeAt >= 0 && (i == timeAt - 1 || i == timeEnd + 1 || (i == timeAt - 2 && used[timeAt - 1]))
            when {
                w == "aujourd'hui" || w == "aujourdhui" -> { date = today; used[i] = true }
                w == "demain" -> { date = today.plusDays(1); used[i] = true }
                w == "apres-demain" -> { date = today.plusDays(2); used[i] = true }
                w == "apres" && n.getOrNull(i + 1) == "demain" -> { date = today.plusDays(2); used[i] = true; used[i + 1] = true }
                w in WEEKDAYS || (w in WEEKDAY_SHORT && (i == 0 || nearTime || n.getOrNull(i + 1)?.startsWith("prochain") == true)) -> {
                    val next = n.getOrNull(i + 1)?.startsWith("prochain") == true
                    date = nextOf(WEEKDAYS[w] ?: WEEKDAY_SHORT.getValue(w), next)
                    used[i] = true
                    if (next) used[i + 1] = true
                    dropLe(i)
                }
                NUM_DATE.matchEntire(w) != null -> {
                    val m = NUM_DATE.matchEntire(w)!!
                    val d = m.groupValues[2].toInt().takeIf { it in 1..12 }?.let { withYear(m.groupValues[1].toInt(), it, m.groupValues[3].takeIf { y -> y.isNotEmpty() }) }
                    if (d != null) { date = d; used[i] = true; dropLe(i) }
                }
                DAY_NUM.matchEntire(w) != null && n.getOrNull(i + 1) in MONTHS -> {
                    val year = n.getOrNull(i + 2)?.takeIf { it.length == 4 && it.all(Char::isDigit) }
                    val d = withYear(DAY_NUM.matchEntire(w)!!.groupValues[1].toInt(), MONTHS.getValue(n[i + 1]), year)
                    if (d != null) {
                        date = d; used[i] = true; used[i + 1] = true
                        if (year != null) used[i + 2] = true
                        dropLe(i)
                    }
                }
            }
            if (date != null) break
        }

        val rest = words.filterIndexed { i, _ -> !used[i] }.joinToString(" ").trim(' ', ',', '-', '–', ':')
        return Parsed(rest.replaceFirstChar { it.titlecase(Locale.FRENCH) }, date, hour, minute)
    }

    /** « vendredi 11 décembre · 19:30 »: what [parse] understood, to show before it is applied. */
    fun describe(p: Parsed): String = listOfNotNull(
        p.date?.format(DateTimeFormatter.ofPattern("EEEE d MMMM", Locale.FRENCH)),
        p.hour?.let { "%02d:%02d".format(it, p.minute ?: 0) },
    ).joinToString(" · ")

    // Words that make a line an appointment: « rdv dentiste jeudi 9h » is a Rendez-vous, not a Sortie.
    private val APPOINTMENT_WORDS = setOf("rdv", "rendez-vous", "dentiste", "medecin", "docteur")

    /** The kind a line names (« rdv », « dentiste », « médecin » → Rendez-vous); null = the field's default. */
    fun guessKind(text: String): EventKind? =
        if (text.trim().split(Regex("\\s+")).filter { it.isNotEmpty() }.map(::norm).any { it in APPOINTMENT_WORDS }) EventKind.Rendezvous else null
}
