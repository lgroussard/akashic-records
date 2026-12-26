package com.akashicrecords.ladder

import kotlin.math.abs
import kotlin.math.min

/**
 * The computer's chess (docs/echecs/RULES.md), five levels. Work is counted in positions, never in time, and what is left to
 * chance comes from the seed given: same position, same seed, same move on both devices. Slow (up to a few seconds at the last
 * level): never called on the screen's thread. The desktop's src/AkashicRecords.Domain/ChessEngine.cs line for line: change
 * both (ChessTest compares them). The board is searched in place, and left as it was: give a copy when it is on screen.
 */
class ChessEngine(private val b: ChessBoard) {
    // depth: half-moves looked ahead; nodes: positions at most; noise: the most a move's worth is misjudged by (hundredths of a
    // pawn); blunder: one move in so many played at random (0: never); calm: exchanges under way are followed to their end.
    private class Level(val depth: Int, val nodes: Int, val noise: Int, val blunder: Int, val calm: Boolean)

    private val moves = Array(MAX_PLY + 1) { IntArray(256) }
    private val order = Array(MAX_PLY + 1) { IntArray(256) }
    private val killers = IntArray((MAX_PLY + 1) * 2)
    private val history = IntArray(2 * 64 * 64)
    private val keys = LongArray(TABLE_SIZE)
    private val data = LongArray(TABLE_SIZE) // move, score, depth, kind of score
    private var budget = Int.MAX_VALUE
    private var calm = true
    private var stopped = false

    /** Set from another thread: the search ends at once, its answer is not to be played. */
    @Volatile var cancelled = false
    var nodes = 0; private set

    /** The worth of the move answered, for the side that plays it (hundredths of a pawn). */
    var score = 0; private set

    /** The move a level (1 to 5) plays here, or 0 when there is none. */
    fun best(level: Int, seed: Long): Int {
        val how = ALL[level.coerceIn(1, LEVELS) - 1]
        val luck = ChessBoard.Luck(seed)
        val legal = b.legalMoves()
        if (legal.size <= 1) return legal.firstOrNull() ?: 0
        calm = how.calm
        if (how.blunder > 0 && luck.below(how.blunder) == 0) return legal[luck.below(legal.size)]
        if (how.noise > 0) return noisy(legal, how.depth, how.noise, luck)
        // The strong levels do not always open the same way.
        if (b.made < OPENING_MOVES) return noisy(legal, OPENING_DEPTH, OPENING_NOISE, luck)
        budget = how.nodes
        var best = legal[0]
        for (depth in 1..how.depth) {
            val found = search(depth, -INFINITE, INFINITE, 0, false)
            if (stopped) break // the depth before is the answer
            best = (data[slot(b.key)] and 0xFFFF).toInt()
            score = found
            if (abs(found) > MATE - MAX_PLY) break // a mate seen: no need to look further
        }
        return best
    }

    // Every move weighed for itself, then misjudged a little.
    private fun noisy(legal: List<Int>, depth: Int, noise: Int, luck: ChessBoard.Luck): Int {
        var best = 0
        var top = -INFINITE * 2
        for (move in legal) {
            b.make(move)
            val found = -search(depth - 1, -INFINITE, INFINITE, 1, false)
            b.unmake()
            if (cancelled) return move
            var seen = found + luck.below(noise + 1)
            if (abs(found) > MATE - MAX_PLY) seen = found // a mate is never missed
            if (seen <= top) continue
            best = move
            top = seen
            score = found
        }
        return best
    }

    private fun slot(key: Long) = (key and (TABLE_SIZE - 1).toLong()).toInt()

    private fun counted(): Boolean {
        nodes++
        if (nodes >= budget || cancelled) stopped = true
        return !stopped
    }

