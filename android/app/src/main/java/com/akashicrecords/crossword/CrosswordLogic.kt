package com.akashicrecords.crossword

import org.json.JSONObject
import java.text.Normalizer
import java.time.LocalDate

// Pure crossword logic, shared by both looks and unit-tested: the cursor moves (typing, ⌫, resuming), the grid's
// honest status (full but wrong, finished with help), the clue filter, the daily seed and the grid numbers.

/** Where the player is: a square and the direction of the word being filled. */
data class Cursor(val row: Int, val col: Int, val across: Boolean)

/** What the play left besides the letters, kept inside PuzzleJson (key "play"; no new column): the helps used
 *  (Vérifier, Une lettre, Le mot, long press), whether « Solution » was shown, and where the cursor was. */
data class PlayMeta(val helps: Int = 0, val shown: Boolean = false, val cursor: Cursor? = null) {
    companion object {
        private const val KEY = "play"

        fun read(puzzleJson: String): PlayMeta = runCatching {
            val p = JSONObject(puzzleJson).optJSONObject(KEY) ?: return PlayMeta()
            val cursor = if (p.has("r") && p.has("c")) Cursor(p.getInt("r"), p.getInt("c"), p.optBoolean("a", true)) else null
            PlayMeta(p.optInt("helps", 0), p.optBoolean("shown", false), cursor)
        }.getOrDefault(PlayMeta())

        fun write(puzzleJson: String, meta: PlayMeta): String {
            val o = JSONObject(puzzleJson)
            val p = JSONObject().put("helps", meta.helps).put("shown", meta.shown)
            meta.cursor?.let { p.put("r", it.row).put("c", it.col).put("a", it.across) }
            return o.put(KEY, p).toString()
        }
    }
}

object CrosswordLogic {
    /** The clues in reading order: across ones by number, then down ones. */
    fun ordered(p: Puzzle): List<Clue> = p.clues.sortedWith(compareBy({ !it.across }, { it.number }))

    fun clueOf(p: Puzzle, cur: Cursor): Clue? = p.clueAt(cur.row, cur.col, cur.across) ?: p.clueAt(cur.row, cur.col, !cur.across)

    private fun empty(letters: List<Char>, cols: Int, cell: Pair<Int, Int>) = letters[cell.first * cols + cell.second] !in 'A'..'Z'

    fun isDone(clue: Clue, letters: List<Char>, cols: Int) = clue.cells().none { empty(letters, cols, it) }

    /** The word's first empty square, else its start. */
    fun goTo(clue: Clue, letters: List<Char>, cols: Int): Cursor {
        val (r, c) = clue.cells().firstOrNull { empty(letters, cols, it) } ?: (clue.row to clue.col)
        return Cursor(r, c, clue.across)
    }

    /** Resuming: the saved cursor when it is still on a white square, else the first unfinished clue. */
    fun resume(p: Puzzle, letters: List<Char>, saved: Cursor?): Cursor {
        if (saved != null && saved.row in 0 until p.rows && saved.col in 0 until p.cols && !p.isBlack(saved.row, saved.col)) {
            val dirOk = p.clueAt(saved.row, saved.col, saved.across) != null
            return if (dirOk) saved else saved.copy(across = !saved.across)
        }
        val list = ordered(p)
        val clue = list.firstOrNull { !isDone(it, letters, p.cols) } ?: list.firstOrNull() ?: return Cursor(0, 0, true)
        return goTo(clue, letters, p.cols)
    }

    /** The next clue after [from] (in reading order, wrapping) that still has an empty square; null when the grid is full. */
    fun nextUnfinished(p: Puzzle, letters: List<Char>, from: Clue?): Clue? {
        val list = ordered(p)
        val start = list.indexOf(from)
        for (k in 1..list.size) {
            val c = list[(start + k).mod(list.size)]
            if (!isDone(c, letters, p.cols)) return c
        }
        return null
    }

    /** Where the cursor goes once a letter was typed at [cur] ([letters] already holds it; [wasFilled]: the square had
     *  a letter before, i.e. a correction). The next empty square of the word; else its first hole; a full word sends
     *  to the next unfinished clue — except a correction inside a full word, which just steps to the next square. */
    fun afterType(p: Puzzle, letters: List<Char>, cur: Cursor, wasFilled: Boolean): Cursor {
        val clue = clueOf(p, cur) ?: return cur
        val cells = clue.cells()
        val i = cells.indexOf(cur.row to cur.col)
        cells.drop(i + 1).firstOrNull { empty(letters, p.cols, it) }?.let { return Cursor(it.first, it.second, clue.across) }
        cells.take(i).firstOrNull { empty(letters, p.cols, it) }?.let {
            // A hole earlier in the word, but the end of the word not reached yet while correcting: next square.
            if (wasFilled && i < cells.lastIndex) return Cursor(cells[i + 1].first, cells[i + 1].second, clue.across)
            return Cursor(it.first, it.second, clue.across)
        }
        // The word is full.
        if (wasFilled && i < cells.lastIndex) return Cursor(cells[i + 1].first, cells[i + 1].second, clue.across)
        val next = nextUnfinished(p, letters, clue) ?: return if (i < cells.lastIndex) Cursor(cells[i + 1].first, cells[i + 1].second, clue.across) else cur
        return goTo(next, letters, p.cols)
    }

