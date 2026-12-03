package com.akashicrecords.crossword

import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.CrosswordGame
import com.akashicrecords.journaux.ConfirmDelete
import com.akashicrecords.journaux.datePart
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

// Mots croisés in the new look (« Style de l'app » = Nouveau; Classique = CrosswordScreen.kt): black and white like a
// newspaper page. Same features as the classic screens: new grid (generated), continue the grid in progress,
// import a .ipuz, the list of grids with their progress, delete; playing: tap a square (again = other direction),
// the clue in a black bar right above the keyboard (‹ › previous / next), Vérifier, Une lettre, Le mot, Solution,
// progress saved as you type. Nothing is drawn over the grid.

private val TODAY = DateTimeFormatter.ofPattern("EEEE d MMMM", Locale.FRENCH)
private val ROW_DATE = DateTimeFormatter.ofPattern("EEE d MMM", Locale.FRENCH)

@Composable
internal fun GameListNew(db: AkashicDatabase, onOpen: (Int) -> Unit, onExit: () -> Unit) {
    BackHandler(onBack = onExit)
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var games by remember { mutableStateOf<List<CrosswordGame>?>(null) }
    var version by remember { mutableStateOf(0) }
    var generating by remember { mutableStateOf(false) }
    var deleting by remember { mutableStateOf<CrosswordGame?>(null) }

    LaunchedEffect(version) {
        games = withContext(Dispatchers.IO) {
            val dao = db.crosswordGameDao()
            // Grids made before they were numbered were called "Grille 9×9": they get their number, in creation order.
            val all = dao.getAll()
            val old = Regex("^Grille \\d+×\\d+$")
            if (all.any { old.matches(it.Title) }) {
                all.sortedBy { it.CreatedAt }.forEachIndexed { i, g ->
                    if (old.matches(g.Title)) dao.update(g.copy(Title = "Grille n°${i + 1}"))
                }
                dao.getAll()
            } else all
        }
    }

    // A generated grid is named by its number ("Grille n°12"); an imported one keeps its own title.
    suspend fun save(puzzle: Puzzle, source: String, title: String? = null): Int = withContext(Dispatchers.IO) {
        val now = nowIso()
        val name = title ?: "Grille n°${db.crosswordGameDao().getAll().size + 1}"
        db.crosswordGameDao().add(
            CrosswordGame(
                Title = name, Source = source, PuzzleJson = puzzle.toJson(),
                Progress = puzzle.solution.joinToString("\n") { row -> row.map { if (it == '#') '#' else '.' }.joinToString("") },
                CreatedAt = now, UpdatedAt = now, CompletedAt = null,
            ),
        ).toInt()
    }

    fun newGrid() {
        if (generating) return
        generating = true
        val size = (7..9).random()
        scope.launch {
            val puzzle = withContext(Dispatchers.Default) {
                val words = WordList.load(context)
                // Words of the last 15 grids are left out, so the next ones do not repeat them.
                val recent = withContext(Dispatchers.IO) { db.crosswordGameDao().latestPuzzles(15) }
                    .flatMap { runCatching { Puzzle.fromJson(it).clues.map { c -> c.answer } }.getOrDefault(emptyList()) }.toSet()
                Generator.generate(words, size, avoid = recent)
            }
            val id = save(puzzle, "Générée")
            generating = false
            onOpen(id)
        }
    }

    val importer = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            val result = withContext(Dispatchers.IO) {
                runCatching {
                    val name = uri.lastPathSegment?.substringAfterLast('/')?.substringBeforeLast('.') ?: "Grille importée"
                    val text = context.contentResolver.openInputStream(uri)!!.use { it.readBytes().decodeToString() }
                    Ipuz.parse(text, name).also { require(it.clues.isNotEmpty()) { "aucune définition dans ce fichier" } } to name
                }
            }
            result.onSuccess { (puzzle, name) -> onOpen(save(puzzle, "Importée", title = puzzle.title.ifBlank { name })) }
                .onFailure { Toast.makeText(context, "Fichier illisible (.ipuz attendu) : ${it.message}", Toast.LENGTH_LONG).show() }
        }
    }

    com.akashicrecords.TintBottomBar(CrosswordStyles) // the bottom bar in the crossword's colours
    ProvideSectionStyle(CrosswordStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val list = games
        val current = list?.firstOrNull { it.CompletedAt == null }
        val label = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, fontWeight = FontWeight.Black, letterSpacing = 0.14.em, color = s.ink)
        LazyColumn(Modifier.fillMaxSize().background(s.page), contentPadding = PaddingValues(horizontal = s.pageInsetStart)) {
            item {
                TextAction("‹ Jeux", onClick = onExit, color = s.inkMuted, modifier = Modifier.offset(x = -g).padding(top = g * 0.5f))
                Text("Mots croisés", style = s.displayText(34.sp).copy(fontWeight = FontWeight.SemiBold))
                // The double rule under the masthead.
                Spacer(Modifier.height(g * 0.75f))
                HorizontalDivider(color = s.ink, thickness = 1.dp)
                Spacer(Modifier.height(2.dp))
                HorizontalDivider(color = s.ink, thickness = 1.dp)
                Row(Modifier.fillMaxWidth().padding(vertical = g * 1.75f)) {
                    Text(LocalDate.now().format(TODAY).uppercase(), style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.inkMuted), modifier = Modifier.weight(1f))
                    val done = list.orEmpty().count { it.CompletedAt != null }
                    if (done > 0) Text(if (done == 1) "1 terminée" else "$done terminées", style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.inkMuted))
                }
                // The grid in progress (the newspaper's « grille du jour » box), or a new one.
                Column(
                    Modifier.fillMaxWidth().border(2.dp, s.ink).clickable(enabled = current != null || !generating) {
                        if (current != null) onOpen(current.Id) else newGrid()
                    }.padding(g * 2.25f),
                    verticalArrangement = Arrangement.spacedBy(g * 0.75f),
                ) {
                    Text(if (current != null) "EN COURS" else "NOUVELLE GRILLE", style = label)
                    if (current != null) {
                        val p = remember(current.Id) { runCatching { Puzzle.fromJson(current.PuzzleJson) }.getOrNull() }
                        Text(
                            listOfNotNull(current.Title, p?.let { "${it.cols}×${it.rows}" }).joinToString(" · "),
                            style = s.displayText(24.sp).copy(fontWeight = FontWeight.SemiBold),
                            maxLines = 2, overflow = TextOverflow.Ellipsis,
                        )
                        Text("commencée · ${(Thumbnail.filled(current.Progress) * 100).toInt()} %", style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.inkMuted))
                    } else {
                        Text(if (generating) "Création…" else "Une grille de 7 à 9 cases, tirée au hasard", style = s.displayText(20.sp))
                    }
                }
                Spacer(Modifier.height(g * 1.5f))
                Row(horizontalArrangement = Arrangement.spacedBy(g), verticalAlignment = Alignment.CenterVertically) {
                    PillButton(if (generating) "Création…" else "Nouvelle grille", onClick = { newGrid() }, enabled = !generating)
                    PillButton("Importer (.ipuz)", onClick = { importer.launch(arrayOf("*/*")) }, primary = false)
                    if (generating) CircularProgressIndicator(Modifier.size(22.dp), color = s.ink, strokeWidth = 2.dp)
                }
                Text("ARCHIVES", style = label, modifier = Modifier.padding(top = g * 3, bottom = g))
            }
            when {
                list == null -> {}
                list.isEmpty() -> item {
                    Text("Aucune grille pour l'instant : touche « Nouvelle grille ».", style = s.bodyText(s.inkMuted))
                }
                else -> items(list, key = { it.Id }) { game -> ArchiveRow(game, onOpen = { onOpen(game.Id) }, onDelete = { deleting = game }) }
            }
            item {
                Text(
                    "Définitions : Akashic et Wiktionnaire (contributeurs du Wiktionnaire, licence CC BY-SA).",
                    style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = s.inkFaint),
                    modifier = Modifier.padding(vertical = g * 2),
                )
            }
        }
    }

    deleting?.let { game -> ProvideSectionStyle(CrosswordStyles) {
        ConfirmDelete("la grille « ${game.Title} »", onConfirm = {
            deleting = null
            scope.launch { withContext(Dispatchers.IO) { db.crosswordGameDao().deleteById(game.Id) }; version++ }
        }, onDismiss = { deleting = null })
    } }
}