    private fun search(asked: Int, low: Int, beta: Int, ply: Int, canPass: Boolean): Int {
        var depth = asked
        var alpha = low
        if (ply > 0 && (b.quiet >= 100 || b.seenBefore() > 0)) return 0
        val check = b.inCheck
        if (check) depth++
        if (depth <= 0) return if (calm) exchanges(alpha, beta, ply) else evaluate()
        if (!counted()) return 0
        if (ply >= MAX_PLY) return evaluate()

        val slot = slot(b.key)
        var known = 0
        if (keys[slot] == b.key && data[slot] != 0L) {
            val there = data[slot]
            known = (there and 0xFFFF).toInt()
            val kind = ((there shr 24) and 3).toInt()
            var found = (there shr 32).toInt()
            if (found > MATE - 1000) found -= ply else if (found < -MATE + 1000) found += ply
            if (ply > 0 && ((there shr 16) and 0xFF).toInt() >= depth && (kind == EXACT || (kind == AT_LEAST && found >= beta) || (kind == AT_MOST && found <= alpha))) return found
        }

        // So good that even giving the turn away stays too good: not looked at further.
        if (canPass && !check && depth >= 3 && beta < MATE - 1000 && hasPieces() && evaluate() >= beta) {
            b.pass()
            val found = -search(depth - 3, -beta, -beta + 1, ply + 1, false)
            b.unmake()
            if (stopped) return 0
            if (found >= beta) return beta
        }

        val moves = moves[ply]
        val order = order[ply]
        val n = b.moves(moves)
        val side = if (b.whiteToMove) 0 else 4096
        for (i in 0 until n) order[i] = rank(moves[i], known, ply, side)
        var best = -INFINITE
        var bestMove = 0
        val first = alpha
        var played = 0
        for (i in 0 until n) {
            val move = next(moves, order, i, n)
            val quiet = b.taken(move) == 0 && ChessBoard.promotion(move) == 0
            if (!b.make(move)) continue
            played++
            var found: Int
            if (played == 1) found = -search(depth - 1, -beta, -alpha, ply + 1, true)
            else {
                // Late quiet moves are looked at less far first; whatever looks better than expected is looked at again in full.
                val less = if (depth >= 3 && played > 3 && quiet && !check && !b.inCheck) (if (played > 10 && depth > 3) 2 else 1) else 0
                found = -search(depth - 1 - less, -alpha - 1, -alpha, ply + 1, true)
                if (found > alpha && less > 0) found = -search(depth - 1, -alpha - 1, -alpha, ply + 1, true)
                if (found > alpha && found < beta) found = -search(depth - 1, -beta, -alpha, ply + 1, true)
            }
            b.unmake()
            if (stopped) return 0
            if (found > best) { best = found; bestMove = move }
            if (found > alpha) alpha = found
            if (alpha < beta) continue
            if (quiet) {
                if (killers[ply * 2] != move) { killers[ply * 2 + 1] = killers[ply * 2]; killers[ply * 2] = move }
                val at = side + (move and 4095)
                history[at] = min(800_000, history[at] + depth * depth)
            }
            break
        }
        if (played == 0) return if (check) -MATE + ply else 0
        val stored = if (best > MATE - 1000) best + ply else if (best < -MATE + 1000) best - ply else best
        val kind = if (best >= beta) AT_LEAST else if (best > first) EXACT else AT_MOST
        keys[slot] = b.key
        data[slot] = (stored.toLong() shl 32) or (kind.toLong() shl 24) or (min(depth, 255).toLong() shl 16) or bestMove.toLong()
        return best
    }

    // Captures only, until nothing hangs any more.
    private fun exchanges(low: Int, beta: Int, ply: Int): Int {
        var alpha = low
        if (!counted()) return 0
        var best = evaluate()
        if (best >= beta || ply >= MAX_PLY) return best
        if (best > alpha) alpha = best
        val moves = moves[ply]
        val order = order[ply]
        val n = b.moves(moves, true)
        for (i in 0 until n) order[i] = rank(moves[i], 0, ply, 0)
        for (i in 0 until n) {
            val move = next(moves, order, i, n)
            if (!b.make(move)) continue
            val found = -exchanges(-beta, -alpha, ply + 1)
            b.unmake()
            if (stopped) return 0
            if (found > best) best = found
            if (found > alpha) alpha = found
            if (alpha >= beta) break
        }
        return best
    }

