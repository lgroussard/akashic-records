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
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.CrosswordGame
import com.akashicrecords.journaux.ConfirmDelete
import com.akashicrecords.journaux.nowIso
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Plus → Jeux → Mots croisés (phone only): grids generated from the bundled word lists, or imported as .ipuz files.
// [onExit]: back to the list of games.
@Composable
fun CrosswordSection(db: AkashicDatabase, onExit: () -> Unit = {}, initialOpen: Int? = null) {
    var openId by remember(initialOpen) { mutableStateOf(initialOpen) }
    val id = openId
    val newLook = com.akashicrecords.style.isNewLook()
    if (id == null) {
        if (newLook) GameListNew(db, onOpen = { openId = it }, onExit = onExit) else GameList(db, onOpen = { openId = it }, onExit = onExit)
    } else GameScreen(db, id, onBack = { openId = null })
}

// ---- List of grids ----

@Composable
private fun GameList(db: AkashicDatabase, onOpen: (Int) -> Unit, onExit: () -> Unit) {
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

    Column(Modifier.fillMaxSize().padding(horizontal = 16.dp)) {
        TextButton(onClick = onExit, modifier = Modifier.padding(top = 4.dp)) { Text("← Jeux") }
        val list = games
        val current = list?.firstOrNull { it.CompletedAt == null }
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(bottom = 4.dp)) {
            Button(onClick = { newGrid() }, enabled = !generating) { Text(if (generating) "Création…" else "Nouvelle grille") }
            Spacer(Modifier.width(8.dp))
            // The grid in progress, one tap away.
            if (current != null) OutlinedButton(onClick = { onOpen(current.Id) }) { Text("Continuer") }
            if (generating) {
                Spacer(Modifier.width(8.dp))
                CircularProgressIndicator(Modifier.size(22.dp), color = Palette.Accent, strokeWidth = 2.dp)
            }
        }

        when {
            list == null -> {}
            list.isEmpty() -> Text("Aucune grille pour l'instant : touche « Nouvelle grille ».", color = Palette.TextMuted, modifier = Modifier.padding(top = 16.dp))
            else -> LazyColumn(Modifier.weight(1f).padding(top = 8.dp)) {
                items(list, key = { it.Id }) { g -> GameRow(g, onOpen = { onOpen(g.Id) }, onDelete = { deleting = g }) }
            }
        }
        TextButton(onClick = { importer.launch(arrayOf("*/*")) }) { Text("Importer une grille (.ipuz)…", fontSize = 13.sp) }
        Spacer(Modifier.weight(if (list.isNullOrEmpty()) 1f else 0.001f))
        Text(
            "Définitions : Akashic et Wiktionnaire (contributeurs du Wiktionnaire, licence CC BY-SA).",
            fontSize = 11.sp, color = Palette.TextFaint, modifier = Modifier.padding(vertical = 8.dp),
        )
    }

    deleting?.let { g ->
        ConfirmDelete("la grille « ${g.Title} »", onConfirm = {
            deleting = null
            scope.launch { withContext(Dispatchers.IO) { db.crosswordGameDao().deleteById(g.Id) }; version++ }
        }, onDismiss = { deleting = null })
    }
}

private val SHORT_DATE = java.time.format.DateTimeFormatter.ofPattern("d MMM", java.util.Locale.FRENCH)