/** A line of the archives: « Lun. 30 nov. · Grille n°12 · 9×9 », then ✓ or how far along, and ✕. */
@Composable
private fun ArchiveRow(game: CrosswordGame, onOpen: () -> Unit, onDelete: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val puzzle = remember(game.Id) { runCatching { Puzzle.fromJson(game.PuzzleJson) }.getOrNull() }
    val date = datePart(game.CreatedAt)?.format(ROW_DATE)?.replaceFirstChar { it.uppercase() }
    Column {
        Row(Modifier.fillMaxWidth().clickable(onClick = onOpen).padding(vertical = g * 1.25f), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(
                    listOfNotNull(game.Title, puzzle?.let { "${it.cols}×${it.rows}" }).joinToString(" · "),
                    style = TextStyle(fontFamily = s.base.body, fontSize = 15.sp, color = s.ink), maxLines = 1, overflow = TextOverflow.Ellipsis,
                )
                val sub = listOfNotNull(date, game.Source.takeIf { it != "Générée" }?.lowercase()).joinToString(" · ")
                if (sub.isNotEmpty()) Text(sub, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted))
            }
            Text(
                if (game.CompletedAt != null) "✓ terminée" else "${(Thumbnail.filled(game.Progress) * 100).toInt()} %",
                style = TextStyle(fontFamily = s.base.body, fontSize = 14.sp, color = s.inkMuted),
            )
            TextAction("✕", onClick = onDelete, color = s.inkFaint)
        }
        HorizontalDivider(color = s.divider)
    }
}