    /** ⌫: clears the current square if it has a letter; else steps back one square — across to the previous word's
     *  last square at a word's start — and clears that one. Returns the new cursor and the index to clear (or null). */
    fun erase(p: Puzzle, letters: List<Char>, cur: Cursor): Pair<Cursor, Int?> {
        val here = cur.row * p.cols + cur.col
        if (letters[here] in 'A'..'Z') return cur to here
        val clue = clueOf(p, cur) ?: return cur to null
        val cells = clue.cells()
        val i = cells.indexOf(cur.row to cur.col)
        val target: Cursor = if (i > 0) {
            Cursor(cells[i - 1].first, cells[i - 1].second, clue.across)
        } else {
            val list = ordered(p)
            val prev = list[(list.indexOf(clue) - 1).mod(list.size)]
            val last = prev.cells().last()
            Cursor(last.first, last.second, prev.across)
        }
        val index = target.row * p.cols + target.col
        return target to (if (letters[index] in 'A'..'Z') index else null)
    }

    /** Wrong letters (indices) among those typed. */
    fun errors(p: Puzzle, letters: List<Char>): Set<Int> =
        letters.indices.filter { i -> letters[i] in 'A'..'Z' && letters[i] != p.solution[i / p.cols][i % p.cols] }.toSet()

    fun isFull(p: Puzzle, letters: List<Char>): Boolean =
        letters.indices.all { i -> p.solution[i / p.cols][i % p.cols] == '#' || letters[i] in 'A'..'Z' }

    fun isSolved(p: Puzzle, letters: List<Char>): Boolean =
        letters.indices.all { i -> val s = p.solution[i / p.cols][i % p.cols]; s == '#' || letters[i] == s }

    /** The top bar's status: « ✓ terminée », « ✓ terminée avec aide », « solution affichée », « Grille pleine · 3 erreurs »
     *  or the share filled. */
    fun statusText(completed: Boolean, meta: PlayMeta, full: Boolean, errorCount: Int, share: Float): String = when {
        completed && meta.shown -> "solution affichée"
        completed && meta.helps > 0 -> "✓ terminée avec aide"
        completed -> "✓ terminée"
        full && errorCount > 0 -> "Grille pleine · $errorCount ${if (errorCount == 1) "erreur" else "erreurs"}"
        else -> "${(share * 100).toInt()} %"
    }

    /** The label of a grid in the lists (finished ones only). */
    fun finishedLabel(meta: PlayMeta): String = when {
        meta.shown -> "solution affichée"
        meta.helps > 0 -> "✓ terminée avec aide"
        else -> "✓ terminée"
    }

    /** « 4 horiz. · Fleuve de Nantes (5) ». */
    fun clueLine(clue: Clue): String = "${clue.number} ${if (clue.across) "horiz." else "vert."} · ${clue.text.ifBlank { "(sans définition)" }} (${clue.length})"

    // ---- Grid numbers and the daily grid ----

    private val NUMBERED = Regex("^Grille n°(\\d+)$")

    /** The number for the next generated grid: the highest existing « Grille n°N » + 1 (a deletion never reuses one). */
    fun nextGridNumber(titles: List<String>): Int = (titles.mapNotNull { NUMBERED.find(it)?.groupValues?.get(1)?.toIntOrNull() }.maxOrNull() ?: 0) + 1

    const val DAILY_SOURCE = "Du jour"

    /** The daily grid's seed: the same day always gives the same grid. */
    fun dailySeed(day: LocalDate): Long = day.year * 10_000L + day.monthValue * 100L + day.dayOfMonth

    /** The daily grid's size (7 to 9), from its seed. */
    fun dailySize(day: LocalDate): Int = 7 + (dailySeed(day) % 3).toInt()

    fun isDailyOf(source: String, createdAt: String, day: LocalDate) = source == DAILY_SOURCE && createdAt.take(10) == day.toString()
}

// ---- Cleaning the clues at load ----

object ClueFilter {
    private val WEAK_STARTS = listOf("famille", "genre de", "ancienne monnaie")

    /** Lower case, no accents, Œ/Æ spelled out. */
    fun fold(s: String): String =
        Normalizer.normalize(s.lowercase().replace("œ", "oe").replace("æ", "ae"), Normalizer.Form.NFD).replace(Regex("\\p{Mn}+"), "")

    /** False for a clue that gives its answer away (contains its first 5 letters; a short answer: as a whole word), or
     *  that starts with « Famille », « Genre de », « Ancienne monnaie » (taxonomy and coins nobody knows). */
    fun keep(word: String, clue: String): Boolean {
        if (clue.isBlank()) return false
        val c = fold(clue)
        val w = fold(word)
        if (WEAK_STARTS.any { c.startsWith(it) }) return false
        return if (w.length >= 5) !c.contains(w.take(5))
        else !Regex("(^|[^a-z])${Regex.escape(w)}([^a-z]|$)").containsMatchIn(c)
    }
}
