package com.akashicrecords.collections

import com.akashicrecords.data.WatchlistItem
import java.time.LocalDate

/**
 * « Ce soir »: the film picked for an evening from the « À voir » list. The SAME rule is written on the PC
 * (src/AkashicRecords.Domain/TonightPick.cs) so the phone and the PC show the same film on the same evening.
 * Only synced values are used (AddedAt as stored — the WatchlistItem match key —, Title, Priority), never local
 * row ids. Keep both files identical in behaviour; both tests hold the same fixture with the same answers.
 *
 *   1. items sorted by AddedAt text (ordinal), then Title (ordinal);
 *   2. pool = each item repeated max(1, Priority) times (Need ×3, Want ×2, Should ×1);
 *   3. start = mix(local date as days since 1970-01-01) mod pool size (splitmix64);
 *   4. order = the pool read from start, wrapping, each item kept once; the pick is order[shift mod count].
 * shift 0 is the shared pick; « Autre chose » / ↻ adds to shift on this device only (not synced): FilmPickShift below.
 */
object TonightPick {
    fun pick(items: List<WatchlistItem>, day: LocalDate = LocalDate.now(), shift: Int = 0): WatchlistItem? =
        pick(items, { it.AddedAt }, { it.Title }, { it.Priority }, day.toEpochDay(), shift)

    fun <T> pick(items: List<T>, addedAt: (T) -> String, title: (T) -> String, priority: (T) -> Int, epochDay: Long, shift: Int = 0): T? {
        // String.compareTo is ordinal on UTF-16 units, like StringComparer.Ordinal.
        val sorted = items.sortedWith(compareBy<T>({ addedAt(it) }, { title(it) }))
        if (sorted.isEmpty()) return null
        val pool = sorted.flatMap { item -> List(maxOf(1, priority(item))) { item } }
        val start = (mix(epochDay) % pool.size.toULong()).toInt()
        val order = ArrayList<T>()
        for (i in pool.indices) {
            val item = pool[(start + i) % pool.size]
            if (order.none { it === item }) order.add(item)
        }
        return order[Math.floorMod(shift, order.size)]
    }

    /** splitmix64 of the day number: spreads consecutive days over the whole pool. */
    fun mix(epochDay: Long): ULong {
        var z = epochDay.toULong() + 0x9E3779B97F4A7C15uL
        z = (z xor (z shr 30)) * 0xBF58476D1CE4E5B9uL
        z = (z xor (z shr 27)) * 0x94D049BB133111EBuL
        return z xor (z shr 31)
    }
}

/**
 * 5. ONE shift per phone and day for the film picks, used by both « Autre chose » (Collections) and the widget's ↻:
 *    it counts only on the day it was stored (TonightPick.cs ShiftFor; tests/collections-rules.tsv).
 * 6. Shown Film first, then Animation, in the widget and in the app ([kinds]).
 */
object FilmPickShift {
    private const val SHIFT = "FilmPickShift"
    private const val DAY = "FilmPickShiftDay"

    fun shiftFor(storedDay: String?, storedShift: Int, today: String): Int = if (storedDay == today) storedShift else 0

    /** 0 = film, 1 = animated film (the WatchlistItem categories), in the order they are shown. */
    fun kinds(hasFilm: Boolean, hasAnimation: Boolean): List<Int> = listOfNotNull(0.takeIf { hasFilm }, 1.takeIf { hasAnimation })

    private fun prefs(context: android.content.Context) =
        context.applicationContext.getSharedPreferences("akashic_config", android.content.Context.MODE_PRIVATE)

    fun get(context: android.content.Context): Int {
        val p = prefs(context)
        return shiftFor(p.getString(DAY, null), p.getInt(SHIFT, 0), LocalDate.now().toString())
    }

    /** « Autre chose » / ↻: the next picks for today on this phone. Returns the new shift. */
    fun next(context: android.content.Context): Int {
        val shift = get(context) + 1
        prefs(context).edit().putInt(SHIFT, shift).putString(DAY, LocalDate.now().toString()).apply()
        return shift
    }
}
