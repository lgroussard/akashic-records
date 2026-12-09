package com.akashicrecords.journaux

import com.akashicrecords.data.CookLog
import java.time.LocalDate
import java.time.LocalDateTime

/**
 * What the CookLog says about the recipes, read once for the whole list: « Cuisinée 3× · 14 nov. » on each card (or
 * « Jamais testée »), the page's « Cuisinée 3 fois · la dernière : 14 nov. », and when each was last cooked before a
 * week (WeekDishes). The date is the same « d MMM » as the page and the cooking mode ([cookDate]).
 */
internal object CookStats {
    data class Summary(val count: Int, val lastIso: String)

    /** Per recipe id: how many times, and the latest CookedAt. */
    fun summaries(logs: List<CookLog>): Map<Int, Summary> =
        logs.groupBy { it.RecipeId }.mapValues { (_, l) -> Summary(l.size, l.maxOf { it.CookedAt }) }

    /** Per recipe id: the latest day it was cooked strictly before [monday] (none: not in the map). */
    fun lastBefore(logs: List<CookLog>, monday: LocalDate): Map<Int, LocalDate> =
        logs.mapNotNull { c -> day(c.CookedAt)?.takeIf { it.isBefore(monday) }?.let { c.RecipeId to it } }
            .groupBy({ it.first }, { it.second }).mapValues { (_, days) -> days.max() }

    /** The card's line. */
    fun cardLine(s: Summary?, today: LocalDate = LocalDate.now()): String =
        if (s == null || s.count == 0) NEVER else "Cuisinée ${s.count}× · ${cookDate(s.lastIso, today)}"

    /** The recipe page's line (the carnet). */
    fun pageLine(s: Summary?, today: LocalDate = LocalDate.now()): String =
        if (s == null || s.count == 0) NEVER else "Cuisinée ${s.count} fois · la dernière : ${cookDate(s.lastIso, today)}"

    const val NEVER = "Jamais testée"

    private fun day(iso: String): LocalDate? =
        runCatching { LocalDateTime.parse(iso.take(19)).toLocalDate() }.getOrNull() ?: datePart(iso)
}

/**
 * « Autres idées » of « Cette semaine »: a shift kept with the Monday of the week it was pressed in, on this phone only;
 * a new week starts again from the shared pick (shift 0).
 */
internal object WeekShift {
    fun current(savedMonday: String?, savedShift: Int, monday: LocalDate): Int =
        if (savedMonday == monday.toString()) savedShift.coerceAtLeast(0) else 0

    /** What to save after « Autres idées »: (Monday, shift). */
    fun next(savedMonday: String?, savedShift: Int, monday: LocalDate): Pair<String, Int> =
        monday.toString() to current(savedMonday, savedShift, monday) + 1

    /**
     * The « Plat de la semaine » widget: its ↻ count walks through the week's dishes, the second of the pair then the
     * next pair. Returns (shift to give WeekDishes.pick, index in that pair).
     */
    fun widgetStep(appShift: Int, widgetShift: Int): Pair<Int, Int> {
        val w = widgetShift.coerceAtLeast(0)
        return (appShift + w / WeekDishes.COUNT) to (w % WeekDishes.COUNT)
    }
}
