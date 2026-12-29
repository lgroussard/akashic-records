package com.akashicrecords.ladder

import org.json.JSONException
import org.json.JSONObject

/**
 * « La vente aux enchères » (docs/encheres/RULES.md): six veiled lots, one player against three collectors with a purse for
 * the whole sale; a game's saved state (LadderGame.State as JSON) and all its rules. The desktop's
 * src/AkashicRecords.Domain/Auction.cs line for line: change both; AuctionTest compares them. Between two choices the
 * player never holds the bid, so what is written is always really spent.
 */
class AuctionSale private constructor(val seed: Long, val twist: Int) {
    /** What just happened, for the screens (not saved): someone raised, jumped, gave up, or the hammer fell. */
    data class Happening(val who: Int, val what: Int, val price: Int)
    data class Result(val buyer: Int, val price: Int)

    /** What a collector has in mind for the lot shown: their limit, and whether they talk as if they wanted it. */
    data class Mind(val limit: Int, val saysKeen: Boolean)

    var lot = 1; private set

    /** SHOW: the lot is on its easel, nothing is bid; BIDDING: the player's turn; SOLD: the hammer fell; OVER. */
    var phase = SHOW; private set
    var moves = 0; private set
    val purses = START_PURSES.copyOf()
    val limits = IntArray(RIVALS)
    val stillIn = BooleanArray(RIVALS)
    var price = 0; private set
    var holder = NOBODY; private set

    /** The player took the last lot from under the colonel's nose. */
    var vexed = false; private set
    val results = ArrayList<Result>()

    /** A lot that is one of the player's lost pictures (HomeBase.Missing), and its ImagePath; 0 and "" without one. */
    var lentLot = 0; private set
    var lent = ""; private set
    val happened = ArrayList<Happening>()

    /** A special sale's lots, in order: pictures of finished conquests that were never won, each with its rank and its name
     *  there. Empty for an ordinary sale. Nothing is made by the AI for such a sale. */
    data class Find(val path: String, val rank: String, val title: String)
    val finds = ArrayList<Find>()
    /** A picture a collector took home from a special sale. */
    data class HeldPicture(val path: String, val rank: String, val title: String, val who: Int)

    val isSpecial get() = finds.isNotEmpty()

    /** When this special sale opened (Unix time, seconds; HomeBase.saleOpens). */
    var began = 0L; private set

    /** How many lots this sale has. */
    val count get() = if (isSpecial) finds.size else LOTS

    val isOver get() = phase == OVER
    val spent get() = results.filter { it.buyer == ME }.sumOf { it.price }

    // ------------------------------------------------------------------ what the seed decides

    // A number below n for a place of the sale (SplitMix64's mixing of the seed and the place).
    private fun draw(place: Int, n: Int): Int {
        var z = seed + (place + 1).toLong() * -0x61c8864680b583ebL
        z = (z xor (z ushr 30)) * -0x40a7b892e31b1a47L
        z = (z xor (z ushr 27)) * -0x6b2fb644ecceee15L
        z = z xor (z ushr 31)
        return ((z ushr 11) % n).toInt()
    }

    /** The floors (LadderShot.Stage) of the six lots: two D, then one of each rank; the S never in the first half. */
    val stages: List<Int> by lazy {
        if (isSpecial) return@lazy (1..count).map { LadderMath.STAGES + it } // places of its own: these pictures are other games'
        val others = mutableListOf(1, 2, 5, 8, 12)
        for (i in 4 downTo 1) {
            val j = draw(i, i + 1)
            val x = others[i]; others[i] = others[j]; others[j] = x
        }
        others.add(3 + draw(9, 3), 15)
        others
    }

    fun stage(lot: Int) = stages[lot - 1]
    fun rankIndex(lot: Int) = if (isSpecial) indexOf(finds[lot - 1].rank) else LadderPrompts.rankOf(stage(lot))
    fun rank(lot: Int): String = LadderPrompts.RANKS[rankIndex(lot)].letter

