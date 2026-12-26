package com.akashicrecords.ladder

import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.sqrt

/**
 * « La conquête » (docs/conquete/RULES.md): a game's saved state (LadderGame.State as JSON) and one board being played.
 * The desktop's src/AkashicRecords.Domain/Conquest.cs line for line: change both; ConquestTest compares them.
 */
class ConquestRun private constructor(val seed: Long, val twist: Int) {
    data class Win(val board: Int, val percent: Int, val biggest: Int, val lives: Int) {
        val surfaceCoins get() = percent
        val biggestCoins get() = biggest * 3
        val livesCoins get() = lives * 10
        val coins get() = surfaceCoins + biggestCoins + livesCoins
    }

    var board = 1; private set
    var lives = MAX_LIVES; private set

    /** PLAY: the board is to be won; WON: its picture is shown, go on or stop; OVER: stopped, lost or finished. */
    var phase = PLAY; private set
    val wins = ArrayList<Win>()

    val isOver get() = phase == OVER
    val coins get() = wins.sumOf { it.coins }
    val complete get() = wins.size >= BOARDS

    fun hasWon(board: Int) = wins.any { it.board == board }

    /** The board whose picture is to be made next (the one played, then the one after it), or 0. */
    fun nextPicture(stagesMade: Collection<Int>): Int {
        if (isOver) return 0
        for (b in board..minOf(BOARDS, board + 1)) if (stage(b) !in stagesMade) return b
        return 0
    }

    fun loseLife() {
        if (phase != PLAY) return
        lives = maxOf(0, lives - 1)
        if (lives == 0) phase = OVER
    }

    fun winBoard(percent: Int, biggest: Int) {
        if (phase != PLAY || hasWon(board)) return
        wins.add(Win(board, percent.coerceIn(0, 100), biggest.coerceIn(0, 100), lives))
        phase = if (board >= BOARDS) OVER else WON
    }

    /** The next board; a life comes back (three at most). */
    fun goOn() {
        if (phase != WON) return
        board++
        lives = minOf(MAX_LIVES, lives + 1)
        phase = PLAY
    }

    fun stop() { phase = OVER }

    private val progress get() = (board * 3 + (if (phase == PLAY) 0 else if (phase == WON) 1 else 2)) * 10 + (if (phase == PLAY) MAX_LIVES - lives else 0)

    fun toJson(): String = MARK + ",\"v\":1,\"seed\":$seed,\"twist\":$twist,\"board\":$board,\"lives\":$lives,\"phase\":\"$phase\",\"wins\":[" +
        wins.joinToString(",") { "[${it.board},${it.percent},${it.biggest},${it.lives}]" } +
        "],\"coins\":$coins,\"won\":[" + wins.joinToString(",") { stage(it.board).toString() } + "]}" // what every game says (GameState)

    companion object {
        const val BOARDS = 5
        const val MAX_LIVES = 3

        /** How the state's JSON starts: tells these games from the others of the table. */
        const val KIND = "conquest"
        const val MARK = GameState.START + KIND + "\""
        const val PLAY = "play"
        const val WON = "won"
        const val OVER = "over"

        fun new(seed: Long) = ConquestRun(seed and 0x1FFFFFFFFFFFFFL, (seed.toULong() % LadderPrompts.TWISTS.size.toULong()).toInt())

        /** The floor (1..15) whose sentence and richness a board's picture takes: one per rank. */
        fun stage(board: Int) = when (board) { 1 -> 1; 2 -> 5; 3 -> 8; 4 -> 12; else -> 15 }

        fun rank(board: Int): String = "DCBAS"[board.coerceIn(1, BOARDS) - 1].toString()

        fun isAhead(a: ConquestRun, b: ConquestRun) = a.seed == b.seed && a.progress > b.progress

        fun fromJson(json: String?): ConquestRun? {
            if (json == null || !json.startsWith(MARK)) return null
            return try {
                val r = JSONObject(json)
                ConquestRun(r.getLong("seed"), r.getInt("twist")).apply {
                    board = r.getInt("board").coerceIn(1, BOARDS)
                    lives = r.getInt("lives").coerceIn(0, MAX_LIVES)
                    phase = r.getString("phase").takeIf { it == WON || it == OVER } ?: PLAY
                    val list = r.getJSONArray("wins")
                    for (i in 0 until list.length()) {
                        val w: JSONArray = list.getJSONArray(i)
                        wins.add(Win(w.getInt(0), w.getInt(1), w.getInt(2), w.getInt(3)))
                    }
                }
            } catch (e: org.json.JSONException) {
                null
            }
        }
    }
}

