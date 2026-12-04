package com.akashicrecords.ladder

import org.json.JSONArray
import org.json.JSONObject

/**
 * A run's statistics, for balancing (as on the PC, RogueStats.cs, line for line): per floor (rows 1..15) a row of
 * [FIELDS] numbers: counters added by [RogueFight] and [RogueRun.farmKill], build columns set at the end of each fight
 * ([RogueRun.snap]). Finished runs are kept as [Summary] in [RogueRun.history] (the last [HISTORY_MAX]).
 */
object RogueStats {
    const val TIME = 0
    const val FARM_TIME = 1
    const val CLICK_DMG = 2
    const val CRIT_DMG = 3
    const val AUTO_DMG = 4
    const val ALLY_DMG = 5
    const val OTHER_DMG = 6
    const val TAKEN = 7
    const val BLOCKED = 8
    const val HEALED = 9
    const val GOLD = 10
    const val KILLS = 11
    const val FARM_KILLS = 12
    const val CLICKS = 13
    const val AUTO_CLICKS = 14
    const val CRITS = 15
    const val SKILLS = 16
    const val REVIVED = 17
    const val CLICK_LV = 18
    const val CRIT_LV = 19
    const val LIFE_LV = 20
    const val AUTO_LV = 21
    const val ALLY_DPS = 22
    const val MAX_LIFE = 23
    const val CLICK_VALUE = 24
    const val MENACE = 25
    const val PASSIVE_COUNT = 26
    const val LEGEND_COUNT = 27
    const val FIELDS = 28
    const val HISTORY_MAX = 20

    fun empty(): Array<DoubleArray> = Array(RogueMath.FLOORS + 1) { DoubleArray(FIELDS) }

    private fun n(d: Double) = if (d.isFinite()) LadderNumbers.roundTrip(d) else "0"

    /** Rows 1.. up to the last one holding anything, as a JSON array of arrays (as on the PC, Write). */
    fun write(rows: Array<DoubleArray>): String {
        var last = 0
        for (i in 1 until rows.size) if (rows[i].any { it != 0.0 }) last = i
        val parts = ArrayList<String>()
        for (i in 1..last) parts.add("[" + rows[i].joinToString(",") { n(it) } + "]")
        return "[" + parts.joinToString(",") + "]"
    }

    fun read(e: Any?): Array<DoubleArray> {
        val rows = empty()
        val a = e as? JSONArray ?: return rows
        var i = 1
        for (k in 0 until a.length()) {
            if (i > RogueMath.FLOORS) break
            val row = a.opt(k) as? JSONArray
            if (row != null) for (j in 0 until minOf(FIELDS, row.length())) rows[i][j] = (row.opt(j) as? Number)?.toDouble() ?: 0.0
            i++
        }
        return rows
    }

    /** A finished run: where it ended, its build, its statistics. */
    class Summary(
        val run: Int, val palier: Int, val floor: Int, val won: Boolean,
        val passives: IntArray, val legends: IntArray, val skills: IntArray, val owned: IntArray, val stats: Array<DoubleArray>,
    ) {
        fun toJson(): String {
            fun a(x: IntArray) = "[" + x.joinToString(",") + "]"
            return "{\"run\":" + run + ",\"palier\":" + palier + ",\"floor\":" + floor + ",\"won\":" + (if (won) "1" else "0") +
                ",\"passives\":" + a(passives) + ",\"legends\":" + a(legends) + ",\"skills\":" + a(skills) + ",\"owned\":" + a(owned) +
                ",\"stats\":" + write(stats) + "}"
        }

        companion object {
            fun read(e: Any?): Summary? {
                val o = e as? JSONObject ?: return null
                fun i(k: String): Int = (o.opt(k) as? Number)?.toDouble()?.toInt() ?: 0
                fun a(k: String): IntArray {
                    val arr = o.opt(k) as? JSONArray ?: return IntArray(0)
                    return IntArray(arr.length()) { (arr.opt(it) as? Number)?.toDouble()?.toInt() ?: 0 }
                }
                return Summary(i("run"), i("palier"), i("floor"), i("won") != 0, a("passives"), a("legends"), a("skills"), a("owned"),
                    if (o.has("stats")) RogueStats.read(o.opt("stats")) else empty())
            }
        }
    }
}