    // What to try first: the move known from before, the biggest piece by the smallest, then what worked elsewhere.
    private fun rank(move: Int, known: Int, ply: Int, side: Int): Int {
        if (move == known) return 3_000_000
        val taken = b.taken(move)
        if (taken > 0 || ChessBoard.promotion(move) > 0) return 2_000_000 + (taken + ChessBoard.promotion(move)) * 10 - abs(b.squares[ChessBoard.from(move)])
        if (move == killers[ply * 2]) return 1_000_001
        return if (move == killers[ply * 2 + 1]) 1_000_000 else history[side + (move and 4095)]
    }

    private fun next(moves: IntArray, order: IntArray, from: Int, n: Int): Int {
        var at = from
        for (i in from + 1 until n) if (order[i] > order[at]) at = i
        val move = moves[at]
        moves[at] = moves[from]
        moves[from] = move
        val rank = order[at]
        order[at] = order[from]
        order[from] = rank
        return move
    }

    private fun hasPieces(): Boolean {
        val sign = if (b.whiteToMove) 1 else -1
        for (s in 0 until 64) if (b.squares[s] * sign in ChessBoard.KNIGHT..ChessBoard.QUEEN) return true
        return false
    }

    // ------------------------------------------------------------------ what a position is worth

    // By file (1 to 8, one more on each side): how many pawns, the furthest back white one, the furthest back black one.
    private val whitePawns = IntArray(10)
    private val blackPawns = IntArray(10)
    private val whiteBack = IntArray(10)
    private val blackBack = IntArray(10)

    /** The position's worth for the side to move, in hundredths of a pawn. */
    fun evaluate(): Int {
        val squares = b.squares
        whitePawns.fill(0); blackPawns.fill(0); whiteBack.fill(7); blackBack.fill(0)
        var pieces = 0
        var pawns = 0
        for (s in 0 until 64) {
            val p = squares[s]
            if (p == 0) continue
            val f = s % 8 + 1
            val r = s / 8
            if (p == ChessBoard.PAWN) { pawns++; whitePawns[f]++; if (r < whiteBack[f]) whiteBack[f] = r }
            else if (p == -ChessBoard.PAWN) { pawns++; blackPawns[f]++; if (r > blackBack[f]) blackBack[f] = r }
            else pieces += WEIGHT[abs(p)]
        }
        if (pawns == 0 && pieces <= 2 && b.tooFewPieces()) return 0

        var early = 0
        var late = 0
        var whiteBishops = 0
        var blackBishops = 0
        for (s in 0 until 64) {
            val p = squares[s]
            if (p == 0) continue
            val white = p > 0
            val sign = if (white) 1 else -1
            val kind = p * sign
            val seen = kind * 64 + if (white) s else s xor 56
            var e = EARLY[seen]
            var l = LATE[seen]
            val f = s % 8 + 1
            val r = if (white) s / 8 else 7 - s / 8
            val own = if (white) whitePawns else blackPawns
            val other = if (white) blackPawns else whitePawns
            when (kind) {
                ChessBoard.PAWN -> {
                    if (own[f] > 1) { e -= 8; l -= 14 }
                    if (own[f - 1] + own[f + 1] == 0) { e -= 12; l -= 10 }
                    val free = if (white) blackBack[f - 1] <= r && blackBack[f] <= r && blackBack[f + 1] <= r
                    else whiteBack[f - 1] >= 7 - r && whiteBack[f] >= 7 - r && whiteBack[f + 1] >= 7 - r
                    if (free) { e += r * r * 2; l += r * r * 4 }
                }
                ChessBoard.BISHOP -> {
                    if (white) whiteBishops++ else blackBishops++
                    val sees = b.sees(s, kind)
                    e += sees * 4 - 24; l += sees * 4 - 24
                }
                ChessBoard.ROOK -> {
                    if (own[f] == 0) { e += if (other[f] == 0) 20 else 10; l += 6 }
                    l += b.sees(s, kind) * 3 - 20
                }
                ChessBoard.KING -> for (file in f - 2..f) // the pawns just in front
                    if (r < 7 && file in 0..7 && squares[s - s % 8 + 8 * sign + file] == sign * ChessBoard.PAWN) e += 11
            }
            early += e * sign
            late += l * sign
        }
        if (whiteBishops >= 2) { early += 28; late += 42 }
        if (blackBishops >= 2) { early -= 28; late -= 42 }

        // Far ahead against a bare side: its king is pushed to an edge, ours comes close.
        if (abs(late) > 350 && pieces <= 12) {
            val strong = late > 0
            if ((if (strong) blackPawns else whitePawns).sum() == 0) {
                val k = b.kingSquare(!strong)
                val mine = b.kingSquare(strong)
                val edge = 6 - min(k % 8, 7 - k % 8) - min(k / 8, 7 - k / 8)
                val apart = abs(k % 8 - mine % 8) + abs(k / 8 - mine / 8)
                late += (edge * 12 + (14 - apart) * 5) * (if (strong) 1 else -1)
            }
        }
        val phase = min(24, pieces)
        val worth = (early * phase + late * (24 - phase)) / 24
        return (if (b.whiteToMove) worth else -worth) + 10
    }