// ---- Playing a grid ----

@Composable
internal fun PlayingNew(db: AkashicDatabase, game: CrosswordGame, puzzle: Puzzle, onBack: () -> Unit) {
    val context = LocalContext.current
    val rows = puzzle.rows
    val cols = puzzle.cols
    // Letters typed, row-major ('.' = empty).
    val letters = remember(game.Id) {
        val saved = game.Progress.split('\n')
        mutableStateListOf<Char>().apply {
            for (r in 0 until rows) for (c in 0 until cols) {
                val ch = saved.getOrNull(r)?.getOrNull(c) ?: '.'
                add(if (puzzle.isBlack(r, c)) '#' else if (ch in 'A'..'Z') ch else '.')
            }
        }
    }
    fun at(r: Int, c: Int) = letters[r * cols + c]
    val firstClue = puzzle.clues.minByOrNull { it.number * 2 + if (it.across) 0 else 1 }
    var row by remember(game.Id) { mutableStateOf(firstClue?.row ?: 0) }
    var col by remember(game.Id) { mutableStateOf(firstClue?.col ?: 0) }
    var across by remember(game.Id) { mutableStateOf(firstClue?.across ?: true) }
    var wrong by remember(game.Id) { mutableStateOf<Set<Int>>(emptySet()) }
    var completed by remember(game.Id) { mutableStateOf(game.CompletedAt != null) }
    var revealAll by remember { mutableStateOf(false) }

    val clue = puzzle.clueAt(row, col, across) ?: puzzle.clueAt(row, col, !across)
    val wordCells = clue?.cells()?.toSet() ?: emptySet()
    val ordered = remember(puzzle) { puzzle.clues.sortedWith(compareBy({ !it.across }, { it.number })) }

    // Progress saved shortly after each change; the grid is finished when every letter is right.
    val progress = (0 until rows).joinToString("\n") { r -> (0 until cols).map { c -> at(r, c) }.joinToString("") }
    LaunchedEffect(progress) {
        delay(400)
        val solved = (0 until rows).all { r -> (0 until cols).all { c -> puzzle.isBlack(r, c) || at(r, c) == puzzle.letter(r, c) } }
        if (solved && !completed) {
            completed = true
            Toast.makeText(context, "Bravo, grille terminée !", Toast.LENGTH_LONG).show()
        }
        withContext(Dispatchers.IO) {
            db.crosswordGameDao().update(
                game.copy(Progress = progress, UpdatedAt = nowIso(), CompletedAt = if (solved) game.CompletedAt ?: nowIso() else null),
            )
        }
    }

    fun select(r: Int, c: Int) {
        if (puzzle.isBlack(r, c)) return
        if (r == row && c == col) {
            if (puzzle.clueAt(r, c, !across) != null) across = !across
        } else {
            row = r; col = c
            if (puzzle.clueAt(r, c, across) == null) across = !across
        }
    }
    fun goTo(target: Clue) {
        across = target.across
        // The first empty square of the word, else its start.
        val (r, c) = target.cells().firstOrNull { (r, c) -> at(r, c) == '.' } ?: (target.row to target.col)
        row = r; col = c
    }
    fun type(ch: Char) {
        letters[row * cols + col] = ch
        wrong = wrong - (row * cols + col)
        val cells = clue?.cells() ?: return
        val i = cells.indexOf(row to col)
        cells.getOrNull(i + 1)?.let { (r, c) -> row = r; col = c }
    }
    fun erase() {
        val index = row * cols + col
        if (letters[index] != '.') { letters[index] = '.'; return }
        val cells = clue?.cells() ?: return
        val i = cells.indexOf(row to col)
        cells.getOrNull(i - 1)?.let { (r, c) -> row = r; col = c; letters[r * cols + c] = '.' }
    }

    com.akashicrecords.TintBottomBar(CrosswordStyles) // the bottom bar in the crossword's colours
    ProvideSectionStyle(CrosswordStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val wordTint = s.swatches.getOrNull(0) ?: s.chip
        val wrongInk = s.swatches.getOrNull(1) ?: s.accentInk
        Column(Modifier.fillMaxSize().background(s.page)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = g, vertical = g * 0.5f), verticalAlignment = Alignment.CenterVertically) {
                TextAction("‹ Grilles", onClick = onBack, color = s.inkMuted)
                Text(
                    game.Title, style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.inkMuted),
                    maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f),
                )
                Text(
                    if (completed) "✓ terminée" else "${(Thumbnail.filled(progress) * 100).toInt()} %",
                    style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, fontWeight = if (completed) FontWeight.SemiBold else FontWeight.Normal, color = if (completed) s.ink else s.inkMuted),
                    modifier = Modifier.padding(end = g),
                )
            }

            // The grid takes what the clue, the helps and the keyboard leave: it shrinks on a short screen instead of
            // pushing the keyboard (and its ⌫) off the bottom.
            BoxWithConstraints(Modifier.fillMaxWidth().weight(1f).padding(horizontal = g * 2), contentAlignment = Alignment.Center) {
                val cell = minOf((maxWidth - 4.dp) / cols, (maxHeight - 4.dp) / rows, 52.dp)
                Column(Modifier.border(2.dp, s.outline).padding(2.dp)) {
                    for (r in 0 until rows) Row {
                        for (c in 0 until cols) {
                            val black = puzzle.isBlack(r, c)
                            val index = r * cols + c
                            val selected = r == row && c == col
                            val inWord = (r to c) in wordCells
                            Box(
                                Modifier.size(cell)
                                    .background(
                                        when {
                                            black -> s.deep
                                            selected -> s.accentSoft
                                            inWord -> wordTint
                                            else -> s.card
                                        },
                                    )
                                    .border(0.5.dp, s.rule)
                                    .clickable(enabled = !black) { select(r, c) },
                            ) {
                                puzzle.numbers[r to c]?.let { n ->
                                    Text("$n", style = TextStyle(fontFamily = s.base.body, fontSize = 10.sp, color = s.inkMuted), modifier = Modifier.padding(start = 2.dp))
                                }
                                val ch = letters[index]
                                if (!black && ch != '.') {
                                    Text(
                                        ch.toString(),
                                        style = TextStyle(
                                            fontFamily = s.base.body, fontSize = (cell.value * 0.5f).sp, fontWeight = FontWeight.Bold,
                                            color = if (index in wrong) wrongInk else s.ink, textAlign = TextAlign.Center,
                                        ),
                                        modifier = Modifier.align(Alignment.Center),
                                    )
                                }
                            }
                        }
                    }
                }
            }

            // Help
            Row(Modifier.fillMaxWidth().padding(horizontal = g, vertical = g * 0.5f), horizontalArrangement = Arrangement.SpaceEvenly) {
                TextAction("Vérifier", onClick = {
                    wrong = letters.indices.filter { i -> letters[i] in 'A'..'Z' && letters[i] != puzzle.solution[i / cols][i % cols] }.toSet()
                    Toast.makeText(context, if (wrong.isEmpty()) "Aucune erreur" else "${wrong.size} lettre(s) fausse(s)", Toast.LENGTH_SHORT).show()
                })
                TextAction("Une lettre", onClick = { type(puzzle.letter(row, col)) })
                TextAction("Le mot", onClick = { clue?.cells()?.forEach { (r, c) -> letters[r * cols + c] = puzzle.letter(r, c) } })
                TextAction("Solution", onClick = { revealAll = true }, color = s.inkMuted)
            }

            // Current clue, right above the keyboard, with the previous / next one.
            Row(Modifier.fillMaxWidth().background(s.bar).padding(horizontal = g * 0.5f), verticalAlignment = Alignment.CenterVertically) {
                TextAction("‹", onClick = {
                    val i = ordered.indexOf(clue)
                    ordered.getOrNull(if (i <= 0) ordered.lastIndex else i - 1)?.let(::goTo)
                }, color = s.onPhoto, size = 20.sp)
                Text(
                    buildClue(clue),
                    style = TextStyle(fontFamily = s.base.body, fontSize = 15.sp, lineHeight = 20.sp, color = s.onPhoto),
                    modifier = Modifier.weight(1f).padding(vertical = g * 1.5f), maxLines = 3, overflow = TextOverflow.Ellipsis,
                )
                TextAction("›", onClick = {
                    val i = ordered.indexOf(clue)
                    ordered.getOrNull(if (i < 0 || i >= ordered.lastIndex) 0 else i + 1)?.let(::goTo)
                }, color = s.onPhoto, size = 20.sp)
            }

            KeyboardNew(onLetter = ::type, onErase = ::erase)
        }
    }

    if (revealAll) ProvideSectionStyle(CrosswordStyles) {
        AlertDialog(
            onDismissRequest = { revealAll = false },
            title = { Text("Afficher la solution ?") },
            text = { Text("Toute la grille sera remplie.") },
            confirmButton = {
                TextButton(onClick = {
                    revealAll = false
                    for (r in 0 until rows) for (c in 0 until cols) if (!puzzle.isBlack(r, c)) letters[r * cols + c] = puzzle.letter(r, c)
                }) { Text("Afficher") }
            },
            dismissButton = { TextButton(onClick = { revealAll = false }) { Text("Annuler") } },
        )
    }
}

