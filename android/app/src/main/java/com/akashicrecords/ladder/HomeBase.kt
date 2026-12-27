package com.akashicrecords.ladder

import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject

/**
 * The base (docs/base/RULES.md): where the collection is kept. Pictures on the wall give bonuses and are what thieves go for;
 * those in the safe cannot be taken; the rest is the reserve. One game of its own kind, LadderGame.State as JSON. Attacks count
 * finished games, never time. The desktop's src/AkashicRecords.Domain/HomeBase.cs line for line: change both.
 */
class HomeBase private constructor(val seed: Long) {
    data class Event(val what: Int, val rank: String, val path: String)

    /** A lost picture: stolen from the base, or held by the chess. */
    data class Missing(val path: String, val rank: String, val stolen: Boolean)

    var step = 0; private set

    /** Attacks begin once the base has been opened. */
    var opened = false; private set

    /** What the base spent and earned. */
    var purse = 0; private set
    var safePlaces = SAFE_START; private set
    var walls = 0; private set
    var guards = false; private set

    /** Finished games to go before the attack; 1: it is announced. */
    var toGo = EVERY; private set
    var attacks = 0; private set

    /** The events not read yet. */
    var unread = 0; private set

    /** What was already counted: finished games, victories by rank, sales whose lost lot was given back. */
    var finished = 0; private set
    val victories = IntArray(5)
    val sales = ArrayList<Long>()
    val safe = ArrayList<String>()
    val wall = ArrayList<String>()
    val traps = ArrayList<String>()
    val stolen = ArrayList<Missing>()
    val events = ArrayList<Event>()

    /** What the wall gives of one kind, counting only the pictures still in the collection. */
    fun bonus(kind: Int, collection: List<CollectedPicture>) =
        collection.filter { it.shot.ImagePath in wall && bonusKind(it.shot.ImagePath) == kind }.sumOf { bonusSize(it.shot.ImagePath, it.rank) }

    // ------------------------------------------------------------------ what the player does

    fun open() {
        if (opened && unread == 0) return
        opened = true
        unread = 0
        step++
    }

    /** Puts a picture on the wall, in the safe, or back in the reserve; false when there is no place. */
    fun put(path: String, onWall: Boolean, inSafe: Boolean, collection: List<CollectedPicture>): Boolean {
        // A picture that is no longer there leaves its place.
        fun gone(p: String) = collection.none { it.shot.ImagePath == p }
        wall.removeAll { gone(it) }
        safe.removeAll { gone(it) }
        if (gone(path) || (onWall && path !in wall && wall.size >= WALL_PLACES) || (inSafe && path !in safe && safe.size >= safePlaces)) return false
        wall.remove(path)
        safe.remove(path)
        if (onWall) wall.add(path) else if (inSafe) safe.add(path)
        step++
        return true
    }

    /** What the next one costs, or 0 when there is none. */
    val safePrice get() = if (safePlaces < SAFE_MAX) SAFE_PRICES[safePlaces - SAFE_START] else 0
    val wallsPrice get() = if (walls < WALLS_MAX) WALLS_PRICES[walls] else 0

    private fun pay(price: Int, coins: Int): Boolean {
        if (price <= 0 || price > coins) return false
        purse -= price
        step++
        return true
    }

    fun buySafe(coins: Int): Boolean {
        if (!pay(safePrice, coins)) return false
        safePlaces++
        return true
    }

    fun buyWalls(coins: Int): Boolean {
        if (!pay(wallsPrice, coins)) return false
        walls++
        return true
    }

    fun buyGuards(coins: Int): Boolean {
        if (guards || !announced || !pay(GUARDS_PRICE, coins)) return false
        guards = true
        return true
    }

    fun buyTrap(path: String, rank: String, coins: Int): Boolean {
        if (!canTrap(rank) || path in traps || !pay(trapPrice(rank), coins)) return false
        traps.add(path)
        return true
    }

    /** The chess took the bait: the trap is spent. */
    fun trapUsed(path: String): Boolean {
        if (!traps.remove(path)) return false
        step++
        return true
    }

    // ------------------------------------------------------------------ attacks

    val announced get() = opened && toGo == 1

    /** The next attack's force, 30 to 80: known once announced. */
    val force get() = 40 + minOf(attacks * 5, 30) - 10 + ChessBoard.Luck(seed + attacks * 6007L).below(21)

    /** The chance (out of 100) that it gets through. */
    val risk get() = (force - walls * WALLS_FORCE - (if (guards) GUARDS_FORCE else 0)).coerceIn(5, 90)

    private fun tell(what: Int, rank: String, path: String) {
        events.add(Event(what, rank, path))
        if (events.size > EVENTS_KEPT) events.removeAt(0)
        unread = minOf(EVENTS_KEPT, unread + 1)
    }

