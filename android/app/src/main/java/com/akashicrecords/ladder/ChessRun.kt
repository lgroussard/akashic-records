package com.akashicrecords.ladder

import org.json.JSONObject
import kotlin.math.abs

/**
 * « Les échecs à otages » (docs/echecs/RULES.md): a series of five levels, ranks D to S, each hiding a picture; any level can be
 * played at any time. This is the series' saved state (LadderGame.State as JSON): the moves of the game under way, the coins,
 * the levels won, the pictures held hostage. The desktop's src/AkashicRecords.Domain/ChessRun.cs line for line: change both.
 */
class ChessRun private constructor(val seed: Long, val twist: Int) {
    /** A picture held by a level (its ImagePath). */
    data class Hostage(val level: Int, val path: String)

    /** A trap that worked: the level's house is open, its bait inside. */
    data class OpenDoor(val level: Int, val bait: String)

    /** Grows at each change: the further copy of two devices is the one kept. */
    var step = 0; private set
    var phase = MENU; private set

    /** The level played, or played last. */
    var level = 1; private set

    /** How many games were started; the odd ones are played with white. */
    var game = 0; private set
    var result = ""; private set
    var reason = ""; private set

    /** The coins of the finished games. */
    var bank = 0; private set

    /** The bonus and the hostages back, of the last game. */
    var bonus = 0; private set
    var freed = 0; private set

    /** The hostages taken during this game. */
    var stolen = 0; private set

    /** The S picture's chance: added by the misses so far, and by the wall of the base for the game under way. */
    var pity = 0; private set
    var charm = 0; private set

    /** The last game's mate won the S picture by luck. */
    var lucky = false; private set

    /** The doors open to a break-in, oldest first. */
    val doors = ArrayList<OpenDoor>()

    /** The break-in under way or just over, and the player's own pictures in the house (the loots of value 0, in order). */
    var house: Heist? = null; private set
    val baits = ArrayList<String>()
    val won = ArrayList<Int>()

    /** Levels won whose picture was not there yet: it is still to be made (a picture deleted since is not). */
    val waiting = ArrayList<Int>()
    val hostages = ArrayList<Hostage>()
    val moves = ArrayList<Int>()

    /** The pieces taken by the player, and by the computer, in order. */
    val caught = ArrayList<Int>()
    val lost = ArrayList<Int>()

    /** The position; its moves are played through this class only. */
    var board = ChessBoard(); private set

    val playing get() = phase == PLAY
    val playerIsWhite get() = game % 2 == 1
    val playerToMove get() = playing && board.whiteToMove == playerIsWhite
    val computerToMove get() = playing && board.whiteToMove != playerIsWhite
    fun hasWon(level: Int) = level in won

    /** What the pieces taken in this game bring. */
    val gameCoins get() = caught.sumOf { value(it) } * level
    val coins get() = bank + if (playing) gameCoins else 0

    /** What the computer draws its luck from, for the move to come. */
    val moveSeed get() = seed * 31 + game * 1_000_003L + moves.size

    /** The chance (out of 100) that a mate at this level wins the S picture; 0 once it is won. */
    fun sChance(level: Int, charm: Int) = if (hasWon(LEVELS)) 0 else minOf(100, CHANCES[level - 1] + if (level == LEVELS) 0 else pity + charm)

    fun start(level: Int, charm: Int = 0) {
        if (playing || phase == ROB || level !in 1..LEVELS) return
        this.level = level
        game++
        phase = PLAY
        result = ""; reason = ""
        bonus = 0; freed = 0; stolen = 0
        this.charm = charm
        lucky = false
        moves.clear(); caught.clear(); lost.clear()
        board = ChessBoard()
        step++
    }

    /** Back to the choice of a level, once the result is seen. */
    fun leave() {
        if (phase != OVER) return
        phase = MENU
        step++
    }

    /** The player's move; false when it is not one. */
    fun playerMove(move: Int): Boolean {
        if (!playerToMove || move !in board.legalMoves()) return false
        apply(move)
        step++
        return true
    }