    /** The auctioneer's titles (theme × 6 + number): a theme for each collector's weakness and one for nobody's; each theme
     *  at least once in a sale. They say nothing of the rank. */
    val titles: List<Int> by lazy {
        val themes = mutableListOf(0, 1, 2, 3, draw(20, 4), draw(21, 4))
        for (i in 5 downTo 1) {
            val j = draw(22 + i, i + 1)
            val x = themes[i]; themes[i] = themes[j]; themes[j] = x
        }
        val used = IntArray(4)
        themes.map { t -> t * 6 + (draw(30 + t, 6) + used[t]++) % 6 }
    }

    fun theme(lot: Int) = titles[lot - 1] / 6
    /** The title of a lot: the one written after its picture (LadderPrompts.lotTitle), else the auctioneer's own. */
    /** The pictures of an ordinary sale the player did not get: with the collector who bought each, or with nobody (unsold, or
     *  left behind by going home): those wait for a special sale. Without the lost picture lent to the sale, which can be found
     *  elsewhere. [path] and [written] say a lot's picture ("" without one) and its written title. */
    fun left(path: (Int) -> String, written: (Int) -> String): List<HeldPicture> {
        if (isSpecial) return emptyList()
        return (1..(if (isOver) LOTS else results.size)).filter { it != lentLot && !hasWon(it) && path(it).isNotEmpty() }
            .map { HeldPicture(path(it), rank(it), title(it, written(it)), if (it <= results.size) results[it - 1].buyer else NOBODY) }
    }

    fun title(lot: Int, written: String = ""): String = written.ifEmpty { if (isSpecial) finds[lot - 1].title else "" }.ifEmpty { AuctionTexts.TITLES[titles[lot - 1]] }
    fun origin(lot: Int): String = AuctionTexts.ORIGINS[theme(lot)]

    /** What a collector thinks of the lot shown (before anything is bid). */
    fun mindOf(who: Int): Mind {
        val at = 100 * lot + 20 * who
        val rank = rankIndex(lot)
        // The eye: the miser's is good, the baroness's fair, the colonel has none.
        val roll = draw(at, 100)
        val guess = (if (who == COLONEL) draw(at + 1, 5) else if (roll < (if (who == MISER) 70 else 45)) rank else if (draw(at + 1, 2) == 0) rank - 1 else rank + 1).coerceIn(0, 4)
        var limit = WORTH[guess] * (85 + draw(at + 2, 41)) / 100
        val bluff = guess <= 1 && draw(at + 3, 100) < (if (who == MISER) 45 else 25)
        if (bluff) limit *= 2
        // They keep something for later, until the last lot; but a weakness, or a hurt pride, forgets everything.
        val share = if (lot >= count) 100 else if (lot > count / 2) 75 else 50
        limit = minOf(limit, purses[who] * share / 100)
        if (theme(lot) == who || (who == COLONEL && vexed)) limit = maxOf(limit, purses[who] * (55 + draw(at + 5, 41)) / 100)
        val keen = limit >= 90
        // The baroness says the contrary, the colonel wants everything, the miser is honest unless he bluffs or hides.
        val says = if (who == BARONESS) !keen else who == COLONEL || bluff || (keen && draw(at + 4, 100) >= 25)
        return Mind(limit, says)
    }

    /** The collector's words about the lot shown. */
    fun words(who: Int): String =
        if (who == COLONEL && vexed) AuctionTexts.VEXED_WORDS[draw(100 * lot + 17, AuctionTexts.VEXED_WORDS.size)]
        else AuctionTexts.WORDS[who * 2 + (if (mindOf(who).saysKeen) 1 else 0)][draw(100 * lot + 20 * who + 10, 4)]

    // ------------------------------------------------------------------ the bidding