    private fun attack(exposed: MutableList<CollectedPicture>) {
        val risk = risk
        val luck = ChessBoard.Luck(seed * 5 + attacks * 7027L + 1)
        attacks++
        guards = false
        toGo = EVERY
        if (luck.below(100) >= risk) { tell(HELD, "", ""); return }
        var n = if (luck.below(3) == 0) 2 else 1
        while (n > 0 && exposed.isNotEmpty()) {
            // The wall first, seven times in ten.
            val shown = exposed.filter { it.shot.ImagePath in wall }
            val hidden = exposed.filter { it.shot.ImagePath !in wall }
            val from = if (hidden.isEmpty() || (shown.isNotEmpty() && luck.below(10) < 7)) shown else hidden
            val taken = from[luck.below(from.size)]
            exposed.remove(taken)
            wall.remove(taken.shot.ImagePath)
            stolen.add(Missing(taken.shot.ImagePath, taken.rank, true))
            tell(LOST, taken.rank, taken.shot.ImagePath)
            n--
        }
    }

    // ------------------------------------------------------------------ what the other games bring

    /** What the stored games amount to: finished ones, boards and floors won by rank, sales with a lost picture bought. */
    class Tally(val finished: Int, val victories: IntArray, val sales: List<Pair<Long, String>>) {
        companion object {
            fun of(states: List<String>): Tally {
                var finished = 0
                val won = IntArray(5)
                val sales = ArrayList<Pair<Long, String>>()
                for (state in states) when (GameState.kind(state)) {
                    ChessRun.KIND -> ChessRun.fromJson(state)?.let { finished += it.game - (if (it.playing) 1 else 0) }
                    ConquestRun.KIND -> ConquestRun.fromJson(state)?.let { run ->
                        if (run.isOver) finished++
                        for (win in run.wins) won[rankIndex(ConquestRun.rank(win.board))]++
                    }
                    AuctionSale.KIND -> AuctionSale.fromJson(state)?.let { sale ->
                        if (sale.isOver) finished++
                        if (sale.lentLot > 0 && sale.hasWon(sale.lentLot)) sales.add(sale.seed to sale.lent)
                    }
                    "" -> RogueRun.fromJson(state)?.let { run ->
                        finished += run.runIndex + (if (run.over) 1 else 0)
                        for (reached in run.reached) for (f in 1..minOf(reached, RogueMath.FLOORS)) won[LadderPrompts.rankOf(f)]++
                    }
                }
                return Tally(finished, won, sales)
            }
        }
    }

    /** Counts what was played since the last time: each board or boss beaten brings back a lost picture of its rank or below
     *  (the best one; stolen ones first), each lost lot bought comes back, and finished games bring the income and the attacks.
     *  True when something changed; [freed]: the chess hostages to give back. */
    fun settle(now: Tally, hostages: List<Missing>, collection: List<CollectedPicture>, freed: MutableList<String>): Boolean {
        val before = step
        val held = hostages.toMutableList()
        fun found(one: Missing) {
            if (one.stolen) stolen.removeAll { it.path == one.path }
            else { held.removeAll { it.path == one.path }; freed.add(one.path) }
            tell(BACK, one.rank, one.path)
        }
        for ((sale, path) in now.sales) {
            if (sale in sales) continue
            sales.add(sale)
            step++
            (stolen + held).firstOrNull { it.path == path }?.let { found(it) }
        }
        for (rank in 4 downTo 0) {
            for (n in 0 until now.victories[rank] - victories[rank])
                (stolen + held).filter { rankIndex(it.rank) <= rank }
                    .sortedWith(compareByDescending<Missing> { rankIndex(it.rank) }.thenBy { if (it.stolen) 0 else 1 }.thenBy { it.path }).firstOrNull()?.let { found(it) }
            if (now.victories[rank] <= victories[rank]) continue // fewer: the other device's games are not here yet
            victories[rank] = now.victories[rank]
            step++
        }
        if (now.finished > finished) {
            val games = now.finished - finished
            finished = now.finished
            step++
            purse += games * bonus(INCOME, collection)
            if (opened) for (g in 0 until games) {
                val exposed = collection.filter { c -> c.shot.ImagePath !in safe && stolen.none { it.path == c.shot.ImagePath } }.sortedBy { it.shot.ImagePath }.toMutableList()
                if (exposed.size < LEAST_EXPOSED) break // nothing worth the trip
                if (--toGo <= 0) attack(exposed)
            }
        }
        return step != before
    }

    /** Two devices each made a base before they met: this one takes in what the other had, which is left empty. */
    fun absorb(other: HomeBase) {
        purse += other.purse
        safePlaces = maxOf(safePlaces, other.safePlaces)
        walls = maxOf(walls, other.walls)
        opened = opened || other.opened
        for (t in other.traps) if (t !in traps) traps.add(t)
        for (m in other.stolen) if (stolen.none { it.path == m.path }) stolen.add(m)
        other.purse = 0
        other.traps.clear()
        other.stolen.clear()
        other.step++
        step++
    }

    val isEmpty get() = purse == 0 && traps.isEmpty() && stolen.isEmpty()

