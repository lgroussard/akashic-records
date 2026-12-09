package com.akashicrecords.journaux

import com.akashicrecords.collections.TonightPick
import java.time.DayOfWeek
import java.time.LocalDate

/**
 * « Plats de la semaine »: the dishes picked for a week (Monday to Sunday) from the recipes. The SAME rule is written on
 * the PC (src/AkashicRecords.Domain/WeekDishes.cs) so the phone and the PC suggest the same dishes the same week. Only
 * synced values are used (Title, Ingredients, Category, the cooking dates), never local row ids, which differ between
 * devices. Keep both files identical in behaviour; both tests read tests/week-dishes.tsv.
 *
 *   1. candidates: the recipes whose category is not a drink or a dessert (all of them if that leaves fewer than
 *      COUNT); sorted by Title (ordinal), then Ingredients (ordinal);
 *   2. weight: 3 when never cooked before the week, 2 when last cooked 28 days or more before it, 1 otherwise;
 *   3. pool = each recipe repeated weight times; start = TonightPick.mix(Monday as days since 1970-01-01) mod pool size;
 *   4. order = the pool read from start, wrapping, each recipe kept once; the picks are order[shift·COUNT …], COUNT of
 *      them, wrapping. shift 0 is the shared pick; « Autres idées » adds to shift on this device only.
 */
object WeekDishes {
    const val COUNT = 2

    /** Monday of the week the day falls in. */
    fun weekStart(day: LocalDate = LocalDate.now()): LocalDate = day.with(DayOfWeek.MONDAY)

    /** [lastCooked]: when the recipe was last cooked before [monday] (null: never). */
    fun <T> pick(
        recipes: List<T>,
        title: (T) -> String,
        ingredients: (T) -> String,
        category: (T) -> String,
        lastCooked: (T) -> LocalDate?,
        monday: LocalDate,
        shift: Int = 0,
    ): List<T> {
        val mains = recipes.filter { !isSide(category(it)) }
        // String.compareTo is ordinal on UTF-16 units, like StringComparer.Ordinal.
        val sorted = (if (mains.size >= COUNT) mains else recipes).sortedWith(compareBy<T>({ title(it) }, { ingredients(it) }))
        if (sorted.isEmpty()) return emptyList()
        val pool = sorted.flatMap { r -> List(weight(lastCooked(r), monday)) { r } }
        val start = (TonightPick.mix(monday.toEpochDay()) % pool.size.toULong()).toInt()
        val order = ArrayList<T>()
        for (i in pool.indices) {
            val r = pool[(start + i) % pool.size]
            if (order.none { it === r }) order.add(r)
        }
        val n = minOf(COUNT, order.size)
        val first = Math.floorMod(shift.toLong() * n, order.size.toLong()).toInt()
        return List(n) { order[(first + it) % order.size] }
    }

    fun weight(lastCooked: LocalDate?, monday: LocalDate): Int = when {
        lastCooked == null || !lastCooked.isBefore(monday) -> 3
        monday.toEpochDay() - lastCooked.toEpochDay() >= 28 -> 2
        else -> 1
    }

    // A drink or a dessert is not a dish of the week.
    private fun isSide(category: String): Boolean {
        val c = category.trim().lowercase()
        return listOf("boisson", "dessert", "cocktail", "smoothie", "goûter").any { c.contains(it) }
    }
}