/** « 4 horiz. · Fleuve de Nantes (5) », the number and direction in bold. */
private fun buildClue(clue: Clue?) = androidx.compose.ui.text.buildAnnotatedString {
    if (clue == null) return@buildAnnotatedString
    pushStyle(androidx.compose.ui.text.SpanStyle(fontWeight = FontWeight.Bold))
    append("${clue.number} ${if (clue.across) "horiz." else "vert."}")
    pop()
    append(" · ")
    append(clue.text.ifBlank { "(sans définition)" })
    append(" (${clue.length})")
}

// A–Z keyboard (AZERTY), as the classic one: crosswords have no accents, the grid keeps the screen.
@Composable
private fun KeyboardNew(onLetter: (Char) -> Unit, onErase: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val rows = listOf("AZERTYUIOP", "QSDFGHJKLM", "WXCVBN")
    Column(Modifier.fillMaxWidth().background(s.pageAlt).padding(horizontal = g * 0.5f, vertical = g)) {
        rows.forEachIndexed { i, keys ->
            Row(Modifier.fillMaxWidth().padding(vertical = 3.dp), horizontalArrangement = Arrangement.Center) {
                keys.forEach { k -> KeyNew(k.toString(), Modifier.weight(1f)) { onLetter(k) } }
                if (i == rows.lastIndex) KeyNew("⌫  Effacer", Modifier.weight(4f), strong = true) { onErase() }
            }
        }
    }
}

@Composable
private fun KeyNew(label: String, modifier: Modifier, strong: Boolean = false, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Box(
        modifier.padding(horizontal = 2.5.dp).height(46.dp).clip(RoundedCornerShape(5.dp))
            .background(if (strong) s.deepRaised else s.card).clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(label, style = TextStyle(fontFamily = s.base.body, fontSize = 17.sp, fontWeight = FontWeight.Medium, color = if (strong) s.deepRaisedInk else s.ink))
    }
}
