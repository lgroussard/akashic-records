package com.akashicrecords.ladder

import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject

/**
 * The base (docs/base/RULES.md): a museum to run and defend. Pictures in the hall (wall) give bonuses; those on display are what thieves go for;
 * those in the safe cannot be taken; the rest is the reserve. One game of its own kind, LadderGame.State as JSON. Attacks count
 * finished games, never time. The desktop's src/AkashicRecords.Domain/HomeBase.cs and HomeBase.Museum.cs line for line: change both.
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

    // ------------------------------------------------------------------ the museum (the PC's HomeBase.Museum.cs)

    /** [count] pictures of [rank] (SEES: or better); [coins] for each one (BUYS) or for the whole. */
    data class Order(val kind: Int, val rank: String, val count: Int, val coins: Int)

    val rooms = ArrayList<ArrayList<String>>()

    /** How far each room was enlarged (0 to 5): a fifth more visitors each time, and as much rent again. */
    val levels = ArrayList<Int>()

    /** For how many finished games a picture was on display, less two for each one spent off it: visitors tire of it. */
    val seen = java.util.TreeMap<String, Int>()
    val staff = ArrayList<Int>()

    /** Finished games since the hunter's last find. */
    var hunt = 0; private set
    var reputation = 0; private set

    /** How many orders came, the finished games left for this one (0: none now), the pictures delivered for it. */
    var orders = 0; private set
    var orderLeft = 0; private set
    var delivered = 0; private set

    /** The pictures collectors bought: out of the collection for good. */
    val given = ArrayList<String>()

    /** What the floors already brought: their coins, their runs won to the top. −1: a base from before, counted from now on. */
    var climb = -1; private set
    var summits = 0; private set

    /** One more for each run won to the top, in this order: a place in the hall, two in the safe, 20 % more visitors, a weaker
     *  attack, a star. */
    var relics = 0; private set

    val hallPlaces get() = WALL_PLACES + (if (relics > 0) 1 else 0)
    val safeTotal get() = safePlaces + (if (relics > 1) 2 else 0)
    val stars get() = minOf(STARS_MAX, STARS_AT.count { reputation >= it } + (if (relics > 4) 1 else 0))

    /** The reputation of the next star, or 0. */
    val nextStar get() = STARS_AT.firstOrNull { reputation < it } ?: 0
    val roomPrice get() = if (rooms.size < ROOMS_MAX) ROOM_PRICES[rooms.size] else 0

    /** What each finished game costs: the staff and the rooms' rent. */
    val wagesTotal get() = staff.sumOf { WAGES[it] } + RENT * (rooms.size + levels.sum())
    fun levelPrice(room: Int) = if (room in 1..rooms.size && levels[room - 1] < LEVELS_MAX) LEVEL_PRICES[levels[room - 1]] else 0

    /** What is left of the visitors' interest in a picture (100 to 40 %). */
    fun freshness(path: String) = (100 - 8 * ((seen[path] ?: 0) - FRESH_GAMES)).coerceIn(40, 100)

    /** Where a picture is: a room's number, [IN_SAFE] or [RESERVE]. */
    fun placeOf(path: String): Int = when (path) {
        in wall -> HALL
        in safe -> IN_SAFE
        else -> rooms.indexOfFirst { path in it }.let { if (it >= 0) it + 1 else RESERVE }
    }

    fun isShown(path: String) = placeOf(path) >= HALL

    /** How much visitors like a room (0 the hall, whose pictures give their bonuses instead of a set). */
    fun roomAppeal(room: Int, collection: List<CollectedPicture>): Int {
        val there = pictures(room, collection)
        return there.sumOf { value(it.rank) * freshness(it.shot.ImagePath) } * (if (room == HALL) 10 else TENTHS[gathers(there)]) * (if (room == HALL) 5 else 5 + levels[room - 1]) / 5000
    }

    fun pictures(room: Int, collection: List<CollectedPicture>): List<CollectedPicture> {
        val there = if (room == HALL) wall else rooms[room - 1]
        return collection.filter { it.shot.ImagePath in there }
    }

    fun appeal(collection: List<CollectedPicture>) = (0..rooms.size).sumOf { roomAppeal(it, collection) }

    /** The coins visitors leave for one finished game. */
    fun visits(collection: List<CollectedPicture>) =
        appeal(collection) * (100 + stars * 5 + (if (GUIDE in staff) 30 else 0) + (if (relics > 2) 20 else 0)) / 100 + bonus(INCOME, collection)

    /** Hangs the best set for a room among its own pictures and the reserve: a series, one rank, one game or simply the best. */
    fun fill(room: Int, collection: List<CollectedPicture>): Boolean {
        if (room !in HALL..rooms.size) return false
        fun worth(p: CollectedPicture) = value(p.rank) * freshness(p.shot.ImagePath)
        val free = collection.filter { p -> placeOf(p.shot.ImagePath).let { it == RESERVE || it == room } }
            .sortedWith(compareByDescending<CollectedPicture> { worth(it) }.thenBy { it.shot.ImagePath })
        val places = if (room == HALL) hallPlaces else ROOM_PLACES
        val sets = arrayListOf(free.take(places))
        if (room != HALL) {
            for (game in free.groupBy { seriesOf(it) }.values) {
                sets.add(game.distinctBy { it.rank })
                sets.add(game.take(places))
            }
            for (rank in free.groupBy { it.rank }.values) sets.add(rank.take(places))
        }
        val best = sets.maxByOrNull { set -> set.sumOf { worth(it) } * (if (room == HALL) 10 else TENTHS[gathers(set)]) }!! // the first of the best
        if (best.isEmpty()) return false
        val there = if (room == HALL) wall else rooms[room - 1]
        there.clear()
        there.addAll(best.map { it.shot.ImagePath })
        step++
        return true
    }

    fun buyRoom(coins: Int): Boolean {
        if (!pay(roomPrice, coins)) return false
        rooms.add(ArrayList())
        levels.add(0)
        return true
    }

    fun enlarge(room: Int, coins: Int): Boolean {
        if (!pay(levelPrice(room), coins)) return false
        levels[room - 1]++
        return true
    }

    fun hire(who: Int, coins: Int): Boolean {
        if (who in staff || !pay(hirePrice(who), coins)) return false
        staff.add(who)
        staff.sort()
        if (who == HUNTER) hunt = 0
        return true
    }

    fun dismiss(who: Int): Boolean {
        if (!staff.remove(who as Any)) return false
        step++
        return true
    }

    /** The order waiting, or null. */
    val asked: Order?
        get() {
            if (orderLeft <= 0) return null
            val luck = ChessBoard.Luck(seed * 11 + orders * 9001L)
            var kind = luck.below(4)
            if (stars == 0) kind %= 2 // whole rooms once the museum is known
            val draw = luck.below(60)
            val rank = when (kind) { BUYS -> draw % 4; SEES -> draw % 5; else -> 0 }
            return when (kind) {
                BUYS -> Order(kind, "DCBAS"[rank].toString(), if (rank < 2) 3 else 2, AuctionSale.RESALE[rank] * 5 / 2)
                SEES -> Order(kind, "DCBAS"[rank].toString(), 3, 40 * (rank + 1))
                WANTS_RANK -> Order(kind, "", ROOM_PLACES, 200)
                else -> Order(kind, "", ROOM_PLACES, 350)
            }
        }

    /** What is on display answers the order (never for one that buys: [give]). */
    fun orderReady(collection: List<CollectedPicture>): Boolean {
        val o = asked ?: return false
        return when (o.kind) {
            SEES -> collection.count { isShown(it.shot.ImagePath) && rankIndex(it.rank) >= rankIndex(o.rank) } >= o.count
            WANTS_RANK -> (1..rooms.size).any { gathers(pictures(it, collection)) == SAME_RANK }
            WANTS_SERIES -> (1..rooms.size).any { gathers(pictures(it, collection)) == SERIES }
            else -> false
        }
    }

    private fun orderDone(o: Order) {
        reputation += if (o.kind == WANTS_RANK || o.kind == WANTS_SERIES) 20 else 10
        orderLeft = 0
        delivered = 0
    }

    fun takeReward(collection: List<CollectedPicture>): Boolean {
        if (!orderReady(collection)) return false
        val order = asked!!
        purse += order.coins
        orderDone(order)
        step++
        return true
    }

    fun refuse(): Boolean {
        if (orderLeft <= 0) return false
        orderLeft = 0
        delivered = 0
        step++
        return true
    }

    fun canGive(rank: String) = asked?.let { it.kind == BUYS && it.rank == rank } ?: false

    /** Sells a picture to the collector who asked: it is gone for good, its trap with it. */
    fun give(path: String, collection: List<CollectedPicture>): Boolean {
        val mine = collection.firstOrNull { it.shot.ImagePath == path } ?: return false
        if (path in given || !canGive(mine.rank)) return false
        val order = asked!!
        leave(path)
        safe.remove(path)
        traps.remove(path)
        given.add(path)
        purse += order.coins
        if (++delivered >= order.count) orderDone(order)
        step++
        return true
    }

    private fun leave(path: String) {
        wall.remove(path)
        for (room in rooms) room.remove(path)
    }

    // The visitors, the wages, the hunter and the collectors for one finished game; [have]: the coins there are.
    private fun day(have: Int, collection: List<CollectedPicture>): Pair<Int, Int> {
        val visits = visits(collection)
        if (staff.isNotEmpty() && have + visits < wagesTotal) {
            staff.clear()
            tell(LEFT, "", "")
        }
        val wages = minOf(wagesTotal, maxOf(0, have) + visits) // a rent that cannot be paid is let go
        purse += visits - wages
        for (p in collection.map { it.shot.ImagePath }) {
            val times = ((seen[p] ?: 0) + (if (isShown(p)) 1 else -2)).coerceIn(0, TIRED_MAX)
            if (times > 0) seen[p] = times else seen.remove(p)
        }
        reputation += minOf(5, appeal(collection) / 15)
        if (HUNTER in staff && stolen.isNotEmpty() && ++hunt >= HUNT_GAMES) {
            hunt = 0
            val found = stolen.removeAt(0)
            tell(BACK, found.rank, found.path)
        }
        if (orderLeft == 0) {
            orders++
            orderLeft = ORDER_GAMES
            delivered = 0
        } else if (--orderLeft == 0) {
            delivered = 0
            tell(EXPIRED, "", "")
        }
        return visits to wages
    }

    // What the expeditions brought since the last time.
    private fun expeditions(now: Tally) {
        if (climb < 0) {
            climb = now.climb
            summits = now.summits
            step++
            return
        }
        if (now.climb > climb) {
            purse += now.climb - climb
            quietly(CLIMBED, (now.climb - climb).toString())
            climb = now.climb
            step++
        }
        while (summits < now.summits) {
            if (relics < RELICS_MAX) tell(RELIC, "", (relics++).toString()) else purse += SUMMIT_COINS
            summits++
            step++
        }
    }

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

    /** Puts a picture in a room ([HALL], 1…), in the safe, or back in the reserve; false when there is no place. */
    fun put(path: String, place: Int, collection: List<CollectedPicture>): Boolean {
        // A picture that is no longer there leaves its place.
        fun gone(p: String) = collection.none { it.shot.ImagePath == p }
        wall.removeAll { gone(it) }
        safe.removeAll { gone(it) }
        for (room in rooms) room.removeAll { gone(it) }
        if (gone(path) || place > rooms.size) return false
        val to = when (place) { HALL -> wall; IN_SAFE -> safe; RESERVE -> null; else -> rooms[place - 1] }
        val places = when (place) { HALL -> hallPlaces; IN_SAFE -> safeTotal; else -> ROOM_PLACES }
        if (to != null && path !in to && to.size >= places) return false
        leave(path)
        safe.remove(path)
        to?.add(path)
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

    /** The next attack's force, 30 to 115: known once announced. */
    val force get() = 30 + minOf(attacks * 3, 50) + stars * 3 + ChessBoard.Luck(seed + attacks * 6007L).below(21)

    /** The chance (out of 100) that it gets through. */
    val risk get() = (force - walls * WALLS_FORCE - (if (guards) GUARDS_FORCE else 0) - (if (GUARD in staff) GUARD_FORCE else 0) - (if (relics > 3) RELIC_FORCE else 0)).coerceIn(5, 90)

    private fun tell(what: Int, rank: String, path: String) {
        events.add(Event(what, rank, path))
        if (events.size > EVENTS_KEPT) events.removeAt(0)
        unread = minOf(EVENTS_KEPT, unread + 1)
    }

    // Told without the tab's count of news.
    private fun quietly(what: Int, about: String) {
        events.add(Event(what, "", about))
        if (events.size > EVENTS_KEPT) events.removeAt(0)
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
            // What is on display first, seven times in ten.
            val shown = exposed.filter { isShown(it.shot.ImagePath) }
            val hidden = exposed.filter { !isShown(it.shot.ImagePath) }
            val from = if (hidden.isEmpty() || (shown.isNotEmpty() && luck.below(10) < 7)) shown else hidden
            val taken = from[luck.below(from.size)]
            exposed.remove(taken)
            n--
            if (FORGER in staff && isShown(taken.shot.ImagePath) && luck.below(2) == 0) {
                tell(COPIED, taken.rank, taken.shot.ImagePath)
                continue
            }
            leave(taken.shot.ImagePath)
            reputation = maxOf(0, reputation - value(taken.rank) * 2)
            stolen.add(Missing(taken.shot.ImagePath, taken.rank, true))
            tell(LOST, taken.rank, taken.shot.ImagePath)
        }
    }

    // ------------------------------------------------------------------ what the other games bring

    /** What the stored games amount to: finished ones, boards and floors won by rank, sales with a lost picture bought,
     *  the coins of the floors beaten and the runs won to the top. */
    class Tally(val finished: Int, val victories: IntArray, val sales: List<Pair<Long, String>>, val climb: Int = 0, val summits: Int = 0) {
        companion object {
            fun of(states: List<String>): Tally {
                var finished = 0
                val won = IntArray(5)
                val sales = ArrayList<Pair<Long, String>>()
                var climb = 0
                var summits = 0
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
                        for (reached in run.reached) {
                            for (f in 1..minOf(reached, RogueMath.FLOORS)) {
                                won[LadderPrompts.rankOf(f)]++
                                climb += floorCoins(f)
                            }
                            if (reached >= RogueMath.FLOORS) summits++
                        }
                    }
                }
                return Tally(finished, won, sales, climb, summits)
            }
        }
    }

    /** Counts what was played since the last time: each board or boss beaten brings back a lost picture of its rank or below
     *  (the best one; stolen ones first), each lost lot bought comes back, the floors bring their coins, and each finished game its
     *  visitors, wages and attacks. True when something changed; [freed]: the chess hostages to give back; [coins]: the purse now. */
    fun settle(now: Tally, hostages: List<Missing>, collection: List<CollectedPicture>, freed: MutableList<String>, coins: Int = 0): Boolean {
        val before = step
        val had = purse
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
        expeditions(now)
        if (now.finished > finished) {
            val games = now.finished - finished
            finished = now.finished
            step++
            var days = 0
            var visits = 0
            var wages = 0
            if (opened) for (g in 0 until games) {
                val here = collection.filter { c -> stolen.none { it.path == c.shot.ImagePath } }
                val (came, paid) = day(coins + purse - had, here)
                days++
                visits += came
                wages += paid
                val exposed = here.filter { it.shot.ImagePath !in safe }.sortedBy { it.shot.ImagePath }.toMutableList()
                if (exposed.size >= LEAST_EXPOSED && --toGo <= 0) attack(exposed) // fewer: nothing worth the trip
            }
            if (visits + wages > 0) quietly(VISITED, "$days/$visits/$wages")
        }
        return step != before
    }

    /** Two devices each made a base before they met: this one takes in what the other had, which is left empty. */
    fun absorb(other: HomeBase) {
        purse += other.purse
        safePlaces = maxOf(safePlaces, other.safePlaces)
        walls = maxOf(walls, other.walls)
        opened = opened || other.opened
        for (i in rooms.size until other.rooms.size) { rooms.add(ArrayList()); levels.add(other.levels[i]) }
        reputation = maxOf(reputation, other.reputation)
        relics = maxOf(relics, other.relics)
        for (g in other.given) if (g !in given) given.add(g)
        other.given.clear()
        for (t in other.traps) if (t !in traps) traps.add(t)
        for (m in other.stolen) if (stolen.none { it.path == m.path }) stolen.add(m)
        other.purse = 0
        other.traps.clear()
        other.stolen.clear()
        other.step++
        step++
    }

    val isEmpty get() = purse == 0 && traps.isEmpty() && stolen.isEmpty() && given.isEmpty()

    // ------------------------------------------------------------------ saving

    fun toJson(): String {
        fun s(v: String) = "\"" + v.replace("\\", "\\\\").replace("\"", "\\\"") + "\""
        fun l(v: List<Any>) = v.joinToString(",", "[", "]")
        return MARK + ",\"v\":1,\"seed\":$seed,\"step\":$step,\"opened\":${if (opened) 1 else 0},\"places\":$safePlaces,\"walls\":$walls,\"guards\":${if (guards) 1 else 0}" +
            ",\"togo\":$toGo,\"attacks\":$attacks,\"unread\":$unread,\"finished\":$finished,\"victories\":${l(victories.toList())},\"sales\":${l(sales)}" +
            ",\"safe\":${l(safe.map { s(it) })},\"wall\":${l(wall.map { s(it) })},\"traps\":${l(traps.map { s(it) })},\"ranks\":${l(stolen.map { s(it.rank) })}" +
            ",\"events\":${l(events.map { l(listOf(it.what, s(it.rank), s(it.path))) })}" +
            ",\"rooms\":${l(rooms.map { r -> l(r.map { s(it) }) })},\"levels\":${l(levels)},\"seen\":${l(seen.map { l(listOf(s(it.key), it.value)) })},\"staff\":${l(staff)}" +
            ",\"hunt\":$hunt,\"rep\":$reputation,\"orders\":$orders,\"left\":$orderLeft,\"delivered\":$delivered,\"given\":${l(given.map { s(it) })}" +
            ",\"climb\":$climb,\"summits\":$summits,\"relics\":$relics" +
            ",\"coins\":$purse,\"won\":[],\"gone\":${l(stolen.map { s(it.path) } + given.map { s(it) })}}" // what every game says (GameState)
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

        /** What happened: an attack that failed, a picture stolen, one back; visitors (path: "games/coins/wages"), the staff gone
         *  unpaid, an order too late, a relic (path: its number), coins of an expedition (path), a copy stolen instead. */
        const val HELD = 0
        const val LOST = 1
        const val BACK = 2
        const val VISITED = 3
        const val LEFT = 4
        const val EXPIRED = 5
        const val RELIC = 6
        const val CLIMBED = 7
        const val COPIED = 8

        const val ROOM_PLACES = 5
        const val ROOMS_MAX = 4
        const val STARS_MAX = 5
        const val ORDER_GAMES = 8
        const val HUNT_GAMES = 5
        const val RELICS_MAX = 5
        const val RENT = 10
        const val LEVELS_MAX = 5
        const val FRESH_GAMES = 5
        const val TIRED_MAX = 15
        const val RELIC_FORCE = 10
        const val GUARD_FORCE = 15
        const val SUMMIT_COINS = 500

        /** Where a picture is put: 0 the hall, 1… the rooms. */
        const val RESERVE = -1
        const val IN_SAFE = -2
        const val HALL = 0

        /** The staff: the guard (attacks), the guide (visitors), the hunter (stolen pictures), the forger (copies). */
        const val GUARD = 0
        const val GUIDE = 1
        const val HUNTER = 2
        const val FORGER = 3

        /** What a room gathers: nothing, three pictures or more of one game, five of one rank, a whole series from D to S. */
        const val MIXED = 0
        const val SAME_GAME = 1
        const val SAME_RANK = 2
        const val SERIES = 3

        /** What a collector asks: to buy pictures of a rank, to see three on display, a room of one rank, a whole series. */
        const val BUYS = 0
        const val SEES = 1
        const val WANTS_RANK = 2
        const val WANTS_SERIES = 3
        val WAGES = intArrayOf(10, 12, 8, 15)
        private val ROOM_PRICES = intArrayOf(150, 300, 500, 800)
        private val LEVEL_PRICES = intArrayOf(400, 1000, 2000, 4000, 8000)
        private val STARS_AT = intArrayOf(20, 60, 120, 200, 300)
        private val TENTHS = intArrayOf(10, 15, 20, 25)
        fun hirePrice(who: Int) = WAGES[who] * 3

        /** What the boss of a floor brings back. */
        fun floorCoins(floor: Int) = 10 + 5 * floor

        private fun seriesOf(p: CollectedPicture) = "${p.game.Id}/${p.shot.Round}"

        /** What the pictures of a room gather. */
        fun gathers(room: List<CollectedPicture>): Int {
            if (room.size < 3) return MIXED
            val one = room.map { seriesOf(it) }.distinct().size == 1
            val ranks = room.map { it.rank }.distinct().size
            if (room.size == ROOM_PLACES && one && ranks == ROOM_PLACES) return SERIES
            if (room.size == ROOM_PLACES && ranks == 1) return SAME_RANK
            return if (one) SAME_GAME else MIXED
        }

        private val SAFE_PRICES = intArrayOf(100, 150, 200, 250, 300)
        private val WALLS_PRICES = intArrayOf(60, 120, 200, 300, 420)
        private val UNITS = intArrayOf(1, 2, 4, 3)

        fun new(seed: Long, now: Tally) = HomeBase(seed and 0x1FFFFFFFFFFFFFL).apply {
            finished = now.finished
            now.victories.copyInto(victories)
            climb = now.climb
            summits = now.summits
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
                    if (r.has("rooms")) { // a base from before the museum has none of it
                        r.getJSONArray("rooms").let { a -> for (i in 0 until minOf(ROOMS_MAX, a.length())) rooms.add(ArrayList(texts(a.getJSONArray(i)))) }
                        r.getJSONArray("levels").let { a -> for (i in rooms.indices) levels.add(a.getInt(i).coerceIn(0, LEVELS_MAX)) }
                        r.getJSONArray("seen").let { a -> for (i in 0 until a.length()) a.getJSONArray(i).let { seen[it.getString(0)] = it.getInt(1) } }
                        r.getJSONArray("staff").let { a -> for (i in 0 until a.length()) if (a.getInt(i) in WAGES.indices) staff.add(a.getInt(i)) }
                        hunt = r.getInt("hunt"); reputation = r.getInt("rep"); orders = r.getInt("orders"); orderLeft = r.getInt("left"); delivered = r.getInt("delivered")
                        given.addAll(texts(r.getJSONArray("given")))
                        climb = r.getInt("climb"); summits = r.getInt("summits"); relics = r.getInt("relics").coerceIn(0, RELICS_MAX)
                    }
                }
            } catch (e: JSONException) {
                null
            }
        }
    }
}
