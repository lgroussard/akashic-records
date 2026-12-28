package com.akashicrecords.ladder

import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject

/**
 * The base (docs/base/RULES.md): a museum to run and defend. Pictures in the hall (wall) give bonuses; those on display are what thieves go for;
 * those in the safe cannot be taken; the rest is the reserve. One game of its own kind, LadderGame.State as JSON. Attacks count
 * finished games, never time. The desktop's src/AkashicRecords.Domain/HomeBase.cs, HomeBase.Museum.cs and HomeBase.People.cs line for line: change both.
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

    /** When the next attack comes, and when the next special sale opens and closes (Unix time, seconds; 0: not known yet). They
     *  come at their hour, the player there or not: settle catches up. */
    var nextAttack = 0L; private set
    var saleOpens = 0L; private set
    var saleCloses = 0L; private set

    /** The special sales there were. */
    var saleTurn = 0; private set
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

    /** How far each room was enlarged: a tenth more visitors each time, and a little rent. */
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
    val stars get() = starsFor(reputation) + (if (relics > 4) 1 else 0)

    /** The reputation of the next star. */
    val nextStar get() = starAt(starsFor(reputation) + 1)

    /** The next room, or 0 while the house must grow first. */
    val roomPrice get() = if (rooms.size >= roomsAllowed) 0 else if (rooms.size < ROOM_PRICES.size) ROOM_PRICES[rooms.size] else 60 * rooms.size * rooms.size + 200

    /** What each finished game costs: the staff and the rooms' rent. */
    val wagesTotal get() = staff.sumOf { WAGES[it] } + RENT * rooms.size + LEVEL_RENT * levels.sum()
    fun levelPrice(room: Int) = if (room in 1..rooms.size) LEVEL_BASE + 100 * levels[room - 1] * (levels[room - 1] + 3) else 0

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
    fun roomAppeal(room: Int, collection: List<CollectedPicture>): Int = appealOf(room, pictures(room, collection))

    private fun appealOf(room: Int, there: List<CollectedPicture>): Int =
        there.sumOf { value(it.rank) * freshness(it.shot.ImagePath) } * (if (room == HALL) 10 else TENTHS[gathers(there)]) * (if (room == HALL) 10 else 10 + levels[room - 1]) / 10000

    fun pictures(room: Int, collection: List<CollectedPicture>): List<CollectedPicture> {
        val there = if (room == HALL) wall else rooms[room - 1]
        return collection.filter { it.shot.ImagePath in there }
    }

    fun appeal(collection: List<CollectedPicture>): Int {
        val there = List(rooms.size + 1) { ArrayList<CollectedPicture>() }
        val at = HashMap<String, Int>()
        for (path in wall) at[path] = HALL
        rooms.forEachIndexed { r, room -> for (path in room) at[path] = r + 1 }
        for (p in collection) at[p.shot.ImagePath]?.let { there[it].add(p) }
        return there.withIndex().sumOf { (room, pictures) -> appealOf(room, pictures) }
    }

    /** The coins visitors leave for one finished game. */
    fun visits(collection: List<CollectedPicture>) =
        appeal(collection) * (100 + stars * 5 + (if (GUIDE in staff) 30 else 0) + (if (relics > 2) 20 else 0)) / 100 + bonus(INCOME, collection)

    /** Hangs the best set for a room among its own pictures and the reserve: a series, one rank, one game or simply the best. */
    fun fill(room: Int, collection: List<CollectedPicture>): Boolean {
        if (room !in HALL..rooms.size || !hang(room, collection, crates(collection))) return false
        step++
        return true
    }

    private fun hang(room: Int, collection: List<CollectedPicture>, crates: Set<String>): Boolean {
        fun worth(p: CollectedPicture) = value(p.rank) * freshness(p.shot.ImagePath)
        val taken = placed()
        taken.removeAll((if (room == HALL) wall else rooms[room - 1]).toSet())
        taken.addAll(crates)
        val free = collection.filter { it.shot.ImagePath !in taken }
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
        return true
    }

    fun buyRoom(coins: Int): Boolean {
        if (!pay(roomPrice, coins)) return false
        rooms.add(ArrayList())
        levels.add(0)
        themes.add("")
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
            fun fee(coins: Int) = coins * (10 + stars) / 10 // the better known, the better paid
            return when (kind) {
                BUYS -> Order(kind, "DCBAS"[rank].toString(), if (rank < 2) 3 else 2, fee(AuctionSale.RESALE[rank] * 5 / 2))
                SEES -> Order(kind, "DCBAS"[rank].toString(), 3, fee(40 * (rank + 1)))
                WANTS_RANK -> Order(kind, "", ROOM_PLACES, fee(200))
                else -> Order(kind, "", ROOM_PLACES, fee(350))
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
        val shown = placed().apply { removeAll(safe.toSet()) }
        for (p in collection.map { it.shot.ImagePath }) {
            val times = ((seen[p] ?: 0) + (if (p in shown) 1 else -2)).coerceIn(0, TIRED_MAX)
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

    // ------------------------------------------------------------------ the house and the characters (the PC's HomeBase.People.cs)

    /** How someone is in one room: what they say there (D to S), and whether the AI gave it their voice. */
    class Look(val room: Int, var lines: ArrayList<String>, var voiced: Boolean = false)

    /** A character out of their frames: they have a bedroom in the house and walk about the rooms they have a look for.
     *  [about]: what the player says of them, for the AI that writes their lines. */
    class Resident(val key: String, val name: String, var about: String) {
        val looks = ArrayList<Look>()
    }

    /** The theme of each room, "" for none. */
    val themes = ArrayList<String>()

    /** The house's level: a bedroom each, more places to buy in the safe, higher walls, three more rooms for the museum. */
    var house = 1; private set

    /** Places the reserve got the first time it was counted, for what was already there. −1: not counted yet. */
    var shelves = -1; private set
    val people = ArrayList<Resident>()

    val roomsAllowed get() = 1 + 3 * house
    val safeAllowed get() = 5 + 3 * house
    val wallsAllowed get() = 3 + 4 * house
    val bedrooms get() = house

    /** The house never goes past the museum: as many levels as it has rooms. */
    val housePrice get() = if (house < rooms.size) 300 * house * (house + 1) else 0

    /** What the reserve holds: more with each room and each enlarging. */
    val capacity get() = 40 + 10 * rooms.size + 2 * levels.sum() + maxOf(0, shelves)

    fun buyHouse(coins: Int): Boolean {
        if (!pay(housePrice, coins)) return false
        house++
        return true
    }

    /** The pictures waiting in crates, the newest ones when the reserve is full: they can be sold or put in the safe, not shown. */
    fun crates(collection: List<CollectedPicture>): Set<String> {
        if (shelves < 0) return emptySet()
        val placed = placed()
        return collection.filter { it.shot.ImagePath !in placed }.sortedWith(compareBy({ it.shot.CreatedAt }, { it.shot.ImagePath })).drop(capacity).map { it.shot.ImagePath }.toHashSet()
    }

    private fun placed(): HashSet<String> = HashSet(wall).apply { addAll(safe); for (room in rooms) addAll(room) }

    /** Hangs the best sets again in every room, the largest first; the hall is left as it is. */
    fun fillAll(collection: List<CollectedPicture>): Boolean {
        if (rooms.isEmpty()) return false
        val crates = crates(collection)
        for (room in rooms) room.clear()
        for (room in (1..rooms.size).sortedByDescending { levels[it - 1] }) hang(room, collection, crates)
        step++
        return true
    }

    /** What a room's theme costs: the first is free. */
    fun themeCost(room: Int) = if (themes[room - 1].isEmpty()) 0 else THEME_PRICE

    /** Why a room cannot take this theme: "" when it can, else "empty", "taken" (another room has one of its words) or "lived"
     *  (someone has a look there). */
    fun themeRefusal(room: Int, text: String): String {
        val theme = MuseumPeople.theme(text)
        if (theme.isEmpty()) return "empty"
        if (people.any { p -> p.looks.any { it.room == room } }) return "lived"
        return if (themes.withIndex().any { (i, t) -> i != room - 1 && MuseumPeople.shares(t, theme) }) "taken" else ""
    }

    fun setTheme(room: Int, text: String, coins: Int): Boolean {
        if (room !in 1..rooms.size || themeRefusal(room, text).isNotEmpty()) return false
        val theme = MuseumPeople.theme(text)
        val price = themeCost(room)
        if (theme == themes[room - 1] || (price > 0 && !pay(price, coins))) return false
        themes[room - 1] = theme
        step++
        return true
    }

    /** The room a title belongs to: the first whose theme shares a word with it, 0 for none. */
    fun roomOf(title: String) = themes.indexOfFirst { MuseumPeople.shares(title, it) } + 1

    /** Who is shown in which room, by rank ([shownIn]). */
    class Shown {
        private val pictures = HashMap<Pair<String, Int>, List<ArrayList<CollectedPicture>>>()
        fun of(key: String, room: Int): List<ArrayList<CollectedPicture>> = pictures.getOrPut(key to room) { List(5) { ArrayList() } }
    }

    /** The rooms' themes against every title, once: who is shown where, by rank (D to S). */
    fun shownIn(portraits: List<Portrait>): Shown {
        val words = themes.map { MuseumPeople.words(it) }
        val shown = Shown()
        for (p in portraits.sortedBy { it.picture.shot.ImagePath }) {
            val title = MuseumPeople.words(p.title)
            val room = words.indexOfFirst { t -> t.any { it in title } } + 1
            if (room == 0) continue
            for (key in p.who.keys) shown.of(key, room)[rankIndex(p.picture.rank)].add(p.picture)
        }
        return shown
    }

    /** The rooms where a picture of each rank shows them. */
    fun fullRooms(key: String, shown: Shown) = (1..rooms.size).filter { r -> themes[r - 1].isNotEmpty() && shown.of(key, r).all { it.isNotEmpty() } }

    val embodyPrice get() = 500 * people.size * people.size + 1500 * people.size + 3000

    private fun newLook(key: String, room: Int): Look {
        var luck = seed * 17 + room * 7919L
        for (c in key) luck = luck * 31 + c.code
        return Look(room, ArrayList(MuseumPeople.firstLines(themes[room - 1], luck)))
    }

    /** Someone steps out of their frames: a free bedroom, a picture of each rank in three themed rooms, and a great deal of coins. */
    fun embody(key: String, name: String, about: String, shown: Shown, coins: Int): Boolean {
        if (key.isEmpty() || people.size >= bedrooms || people.any { it.key == key }) return false
        val full = fullRooms(key, shown)
        if (full.size < LOOKS_NEEDED || !pay(embodyPrice, coins)) return false
        people.add(Resident(key, name, MuseumPeople.about(about)).apply { looks.addAll(full.take(LOOKS_NEEDED).map { newLook(key, it) }) })
        quietly(EMBODIED, name)
        return true
    }

    /** One more room for them to walk in. */
    fun addLook(index: Int, room: Int, shown: Shown, coins: Int): Boolean {
        val who = people.getOrNull(index) ?: return false
        if (who.looks.any { it.room == room } || room !in fullRooms(who.key, shown) || !pay(lookPrice(who), coins)) return false
        who.looks.add(newLook(who.key, room))
        return true
    }

    /** The room someone is in: another one, perhaps, after each finished game. */
    fun whereIs(index: Int): Int = people[index].looks.let { it[ChessBoard.Luck(seed * 19 + finished * 5003L + index * 101L).below(it.size)].room }

    fun inRoom(room: Int): List<Resident> = people.filterIndexed { i, _ -> whereIs(i) == room }

    /** Their shape for each rank in a room, drawn again after each finished game among their pictures; null where the last one was
     *  sold or stolen. */
    fun forms(who: Resident, room: Int, shown: Shown): List<CollectedPicture?> {
        val luck = ChessBoard.Luck(seed * 23 + finished * 6101L + room)
        return shown.of(who.key, room).map { l -> luck.below(maxOf(1, l.size)).let { l.getOrNull(it) } }
    }

    private fun lookIn(index: Int, room: Int): Look? = people.getOrNull(index)?.looks?.firstOrNull { it.room == room }

    /** A line rewritten by the player; false when it is empty or unchanged. */
    fun setLine(index: Int, room: Int, rank: Int, text: String): Boolean {
        val line = MuseumPeople.line(text)
        val look = lookIn(index, room) ?: return false
        if (rank !in 0..4 || line.isEmpty() || look.lines[rank] == line) return false
        look.lines[rank] = line
        step++
        return true
    }

    /** The AI's lines for a room, once: nothing when they were given meanwhile. A line the player changed is kept ([asked]: the lines sent). */
    fun voice(key: String, room: Int, asked: List<String>, lines: List<String>): Boolean {
        val look = lookIn(people.indexOfFirst { it.key == key }, room) ?: return false
        if (look.voiced || lines.size != 5 || asked.size != 5) return false
        for (i in 0 until 5) if (look.lines[i] == asked[i]) look.lines[i] = lines[i]
        look.voiced = true
        step++
        return true
    }

    /** What the player says of someone; their lines are then written again from the start (the player's own words too). */
    fun rewrite(index: Int, about: String): Boolean {
        val who = people.getOrNull(index) ?: return false
        who.about = MuseumPeople.about(about)
        for (look in who.looks) {
            look.lines = newLook(who.key, look.room).lines
            look.voiced = false
        }
        step++
        return true
    }

    /** The next look the AI has not given a voice to. */
    fun toVoice(): Pair<Resident, Look>? = people.firstNotNullOfOrNull { p -> p.looks.firstOrNull { !it.voiced }?.let { p to it } }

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
        if (place >= HALL && placeOf(path) == RESERVE && path in crates(collection)) return false // in a crate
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

    /** What the next one costs, or 0 while the house must grow first. */
    val safePrice get() = if (safePlaces < safeAllowed) 100 + 50 * (safePlaces - SAFE_START) else 0
    val wallsPrice get() = if (walls < wallsAllowed) 10 * (walls + 2) * (walls + 3) else 0
    val guardsPrice get() = 40 + 10 * rooms.size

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
        if (guards || !announced || !pay(guardsPrice, coins)) return false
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

    val announced get() = opened && nextAttack > 0

    /** The next attack's force: 30 to 50, and more with the size of the museum, never with time. */
    val force get() = 30 + fame + ChessBoard.Luck(seed + attacks * 6007L).below(21)

    /** What the size of the museum adds to the force of the attacks. */
    val fame get() = 5 * rooms.size + levels.sum() / 3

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

    // ------------------------------------------------------------------ what comes at its hour

    // From [least] to [most] hours, drawn from the moment it is counted from: both devices find the same.
    private fun hours(what: Int, from: Long, least: Int, most: Int): Long =
        (least * 60L + ChessBoard.Luck(seed * 11 + from + what * 7919L).below((most - least) * 60)) * 60

    private fun clock(now: Long, collection: List<CollectedPicture>) {
        if (!opened || now <= 0) return
        if (nextAttack == 0L) { nextAttack = now + hours(1, now, 10, 40); step++ }
        var n = 0
        while (nextAttack <= now) {
            step++
            val exposed = collection.filter { c -> c.shot.ImagePath !in safe && stolen.none { it.path == c.shot.ImagePath } }.sortedBy { it.shot.ImagePath }.toMutableList()
            if (n == MOST_AWAY || exposed.size < LEAST_EXPOSED) { // fewer: nothing worth the trip
                nextAttack = now + hours(1, now, 10, 40)
                return
            }
            nextAttack += hours(1, nextAttack, 10, 40)
            attack(exposed)
            n++
        }
    }

    private fun planSale(opens: Long) {
        saleOpens = opens
        saleCloses = opens + hours(3, opens, 6, 14)
        step++
    }

    private fun nextSale(): Long {
        val seed = ChessBoard.Luck(seed * 17 + saleOpens).next() and 0x1FFFFFFFFFFFFFL
        saleTurn++
        planSale(saleCloses + hours(2, saleCloses, 20, 60))
        return seed
    }

    fun saleIsOpen(now: Long) = saleOpens in 1..now && now < saleCloses

    /** Plans the special sales while pictures wait: the first at once, the others 20 to 60 hours apart, each open for 6 to 14
     *  hours. The opening hour and the seed of one that closed without the player, or null; to be asked again until then. */
    fun missedSale(now: Long, waiting: Int): Pair<Long, Long>? {
        if (waiting == 0) {
            if (saleOpens != 0L) { saleOpens = 0; saleCloses = 0; step++ }
            return null
        }
        if (saleOpens == 0L) planSale(if (saleTurn == 0) now else now + hours(2, now, 20, 60))
        if (now < saleCloses) return null
        tell(SALE_MISSED, "", minOf(waiting, AuctionSale.MOST_FINDS).toString())
        val opened = saleOpens
        return opened to nextSale()
    }

    data class SaleSlot(val opens: Long, val closes: Long, val lots: Int)

    /** The special sales to come with the pictures that wait now, five at most, gone to or missed: their hours do not move.
     *  Pictures found meanwhile, or lots nobody bought, only add others after them. */
    fun upcoming(waiting: Int): List<SaleSlot> {
        val list = ArrayList<SaleSlot>()
        var opens = saleOpens
        var closes = saleCloses
        var left = waiting
        while (opens > 0 && left > 0 && list.size < 5) {
            list.add(SaleSlot(opens, closes, minOf(left, AuctionSale.MOST_FINDS)))
            left -= AuctionSale.MOST_FINDS
            opens = closes + hours(2, closes, 20, 60)
            closes = opens + hours(3, opens, 6, 14)
        }
        return list
    }

    /** The player goes to the sale: its opening hour and its seed, or null when it is not open. */
    fun goToSale(now: Long): Pair<Long, Long>? = if (saleIsOpen(now)) saleOpens.let { it to nextSale() } else null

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
                        if (sale.isOver && !sale.isSpecial) finished++ // a special one goes on without the player too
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
     *  visitors and wages; the attacks come at their hour ([time], Unix time in seconds). True when something changed; [freed]: the
     *  chess hostages to give back; [coins]: the purse now. */
    fun settle(now: Tally, hostages: List<Missing>, collection: List<CollectedPicture>, freed: MutableList<String>, coins: Int = 0, time: Long = 0): Boolean {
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
        if (shelves < 0) {
            val placed = placed()
            shelves = maxOf(0, collection.count { it.shot.ImagePath !in placed } - capacity)
            step++
        }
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
            }
            if (visits + wages > 0) quietly(VISITED, "$days/$visits/$wages")
        }
        clock(time, collection)
        return step != before
    }

    /** Two devices each made a base before they met: this one takes in what the other had, which is left empty. */
    fun absorb(other: HomeBase) {
        purse += other.purse
        safePlaces = maxOf(safePlaces, other.safePlaces)
        walls = maxOf(walls, other.walls)
        opened = opened || other.opened
        nextAttack = maxOf(nextAttack, other.nextAttack)
        saleTurn = maxOf(saleTurn, other.saleTurn)
        for (i in rooms.size until other.rooms.size) { rooms.add(ArrayList()); levels.add(other.levels[i]); themes.add(other.themes[i]) }
        house = maxOf(house, other.house)
        shelves = maxOf(shelves, other.shelves)
        if (people.isEmpty() && themes == other.themes) { people.addAll(other.people); other.people.clear() }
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

    val isEmpty get() = purse == 0 && traps.isEmpty() && stolen.isEmpty() && given.isEmpty() && people.isEmpty()

    // ------------------------------------------------------------------ saving

    fun toJson(): String {
        fun s(v: String) = "\"" + v.replace("\\", "\\\\").replace("\"", "\\\"") + "\""
        fun l(v: List<Any>) = v.joinToString(",", "[", "]")
        return MARK + ",\"v\":1,\"seed\":$seed,\"step\":$step,\"opened\":${if (opened) 1 else 0},\"places\":$safePlaces,\"walls\":$walls,\"guards\":${if (guards) 1 else 0}" +
            ",\"togo\":3,\"attack\":$nextAttack,\"opens\":$saleOpens,\"closes\":$saleCloses,\"turn\":$saleTurn" + // togo: an app from when attacks were counted in games still reads it
            ",\"attacks\":$attacks,\"unread\":$unread,\"finished\":$finished,\"victories\":${l(victories.toList())},\"sales\":${l(sales)}" +
            ",\"safe\":${l(safe.map { s(it) })},\"wall\":${l(wall.map { s(it) })},\"traps\":${l(traps.map { s(it) })},\"ranks\":${l(stolen.map { s(it.rank) })}" +
            ",\"events\":${l(events.map { l(listOf(it.what, s(it.rank), s(it.path))) })}" +
            ",\"rooms\":${l(rooms.map { r -> l(r.map { s(it) }) })},\"levels\":${l(levels)},\"seen\":${l(seen.map { l(listOf(s(it.key), it.value)) })},\"staff\":${l(staff)}" +
            ",\"hunt\":$hunt,\"rep\":$reputation,\"orders\":$orders,\"left\":$orderLeft,\"delivered\":$delivered,\"given\":${l(given.map { s(it) })}" +
            ",\"climb\":$climb,\"summits\":$summits,\"relics\":$relics" +
            ",\"themes\":${l(themes.map { s(it) })},\"house\":$house,\"shelves\":$shelves" +
            ",\"people\":${l(people.map { p -> l(listOf(s(p.key), s(p.name), s(p.about), l(p.looks.map { k -> l(listOf(k.room, if (k.voiced) 1 else 0, l(k.lines.map { s(it) }))) }))) })}" +
            ",\"coins\":$purse,\"won\":[],\"gone\":${l(stolen.map { s(it.path) } + given.map { s(it) })}}" // what every game says (GameState)
    }

    companion object {
        const val KIND = "base"
        const val MARK = GameState.START + KIND + "\""
        /** The most attacks that come during one absence, however long. */
        const val MOST_AWAY = 3
        const val WALL_PLACES = 5
        const val SAFE_START = 3
        const val WALLS_FORCE = 10
        const val GUARDS_FORCE = 25
        const val LEAST_EXPOSED = 3
        private const val EVENTS_KEPT = 12

        /** What a picture on the wall brings: its kind is drawn from its file name, its size from its rank. */
        const val LUCK = 0
        const val SLOW = 1
        const val STRENGTH = 2
        const val INCOME = 3

        /** What happened: an attack that failed, a picture stolen, one back; visitors (path: "games/coins/wages"), the staff gone
         *  unpaid, an order too late, a relic (path: its number), coins of an expedition (path), a copy stolen instead, someone out of their frames (path: the name),
         *  a special sale that went by without the player (path: how many lots). */
        const val HELD = 0
        const val LOST = 1
        const val BACK = 2
        const val VISITED = 3
        const val LEFT = 4
        const val EXPIRED = 5
        const val RELIC = 6
        const val CLIMBED = 7
        const val COPIED = 8
        const val EMBODIED = 9
        const val SALE_MISSED = 10

        const val ROOM_PLACES = 5
        const val ORDER_GAMES = 8
        const val HUNT_GAMES = 5
        const val RELICS_MAX = 5
        const val RENT = 10
        const val LEVEL_RENT = 1
        const val LEVEL_BASE = 300
        const val LOOKS_NEEDED = 3
        const val THEME_PRICE = 250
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

        // 20, 60, 120, 200, 300, 420…: never the last one.
        private fun starAt(star: Int) = 10 * star * (star + 1)
        private fun starsFor(reputation: Int): Int {
            var stars = 0
            while (starAt(stars + 1) <= reputation) stars++
            return stars
        }

        fun lookPrice(who: Resident) = 500 * maxOf(2, who.looks.size - 1)

        /** How many hearts fill a shape: a little more for each rank. */
        fun hearts(rank: Int) = 6 + 2 * rank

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
                    step = r.getInt("step"); opened = r.getInt("opened") != 0; safePlaces = r.getInt("places").coerceAtLeast(SAFE_START)
                    walls = r.getInt("walls").coerceAtLeast(0); guards = r.getInt("guards") != 0
                    if (r.has("attack")) { nextAttack = r.getLong("attack"); saleOpens = r.getLong("opens"); saleCloses = r.getLong("closes"); saleTurn = r.getInt("turn") }
                    attacks = r.getInt("attacks"); unread = r.getInt("unread"); finished = r.getInt("finished"); purse = r.getInt("coins")
                    for (i in 0 until 5) victories[i] = r.getJSONArray("victories").getInt(i)
                    r.getJSONArray("sales").let { a -> for (i in 0 until a.length()) sales.add(a.getLong(i)) }
                    safe.addAll(texts(r.getJSONArray("safe")))
                    wall.addAll(texts(r.getJSONArray("wall")))
                    traps.addAll(texts(r.getJSONArray("traps")))
                    texts(r.getJSONArray("gone")).zip(texts(r.getJSONArray("ranks"))).forEach { (path, rank) -> stolen.add(Missing(path, rank, true)) }
                    r.getJSONArray("events").let { a -> for (i in 0 until a.length()) a.getJSONArray(i).let { e -> events.add(Event(e.getInt(0), e.getString(1), e.getString(2))) } }
                    if (r.has("rooms")) { // a base from before the museum has none of it
                        r.getJSONArray("rooms").let { a -> for (i in 0 until a.length()) rooms.add(ArrayList(texts(a.getJSONArray(i)))) }
                        r.getJSONArray("levels").let { a -> for (i in rooms.indices) levels.add(a.getInt(i).coerceAtLeast(0)) }
                        r.getJSONArray("seen").let { a -> for (i in 0 until a.length()) a.getJSONArray(i).let { seen[it.getString(0)] = it.getInt(1) } }
                        r.getJSONArray("staff").let { a -> for (i in 0 until a.length()) if (a.getInt(i) in WAGES.indices) staff.add(a.getInt(i)) }
                        hunt = r.getInt("hunt"); reputation = r.getInt("rep"); orders = r.getInt("orders"); orderLeft = r.getInt("left"); delivered = r.getInt("delivered")
                        given.addAll(texts(r.getJSONArray("given")))
                        climb = r.getInt("climb"); summits = r.getInt("summits"); relics = r.getInt("relics").coerceIn(0, RELICS_MAX)
                    }
                    if (r.has("house")) { // nor one from before the house of its people
                        house = r.getInt("house").coerceAtLeast(1)
                        shelves = r.getInt("shelves")
                        themes.addAll(texts(r.getJSONArray("themes")).take(rooms.size))
                        r.getJSONArray("people").let { a ->
                            for (i in 0 until a.length()) {
                                val p = a.getJSONArray(i)
                                val who = Resident(p.getString(0), p.getString(1), p.getString(2))
                                val looks = p.getJSONArray(3)
                                for (k in 0 until looks.length()) looks.getJSONArray(k).let { l ->
                                    val lines = texts(l.getJSONArray(2))
                                    if (l.getInt(0) in 1..rooms.size && lines.size == 5) who.looks.add(Look(l.getInt(0), ArrayList(lines), l.getInt(1) != 0))
                                }
                                if (who.looks.isNotEmpty()) people.add(who)
                            }
                        }
                    }
                    while (themes.size < rooms.size) themes.add("")
                }
            } catch (e: JSONException) {
                null
            }
        }
    }
}