    /** The computer's move. When it takes a piece, it may take a picture of the collection too: the one returned. */
    fun computerMove(move: Int, collection: List<CollectedPicture>, traps: Collection<String> = emptyList(), safe: Collection<String> = emptyList()): CollectedPicture? {
        if (!computerToMove || move !in board.legalMoves()) return null
        val luck = ChessBoard.Luck(moveSeed xor 0x5EED)
        val before = lost.size
        apply(move)
        step++
        if (lost.size == before || stolen >= MAX_TAKEN) return null
        val piece = lost.last()
        if (piece == ChessBoard.PAWN && luck.below(PAWN_ONE_IN) != 0) return null
        val rank = hostageRank(piece)
        // Never one of the base's safe, unless it is trapped.
        val there = collection.filter { c ->
            c.rank == rank && hostages.none { it.path == c.shot.ImagePath } && (c.shot.ImagePath !in safe || c.shot.ImagePath in traps)
        }.sortedBy { it.shot.ImagePath }
        if (there.isEmpty()) return null
        // A trapped picture is always the one it takes: its house opens.
        val bait = there.firstOrNull { it.shot.ImagePath in traps }
        val taken = bait ?: there[luck.below(there.size)]
        if (bait != null) doors.add(OpenDoor(level, bait.shot.ImagePath))
        // A move that mates ends the game: the picture is taken all the same.
        hostages.add(Hostage(level, taken.shot.ImagePath))
        stolen++
        return taken
    }

    fun giveUp() {
        if (!playing) return
        finish(LOSS, BY_GIVING_UP)
        step++
    }

    private fun apply(move: Int) {
        val taken = board.taken(move)
        if (taken > 0) (if (playerToMove) caught else lost).add(taken)
        board.make(move)
        moves.add(move)
        when (board.outcome()) {
            ChessBoard.End.NONE -> {}
            ChessBoard.End.MATE -> finish(if (computerToMove) WIN else LOSS, BY_MATE)
            ChessBoard.End.STALEMATE -> finish(DRAW, BY_STALEMATE)
            ChessBoard.End.REPETITION -> finish(DRAW, BY_REPETITION)
            ChessBoard.End.FIFTY_MOVES -> finish(DRAW, BY_FIFTY)
            ChessBoard.End.MATERIAL -> finish(DRAW, BY_MATERIAL)
        }
    }

    private fun finish(result: String, reason: String) {
        this.result = result
        this.reason = reason
        bonus = if (result == WIN) mateBonus(level) else 0
        bank += gameCoins + bonus
        phase = OVER
        if (result != WIN) return
        if (level < LEVELS && !hasWon(LEVELS)) {
            lucky = ChessBoard.Luck(moveSeed xor 0x57A2).below(100) < sChance(level, charm)
            pity = if (lucky) 0 else minOf(100, pity + CHANCES[level - 1])
            if (lucky) gain(LEVELS)
        }
        gain(level)
        val held = hostages.size
        hostages.removeAll { it.level <= level }
        freed = held - hostages.size
    }

    private fun gain(level: Int) {
        if (hasWon(level)) return
        won.add(level)
        waiting.add(level)
    }

    /** These pictures go back to the collection (found in another game, carried out of a house). Returns how many were here. */
    fun free(paths: Collection<String>): Int {
        val held = hostages.size
        hostages.removeAll { it.path in paths }
        val n = held - hostages.size
        if (n > 0) step++
        return n
    }

    /** A hostage of this series back against coins; false when it is not here. */
    fun ransom(path: String, coins: Int): Boolean {
        if (free(listOf(path)) == 0) return false
        bank -= coins
        return true
    }

    // ------------------------------------------------------------------ the break-in (Heist)

    /** Into the house of the oldest open door, with every picture held, whatever the series: the bait if it still is, two others
     *  at most; then the pictures of this series not won yet, up to one rank above the level, and the vault's. */
    fun enter(held: Collection<String>) {
        if ((phase != MENU && phase != OVER) || doors.isEmpty()) return
        val door = doors.removeAt(0)
        baits.clear()
        baits.addAll(held.distinct().sortedWith(compareBy({ if (it == door.bait) 0 else 1 }, { it })).take(MAX_BAITS))
        val loot = baits.map { 0 } + (1..LEVELS).filter { !hasWon(it) && (it <= door.level + 1 || it == LEVELS) }
        house = Heist(door.level, (seed * 13 + step) and 0x1FFFFFFFFFFFFFL, loot)
        freed = 0
        phase = ROB
        step++
    }

    fun robMove(move: Int): Boolean {
        if (phase != ROB || house?.move(move) != true) return false
        step++
        return true
    }

    /** Out with what was taken: the levels' pictures are won. Returns the player's own pictures carried out (to be freed in every
     *  series), or null when that is not possible now. */
    fun robLeave(): List<String>? {
        val h = house
        if (phase != ROB || h == null || !h.leave()) return null
        for (i in h.taken) if (h.loot[i] > 0) gain(h.loot[i])
        val mine = h.taken.filter { h.loot[it] == 0 }.map { baits[it] }
        free(mine)
        step++
        return mine
    }

