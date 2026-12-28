package com.akashicrecords.ladder

import org.json.JSONException
import org.json.JSONObject

/**
 * A break-in at a collector's (docs/encheres/RULES.md): they hold pictures of a special sale the player did not get. The house and
 * its rules are the chess's ([Heist]); this is a game's saved state, its moves replayed when read. The PC's Raid.cs is the same.
 */
class Raid private constructor(val who: Int, val house: Heist, /** The picture of each loot. */ val paths: List<String>) {
    /** Its end was seen. */
    var closed = false; private set

    fun close() { if (house.over) closed = true }

    private val progress get() = house.turn * 2 + (if (house.out) 1 else 0) + (if (closed) 100000 else 0)

    fun toJson(): String = MARK + ",\"v\":1,\"who\":$who,\"house\":[${house.level},${house.seed},${if (house.out) 1 else 0}],\"loot\":[" + house.loot.joinToString(",") +
        "],\"steps\":\"" + house.moves.joinToString("") + "\",\"paths\":[" + paths.joinToString(",") { JSONObject.quote(it) } +
        "],\"closed\":${if (closed) 1 else 0},\"coins\":${-price(house.level)},\"won\":[],\"found\":[" +
        (if (house.out) house.taken.joinToString(",") { JSONObject.quote(paths[it]) } else "") + "]}" // what every game says (GameState)

    companion object {
        const val KIND = "raid"
        const val MARK = GameState.START + KIND + "\""

        /** The most pictures in one house: the best ones. */
        const val MOST = 4

        /** What there is to take at a collector's, the best first. */
        fun loot(held: List<AuctionSale.HeldPicture>, who: Int): List<AuctionSale.HeldPicture> =
            held.filter { it.who == who }.sortedWith(compareByDescending<AuctionSale.HeldPicture> { HomeBase.rankIndex(it.rank) }.thenBy { it.path }).take(MOST)

        /** The house is as hard as its best picture; the tools are paid at each try. */
        fun level(loot: List<AuctionSale.HeldPicture>) = HomeBase.rankIndex(loot[0].rank) + 1
        fun price(level: Int) = 30 * level

        /** Into a house, [loot] not empty. */
        fun new(seed: Long, loot: List<AuctionSale.HeldPicture>) =
            Raid(loot[0].who, Heist(level(loot), seed and 0x1FFFFFFFFFFFFFL, loot.map { HomeBase.rankIndex(it.rank) + 1 }), loot.map { it.path })

        /** The further copy of two devices is the one kept. */
        fun isAhead(a: Raid, b: Raid) = a.house.seed == b.house.seed && a.progress > b.progress

        fun fromJson(json: String?): Raid? {
            if (json == null || !json.startsWith(MARK)) return null
            return try {
                val r = JSONObject(json)
                val house = r.getJSONArray("house")
                val loot = r.getJSONArray("loot")
                val paths = r.getJSONArray("paths")
                val h = Heist(house.getInt(0), house.getLong(1), (0 until loot.length()).map { loot.getInt(it) })
                for (step in r.getString("steps")) h.move(step - '0')
                if (house.getInt(2) != 0) h.leave()
                if (paths.length() != loot.length()) null
                else Raid(r.getInt("who").coerceIn(0, AuctionSale.RIVALS - 1), h, (0 until paths.length()).map { paths.getString(it) }).apply { closed = r.getInt("closed") != 0 }
            } catch (e: JSONException) {
                null
            }
        }
    }
}

/** A picture bought back from a collector: one game of its own kind for each, never changed afterwards (as [AuctionResale]). */
object AuctionRansom {
    const val KIND = "ransom"

    /** Half as much again as the chess ask. */
    fun price(rank: String): Int = ChessRun.ransomPrice(rank) * 3 / 2

    fun toJson(imagePath: String, coins: Int): String = GameState.START + KIND + "\",\"coins\":${-coins},\"won\":[],\"found\":[" + JSONObject.quote(imagePath) + "]}"
}
