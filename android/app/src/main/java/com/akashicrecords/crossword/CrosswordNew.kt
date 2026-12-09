package com.akashicrecords.crossword

import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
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
import androidx.compose.ui.text.style.TextDecoration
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

    // The day's grid, made on the first open of the day (« Création… » meanwhile).
    LaunchedEffect(Unit) {
        if (CrosswordGames.ensureDaily(db, context, onMaking = { generating = true })) version++
        generating = false
    }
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

    // One button: the size (7 to 9) is picked at random.
    fun newGrid() {
        if (generating) return
        generating = true
        scope.launch {
            val id = CrosswordGames.generate(db, context)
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
            result.onSuccess { (puzzle, name) -> onOpen(CrosswordGames.save(db, puzzle, "Importée", title = puzzle.title.ifBlank { name })) }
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
                if (game.CompletedAt != null) CrosswordLogic.finishedLabel(PlayMeta.read(game.PuzzleJson)) else "${(Thumbnail.filled(game.Progress) * 100).toInt()} %",
                style = TextStyle(fontFamily = s.base.body, fontSize = 14.sp, color = s.inkMuted),
            )
            TextAction("✕", onClick = onDelete, color = s.inkFaint, modifier = Modifier.widthIn(min = 48.dp))
        }
        HorizontalDivider(color = s.divider)
    }
}

// ---- Playing a grid ----

@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
internal fun PlayingNew(db: AkashicDatabase, game: CrosswordGame, puzzle: Puzzle, onBack: () -> Unit) {
    val context = LocalContext.current
    val state = rememberCrosswordState(db, game, puzzle)
    val rows = puzzle.rows
    val cols = puzzle.cols
    var revealAll by remember { mutableStateOf(false) }
    var showClues by remember { mutableStateOf(false) }

    com.akashicrecords.TintBottomBar(CrosswordStyles) // the bottom bar in the crossword's colours
    ProvideSectionStyle(CrosswordStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        if (showClues) {
            ClueListScreen(state, page = s.page, ink = s.ink, muted = s.inkMuted, onClose = { showClues = false }, font = s.base.body)
            return@ProvideSectionStyle
        }
        val clue = state.clue
        val wordCells = state.wordCells
        val cursor = state.cursor
        val wordTint = s.swatches.getOrNull(0) ?: s.chip
        val wrongInk = s.swatches.getOrNull(1) ?: s.accentInk
        Column(Modifier.fillMaxSize().background(s.page)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = g, vertical = g * 0.5f), verticalAlignment = Alignment.CenterVertically) {
                TextAction("‹ Grilles", onClick = onBack, color = s.inkMuted)
                Text(
                    game.Title, style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.inkMuted),
                    maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f),
                )
                val completed = state.completed
                Text(
                    state.status,
                    style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, fontWeight = if (completed) FontWeight.SemiBold else FontWeight.Normal, color = if (completed) s.ink else s.inkMuted),
                    maxLines = 1, modifier = Modifier.padding(end = g),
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
                            val selected = r == cursor.row && c == cursor.col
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
                                    .clickable(enabled = !black) { state.select(r, c) },
                            ) {
                                puzzle.numbers[r to c]?.let { n ->
                                    Text("$n", style = TextStyle(fontFamily = s.base.body, fontSize = 10.sp, color = s.inkMuted), modifier = Modifier.padding(start = 2.dp))
                                }
                                val ch = state.letters[index]
                                if (!black && ch != '.') {
                                    val isWrong = index in state.wrong
                                    Text(
                                        ch.toString(),
                                        style = TextStyle(
                                            fontFamily = s.base.body, fontSize = (cell.value * 0.5f).sp, fontWeight = FontWeight.Bold,
                                            color = if (isWrong) wrongInk else s.ink, textAlign = TextAlign.Center,
                                            // Wrong letters: coloured and underlined (not by colour alone).
                                            textDecoration = if (isWrong) TextDecoration.Underline else null,
                                        ),
                                        modifier = Modifier.align(Alignment.Center),
                                    )
                                }
                            }
                        }
                    }
                }
            }

            // Help: five actions sharing the width by the length of their label.
            Row(Modifier.fillMaxWidth().padding(horizontal = g * 0.5f, vertical = g * 0.5f)) {
                HelpActionNew("Vérifier") {
                    val n = state.check()
                    Toast.makeText(context, if (n == 0) "Aucune erreur" else "$n lettre(s) fausse(s)", Toast.LENGTH_SHORT).show()
                }
                HelpActionNew("Une lettre", onClick = state::revealLetter)
                HelpActionNew("Le mot", onClick = state::revealWord)
                HelpActionNew("Définitions") { showClues = true }
                HelpActionNew("Solution", color = s.inkMuted) { revealAll = true }
            }

            // Current clue, right above the keyboard, with the previous / next one; a tap on it lists every clue, a
            // long press shows one of its letters.
            Row(Modifier.fillMaxWidth().background(s.bar).padding(horizontal = g * 0.5f), verticalAlignment = Alignment.CenterVertically) {
                TextAction("‹", onClick = state::previousClue, color = s.onPhoto, size = 20.sp, modifier = Modifier.widthIn(min = 48.dp))
                Text(
                    buildClue(clue),
                    style = TextStyle(fontFamily = s.base.body, fontSize = 15.sp, lineHeight = 20.sp, color = s.onPhoto),
                    modifier = Modifier.weight(1f).combinedClickable(onClick = { showClues = true }, onLongClick = state::revealOneInClue)
                        .padding(vertical = g * 1.5f),
                    maxLines = 3, overflow = TextOverflow.Ellipsis,
                )
                TextAction("›", onClick = state::nextClue, color = s.onPhoto, size = 20.sp, modifier = Modifier.widthIn(min = 48.dp))
            }

            KeyboardNew(onLetter = state::type, onErase = state::erase)
        }
    }

    if (revealAll) ProvideSectionStyle(CrosswordStyles) {
        AlertDialog(
            onDismissRequest = { revealAll = false },
            title = { Text("Afficher la solution ?") },
            text = { Text("Toute la grille sera remplie (elle ne comptera pas comme gagnée).") },
            confirmButton = {
                TextButton(onClick = { revealAll = false; state.revealAll() }) { Text("Afficher") }
            },
            dismissButton = { TextButton(onClick = { revealAll = false }) { Text("Annuler") } },
        )
    }
}

@Composable
private fun RowScope.HelpActionNew(label: String, color: androidx.compose.ui.graphics.Color = LocalSectionStyle.current.accentInk, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Box(
        Modifier.weight(label.length + 2f).heightIn(min = 48.dp).clip(s.pillShape).clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(label, style = TextStyle(fontFamily = s.base.body, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, color = color), maxLines = 1)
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
        modifier.padding(horizontal = 2.5.dp).height(54.dp).clip(RoundedCornerShape(5.dp))
            .background(if (strong) s.deepRaised else s.card).clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(label, style = TextStyle(fontFamily = s.base.body, fontSize = 17.sp, fontWeight = FontWeight.Medium, color = if (strong) s.deepRaisedInk else s.ink))
    }
}
