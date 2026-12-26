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

    fun start(level: Int) {
        if (playing || level !in 1..LEVELS) return
        this.level = level
        game++
        phase = PLAY
        result = ""; reason = ""
        bonus = 0; freed = 0; stolen = 0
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
    fun computerMove(move: Int, collection: List<CollectedPicture>): CollectedPicture? {
        if (!computerToMove || move !in board.legalMoves()) return null
        val luck = ChessBoard.Luck(moveSeed xor 0x5EED)
        val before = lost.size
        apply(move)
        step++
        if (lost.size == before || stolen >= MAX_TAKEN) return null
        val piece = lost.last()
        if (piece == ChessBoard.PAWN && luck.below(PAWN_ONE_IN) != 0) return null
        val rank = hostageRank(piece)
        val there = collection.filter { c -> c.rank == rank && hostages.none { it.path == c.shot.ImagePath } }.sortedBy { it.shot.ImagePath }
        if (there.isEmpty()) return null
        val taken = there[luck.below(there.size)]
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
        if (!hasWon(level)) { won.add(level); waiting.add(level) }
        val held = hostages.size
        hostages.removeAll { it.level <= level }
        freed = held - hostages.size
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