/** One board being played: the player draws a line through the hidden part; closed on taken ground, it wins every hidden
 *  part without a blob; a blob touching the line costs a life. Fixed steps and its own random numbers. */
class ConquestBoard(board: Int, seed: Long, slow: Int = 0) { // slow: how much slower the blobs go (%), the wall of the base
    enum class Event { NOTHING, PIECE, HIT, WON }

    class Blob(var x: Double, var y: Double, val radius: Double) {
        var dx = 0.0
        var dy = 0.0
        var turn = 0.0
    }

    private val cells = ByteArray(SIDE * SIDE)
    private val line = ArrayList<Int>()
    private val speed: Double
    private var rng = seed + board.toLong() * 7919L
    private var steps = 0.0
    private var from = 0 // where the line started: the player goes back there

    var x = SIDE / 2; private set
    var y = SIDE - 1; private set
    val blobs = ArrayList<Blob>()
    val trail: List<Int> get() = line
    val drawing get() = line.isNotEmpty()
    var takenCells = 0; private set
    var lastPieceCells = 0; private set
    var biggestCells = 0; private set

    /** Changes each time the taken part does (the screen redraws its mask then). */
    var version = 0; private set

    val percent get() = percentOf(takenCells)
    fun cell(x: Int, y: Int): Byte = if (x < 0 || y < 0 || x >= SIDE || y >= SIDE) TAKEN else cells[y * SIDE + x]

    init {
        for (i in 0 until SIDE) {
            cells[i] = TAKEN; cells[(SIDE - 1) * SIDE + i] = TAKEN; cells[i * SIDE] = TAKEN; cells[i * SIDE + SIDE - 1] = TAKEN
        }
        val (count, pace) = LEVELS[board.coerceIn(1, LEVELS.size) - 1]
        speed = pace * (100 - slow.coerceIn(0, 60)) / 100
        for (i in 0 until count) {
            val bx = 14 + next01() * 34
            val by = 12 + next01() * 28
            blobs.add(Blob(bx, by, if (i == 0) 3.4 else 2.6).also { aim(it) })
        }
        from = y * SIDE + x
    }

    // SplitMix64, as RogueRun.next01.
    private fun next01(): Double {
        rng += -0x61c8864680b583ebL
        var z = rng
        z = (z xor (z ushr 30)) * -0x40a7b892e31b1a47L
        z = (z xor (z ushr 27)) * -0x6b2fb644ecceee15L
        z = z xor (z ushr 31)
        return (z ushr 11).toDouble() * (1.0 / 9007199254740992.0)
    }

    private fun aim(b: Blob) {
        val ax = 0.35 + next01() * 0.65
        val ay = 0.35 + next01() * 0.65
        val length = sqrt(ax * ax + ay * ay)
        b.dx = ax / length * (if (next01() < 0.5) -1 else 1)
        b.dy = ay / length * (if (next01() < 0.5) -1 else 1)
        b.turn = 1.2 + next01() * 2
    }

    /** One step of 1/60 s with the direction held (NONE: the player stands still, the blobs do not). */
    fun tick(direction: Int): Event {
        if (percent >= GOAL) return Event.WON
        var piece = false
        if (direction == NONE) steps = 0.0
        else {
            steps += CELLS_PER_TICK
            while (steps >= 1) {
                steps -= 1
                if (walk(direction)) piece = true
            }
        }
        if (percent >= GOAL) return Event.WON
        for (b in blobs) move(b)
        if (drawing && blobs.any { touches(it) }) {
            dropLine()
            return Event.HIT
        }
        return if (piece) Event.PIECE else Event.NOTHING
    }

    private fun walk(direction: Int): Boolean {
        val nx = x + (if (direction == RIGHT) 1 else if (direction == LEFT) -1 else 0)
        val ny = y + (if (direction == DOWN) 1 else if (direction == UP) -1 else 0)
        if (nx < 0 || ny < 0 || nx >= SIDE || ny >= SIDE) return false
        val cell = cells[ny * SIDE + nx]
        if (cell == LINE) {
            // Never across the own line; shut in by it on all sides, the line is let go (no life lost).
            if (cell(x + 1, y) == LINE && cell(x - 1, y) == LINE && cell(x, y + 1) == LINE && cell(x, y - 1) == LINE) dropLine()
            return false
        }
        if (cell == HIDDEN) {
            if (!drawing) from = y * SIDE + x
            cells[ny * SIDE + nx] = LINE
            line.add(ny * SIDE + nx)
        }
        x = nx
        y = ny
        if (cell != TAKEN || !drawing) return false
        close()
        return true
    }

