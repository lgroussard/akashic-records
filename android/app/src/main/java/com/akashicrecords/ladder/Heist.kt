package com.akashicrecords.ladder

/**
 * The break-in (docs/echecs/RULES.md): the computer's house seen from above, turn by turn. The player moves one square, then the
 * guards do; they are chess pieces and watch as those move. Caught on a watched square; the door is always safe. Everything
 * follows from the level, the seed and the moves: same house on both devices. The desktop's
 * src/AkashicRecords.Domain/Heist.cs line for line: change both; HeistTest compares them.
 */
class Heist(level: Int, val seed: Long, loot: List<Int>) {
    /** A guard: a chess piece (rook, bishop or knight) going back and forth along its route (cells). */
    class Guard(val piece: Int, val route: IntArray) {
        fun at(turn: Int): Int {
            val back = 2 * (route.size - 1)
            val t = turn % back
            return route[if (t < route.size) t else back - t]
        }
    }

    val level = level.coerceIn(1, 5)

    /** What there is to take: 0 for one of the player's own pictures, 1 to 5 for the picture of that level. */
    val loot = loot.toIntArray()
    val width = WIDTHS[this.level - 1]
    val height = HEIGHTS[this.level - 1]
    val door = (height - 1) * width + width / 2

    /** The cell of each loot. */
    var places = IntArray(0); private set
    val guards = ArrayList<Guard>()

    /** The guards up at the start; each picture taken wakes one more, the vault two. */
    var awake = 0; private set

    val moves = ArrayList<Int>()
    var at = door; private set
    var caught = false; private set
    var out = false; private set
    val taken = ArrayList<Int>()
    val turn get() = moves.size
    val over get() = caught || out
    val atDoor get() = at == door

    private var cells = IntArray(0)

    init {
        val luck = ChessBoard.Luck(seed)
        // A house where every picture can be reached and carried out; fewer guards when none is found.
        var up = WATCH[this.level - 1]
        search@ while (true) {
            for (i in 0 until TRIES) if (build(luck, maxOf(0, up)) && (up <= 0 || fair())) break@search
            up--
        }
    }

    fun cell(x: Int, y: Int) = if (x < 0 || y < 0 || x >= width || y >= height) WALL else cells[y * width + x]
    val alarm get() = taken.sumOf { wakes(loot[it]) }
    private fun wakes(loot: Int) = if (loot == VAULT) 2 else 1
    fun guardsUp(alarm: Int) = minOf(guards.size, awake + alarm)

    private fun build(luck: ChessBoard.Luck, up: Int): Boolean {
        cells = IntArray(width * height)
        for (c in cells.indices) if (up > 0 && c / width < height - 2 && luck.below(100) < 16) cells[c] = WALL
        places = IntArray(loot.size)
        for (i in loot.indices) {
            // The player's own pictures near the door; the others further in with their rank, the vault at the very end.
            val row = if (loot[i] == 0) height / 2 + luck.below(height / 2 - 2) else minOf(5 - loot[i], 3)
            val there = (0 until width).filter { x -> cell(x, row) == FREE && (0 until i).none { places[it] == row * width + x } }.map { row * width + it }
            if (there.isEmpty()) return false
            places[i] = there[luck.below(there.size)]
        }
        guards.clear()
        awake = up
        val wanted = if (up == 0) 0 else up + loot.size + 1
        var i = 0
        while (i < wanted * 40 && guards.size < wanted) {
            route(luck)?.let { guards.add(it) }
            i++
        }
        return guards.size == wanted
    }

    private fun route(luck: ChessBoard.Luck): Guard? {
        val piece = when (luck.below(3)) { 0 -> ChessBoard.ROOK; 1 -> ChessBoard.BISHOP; else -> ChessBoard.KNIGHT }
        var x = luck.below(width)
        var y = luck.below(height - 3)
        val length = if (piece == ChessBoard.KNIGHT) 2 + luck.below(2) else 3 + 2 * luck.below(2)
        val way = luck.below(8)
        val (dx, dy) = when (piece) {
            ChessBoard.ROOK -> DX[way % 4 + 1] to DY[way % 4 + 1]
            ChessBoard.BISHOP -> (if (way % 2 == 0) 1 else -1) to (if (way % 4 < 2) 1 else -1)
            else -> JUMPS[way]
        }
        val route = IntArray(length)
        for (i in 0 until length) {
            if (y >= height - 3 || cell(x, y) == WALL) return null
            route[i] = y * width + x
            x += dx
            y += dy
        }
        return Guard(piece, route)
    }