// A grid of the list: its picture (filled squares in blue), name, size and date, and how far along it is.
@Composable
private fun GameRow(g: CrosswordGame, onOpen: () -> Unit, onDelete: () -> Unit) {
    val puzzle = remember(g.Id) { runCatching { Puzzle.fromJson(g.PuzzleJson) }.getOrNull() }
    val thumb by produceState<android.graphics.Bitmap?>(null, g.Id, g.Progress) {
        value = puzzle?.let { p -> withContext(Dispatchers.Default) { Thumbnail.render(p, g.Progress, 180) } }
    }
    val done = g.CompletedAt != null
    val share = Thumbnail.filled(g.Progress)
    Row(
        Modifier.fillMaxWidth().padding(vertical = 5.dp).clip(RoundedCornerShape(12.dp)).background(Palette.Surface1)
            .clickable(onClick = onOpen).padding(10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(60.dp).clip(RoundedCornerShape(6.dp)).background(Palette.Surface3), contentAlignment = Alignment.Center) {
            thumb?.let { androidx.compose.foundation.Image(it.asImageBitmap(), contentDescription = null, modifier = Modifier.fillMaxSize()) }
        }
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(g.Title, fontSize = 16.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            val date = com.akashicrecords.journaux.datePart(g.CreatedAt)?.format(SHORT_DATE).orEmpty()
            Text(
                listOfNotNull(puzzle?.let { "${it.cols} × ${it.rows}" }, date.ifBlank { null }, g.Source.takeIf { it != "Générée" }?.lowercase())
                    .joinToString(" · "),
                fontSize = 12.sp, color = Palette.TextMuted,
            )
            Spacer(Modifier.height(6.dp))
            if (done) Text(CrosswordLogic.finishedLabel(PlayMeta.read(g.PuzzleJson)).replaceFirstChar { it.uppercase() }, fontSize = 12.sp, color = Palette.Accent)
            else Row(verticalAlignment = Alignment.CenterVertically) {
                LinearProgressIndicator(progress = { share }, Modifier.weight(1f).height(4.dp), color = Palette.Accent)
                Text("  ${(share * 100).toInt()} %", fontSize = 11.sp, color = Palette.TextMuted)
            }
        }
        TextButton(onClick = onDelete, modifier = Modifier.sizeIn(minWidth = 48.dp, minHeight = 48.dp)) { Text("✕", color = Palette.TextFaint) }
    }
}

// ---- Playing a grid ----

@Composable
private fun GameScreen(db: AkashicDatabase, id: Int, onBack: () -> Unit) {
    val game by produceState<CrosswordGame?>(null, id) { value = withContext(Dispatchers.IO) { db.crosswordGameDao().getById(id) } }
    BackHandler(onBack = onBack)
    val g = game ?: return
    val puzzle = remember(g.Id) { Puzzle.fromJson(g.PuzzleJson) }
    if (com.akashicrecords.style.isNewLook()) PlayingNew(db, g, puzzle, onBack) else Playing(db, g, puzzle, onBack)
}