    /** The break-in is over and its end seen. */
    fun robClose() {
        if (phase != ROB || house?.over != true) return
        house = null
        baits.clear()
        phase = MENU
        step++
    }

    /** In another series: the hostages of the levels up to this one go back, after a win. Returns how many. */
    fun free(level: Int): Int {
        val held = hostages.size
        hostages.removeAll { it.level <= level }
        val n = held - hostages.size
        if (n > 0) step++
        return n
    }

    /** The hostages of older series freed with this win, added to the count shown. */
    fun alsoFreed(n: Int) {
        if (n == 0) return
        freed += n
        step++
    }

    /** The pictures that are there now wait no more; true when that changed something. */
    fun notePictures(stagesMade: Collection<Int>): Boolean {
        if (!waiting.removeAll { stage(it) in stagesMade }) return false
        step++
        return true
    }

    /** The level whose picture is to be made next, or 0: the one played, those won without it, then (for the series being
     *  played) the next one to win and the one after. */
    fun nextPicture(stagesMade: Collection<Int>, current: Boolean = true): Int {
        fun missing(level: Int) = stage(level) !in stagesMade
        if (current && playing && !hasWon(level) && missing(level)) return level
        waiting.firstOrNull { missing(it) }?.let { return it }
        if (!current) return 0
        var ahead = 0
        for (i in 0 until LEVELS) {
            if (ahead >= 2) break
            val l = (level - 1 + i) % LEVELS + 1
            if (hasWon(l)) continue
            if (missing(l)) return l
            ahead++
        }
        return 0
    }

    /** Which tiles of the hidden picture are open: one per point of the pieces taken, side by side when possible. */
    fun open(): BooleanArray {
        val open = BooleanArray(TILES * TILES)
        if (hasWon(level)) { open.fill(true); return open }
        val luck = ChessBoard.Luck(seed * 17 + game)
        for (piece in caught) {
            var last = -1
            repeat(value(piece)) {
                val any = open.indices.filter { !open[it] }
                if (any.isEmpty()) return open
                val beside = if (last < 0) emptyList() else any.filter { abs(it % TILES - last % TILES) + abs(it / TILES - last / TILES) == 1 }
                val from = beside.ifEmpty { any }
                last = from[luck.below(from.size)]
                open[last] = true
            }
        }
        return open
    }

    fun toJson(): String {
        fun s(v: String) = "\"" + v.replace("\\", "\\\\").replace("\"", "\\\"") + "\""
        return MARK + ",\"v\":1,\"seed\":$seed,\"twist\":$twist,\"step\":$step,\"phase\":${s(phase)},\"level\":$level,\"game\":$game" +
            ",\"result\":${s(result)},\"reason\":${s(reason)},\"bank\":$bank,\"bonus\":$bonus,\"freed\":$freed,\"stolen\":$stolen" +
            ",\"moves\":" + s(moves.joinToString(" ") { ChessBoard.text(it) }) +
            ",\"levels\":[" + won.joinToString(",") + "],\"waiting\":[" + waiting.joinToString(",") +
            "],\"held\":[" + hostages.joinToString(",") { it.level.toString() } +
            "],\"pity\":$pity,\"charm\":$charm,\"lucky\":${if (lucky) 1 else 0},\"doors\":[" + doors.joinToString(",") { it.level.toString() } +
            "],\"doorBaits\":[" + doors.joinToString(",") { s(it.bait) } + "],\"house\":[" + (house?.let { "${it.level},${it.seed},${if (it.out) 1 else 0}" } ?: "") +
            "],\"loot\":[" + (house?.loot?.joinToString(",") ?: "") + "],\"steps\":" + s(house?.moves?.joinToString("") ?: "") + ",\"baits\":[" + baits.joinToString(",") { s(it) } +
            "],\"coins\":$coins,\"won\":[" + won.joinToString(",") { stage(it).toString() } + // what every game says (GameState)
            "],\"gone\":[" + hostages.joinToString(",") { s(it.path) } + "]}"
    }