    /** The price of a plain raise, and of a jump. */
    val nextPrice get() = if (holder == NOBODY) 10 else price + stepAt(price)
    val jumpPrice get() = if (holder == NOBODY) 40 else price + 3 * stepAt(price)

    /** Whether the player may raise with these coins. */
    fun canRaise(coins: Int, jump: Boolean) = phase == BIDDING && holder != ME && (if (jump) jumpPrice else nextPrice) <= coins

    /** Whether waiting makes sense: another collector than the holder is still there. */
    val othersIn get() = (0 until RIVALS).any { stillIn[it] && it != holder }

    /** The bidding opens; the collectors speak first. */
    fun open() {
        if (phase != SHOW) return
        begin()
        for (r in 0 until RIVALS) { limits[r] = mindOf(r).limit; stillIn[r] = true }
        price = 0
        holder = NOBODY
        phase = BIDDING
        round()
    }

    fun raise(coins: Int, jump: Boolean) {
        if (!canRaise(coins, jump)) return
        begin()
        val to = if (jump) jumpPrice else nextPrice
        // Her pride, his nerves.
        if (holder == BARONESS) limits[BARONESS] = minOf(purses[BARONESS], limits[BARONESS] + (if (jump) 40 else 15))
        if (jump) limits[MISER] = limits[MISER] * 85 / 100
        price = to
        holder = ME
        happened.add(Happening(ME, if (jump) JUMP else RAISE, to))
        round()
        if (holder == ME) close()
    }

    /** A round without the player, who stays; without any raise the lot is sold. */
    fun waitOut() {
        if (phase != BIDDING) return
        begin()
        if (!round()) close()
    }

    /** The player leaves the lot: the collectors settle it. */
    fun leave() {
        if (phase != BIDDING) return
        begin()
        while (round()) { /* until nobody raises */ }
        close()
    }

    private fun begin() {
        moves++
        happened.clear()
    }

    // Each collector once: raise or give up. True when someone raised.
    private fun round(): Boolean {
        var raised = false
        val first = (lot + price / 10) % RIVALS
        for (i in 0 until RIVALS) {
            val r = (first + i) % RIVALS
            if (!stillIn[r] || holder == r) continue
            if (nextPrice > limits[r]) {
                stillIn[r] = false
                happened.add(Happening(r, OUT, 0))
                continue
            }
            val jump = r == COLONEL && jumpPrice <= limits[r] // he charges
            price = if (jump) jumpPrice else nextPrice
            holder = r
            happened.add(Happening(r, if (jump) JUMP else RAISE, price))
            raised = true
        }
        return raised
    }

    private fun close() {
        if (holder == NOBODY) price = 0
        if (holder in 0 until RIVALS) purses[holder] -= price
        vexed = holder == ME
        results.add(Result(holder, price))
        happened.add(Happening(holder, HAMMER, price))
        phase = SOLD
    }

    fun goOn() {
        if (phase != SOLD) return
        begin()
        if (lot >= count) { phase = OVER; return }
        lot++
        price = 0
        holder = NOBODY
        phase = SHOW
    }

    /** The player goes home; never in the middle of a lot. In a special sale the collectors settle what is left between them, as
     *  they do when the player never came. */
    fun stop() {
        if (phase != SHOW && phase != SOLD) return
        while (isSpecial && phase != OVER) when (phase) {
            SHOW -> open()
            BIDDING -> leave()
            else -> goOn()
        }
        if (phase == OVER) return
        begin()
        phase = OVER
    }

    // ------------------------------------------------------------------ pictures, saving

    /** The lot whose picture is to be made next (the one shown, then every one after it), or 0. */
    fun nextPicture(stagesMade: Collection<Int>): Int {
        if (isOver || isSpecial) return 0
        for (l in lot..LOTS) if (l != lentLot && stage(l) !in stagesMade) return l
        return 0
    }

    fun hasWon(lot: Int) = lot <= results.size && results[lot - 1].buyer == ME