    /** The squares watched at a turn, with this many guards up. The door never is. */
    fun watched(turn: Int, up: Int): BooleanArray {
        val seen = BooleanArray(cells.size)
        for (g in 0 until up) {
            val at = guards[g].at(turn)
            val x = at % width
            val y = at / width
            seen[at] = true
            if (guards[g].piece == ChessBoard.KNIGHT) {
                for ((jx, jy) in JUMPS) if (cell(x + jx, y + jy) == FREE) seen[(y + jy) * width + x + jx] = true
                continue
            }
            val straight = guards[g].piece == ChessBoard.ROOK
            for (way in 0 until 4) {
                val dx = if (straight) DX[way + 1] else if (way % 2 == 0) 1 else -1
                val dy = if (straight) DY[way + 1] else if (way < 2) 1 else -1
                var i = 1
                while (i <= SIGHT && cell(x + dx * i, y + dy * i) == FREE) {
                    seen[(y + dy * i) * width + x + dx * i] = true
                    i++
                }
            }
        }
        seen[door] = false
        return seen
    }

    /** The squares to stay off with the next move: where the guards will look once they have moved. */
    fun danger() = watched(turn + 1, guardsUp(alarm))

    /** The cell a move leads to, or -1 (a wall). */
    fun to(from: Int, move: Int): Int {
        val x = from % width + DX[move]
        val y = from / width + DY[move]
        return if (cell(x, y) == WALL) -1 else y * width + x
    }

    /** One turn; false when that move is not possible. */
    fun move(move: Int): Boolean {
        if (over || move !in WAIT..LEFT) return false
        val to = to(at, move)
        if (to < 0) return false
        val danger = danger()
        moves.add(move)
        at = to
        if (danger[to]) { caught = true; return true }
        val here = places.indexOf(to)
        if (here >= 0 && here !in taken) taken.add(here)
        return true
    }

    /** Out by the door, with what was taken. */
    fun leave(): Boolean {
        if (over || !atDoor) return false
        out = true
        return true
    }

    // ------------------------------------------------------------------ is the house fair?

    // The first picture, whichever it is and whenever it is taken, always leaves a way out. Beyond, the risk is the player's.
    private fun fair(): Boolean {
        val first = reach()
        for (p in places) if ((0 until PERIOD).none { first[p * PERIOD + it] }) return false
        return places.indices.all { i -> (0 until PERIOD).filter { first[places[i] * PERIOD + it] }.all { getsOut(places[i] * PERIOD + it, wakes(loot[i])) } }
    }

    private fun watchedAll(alarm: Int) = Array(PERIOD) { watched(it, guardsUp(alarm)) }

    // Every state (cell, turn) reached from the door without being seen; a picture's square is reached, never gone through.
    private fun reach(): BooleanArray {
        val seen = watchedAll(0)
        val reached = BooleanArray(cells.size * PERIOD)
        val todo = ArrayDeque<Int>()
        reached[door * PERIOD] = true
        todo.addLast(door * PERIOD)
        while (todo.isNotEmpty()) {
            val s = todo.removeLast()
            val next = (s % PERIOD + 1) % PERIOD
            for (m in WAIT..LEFT) {
                val to = to(s / PERIOD, m)
                if (to < 0 || seen[next][to] || reached[to * PERIOD + next]) continue
                reached[to * PERIOD + next] = true
                if (to !in places) todo.addLast(to * PERIOD + next)
            }
        }
        return reached
    }

    private fun getsOut(start: Int, alarm: Int): Boolean {
        val seen = watchedAll(alarm)
        val reached = BooleanArray(cells.size * PERIOD)
        val todo = ArrayDeque<Int>()
        todo.addLast(start)
        while (todo.isNotEmpty()) {
            val s = todo.removeLast()
            val next = (s % PERIOD + 1) % PERIOD
            for (m in WAIT..LEFT) {
                val to = to(s / PERIOD, m)
                if (to == door) return true
                if (to < 0 || seen[next][to] || reached[to * PERIOD + next] || (to in places && to != start / PERIOD)) continue
                reached[to * PERIOD + next] = true
                todo.addLast(to * PERIOD + next)
            }
        }
        return false
    }

    companion object {
        const val FREE = 0
        const val WALL = 1
        const val WAIT = 0
        const val UP = 1
        const val RIGHT = 2
        const val DOWN = 3
        const val LEFT = 4

        /** Every guard is back where it was after this many turns. */
        const val PERIOD = 8
        const val SIGHT = 2
        const val VAULT = 5
        private const val TRIES = 150
        private val WIDTHS = intArrayOf(7, 7, 8, 8, 9)
        private val HEIGHTS = intArrayOf(8, 9, 10, 11, 12)
        private val WATCH = intArrayOf(2, 2, 3, 3, 4)
        private val DX = intArrayOf(0, 0, 1, 0, -1)
        private val DY = intArrayOf(0, -1, 0, 1, 0)
        private val JUMPS = listOf(1 to 2, 2 to 1, 2 to -1, 1 to -2, -1 to -2, -2 to -1, -2 to 1, -1 to 2)
    }
}