    companion object {
        const val LEVELS = ChessEngine.LEVELS
        const val TILES = 7
        const val MAX_TAKEN = 3
        const val PAWN_ONE_IN = 4
        const val KIND = "chess"
        const val MARK = GameState.START + KIND + "\""

        /** Phases: a level is to be picked; a game is under way; it is over (its result is shown). */
        const val MENU = "menu"
        const val PLAY = "play"
        const val OVER = "over"
        const val ROB = "rob"
        private const val MAX_BAITS = 3

        /** What a mate gives as a chance (out of 100) to win the S picture, by level. Each miss adds as much to the next. */
        private val CHANCES = intArrayOf(5, 10, 20, 40, 100)

        /** The coins asked for a hostage's return. */
        fun ransomPrice(rank: String) = when (rank) { "D" -> 20; "C" -> 50; "B" -> 100; "A" -> 180; else -> 320 }
        const val WIN = "win"
        const val LOSS = "loss"
        const val DRAW = "draw"

        /** Why a game ended. */
        const val BY_MATE = "mate"
        const val BY_STALEMATE = "stalemate"
        const val BY_REPETITION = "repetition"
        const val BY_FIFTY = "fifty"
        const val BY_MATERIAL = "material"
        const val BY_GIVING_UP = "quit"

        fun new(seed: Long) = ChessRun(seed and 0x1FFFFFFFFFFFFFL, (seed.toULong() % LadderPrompts.TWISTS.size.toULong()).toInt())

        /** The floor (1..15) whose sentence and richness a level's picture takes: those of the conquest's boards. */
        fun stage(level: Int) = ConquestRun.stage(level)
        fun rank(level: Int) = ConquestRun.rank(level)

        /** What a piece (1..6) is worth. */
        fun value(piece: Int) = when (piece) { ChessBoard.PAWN -> 1; ChessBoard.KNIGHT, ChessBoard.BISHOP -> 3; ChessBoard.ROOK -> 5; ChessBoard.QUEEN -> 9; else -> 0 }
        fun mateBonus(level: Int) = when (level) { 1 -> 40; 2 -> 80; 3 -> 130; 4 -> 200; else -> 300 }

        /** The rank of the picture taken with a piece. */
        fun hostageRank(piece: Int) = when (piece) { ChessBoard.PAWN -> "D"; ChessBoard.KNIGHT, ChessBoard.BISHOP -> "C"; ChessBoard.ROOK -> "B"; else -> "A" }

        fun isAhead(a: ChessRun, b: ChessRun) = a.seed == b.seed && a.step > b.step

        fun fromJson(json: String?): ChessRun? {
            if (json == null || !json.startsWith(MARK)) return null
            return try {
                val r = JSONObject(json)
                val run = ChessRun(r.getLong("seed"), r.getInt("twist"))
                run.step = r.getInt("step"); run.phase = r.getString("phase"); run.level = r.getInt("level").coerceIn(1, LEVELS)
                run.game = r.getInt("game"); run.result = r.getString("result"); run.reason = r.getString("reason")
                run.bank = r.getInt("bank"); run.bonus = r.getInt("bonus"); run.freed = r.getInt("freed"); run.stolen = r.getInt("stolen")
                r.getJSONArray("levels").let { a -> for (i in 0 until a.length()) run.won.add(a.getInt(i)) }
                r.getJSONArray("waiting").let { a -> for (i in 0 until a.length()) run.waiting.add(a.getInt(i)) }
                val held = r.getJSONArray("held")
                r.getJSONArray("gone").let { a -> for (i in 0 until a.length()) run.hostages.add(Hostage(held.getInt(i), a.getString(i))) }
                // Older saves know nothing of what follows.
                if (r.has("pity")) {
                    run.pity = r.getInt("pity"); run.charm = r.getInt("charm"); run.lucky = r.getInt("lucky") != 0
                    val baits = r.getJSONArray("doorBaits")
                    r.getJSONArray("doors").let { a -> for (i in 0 until a.length()) run.doors.add(OpenDoor(a.getInt(i), baits.getString(i))) }
                    r.getJSONArray("baits").let { a -> for (i in 0 until a.length()) run.baits.add(a.getString(i)) }
                    val house = r.getJSONArray("house")
                    if (house.length() == 3) {
                        val loot = r.getJSONArray("loot")
                        val h = Heist(house.getInt(0), house.getLong(1), (0 until loot.length()).map { loot.getInt(it) })
                        for (c in r.getString("steps")) h.move(c - '0')
                        if (house.getInt(2) != 0) h.leave()
                        run.house = h
                    }
                }
                if (run.phase == ROB && run.house == null) run.phase = MENU
                for (name in r.getString("moves").split(' ')) {
                    if (name.isEmpty()) continue
                    val move = run.board.parse(name)
                    if (move == 0) return null
                    val taken = run.board.taken(move)
                    if (taken > 0) (if (run.board.whiteToMove == run.playerIsWhite) run.caught else run.lost).add(taken)
                    run.board.make(move)
                    run.moves.add(move)
                }
                run
            } catch (e: org.json.JSONException) {
                null
            }
        }
    }
}