    /** Whether the hammer fell on the lot with this picture. */
    fun isPlayed(stage: Int) = stages.indexOf(stage) < results.size

    /** A copy to decide on: the one on screen changes only once the choice is written. */
    fun copy(): AuctionSale = fromJson(toJson())!!

    fun toJson(): String = MARK + ",\"v\":1,\"seed\":$seed,\"twist\":$twist,\"lot\":$lot,\"phase\":\"$phase\",\"moves\":$moves" +
        ",\"purses\":${list(purses.asList())},\"limits\":${list(limits.asList())},\"in\":${list(stillIn.map { if (it) 1 else 0 })},\"price\":$price" +
        ",\"holder\":$holder,\"vexed\":${if (vexed) 1 else 0},\"results\":[" + results.joinToString(",") { "[${it.buyer},${it.price}]" } +
        "]" + (if (lentLot == 0) "" else ",\"lentLot\":$lentLot,\"lent\":" + JSONObject.quote(lent)) +
        (if (isSpecial) ",\"began\":$began,\"finds\":[" + finds.joinToString(",") { "[${quote(it.path)},${quote(it.rank)},${quote(it.title)}]" } + "],\"found\":[" + won().joinToString(",") { quote(finds[it - 1].path) } + "]" else "") +
        ",\"coins\":${-spent},\"won\":" + (if (isSpecial) "[]" else list(won().map { stage(it) })) + "}" // what every game says (GameState)

    private fun won() = (1..results.size).filter { hasWon(it) }
    private fun quote(v: String): String = JSONObject.quote(v)
    private fun list(v: List<Int>) = v.joinToString(",", "[", "]")

