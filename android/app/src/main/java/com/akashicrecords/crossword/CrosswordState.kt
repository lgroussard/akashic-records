package com.akashicrecords.crossword

import android.content.Context
import android.widget.Toast
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.CrosswordGame
import com.akashicrecords.journaux.nowIso
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.sync.withLock
import java.time.LocalDate

// One play state for both looks (CrosswordScreen.kt = Classique, CrosswordNew.kt = Nouveau draw it): the letters, the
// wrong ones marked by « Vérifier », the cursor, the helps used, the finish and the saving. The moves themselves are
// CrosswordLogic's (unit-tested).
class CrosswordState(val puzzle: Puzzle, private val game: CrosswordGame) {
    val rows = puzzle.rows
    val cols = puzzle.cols
    val ordered: List<Clue> = CrosswordLogic.ordered(puzzle)

    /** Letters typed, row-major ('.' = empty, '#' = black). */
    val letters = mutableStateListOf<Char>().apply {
        val saved = game.Progress.split('\n')
        for (r in 0 until rows) for (c in 0 until cols) {
            val ch = saved.getOrNull(r)?.getOrNull(c) ?: '.'
            add(if (puzzle.isBlack(r, c)) '#' else if (ch in 'A'..'Z') ch else '.')
        }
    }
    private val startMeta = PlayMeta.read(game.PuzzleJson)
    var cursor by mutableStateOf(CrosswordLogic.resume(puzzle, letters, startMeta.cursor))
        private set
    var wrong by mutableStateOf<Set<Int>>(emptySet())
        private set
    var meta by mutableStateOf(startMeta)
        private set
    var completedAt by mutableStateOf(game.CompletedAt)
        private set
    /** Bumped on every change worth saving (the save waits 400 ms after the last one, or the screen is left). */
    var version by mutableStateOf(0)
        private set
    private var dirty = false

    /** Called once when the grid gets solved by the player (not by « Solution »): the « Bravo ». */
    var onSolved: (withHelp: Boolean) -> Unit = {}

    val clue: Clue? get() = CrosswordLogic.clueOf(puzzle, cursor)
    val wordCells: Set<Pair<Int, Int>> get() = clue?.cells()?.toSet() ?: emptySet()
    val completed: Boolean get() = completedAt != null
    val progress: String get() = (0 until rows).joinToString("\n") { r -> (0 until cols).map { c -> letters[r * cols + c] }.joinToString("") }

    fun isDone(c: Clue) = CrosswordLogic.isDone(c, letters, cols)

    /** The top bar's status (« 64 % », « Grille pleine · 3 erreurs », « ✓ terminée avec aide »…). */
    val status: String get() {
        val full = CrosswordLogic.isFull(puzzle, letters)
        val errors = if (full) CrosswordLogic.errors(puzzle, letters).size else 0
        return CrosswordLogic.statusText(completed, meta, full, errors, Thumbnail.filled(progress))
    }

    private fun changed() {
        dirty = true
        version++
        val solved = CrosswordLogic.isSolved(puzzle, letters)
        if (solved && completedAt == null) {
            completedAt = nowIso()
            if (!meta.shown) onSolved(meta.helps > 0)
        } else if (!solved && completedAt != null) completedAt = null
    }

    private fun helped(shown: Boolean = meta.shown) { meta = meta.copy(helps = meta.helps + 1, shown = shown) }

    private fun set(index: Int, ch: Char) {
        letters[index] = ch
        wrong = wrong - index
    }

    fun select(r: Int, c: Int) {
        if (puzzle.isBlack(r, c)) return
        cursor = if (r == cursor.row && c == cursor.col) {
            if (puzzle.clueAt(r, c, !cursor.across) != null) cursor.copy(across = !cursor.across) else cursor
        } else {
            Cursor(r, c, if (puzzle.clueAt(r, c, cursor.across) == null) !cursor.across else cursor.across)
        }
    }

    fun goTo(target: Clue) { cursor = CrosswordLogic.goTo(target, letters, cols) }

    fun previousClue() {
        val i = ordered.indexOf(clue)
        ordered.getOrNull(if (i <= 0) ordered.lastIndex else i - 1)?.let(::goTo)
    }

    fun nextClue() {
        val i = ordered.indexOf(clue)
        ordered.getOrNull(if (i < 0 || i >= ordered.lastIndex) 0 else i + 1)?.let(::goTo)
    }

    fun type(ch: Char) {
        val index = cursor.row * cols + cursor.col
        val wasFilled = letters[index] in 'A'..'Z'
        set(index, ch)
        cursor = CrosswordLogic.afterType(puzzle, letters, cursor, wasFilled)
        changed()
    }

    fun erase() {
        val (next, clear) = CrosswordLogic.erase(puzzle, letters, cursor)
        cursor = next
        if (clear != null) { set(clear, '.'); changed() }
    }

    /** « Vérifier »: marks the wrong letters; returns how many. */
    fun check(): Int {
        wrong = CrosswordLogic.errors(puzzle, letters)
        helped()
        dirty = true
        version++
        return wrong.size
    }

    /** « Une lettre »: the current square's letter. */
    fun revealLetter() {
        helped()
        type(puzzle.letter(cursor.row, cursor.col))
    }

    /** « Le mot »: the current word. */
    fun revealWord() {
        val cells = clue?.cells() ?: return
        helped()
        cells.forEach { (r, c) -> set(r * cols + c, puzzle.letter(r, c)) }
        changed()
    }

