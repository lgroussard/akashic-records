package com.akashicrecords.ladder

import kotlin.math.abs

/**
 * A chess position and its rules (docs/echecs/RULES.md): legal moves, moves made and taken back, how a game ends. Squares:
 * 0 = a1, 7 = h1, 63 = h8. Pieces: 1 pawn, 2 knight, 3 bishop, 4 rook, 5 queen, 6 king, negative for black. A move is
 * from | to << 6 | promotion piece << 12. The desktop's src/AkashicRecords.Domain/ChessBoard.cs line for line: change both.
 */
class ChessBoard(fen: String = START_FEN) {
    /** How a game stands. */
    enum class End { NONE, MATE, STALEMATE, REPETITION, FIFTY_MOVES, MATERIAL }

    val squares = IntArray(64)
    var whiteToMove = true; private set

    /** The square a pawn taken « en passant » is taken on, or -1 (only when an enemy pawn stands ready to). */
    var passing = -1; private set

    /** Half-moves since the last pawn move or capture. */
    var quiet = 0; private set
    var key = 0L; private set
    var made = 0; private set

    private var castling = 0 // 1 white short, 2 white long, 4 black short, 8 black long
    private val kings = IntArray(2) // white, black

    private class Undo {
        var move = 0; var moved = 0; var taken = 0; var takenAt = 0; var castling = 0; var passing = 0; var quiet = 0; var key = 0L
    }

    private val undo = ArrayList<Undo>() // the first [made] count, the others wait to be used again

    init {
        val parts = fen.split(' ')
        var f = 0
        var r = 7
        for (c in parts[0]) {
            if (c == '/') { f = 0; r-- }
            else if (c.isDigit()) f += c - '0'
            else {
                val piece = LETTERS.indexOf(c.lowercaseChar())
                squares[r * 8 + f] = if (c.isUpperCase()) piece else -piece
                if (piece == KING) kings[if (c.isUpperCase()) 0 else 1] = r * 8 + f
                f++
            }
        }
        whiteToMove = parts[1] == "w"
        castling = (if ('K' in parts[2]) 1 else 0) or (if ('Q' in parts[2]) 2 else 0) or (if ('k' in parts[2]) 4 else 0) or (if ('q' in parts[2]) 8 else 0)
        if (parts[3] != "-" && pawnReady(square(parts[3]), whiteToMove)) passing = square(parts[3])
        quiet = if (parts.size > 4) parts[4].toInt() else 0
        for (s in 0 until 64) if (squares[s] != 0) key = key xor PIECE_KEYS[(squares[s] + 6) * 64 + s]
        key = key xor CASTLING_KEYS[castling]
        if (passing >= 0) key = key xor PASSING_KEYS[passing]
        if (!whiteToMove) key = key xor SIDE_KEY
    }

    /** The legal move of this name, or 0. */
    fun parse(text: String): Int = legalMoves().firstOrNull { text(it) == text } ?: 0

    // ------------------------------------------------------------------ attacks

    val inCheck get() = attacked(kings[if (whiteToMove) 0 else 1], !whiteToMove)
    fun kingSquare(white: Boolean) = kings[if (white) 0 else 1]

    // A pawn of the side to move stands beside, ready to take on [square].
    private fun pawnReady(square: Int, white: Boolean): Boolean {
        val from = square + if (white) -8 else 8
        val pawn = if (white) PAWN else -PAWN
        return (square % 8 > 0 && squares[from - 1] == pawn) || (square % 8 < 7 && squares[from + 1] == pawn)
    }

    fun attacked(square: Int, byWhite: Boolean): Boolean {
        val sign = if (byWhite) 1 else -1
        val from = square - 8 * sign // where a pawn's rank stands
        if (from in 0..63) {
            if (square % 8 > 0 && squares[from - 1] == sign * PAWN) return true
            if (square % 8 < 7 && squares[from + 1] == sign * PAWN) return true
        }
        for (s in KNIGHT_TO[square]) if (squares[s] == sign * KNIGHT) return true
        for (s in KING_TO[square]) if (squares[s] == sign * KING) return true
        for (d in 0 until 8) {
            val slider = if (d < 4) ROOK else BISHOP
            for (s in RAYS[square * 8 + d]) {
                val p = squares[s] * sign
                if (p == 0) continue
                if (p == slider || p == QUEEN) return true
                break
            }
        }
        return false
    }