    companion object {
        const val KIND = "auction"
        const val MARK = GameState.START + KIND + "\""
        const val LOTS = 6
        const val RIVALS = 3

        /** Who holds the bid or bought a lot: a collector (0..2), the player, or nobody. */
        const val BARONESS = 0
        const val COLONEL = 1
        const val MISER = 2
        const val ME = 3
        const val NOBODY = -1
        const val SHOW = "show"
        const val BIDDING = "bid"
        const val SOLD = "sold"
        const val OVER = "over"
        const val RAISE = 1
        const val JUMP = 2
        const val OUT = 3
        const val HAMMER = 4

        val START_PURSES = intArrayOf(340, 310, 280)

        /** What a picture is worth to the collectors, and what the shop gives the player for one, by rank D to S. */
        val WORTH = intArrayOf(30, 60, 110, 190, 320)
        val RESALE = intArrayOf(10, 25, 50, 90, 160)

        /** A new sale. One time in two, a lost picture (path, rank) is among the lots, in the place of the one of its rank. */
        fun new(seed: Long, lost: List<Pair<String, String>> = emptyList()): AuctionSale {
            val sale = AuctionSale(seed and 0x1FFFFFFFFFFFFFL, (seed.toULong() % LadderPrompts.TWISTS.size.toULong()).toInt())
            if (lost.isEmpty() || sale.draw(40, 2) != 0) return sale
            val (path, rank) = lost.sortedBy { it.first }[sale.draw(41, lost.size)]
            sale.lentLot = (1..LOTS).first { sale.rank(it) == rank }
            sale.lent = path
            return sale
        }

        const val MOST_FINDS = 3

        /** A special sale: three lots at most among the pictures waiting, the best one last. */
        fun special(seed: Long, waiting: List<Find>, now: Long = 0): AuctionSale {
            val sale = AuctionSale(seed and 0x1FFFFFFFFFFFFFL, 0)
            sale.began = now
            val all = waiting.sortedBy { it.path }.toMutableList()
            for (i in 0 until MOST_FINDS) if (all.isNotEmpty()) sale.finds.add(all.removeAt(sale.draw(50 + i, all.size)))
            var best = 0
            for (i in 1 until sale.finds.size) if (indexOf(sale.finds[i].rank) > indexOf(sale.finds[best].rank)) best = i
            if (sale.finds.isNotEmpty()) {
                val last = sale.finds.size - 1
                val x = sale.finds[best]; sale.finds[best] = sale.finds[last]; sale.finds[last] = x
            }
            return sale
        }

        /** What the collectors hold, from every game's state: bought in a special sale or in an ordinary one ([left], from
         *  [AuctionSale.left]), and not taken back since. */
        fun heldIn(states: List<String>, left: List<HeldPicture> = emptyList()): List<HeldPicture> {
            val back = states.flatMap { GameState.found(it) + GameState.gone(it) }.toHashSet()
            val held = java.util.TreeMap<String, HeldPicture>()
            for (one in left) if (one.who in 0 until RIVALS && one.path !in back) held[one.path] = one
            for (sale in states.mapNotNull { fromJson(it) }.filter { it.isSpecial }.sortedWith(compareBy({ it.began }, { it.seed })))
                sale.results.forEachIndexed { i, r ->
                    val find = sale.finds[i]
                    if (r.buyer in 0 until RIVALS && find.path !in back) held[find.path] = HeldPicture(find.path, find.rank, sale.title(i + 1), r.buyer)
                }
            return held.values.toList()
        }

        private fun indexOf(rank: String) = "DCBAS".indexOf(rank).coerceIn(0, 4)

        fun stepAt(price: Int) = if (price < 100) 10 else if (price < 200) 20 else 30

        /** The further copy of two devices is the one kept. */
        fun isAhead(a: AuctionSale, b: AuctionSale) = a.seed == b.seed && a.moves > b.moves

        fun fromJson(json: String?): AuctionSale? {
            if (json == null || !json.startsWith(MARK)) return null
            return try {
                val r = JSONObject(json)
                AuctionSale(r.getLong("seed"), r.getInt("twist")).apply {
                    lot = r.getInt("lot").coerceIn(1, LOTS)
                    phase = r.getString("phase").takeIf { it == BIDDING || it == SOLD || it == OVER } ?: SHOW
                    moves = r.getInt("moves")
                    for (i in 0 until RIVALS) {
                        purses[i] = r.getJSONArray("purses").getInt(i)
                        limits[i] = r.getJSONArray("limits").getInt(i)
                        stillIn[i] = r.getJSONArray("in").getInt(i) != 0
                    }
                    price = r.getInt("price")
                    holder = r.getInt("holder").coerceIn(NOBODY, ME)
                    vexed = r.getInt("vexed") != 0
                    lentLot = r.optInt("lentLot").coerceIn(0, LOTS)
                    lent = r.optString("lent")
                    began = r.optLong("began")
                    r.optJSONArray("finds")?.let { a ->
                        for (i in 0 until a.length()) finds.add(Find(a.getJSONArray(i).getString(0), a.getJSONArray(i).getString(1), a.getJSONArray(i).getString(2)))
                    }
                    lot = minOf(lot, count)
                    val all = r.getJSONArray("results")
                    for (i in 0 until all.length()) results.add(Result(all.getJSONArray(i).getInt(0).coerceIn(NOBODY, ME), all.getJSONArray(i).getInt(1)))
                }
            } catch (e: JSONException) {
                null
            }
        }
    }
}

/** A picture of the collection sold to the shop: one game of its own kind for each, never changed afterwards, so two devices
 *  selling at the same time lose nothing. The file stays; the picture is out of the collection (« gone »). */
object AuctionResale {
    const val KIND = "resale"

    fun price(rank: String): Int = AuctionSale.RESALE["DCBAS".indexOf(rank).coerceIn(0, 4)]

    fun toJson(imagePath: String, coins: Int): String = GameState.START + KIND + "\",\"coins\":$coins,\"won\":[],\"gone\":[" + JSONObject.quote(imagePath) + "]}"
}