    /** Long press on the clue: one letter of that word (its first empty or wrong square). */
    fun revealOneInClue() {
        val c = clue ?: return
        val cell = c.cells().firstOrNull { (r, col) -> letters[r * cols + col] != puzzle.letter(r, col) } ?: return
        helped()
        set(cell.first * cols + cell.second, puzzle.letter(cell.first, cell.second))
        changed()
    }

    /** « Solution »: the whole grid; not a win (no « Bravo », « solution affichée » in the lists). */
    fun revealAll() {
        helped(shown = true)
        for (r in 0 until rows) for (c in 0 until cols) if (!puzzle.isBlack(r, c)) set(r * cols + c, puzzle.letter(r, c))
        changed()
    }

    /** The row to write, or null when nothing changed since the last save (just opening a grid rewrites nothing). */
    fun takeChanges(): CrosswordGame? {
        if (!dirty) return null
        dirty = false
        val m = meta.copy(cursor = cursor)
        return game.copy(
            PuzzleJson = PlayMeta.write(game.PuzzleJson, m), Progress = progress, UpdatedAt = nowIso(), CompletedAt = completedAt,
        )
    }
}

/** The play state of [game], saved 400 ms after the last change and also when the screen is left or the app goes to
 *  the background (so the last letters are never lost). */
@Composable
fun rememberCrosswordState(db: AkashicDatabase, game: CrosswordGame, puzzle: Puzzle): CrosswordState {
    val context = LocalContext.current
    val state = remember(game.Id) { CrosswordState(puzzle, game) }
    state.onSolved = { withHelp ->
        Toast.makeText(context, if (withHelp) "Bravo, grille terminée (avec aide) !" else "Bravo, grille terminée !", Toast.LENGTH_LONG).show()
    }
    LaunchedEffect(state.version) {
        delay(400)
        state.takeChanges()?.let { row -> withContext(Dispatchers.IO) { db.crosswordGameDao().update(row) } }
    }
    fun flush() {
        val row = state.takeChanges() ?: return
        val app = context.applicationContext
        CoroutineScope(Dispatchers.IO + NonCancellable).launch {
            db.crosswordGameDao().update(row)
            com.akashicrecords.widgets.CrosswordWidget.refresh(app)
        }
    }
    val lifecycle = androidx.lifecycle.compose.LocalLifecycleOwner.current.lifecycle
    DisposableEffect(state, lifecycle) {
        val observer = androidx.lifecycle.LifecycleEventObserver { _, e -> if (e == androidx.lifecycle.Lifecycle.Event.ON_STOP) flush() }
        lifecycle.addObserver(observer)
        onDispose {
            lifecycle.removeObserver(observer)
            flush()
        }
    }
    return state
}

// ---- Creating grids (shared by both looks' lists) ----

object CrosswordGames {
    private fun emptyProgress(puzzle: Puzzle) =
        puzzle.solution.joinToString("\n") { row -> row.map { if (it == '#') '#' else '.' }.joinToString("") }

    /** Saves a new grid; a generated one is named by its number (« Grille n°12 », highest + 1), an imported one keeps
     *  its own [title]. */
    suspend fun save(db: AkashicDatabase, puzzle: Puzzle, source: String, title: String? = null): Int = withContext(Dispatchers.IO) {
        val now = nowIso()
        val dao = db.crosswordGameDao()
        val name = title ?: "Grille n°${CrosswordLogic.nextGridNumber(dao.getAll().map { it.Title })}"
        dao.add(
            CrosswordGame(
                Title = name, Source = source, PuzzleJson = puzzle.toJson(), Progress = emptyProgress(puzzle),
                CreatedAt = now, UpdatedAt = now, CompletedAt = null,
            ),
        ).toInt()
    }

    /** A new random grid (7 to 9 squares), the words of the last 15 grids left out. */
    suspend fun generate(db: AkashicDatabase, context: Context): Int {
        val size = (7..9).random()
        val puzzle = withContext(Dispatchers.Default) {
            val words = WordList.load(context)
            val recent = withContext(Dispatchers.IO) { db.crosswordGameDao().latestPuzzles(15) }
                .flatMap { runCatching { Puzzle.fromJson(it).clues.map { c -> c.answer } }.getOrDefault(emptyList()) }.toSet()
            Generator.generate(words, size, avoid = recent, preferred = WordList.preferred(context))
        }
        return save(db, puzzle, "Générée")
    }

    private val DAY = java.time.format.DateTimeFormatter.ofPattern("d MMMM", java.util.Locale.FRENCH)
    private val dailyLock = kotlinx.coroutines.sync.Mutex()

    /** The day's grid, made on the first open of the day: the date is its seed, so it is the same grid for the same day
     *  (no time budget, no words left out). [onMaking]: called when it has to be made. Returns true when one was. */
    suspend fun ensureDaily(
        db: AkashicDatabase, context: Context, day: LocalDate = LocalDate.now(), onMaking: () -> Unit = {},
    ): Boolean = dailyLock.withLock {
        val dao = db.crosswordGameDao()
        if (withContext(Dispatchers.IO) { dao.getAll() }.any { CrosswordLogic.isDailyOf(it.Source, it.CreatedAt, day) }) return@withLock false
        onMaking()
        val puzzle = withContext(Dispatchers.Default) { dailyPuzzle(WordList.load(context), WordList.preferred(context), day) }
        save(db, puzzle, CrosswordLogic.DAILY_SOURCE, title = "Grille du jour · ${day.format(DAY)}")
        true
    }

    fun dailyPuzzle(words: Map<String, String>, preferred: Set<String>, day: LocalDate): Puzzle =
        Generator.generate(
            words, CrosswordLogic.dailySize(day), preferred = preferred,
            seed = CrosswordLogic.dailySeed(day), attempts = 20, budgetMs = Long.MAX_VALUE,
        )
}