    // ------------------------------------------------------------------ saving

    fun toJson(): String {
        fun s(v: String) = "\"" + v.replace("\\", "\\\\").replace("\"", "\\\"") + "\""
        fun l(v: List<Any>) = v.joinToString(",", "[", "]")
        return MARK + ",\"v\":1,\"seed\":$seed,\"step\":$step,\"opened\":${if (opened) 1 else 0},\"places\":$safePlaces,\"walls\":$walls,\"guards\":${if (guards) 1 else 0}" +
            ",\"togo\":$toGo,\"attacks\":$attacks,\"unread\":$unread,\"finished\":$finished,\"victories\":${l(victories.toList())},\"sales\":${l(sales)}" +
            ",\"safe\":${l(safe.map { s(it) })},\"wall\":${l(wall.map { s(it) })},\"traps\":${l(traps.map { s(it) })},\"ranks\":${l(stolen.map { s(it.rank) })}" +
            ",\"events\":${l(events.map { l(listOf(it.what, s(it.rank), s(it.path))) })}" +
            ",\"coins\":$purse,\"won\":[],\"gone\":${l(stolen.map { s(it.path) })}}" // what every game says (GameState)
    }

    companion object {
        const val KIND = "base"
        const val MARK = GameState.START + KIND + "\""
        const val EVERY = 3
        const val WALL_PLACES = 5
        const val SAFE_START = 3
        const val SAFE_MAX = 8
        const val WALLS_MAX = 5
        const val WALLS_FORCE = 10
        const val GUARDS_FORCE = 25
        const val GUARDS_PRICE = 40
        const val LEAST_EXPOSED = 3
        private const val EVENTS_KEPT = 12

        /** What a picture on the wall brings: its kind is drawn from its file name, its size from its rank. */
        const val LUCK = 0
        const val SLOW = 1
        const val STRENGTH = 2
        const val INCOME = 3

        /** What happened: an attack that failed, a picture stolen, one back. */
        const val HELD = 0
        const val LOST = 1
        const val BACK = 2
        private val SAFE_PRICES = intArrayOf(100, 150, 200, 250, 300)
        private val WALLS_PRICES = intArrayOf(60, 120, 200, 300, 420)
        private val UNITS = intArrayOf(1, 2, 4, 3)

        fun new(seed: Long, now: Tally) = HomeBase(seed and 0x1FFFFFFFFFFFFFL).apply {
            finished = now.finished
            now.victories.copyInto(victories)
            sales.addAll(now.sales.map { it.first })
        }

        fun rankIndex(rank: String) = "DCBAS".indexOf(rank).coerceIn(0, 4)
        private fun value(rank: String) = if (rankIndex(rank) == 4) 6 else rankIndex(rank) + 1
        fun trapPrice(rank: String) = when (rank) { "D" -> 150; "C" -> 250; "B" -> 400; else -> 600 }
        fun canTrap(rank: String) = rank != "S" // the chess never take an S

        fun bonusKind(path: String): Int {
            var h = 2166136261u
            for (c in path) h = (h xor c.code.toUInt()) * 16777619u
            return ((h shr 8) % 4u).toInt()
        }

        fun bonusSize(path: String, rank: String) = value(rank) * UNITS[bonusKind(path)]

        fun fromJson(json: String?): HomeBase? {
            if (json == null || !json.startsWith(MARK)) return null
            fun texts(a: JSONArray) = (0 until a.length()).map { a.getString(it) }
            return try {
                val r = JSONObject(json)
                HomeBase(r.getLong("seed")).apply {
                    step = r.getInt("step"); opened = r.getInt("opened") != 0; safePlaces = r.getInt("places").coerceIn(SAFE_START, SAFE_MAX)
                    walls = r.getInt("walls").coerceIn(0, WALLS_MAX); guards = r.getInt("guards") != 0; toGo = r.getInt("togo").coerceIn(1, EVERY)
                    attacks = r.getInt("attacks"); unread = r.getInt("unread"); finished = r.getInt("finished"); purse = r.getInt("coins")
                    for (i in 0 until 5) victories[i] = r.getJSONArray("victories").getInt(i)
                    r.getJSONArray("sales").let { a -> for (i in 0 until a.length()) sales.add(a.getLong(i)) }
                    safe.addAll(texts(r.getJSONArray("safe")))
                    wall.addAll(texts(r.getJSONArray("wall")))
                    traps.addAll(texts(r.getJSONArray("traps")))
                    texts(r.getJSONArray("gone")).zip(texts(r.getJSONArray("ranks"))).forEach { (path, rank) -> stolen.add(Missing(path, rank, true)) }
                    r.getJSONArray("events").let { a -> for (i in 0 until a.length()) a.getJSONArray(i).let { e -> events.add(Event(e.getInt(0), e.getString(1), e.getString(2))) } }
                }
            } catch (e: JSONException) {
                null
            }
        }
    }
}