@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
private fun Playing(db: AkashicDatabase, game: CrosswordGame, puzzle: Puzzle, onBack: () -> Unit) {
    val context = LocalContext.current
    val state = rememberCrosswordState(db, game, puzzle)
    val rows = puzzle.rows
    val cols = puzzle.cols
    var revealAll by remember { mutableStateOf(false) }
    var showClues by remember { mutableStateOf(false) }
    if (showClues) {
        ClueListScreen(state, page = Palette.AppBg, ink = Palette.Text, muted = Palette.TextMuted, onClose = { showClues = false })
        return
    }
    val clue = state.clue
    val wordCells = state.wordCells
    val cursor = state.cursor

    Column(Modifier.fillMaxSize()) {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(horizontal = 4.dp)) {
            TextButton(onClick = onBack) { Text("← Grilles") }
            Text(
                game.Title, fontSize = 14.sp, color = Palette.TextMuted, maxLines = 1, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            Text(
                state.status, fontSize = 14.sp, color = if (state.completed) Palette.Accent else Palette.TextMuted, maxLines = 1,
                modifier = Modifier.padding(end = 12.dp),
            )
        }

        // The grid takes what the clue, the helps and the keyboard leave: it shrinks on a short screen instead of
        // pushing the keyboard (and its ⌫) off the bottom.
        BoxWithConstraints(Modifier.fillMaxWidth().weight(1f).padding(horizontal = 12.dp), contentAlignment = Alignment.Center) {
            val cell = minOf(maxWidth / cols, maxHeight / rows, 48.dp)
            Column(Modifier.border(1.dp, Palette.TextFaint)) {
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
                                        black -> Color(0xFF0A0A0E)
                                        selected -> Palette.Accent.copy(alpha = 0.55f)
                                        inWord -> Palette.Accent.copy(alpha = 0.18f)
                                        else -> Color(0xFFEDEDF2)
                                    },
                                )
                                .border(0.5.dp, Color(0xFF55556A))
                                .clickable(enabled = !black) { state.select(r, c) },
                        ) {
                            puzzle.numbers[r to c]?.let { n ->
                                Text("$n", fontSize = 10.sp, lineHeight = 10.sp, fontWeight = FontWeight.SemiBold, color = Color(0xFF22223A), modifier = Modifier.padding(start = 2.dp))
                            }
                            val ch = state.letters[index]
                            if (!black && ch != '.') {
                                val isWrong = index in state.wrong
                                Text(
                                    ch.toString(), fontSize = (cell.value * 0.5f).sp, fontWeight = FontWeight.SemiBold,
                                    color = if (isWrong) Color(0xFFC02020) else Color(0xFF15151F),
                                    // Wrong letters: red and underlined (not by colour alone).
                                    textDecoration = if (isWrong) androidx.compose.ui.text.style.TextDecoration.Underline else null,
                                    textAlign = TextAlign.Center, modifier = Modifier.align(Alignment.Center),
                                )
                            }
                        }
                    }
                }
            }
        }

        // Current clue, with the previous / next one; a long press on the clue shows one of its letters.
        Row(
            Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 8.dp).clip(RoundedCornerShape(8.dp))
                .background(Palette.Surface1),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            TextButton(onClick = state::previousClue, modifier = Modifier.sizeIn(minWidth = 48.dp, minHeight = 48.dp)) { Text("‹", fontSize = 20.sp) }
            Text(
                clue?.let { "${it.number} ${if (it.across) "→" else "↓"}  ${it.text.ifBlank { "(sans définition)" }}" } ?: "",
                fontSize = 15.sp, maxLines = 3, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f).combinedClickable(onClick = { showClues = true }, onLongClick = state::revealOneInClue)
                    .padding(vertical = 6.dp),
            )
            TextButton(onClick = state::nextClue, modifier = Modifier.sizeIn(minWidth = 48.dp, minHeight = 48.dp)) { Text("›", fontSize = 20.sp) }
        }

        // Help: five actions sharing the width by the length of their label (« Définitions » needs the most).
        Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp)) {
            HelpAction("Vérifier") {
                val n = state.check()
                Toast.makeText(context, if (n == 0) "Aucune erreur" else "$n lettre(s) fausse(s)", Toast.LENGTH_SHORT).show()
            }
            HelpAction("Une lettre", onClick = state::revealLetter)
            HelpAction("Le mot", onClick = state::revealWord)
            HelpAction("Définitions") { showClues = true }
            HelpAction("Solution", color = Palette.TextMuted) { revealAll = true }
        }

        Keyboard(onLetter = state::type, onErase = state::erase)
    }

    if (revealAll) {
        AlertDialog(
            onDismissRequest = { revealAll = false },
            containerColor = Palette.Surface1,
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
private fun RowScope.HelpAction(label: String, color: Color = Palette.Accent, onClick: () -> Unit) {
    Box(
        Modifier.weight(label.length + 2f).heightIn(min = 48.dp).clip(RoundedCornerShape(8.dp)).clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) { Text(label, fontSize = 14.sp, color = color, maxLines = 1) }
}

// A–Z keyboard (AZERTY): crosswords have no accents, and the grid keeps the screen instead of the system keyboard.
@Composable
private fun Keyboard(onLetter: (Char) -> Unit, onErase: () -> Unit) {
    val rows = listOf("AZERTYUIOP", "QSDFGHJKLM", "WXCVBN")
    Column(Modifier.fillMaxWidth().background(Palette.Surface1).padding(horizontal = 3.dp, vertical = 6.dp)) {
        rows.forEachIndexed { i, keys ->
            Row(Modifier.fillMaxWidth().padding(vertical = 3.dp), horizontalArrangement = Arrangement.Center) {
                keys.forEach { k -> Key(k.toString(), Modifier.weight(1f)) { onLetter(k) } }
                if (i == rows.lastIndex) {
                    Key("⌫  Effacer", Modifier.weight(4f), highlight = true) { onErase() }
                }
            }
        }
    }
}

@Composable
private fun Key(label: String, modifier: Modifier, highlight: Boolean = false, onClick: () -> Unit) {
    Box(
        modifier.padding(horizontal = 2.dp).height(54.dp).clip(RoundedCornerShape(6.dp))
            .background(if (highlight) Palette.Accent.copy(alpha = 0.35f) else Palette.Surface3).clickable(onClick = onClick),
        contentAlignment = Alignment.Center,
    ) { Text(label, fontSize = 18.sp) }
}