    /** How many squares a rook, bishop or queen standing there sees. */
    fun sees(square: Int, kind: Int): Int {
        var n = 0
        for (d in (if (kind == BISHOP) 4 else 0) until (if (kind == ROOK) 4 else 8))
            for (s in RAYS[square * 8 + d]) { n++; if (squares[s] != 0) break }
        return n
    }

    // ------------------------------------------------------------------ moves

    /** Every move of the side to move, its king's safety not looked at ([make] says it); only captures and promotions to a
     *  queen when asked. Returns how many were written. */
    fun moves(into: IntArray, capturesOnly: Boolean = false): Int {
        var n = 0
        val sign = if (whiteToMove) 1 else -1
        for (s in 0 until 64) {
            val piece = squares[s] * sign
            if (piece <= 0) continue
            when (piece) {
                PAWN -> n = pawnMoves(into, n, s, sign, capturesOnly)
                KNIGHT, KING -> {
                    for (t in if (piece == KNIGHT) KNIGHT_TO[s] else KING_TO[s]) {
                        val there = squares[t] * sign
                        if (there < 0 || (there == 0 && !capturesOnly)) into[n++] = move(s, t)
                    }
                    if (piece == KING && !capturesOnly) n = castles(into, n, s)
                }
                else -> for (d in (if (piece == BISHOP) 4 else 0) until (if (piece == ROOK) 4 else 8))
                    for (t in RAYS[s * 8 + d]) {
                        val there = squares[t] * sign
                        if (there > 0) break
                        if (there < 0) { into[n++] = move(s, t); break }
                        if (!capturesOnly) into[n++] = move(s, t)
                    }
            }
        }
        return n
    }

    private fun pawnMoves(into: IntArray, start: Int, s: Int, sign: Int, capturesOnly: Boolean): Int {
        var n = start
        val up = s + 8 * sign
        val last = up / 8 == 0 || up / 8 == 7
        if (squares[up] == 0) {
            if (last) n = promotions(into, n, s, up, capturesOnly)
            else if (!capturesOnly) {
                into[n++] = move(s, up)
                if (s / 8 == (if (sign > 0) 1 else 6) && squares[up + 8 * sign] == 0) into[n++] = move(s, up + 8 * sign)
            }
        }
        for (side in intArrayOf(-1, 1)) {
            if (s % 8 + side !in 0..7) continue
            val t = up + side
            if (squares[t] * sign >= 0 && t != passing) continue
            if (last) n = promotions(into, n, s, t, capturesOnly) else into[n++] = move(s, t)
        }
        return n
    }

    private fun promotions(into: IntArray, start: Int, from: Int, to: Int, queenOnly: Boolean): Int {
        var n = start
        into[n++] = move(from, to, QUEEN)
        if (queenOnly) return n
        into[n++] = move(from, to, ROOK)
        into[n++] = move(from, to, BISHOP)
        into[n++] = move(from, to, KNIGHT)
        return n
    }

    // The king's own arrival square is checked by make, as for any move.
    private fun castles(into: IntArray, start: Int, s: Int): Int {
        var n = start
        val rights = if (whiteToMove) castling and 3 else castling shr 2
        if (rights == 0 || attacked(s, !whiteToMove)) return n
        if (rights and 1 != 0 && squares[s + 1] == 0 && squares[s + 2] == 0 && !attacked(s + 1, !whiteToMove)) into[n++] = move(s, s + 2)
        if (rights and 2 != 0 && squares[s - 1] == 0 && squares[s - 2] == 0 && squares[s - 3] == 0 && !attacked(s - 1, !whiteToMove)) into[n++] = move(s, s - 2)
        return n
    }

    private fun put(square: Int, piece: Int) {
        val old = squares[square]
        if (old != 0) key = key xor PIECE_KEYS[(old + 6) * 64 + square]
        if (piece != 0) key = key xor PIECE_KEYS[(piece + 6) * 64 + square]
        squares[square] = piece
    }