    companion object {
        const val LEVELS = 5
        const val MATE = 30000
        private const val INFINITE = 32000
        private const val MAX_PLY = 64
        private const val TABLE_SIZE = 1 shl 18
        private const val OPENING_MOVES = 6
        private const val OPENING_DEPTH = 4
        private const val OPENING_NOISE = 25
        private const val EXACT = 1
        private const val AT_LEAST = 2
        private const val AT_MOST = 3
        private val ALL = listOf(
            Level(1, Int.MAX_VALUE, 120, 5, false), Level(2, Int.MAX_VALUE, 80, 0, true), Level(3, Int.MAX_VALUE, 30, 0, true),
            Level(5, 40_000, 0, 0, true), Level(40, 600_000, 0, 0, true),
        )

        private val WORTH = intArrayOf(0, 100, 320, 335, 500, 950, 0)
        private val WORTH_LATE = intArrayOf(0, 120, 300, 325, 530, 960, 0)
        private val WEIGHT = intArrayOf(0, 0, 1, 1, 2, 4, 0)

        // A piece's place, for white, by [piece * 64 + square], early and late in the game.
        private val EARLY = IntArray(7 * 64)
        private val LATE = IntArray(7 * 64)

        init {
            for (s in 0 until 64) {
                val f = s % 8
                val r = s / 8
                val cf = min(f, 7 - f)
                val centre = cf + min(r, 7 - r) // 0 in a corner, 6 in the middle
                fun set(piece: Int, early: Int, late: Int) {
                    EARLY[piece * 64 + s] = WORTH[piece] + early
                    LATE[piece * 64 + s] = WORTH_LATE[piece] + late
                }
                set(ChessBoard.PAWN, (r - 1) * 4 + (if (r == 3 || r == 4) cf * 6 else 0) - (if (r == 1 && cf == 3) 14 else 0), (r - 1) * 8)
                set(ChessBoard.KNIGHT, centre * 11 - 42, centre * 8 - 30)
                set(ChessBoard.BISHOP, centre * 4 - 10 - (if (r == 0) 8 else 0), centre * 3 - 8)
                set(ChessBoard.ROOK, (if (r == 6) 16 else 0) + (if (r == 0) cf * 3 else 0), if (r == 6) 12 else 0)
                set(ChessBoard.QUEEN, centre * 2 - 6 - (if (r in 2..5) 6 else 0), centre * 5 - 14)
                set(ChessBoard.KING, if (r == 0) (if (cf <= 1) 26 else if (cf == 2) 4 else -6) else -22 * r, centre * 9 - 26)
            }
        }
    }
}