    private fun dropLine() {
        for (i in line) cells[i] = HIDDEN
        line.clear()
        x = from % SIDE
        y = from / SIDE
        steps = 0.0
    }

    // The line becomes ground, then every hidden cell no blob can reach.
    private fun close() {
        for (i in line) cells[i] = TAKEN
        line.clear()
        val reached = BooleanArray(cells.size)
        val todo = ArrayDeque<Int>()
        fun visit(i: Int) {
            if (cells[i] != HIDDEN || reached[i]) return
            reached[i] = true
            todo.addLast(i)
        }
        for (b in blobs) visit(b.y.toInt() * SIDE + b.x.toInt())
        while (todo.isNotEmpty()) {
            val i = todo.removeLast()
            visit(i - 1)
            visit(i + 1)
            visit(i - SIDE)
            visit(i + SIDE)
        }
        var taken = 0
        for (cy in 1..INNER) for (cx in 1..INNER) {
            val i = cy * SIDE + cx
            if (cells[i] == HIDDEN && !reached[i]) cells[i] = TAKEN
            if (cells[i] == TAKEN) taken++
        }
        lastPieceCells = taken - takenCells
        biggestCells = maxOf(biggestCells, lastPieceCells)
        takenCells = taken
        version++
    }

    /** The hidden part's outlines (corners of cells, one closed loop each), for the screen to draw. */
    fun outlines(): List<List<Pair<Int, Int>>> {
        val w = SIDE + 1
        // Each side between hidden and taken, walked clockwise around the hidden cell: from a corner to the next.
        val next = HashMap<Int, ArrayList<Int>>()
        fun add(x1: Int, y1: Int, x2: Int, y2: Int) { next.getOrPut(y1 * w + x1) { ArrayList() }.add(y2 * w + x2) }
        for (cy in 1..INNER) for (cx in 1..INNER) {
            if (cell(cx, cy) == TAKEN) continue
            if (cell(cx, cy - 1) == TAKEN) add(cx, cy, cx + 1, cy)
            if (cell(cx + 1, cy) == TAKEN) add(cx + 1, cy, cx + 1, cy + 1)
            if (cell(cx, cy + 1) == TAKEN) add(cx + 1, cy + 1, cx, cy + 1)
            if (cell(cx - 1, cy) == TAKEN) add(cx, cy + 1, cx, cy)
        }
        val loops = ArrayList<List<Pair<Int, Int>>>()
        for (start in 0 until w * w) while (!next[start].isNullOrEmpty()) {
            val loop = ArrayList<Pair<Int, Int>>()
            var at = start
            var heading = 0
            do {
                val outs = next.getValue(at)
                val to = outs.removeAt(outs.size - 1)
                if (to - at != heading) loop.add(at % w to at / w) // corners only
                heading = to - at
                at = to
            } while (at != start)
            loops.add(loop)
        }
        return loops
    }

    private fun move(b: Blob) {
        b.turn -= STEP
        if (b.turn <= 0) aim(b)
        val nx = b.x + b.dx * speed * STEP
        if (free(nx, b.y) && free(nx + (if (b.dx > 0) b.radius else -b.radius), b.y)) b.x = nx else b.dx = -b.dx
        val ny = b.y + b.dy * speed * STEP
        if (free(b.x, ny) && free(b.x, ny + (if (b.dy > 0) b.radius else -b.radius))) b.y = ny else b.dy = -b.dy
    }

    private fun free(px: Double, py: Double) = px >= 0 && py >= 0 && cell(px.toInt(), py.toInt()) != TAKEN

    private fun touches(b: Blob): Boolean {
        val reach = b.radius * 0.85
        for (i in line) {
            val dx = i % SIDE + 0.5 - b.x
            val dy = i / SIDE + 0.5 - b.y
            if (dx * dx + dy * dy < reach * reach) return true
        }
        return false
    }

    companion object {
        /** Hidden cells on a side, and with the border. */
        const val INNER = 60
        const val SIDE = INNER + 2
        const val GOAL = 75
        const val STEP = 1.0 / 60
        private const val CELLS_PER_TICK = 24.0 / 60
        const val HIDDEN: Byte = 0
        const val TAKEN: Byte = 1
        const val LINE: Byte = 2
        const val NONE = 0
        const val UP = 1
        const val RIGHT = 2
        const val DOWN = 3
        const val LEFT = 4

        // Per board: how many blobs, how fast (cells a second).
        private val LEVELS = listOf(1 to 9.0, 2 to 10.0, 3 to 11.0, 3 to 13.5, 4 to 15.0)

        fun percentOf(cells: Int) = cells * 100 / (INNER * INNER)
    }
}