    private fun remember(move: Int, moved: Int, taken: Int, takenAt: Int) {
        if (made == undo.size) undo.add(Undo())
        val u = undo[made++]
        u.move = move; u.moved = moved; u.taken = taken; u.takenAt = takenAt
        u.castling = castling; u.passing = passing; u.quiet = quiet; u.key = key
    }

    /** Plays a move of [moves]; false, and nothing changed, when it leaves the king in check. */
    fun make(move: Int): Boolean {
        val from = from(move)
        val to = Companion.to(move)
        val moved = squares[from]
        val sign = if (whiteToMove) 1 else -1
        val kind = moved * sign
        val takenAt = if (kind == PAWN && to == passing) to - 8 * sign else to
        val taken = squares[takenAt]
        remember(move, moved, taken, takenAt)
        if (taken != 0) put(takenAt, 0)
        put(from, 0)
        put(to, if (promotion(move) > 0) promotion(move) * sign else moved)
        if (kind == KING) {
            kings[if (whiteToMove) 0 else 1] = to
            if (to - from == 2) { put(from + 1, squares[from + 3]); put(from + 3, 0) }
            else if (to - from == -2) { put(from - 1, squares[from - 4]); put(from - 4, 0) }
        }
        val rights = castling and CASTLING_MASK[from] and CASTLING_MASK[to]
        key = key xor CASTLING_KEYS[castling] xor CASTLING_KEYS[rights] xor SIDE_KEY
        castling = rights
        if (passing >= 0) key = key xor PASSING_KEYS[passing]
        passing = -1
        quiet = if (kind == PAWN || taken != 0) 0 else quiet + 1
        whiteToMove = !whiteToMove
        if (kind == PAWN && to - from == 16 * sign && pawnReady(from + 8 * sign, whiteToMove)) {
            passing = from + 8 * sign
            key = key xor PASSING_KEYS[passing]
        }
        if (!attacked(kings[if (whiteToMove) 1 else 0], whiteToMove)) return true
        unmake()
        return false
    }

    fun unmake() {
        val u = undo[--made]
        whiteToMove = !whiteToMove
        castling = u.castling; passing = u.passing; quiet = u.quiet
        key = u.key
        if (u.moved == 0) return // a turn passed
        val from = from(u.move)
        val to = Companion.to(u.move)
        squares[to] = 0
        squares[from] = u.moved
        if (u.taken != 0) squares[u.takenAt] = u.taken
        if (abs(u.moved) == KING) {
            kings[if (whiteToMove) 0 else 1] = from
            if (to - from == 2) { squares[from + 3] = squares[from + 1]; squares[from + 1] = 0 }
            else if (to - from == -2) { squares[from - 4] = squares[from - 1]; squares[from - 1] = 0 }
        }
    }

    /** The turn given to the other side (the search only, never in check); taken back by [unmake]. */
    fun pass() {
        remember(0, 0, 0, 0)
        if (passing >= 0) key = key xor PASSING_KEYS[passing]
        key = key xor SIDE_KEY
        passing = -1
        quiet = 0 // no repetition is looked for across a turn passed
        whiteToMove = !whiteToMove
    }

    fun legalMoves(): List<Int> {
        val all = IntArray(256)
        val n = moves(all)
        val legal = ArrayList<Int>()
        for (i in 0 until n) if (make(all[i])) { unmake(); legal.add(all[i]) }
        return legal
    }

    /** The piece a move takes (1..6), or 0. */
    fun taken(move: Int): Int =
        if (squares[Companion.to(move)] != 0) abs(squares[Companion.to(move)]) else if (Companion.to(move) == passing && abs(squares[from(move)]) == PAWN) PAWN else 0

    // ------------------------------------------------------------------ the end

    /** How many times the position was there before since the last capture or pawn move. */
    fun seenBefore(): Int {
        var seen = 0
        var back = 4
        while (back <= quiet && back <= made) { if (undo[made - back].key == key) seen++; back += 2 }
        return seen
    }

    /** Neither side can ever mate: bare kings, one knight or bishop, or bishops all on one colour. */
    fun tooFewPieces(): Boolean {
        var knights = 0
        var light = 0
        var dark = 0
        for (s in 0 until 64) when (abs(squares[s])) {
            0, KING -> {}
            KNIGHT -> knights++
            BISHOP -> if ((s / 8 + s % 8) % 2 == 0) dark++ else light++
            else -> return false
        }
        return knights + light + dark <= 1 || (knights == 0 && (light == 0 || dark == 0))
    }

    fun outcome(): End {
        if (legalMoves().isEmpty()) return if (inCheck) End.MATE else End.STALEMATE
        if (tooFewPieces()) return End.MATERIAL
        if (quiet >= 100) return End.FIFTY_MOVES
        return if (seenBefore() >= 2) End.REPETITION else End.NONE
    }

    /** The next of a row of random numbers (splitmix64), the same on both devices. */
    class Luck(private var seed: Long) {
        fun next(): Long {
            seed += -0x61C8864680B583EBL
            var z = seed
            z = (z xor (z ushr 30)) * -0x40A7B892E31B1A47L
            z = (z xor (z ushr 27)) * -0x6B2FB644ECCEEE15L
            return z xor (z ushr 31)
        }

        /** 0 until [n]. */
        fun below(n: Int): Int = (next().toULong() % n.toULong()).toInt()
    }

    companion object {
        const val PAWN = 1
        const val KNIGHT = 2
        const val BISHOP = 3
        const val ROOK = 4
        const val QUEEN = 5
        const val KING = 6
        const val START_FEN = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1"
        private const val LETTERS = " pnbrqk"

        private val PIECE_KEYS: LongArray
        private val CASTLING_KEYS: LongArray
        private val PASSING_KEYS: LongArray
        private val SIDE_KEY: Long

        init {
            val luck = Luck(0x41C6CE57L)
            PIECE_KEYS = LongArray(13 * 64) { luck.next() }
            CASTLING_KEYS = LongArray(16) { luck.next() }
            PASSING_KEYS = LongArray(64) { luck.next() }
            SIDE_KEY = luck.next()
        }

        private val CASTLING_MASK = IntArray(64) { 15 }.apply { // rights that stay when a move touches this square
            this[4] = 12; this[7] = 14; this[0] = 13
            this[60] = 3; this[63] = 11; this[56] = 7
        }
        private val KNIGHT_STEPS = listOf(1 to 2, 2 to 1, 2 to -1, 1 to -2, -1 to -2, -2 to -1, -2 to 1, -1 to 2)
        private val KING_STEPS = listOf(0 to 1, 1 to 0, 0 to -1, -1 to 0, 1 to 1, 1 to -1, -1 to -1, -1 to 1) // straight first, then slanted
        private val KNIGHT_TO = Array(64) { reach(it, KNIGHT_STEPS) }
        private val KING_TO = Array(64) { reach(it, KING_STEPS) }
        private val RAYS = Array(64 * 8) { // [square * 8 + direction], nearest first
            val (df, dr) = KING_STEPS[it % 8]
            val ray = ArrayList<Int>()
            var f = it / 8 % 8 + df
            var r = it / 64 + dr
            while (f in 0..7 && r in 0..7) { ray.add(r * 8 + f); f += df; r += dr }
            ray.toIntArray()
        }

        private fun reach(s: Int, steps: List<Pair<Int, Int>>) =
            steps.map { (s % 8 + it.first) to (s / 8 + it.second) }.filter { it.first in 0..7 && it.second in 0..7 }.map { it.second * 8 + it.first }.toIntArray()

        fun from(move: Int) = move and 63
        fun to(move: Int) = (move shr 6) and 63
        fun promotion(move: Int) = move shr 12
        fun move(from: Int, to: Int, promotion: Int = 0) = from or (to shl 6) or (promotion shl 12)
        fun square(name: String) = (name[1] - '1') * 8 + (name[0] - 'a')
        fun name(square: Int) = "${'a' + square % 8}${square / 8 + 1}"

        /** « e2e4 », « e7e8q ». */
        fun text(move: Int) = name(from(move)) + name(Companion.to(move)) + if (promotion(move) > 0) LETTERS[promotion(move)].toString() else ""
    }
}
