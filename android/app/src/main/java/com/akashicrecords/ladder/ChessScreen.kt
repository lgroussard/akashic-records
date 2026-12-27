package com.akashicrecords.ladder

import android.content.Context
import android.graphics.Bitmap
import android.graphics.Paint
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.withTransform
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.input.pointer.changedToUpIgnoreConsumed
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextMeasurer
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.drawText
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.media.ZoomableBitmap
import com.akashicrecords.media.loadCachedImage
import com.akashicrecords.media.rememberZoomState
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.security.SecureRandom
import kotlin.math.abs
import kotlin.math.floor

// « Échecs » on the phone (the PC's LadderView.Chess.cs; rules in ChessRun.kt and docs/echecs/RULES.md). The computer thinks
// here, on another thread, without the PC; only the pictures come from it (LadderJobs), and nothing waits for them.

private const val THINK_AT_LEAST_MS = 550L
private val LEVEL_ABOUT = listOf(
    "Étourdi : il joue parfois au hasard.", "Débutant : il voit les prises simples.", "Amateur : il se trompe encore un peu.",
    "Solide : il ne laisse rien traîner.", "Redoutable : il calcule loin.",
)

private class ChessData(val game: LadderGame?, val stored: ChessRun?, val shots: List<LadderShot>, val hostages: List<Pair<Int, LadderShot>>, val coins: Int, val charm: Int) {
    fun shot(level: Int) = shots.firstOrNull { it.Stage == ChessRun.stage(level) }
}

private suspend fun loadChess(context: Context): ChessData = withContext(Dispatchers.IO) {
    val game = LadderStore.currentOf(context, ChessRun.KIND)
    ChessData(
        game, ChessRun.fromJson(game?.State), game?.let { LadderStore.shots(context, it.Id, 0) } ?: emptyList(),
        ChessLedger.hostages(context), LadderStore.coins(context), BaseLedger.bonus(context, HomeBase.LUCK), // what the wall adds to the S picture's chance
    )
}

private fun many(n: Int, one: String, many: String) = "$n ${if (n == 1) one else many}"

private fun pieceName(piece: Int, yours: Boolean) =
    if (yours) when (piece) { 1 -> "ton pion"; 2 -> "ton cavalier"; 3 -> "ton fou"; 4 -> "ta tour"; else -> "ta dame" }
    else when (piece) { 1 -> "un pion"; 2 -> "un cavalier"; 3 -> "un fou"; 4 -> "une tour"; else -> "la dame" }

@Composable
internal fun ChessSection() {
    val context = LocalContext.current
    val s = LocalSectionStyle.current
    var data by remember { mutableStateOf<ChessData?>(null) }
    var run by remember { mutableStateOf<ChessRun?>(null) }
    var version by remember { mutableIntStateOf(0) } // the run changed (its fields are not states)
    var setup by remember { mutableStateOf(false) }
    var news by remember { mutableStateOf("") }

    suspend fun reload() {
        val d = loadChess(context)
        val mine = run
        // The copy on screen stays unless the stored one is another series, or further (played on the PC).
        if (mine == null || d.game?.Id != data?.game?.Id || (d.stored != null && ChessRun.isAhead(d.stored, mine))) { run = d.stored; news = "" }
        data = d
        val now = run ?: return
        if (d.game == null || !now.notePictures(d.shots.map { it.Stage })) return
        version++
        val json = now.toJson()
        rogueSaveScope.launch { runCatching { ChessLedger.save(context, d.game.Id, json) } }
    }
    LaunchedEffect(Unit) {
        // What other games brought back is counted before the series is read.
        withContext(Dispatchers.IO) { runCatching { BaseLedger.settle(context) } }
        while (true) {
            reload()
            LadderJobs.kick(context, queue = true)
            delay(4000)
        }
    }
    DisposableEffect(Unit) {
        LadderJobs.chessFirst = true
        onDispose { LadderJobs.chessFirst = false }
    }
    // [carried]: pictures brought out of the house, that another series may hold; [trap]: the trapped picture just taken.
    fun changed(r: ChessRun, carried: List<String> = emptyList(), trap: String? = null) {
        val g = data?.game ?: return
        version++
        val json = r.toJson()
        val win = r.phase == ChessRun.OVER && r.result == ChessRun.WIN
        rogueSaveScope.launch {
            runCatching {
                ChessLedger.save(context, g.Id, json)
                ChessLedger.freePaths(context, carried)
                if (trap != null) BaseLedger.change(context) { b, _ -> b.trapUsed(trap) }
                if (win) {
                    val more = ChessLedger.freeElsewhere(context, g.Id, r.level)
                    if (more > 0) {
                        val again = withContext(Dispatchers.Main) { r.alsoFreed(more); version++; r.toJson() }
                        ChessLedger.save(context, g.Id, again)
                    }
                }
            }
            withContext(Dispatchers.Main) { reload() }
            LadderJobs.kick(context, queue = true)
        }
    }
    fun start(subject: String) {
        val old = run
        val oldId = data?.game?.Id
        rogueSaveScope.launch {
            if (old != null && oldId != null && old.playing) {
                val json = withContext(Dispatchers.Main) { old.giveUp(); old.toJson() }
                ChessLedger.save(context, oldId, json)
            }
            LadderStore.startOfKind(context, subject, ChessRun.new(SecureRandom().nextLong()).toJson())
            withContext(Dispatchers.Main) {
                run = null
                reload()
                setup = false
            }
            LadderJobs.kick(context, queue = true)
        }
    }

    val d = data ?: return
    val r = run
    @Suppress("UNUSED_EXPRESSION") version
    if (d.game == null || r == null || setup) {
        RogueSetup(existing = d.game, older = false, canCancel = setup, onCancel = { setup = false }, conquest = true, chess = true, onStart = { subject, _, _ -> start(subject) })
        return
    }
    fun play(level: Int) {
        if (r.phase == ChessRun.OVER) r.leave()
        r.start(level, d.charm)
        news = ""
        changed(r)
    }

    fun enter() {
        r.enter(d.hostages.map { it.second.ImagePath } + r.hostages.map { it.path })
        changed(r)
    }

    // The computer's turn: its own copy of the position (with what was played before, for the repetitions), on another thread.
    LaunchedEffect(r, r.game, r.moves.size, r.phase) {
        if (!r.computerToMove) return@LaunchedEffect
        val engine = ChessEngine(ChessRun.fromJson(r.toJson())!!.board)
        val (level, seed) = r.level to r.moveSeed
        try {
            coroutineScope {
                val thought = async(Dispatchers.Default) { engine.best(level, seed) }
                val collection = async(Dispatchers.IO) { runCatching { LadderStore.collection(context) }.getOrDefault(emptyList()) } // unreadable: no hostage this time
                val base = async(Dispatchers.IO) { runCatching { BaseLedger.forChess(context) }.getOrNull() } // the same: the safe is not known
                delay(THINK_AT_LEAST_MS)
                val before = r.lost.size
                val move = thought.await()
                val doors = r.doors.size
                val kept = base.await()
                val taken = r.computerMove(move, if (kept == null) emptyList() else collection.await(), kept?.first.orEmpty(), kept?.second.orEmpty())
                val trapped = r.doors.size > doors
                news = if (r.lost.size == before) "" else "L'ordi prend ${pieceName(r.lost.last(), true)}" +
                    if (taken == null) "." else if (trapped) " et emporte l'image piégée ! Sa porte est ouverte : entre chez lui après la partie." else " et garde en otage une image de rang ${taken.rank}. Bats-le pour la récupérer."
                changed(r, trap = if (trapped) taken?.shot?.ImagePath else null)
            }
        } finally {
            engine.cancelled = true // the screen goes, or another copy comes: nothing thinks behind it
        }
    }

    when (r.phase) {
        ChessRun.MENU -> ChessMenu(d, r, onPlay = ::play, onSetup = { setup = true }, onSame = { start(d.game.Subject) }, onEnter = ::enter, onRansom = { path, rank ->
            rogueSaveScope.launch {
                runCatching { ChessLedger.ransom(context, path, rank) }
                withContext(Dispatchers.Main) { reload() } // the stored copy, further, is taken
            }
        })
        ChessRun.PLAY -> ChessPlay(d, r, version, news, onMove = { move ->
            val before = r.caught.size
            if (r.playerMove(move)) {
                news = if (r.caught.size == before) "" else "Tu prends ${pieceName(r.caught.last(), false)} : +${many(ChessRun.value(r.caught.last()) * r.level, "pièce", "pièces")}" +
                    if (r.hasWon(r.level)) "." else ", un bout d'image en plus."
                changed(r)
            }
        }, onGiveUp = { r.giveUp(); changed(r) })
        ChessRun.ROB -> HouseScreen(r, version, onMove = { if (r.robMove(it)) changed(r) }, onLeave = { r.robLeave()?.let { changed(r, carried = it) } }, onClose = { r.robClose(); changed(r) })
        else -> ChessOver(d, r, version, onEnter = ::enter, onPick = { r.leave(); changed(r) }, onAgain = { play(r.level) })
    }
}

// ------------------------------------------------------------------ the levels

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ChessMenu(data: ChessData, run: ChessRun, onPlay: (Int) -> Unit, onSetup: () -> Unit, onSame: () -> Unit, onEnter: () -> Unit, onRansom: (String, String) -> Unit) {
    val s = LocalSectionStyle.current
    val muted = small(s, s.inkMuted)
    var paying by remember { mutableStateOf<Pair<String, String>?>(null) } // the hostage (path, rank) to pay for
    paying?.let { (path, rank) ->
        AlertDialog(
            onDismissRequest = { paying = null },
            containerColor = s.card,
            title = { Text("Payer la rançon ?", style = s.displayText(20.sp)) },
            text = { Text("L'image de rang $rank revient dans ta collection contre ${ChessRun.ransomPrice(rank)} pièces.", style = s.bodyText(s.inkSoft)) },
            confirmButton = { TextAction("Payer", onClick = { paying = null; onRansom(path, rank) }) },
            dismissButton = { TextAction("Annuler", onClick = { paying = null }, color = s.inkMuted) },
        )
    }
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        Text("Choisis ton adversaire", style = s.displayText(22.sp))
        Text("Pièces : ${data.coins}", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 4.dp))
        Text(
            "Chaque pièce prise découvre un bout de l'image et rapporte de la monnaie. Le mat gagne l'image entière. " +
                "Tu joues les ${if (run.game % 2 == 0) "blancs" else "noirs"} à la prochaine partie.",
            style = muted, modifier = Modifier.padding(top = 4.dp, bottom = 12.dp),
        )
        if (run.doors.isNotEmpty()) HouseDoor(run, onEnter)
        for (level in 1..ChessRun.LEVELS) {
            val won = run.hasWon(level)
            val shot = data.shot(level)
            val away = shot != null && data.hostages.any { it.second.Id == shot.Id }
            val held = data.hostages.count { it.first == level }
            Row(
                Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(14.dp)).background(s.card).padding(12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                if (won && !away && shot != null) LocalImage(shot.ImagePath, Modifier.size(60.dp).clip(RoundedCornerShape(10.dp)), maxSide = 200)
                else Box(Modifier.size(60.dp).clip(RoundedCornerShape(10.dp)).background(TileClosed), contentAlignment = Alignment.Center) {
                    Text(ChessRun.rank(level), style = s.bodyText(TileInk).copy(fontSize = 24.sp, fontWeight = FontWeight.Bold))
                }
                Column(Modifier.weight(1f).padding(horizontal = 12.dp)) {
                    Text("Niveau $level, rang ${ChessRun.rank(level)}", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
                    Text(LEVEL_ABOUT[level - 1], style = muted)
                    Text("Prises comptées ×$level · mat : +${ChessRun.mateBonus(level)}", style = small(s, s.inkSoft))
                    if (level < ChessRun.LEVELS && !run.hasWon(ChessRun.LEVELS))
                        Text("Mat : ${run.sChance(level, data.charm)} % de chances d'avoir aussi l'image S", style = small(s, s.ink).copy(fontWeight = FontWeight.SemiBold))
                    if (won) Text(if (away) "Image gagnée, en otage" else "Image gagnée ✓", style = small(s, s.accentInk).copy(fontWeight = FontWeight.SemiBold))
                    if (held > 0) Text("Garde ${many(held, "otage", "otages")}", style = small(s, s.accentInk).copy(fontWeight = FontWeight.SemiBold))
                }
                PillButton("Jouer", primary = !won, onClick = { onPlay(level) })
            }
        }
        Text(
            if (data.hostages.isEmpty()) "Aucun otage" else many(data.hostages.size, "image en otage", "images en otage"),
            style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 8.dp),
        )
        Text(
            "Quand l'ordi te prend une pièce, il peut garder une image de ta collection : pion D, cavalier ou fou C, tour B, dame A. " +
                "Trois au plus par partie. Elles reviennent si tu bats le niveau qui les garde, ou un plus fort, si tu paies leur rançon, " +
                "ou en gagnant ailleurs : un tableau de conquête ou un boss d'étage en ramène une de son rang au plus. " +
                "Dans ta base, tu peux aussi piéger une image : l'ordi qui la prend te laisse entrer chez lui.",
            style = muted, modifier = Modifier.padding(top = 4.dp, bottom = 10.dp),
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            for ((level, shot) in data.hostages) Column(Modifier.width(100.dp)) {
                val rank = LadderPrompts.RANKS[LadderPrompts.rankOf(shot.Stage)].letter
                val price = ChessRun.ransomPrice(rank)
                LocalImage(shot.ImagePath, Modifier.size(100.dp).clip(RoundedCornerShape(8.dp)), maxSide = 300)
                Text("Niveau $level, rang $rank", style = small(s, s.inkMuted, 12.sp), modifier = Modifier.padding(top = 2.dp))
                TextAction("Payer $price", enabled = data.coins >= price, onClick = { paying = shot.ImagePath to rank }, size = 14.sp)
            }
        }
        if (run.won.size == ChessRun.LEVELS) {
            Text("Les cinq images de cette série sont à toi : cinq nouvelles t'attendent.", style = muted, modifier = Modifier.padding(top = 14.dp, bottom = 8.dp))
            PillButton("Nouvelle série, même sujet", onClick = onSame)
        }
        TextAction("Nouvelle série", onClick = onSetup, modifier = Modifier.padding(top = 10.dp))
    }
}

// ------------------------------------------------------------------ a game

@Composable
private fun ChessPlay(data: ChessData, run: ChessRun, version: Int, news: String, onMove: (Int) -> Unit, onGiveUp: () -> Unit) {
    val s = LocalSectionStyle.current
    var asking by remember { mutableStateOf(false) }
    var promoting by remember { mutableStateOf<List<Int>>(emptyList()) }
    BoxWithConstraints(Modifier.fillMaxSize().padding(horizontal = 12.dp, vertical = 4.dp)) {
        val side = minOf(maxWidth, maxHeight * 0.62f)
        Column(Modifier.fillMaxSize()) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(
                    if (!run.playerToMove) "L'ordi réfléchit…" else if (run.board.inCheck) "Échec ! Protège ton roi" else "À toi de jouer",
                    style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), maxLines = 1, modifier = Modifier.weight(1f),
                )
                Text("Pièces : ${data.coins}", style = s.bodyText(s.ink))
            }
            Text(
                news.ifEmpty { "Niveau ${run.level}. Tu as les ${if (run.playerIsWhite) "blancs" else "noirs"} : touche une pièce puis sa case, ou fais-la glisser." },
                style = small(s, s.inkMuted), minLines = 2, maxLines = 2,
            )
            Box(Modifier.fillMaxWidth().padding(top = 4.dp), contentAlignment = Alignment.Center) {
                ChessBoardView(run, version, Modifier.size(side)) { from, to ->
                    val moves = run.board.legalMoves().filter { ChessBoard.from(it) == from && ChessBoard.to(it) == to }
                    if (moves.size == 1) onMove(moves[0]) else promoting = moves // a pawn arrived: what it becomes
                }
            }
            Row(Modifier.fillMaxWidth().weight(1f).padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                CoveredPicture(data, run, version, Modifier.weight(1f).fillMaxHeight())
                Column(Modifier.weight(1f).fillMaxHeight().verticalScroll(rememberScrollState())) {
                    Text("Tes prises : +${many(run.gameCoins, "pièce", "pièces")}", style = small(s, s.ink).copy(fontWeight = FontWeight.SemiBold))
                    PiecesRow(run.caught, !run.playerIsWhite, version)
                    Text("Prises par l'ordi", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 2.dp))
                    PiecesRow(run.lost, run.playerIsWhite, version)
                    TextAction("Abandonner", onClick = { asking = true }, color = s.inkMuted)
                }
            }
        }
    }
    if (promoting.isNotEmpty()) AlertDialog(
        onDismissRequest = { promoting = emptyList() },
        containerColor = s.card,
        title = { Text("Ton pion devient…", style = s.displayText(20.sp)) },
        text = {
            Column {
                for ((piece, name) in listOf(ChessBoard.QUEEN to "Dame", ChessBoard.ROOK to "Tour", ChessBoard.BISHOP to "Fou", ChessBoard.KNIGHT to "Cavalier"))
                    TextAction(name, onClick = {
                        val move = promoting.firstOrNull { ChessBoard.promotion(it) == piece }
                        promoting = emptyList()
                        if (move != null) onMove(move)
                    })
            }
        },
        confirmButton = { TextAction("Annuler", onClick = { promoting = emptyList() }, color = s.inkMuted) },
    )
    if (asking) AlertDialog(
        onDismissRequest = { asking = false },
        containerColor = s.card,
        title = { Text("Abandonner la partie ?", style = s.displayText(20.sp)) },
        text = { Text("Elle compte comme perdue. Tes pièces de monnaie restent, les otages déjà pris aussi.", style = s.bodyText(s.inkSoft)) },
        confirmButton = { TextAction("Abandonner", onClick = { asking = false; onGiveUp() }) },
        dismissButton = { TextAction("Annuler", onClick = { asking = false }, color = s.inkMuted) },
    )
}

@Composable
private fun ChessOver(data: ChessData, run: ChessRun, version: Int, onEnter: () -> Unit, onPick: () -> Unit, onAgain: () -> Unit) {
    val s = LocalSectionStyle.current
    val lines = listOfNotNull(
        when (run.reason) {
            ChessRun.BY_STALEMATE -> "Pat : plus aucun coup possible, sans échec."
            ChessRun.BY_REPETITION -> "La même position est revenue trois fois."
            ChessRun.BY_FIFTY -> "Cinquante coups sans prise ni pion avancé."
            ChessRun.BY_MATERIAL -> "Plus assez de pièces pour mater."
            else -> null
        },
        if (run.result == ChessRun.WIN) "Image de rang ${ChessRun.rank(run.level)} gagnée, mat : +${run.bonus} pièces." else null,
        if (run.lucky) "Coup de chance : l'image de rang S de la série est à toi aussi !"
        else if (run.result == ChessRun.WIN && !run.hasWon(ChessRun.LEVELS)) "Pas d'image S cette fois : ${run.sChance(run.level, data.charm)} % au prochain mat de ce niveau." else null,
        "Tes prises : +${many(run.gameCoins, "pièce", "pièces")}.",
        if (run.freed > 0) many(run.freed, "otage libéré : l'image est revenue", "otages libérés : les images sont revenues") + " dans ta collection." else null,
        if (run.result != ChessRun.WIN && run.stolen > 0) "L'ordi garde ${many(run.stolen, "image", "images")} de cette partie. Bats le niveau ${run.level}, ou un plus fort, pour ${if (run.stolen == 1) "la" else "les"} récupérer." else null,
    )
    Column(Modifier.fillMaxSize().padding(horizontal = 12.dp, vertical = 4.dp)) {
        Text(
            when (run.result) {
                ChessRun.WIN -> "Échec et mat, tu gagnes !"
                ChessRun.DRAW -> "Partie nulle"
                else -> if (run.reason == ChessRun.BY_MATE) "Échec et mat, l'ordi gagne" else "Partie abandonnée"
            },
            style = s.displayText(22.sp),
        )
        Text(lines.joinToString("\n"), style = small(s, s.inkSoft), modifier = Modifier.padding(top = 4.dp, bottom = 8.dp))
        if (run.doors.isNotEmpty()) HouseDoor(run, onEnter)
        CoveredPicture(data, run, version, Modifier.fillMaxWidth().weight(1f))
        Row(Modifier.fillMaxWidth().height(156.dp).padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(14.dp), verticalAlignment = Alignment.CenterVertically) {
            ChessBoardView(run, version, Modifier.fillMaxHeight().aspectRatio(1f), onAsked = null)
            Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                PillButton("Choisir un niveau", onClick = onPick)
                PillButton("Rejouer", primary = false, onClick = onAgain)
            }
        }
    }
}

// ------------------------------------------------------------------ the hidden picture

private val TileClosed = Color(0xFF3A2C26)
private val TileInk = Color(0xFFFFF6E8)

/** The picture with its closed tiles drawn over it, as one image (it zooms and moves as a whole); a touch shows it large. */
@Composable
private fun CoveredPicture(data: ChessData, run: ChessRun, version: Int, modifier: Modifier) {
    val s = LocalSectionStyle.current
    val context = LocalContext.current
    val path = data.shot(run.level)?.ImagePath
    val open = remember(run, version, run.level, run.game) { run.open() }
    val count = open.count { it }
    val won = run.hasWon(run.level)
    var covered by remember { mutableStateOf<ImageBitmap?>(null) }
    var large by remember { mutableStateOf(false) }
    LaunchedEffect(path, count, run.level, run.game) {
        val source = path?.let { p -> loadCachedImage(p, 1024) { MediaFiles.resolve(context, p) } }
        covered = withContext(Dispatchers.Default) { cover(source, open) }
    }
    val said = when {
        path == null && won && run.level !in run.waiting -> "Tu as supprimé cette image de ta galerie."
        path == null -> "L'image se prépare sur le PC : elle apparaîtra ici toute seule."
        won -> "Image gagnée. Touche-la pour la voir en grand."
        else -> "${many(count, "morceau", "morceaux")} sur ${open.size}. Touche pour agrandir."
    }
    Column(modifier) {
        ZoomableBitmap(covered, rememberZoomState(run.level, run.game), Modifier.fillMaxWidth().weight(1f), "Image cachée", onTap = { large = true })
        Text(said, style = small(s, s.inkMuted, 12.sp), modifier = Modifier.padding(top = 4.dp))
    }
    if (large) Dialog(onDismissRequest = { large = false }, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(s.deep)) {
            Row(Modifier.fillMaxWidth().background(s.bar).padding(horizontal = 4.dp)) { TextAction("Fermer", onClick = { large = false }) }
            ZoomableBitmap(covered, rememberZoomState(), Modifier.fillMaxWidth().weight(1f), "Image cachée")
        }
    }
}

private fun cover(source: ImageBitmap?, open: BooleanArray): ImageBitmap {
    if (source != null && open.all { it }) return source
    val w = source?.width ?: 700
    val h = source?.height ?: 700
    val out = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888)
    val canvas = android.graphics.Canvas(out)
    if (source == null) canvas.drawColor(0xFF7A6A5C.toInt()) else canvas.drawBitmap(source.asAndroidBitmap(), 0f, 0f, null)
    val fill = Paint().apply { color = 0xFF3A2C26.toInt() }
    val edge = Paint().apply { color = 0xFF54443B.toInt(); style = Paint.Style.STROKE; strokeWidth = w / 250f }
    val n = ChessRun.TILES
    for (t in open.indices) {
        if (open[t]) continue
        val left = t % n * w / n.toFloat()
        val top = t / n * h / n.toFloat()
        canvas.drawRect(left, top, left + w / n.toFloat(), top + h / n.toFloat(), fill)
        canvas.drawRect(left, top, left + w / n.toFloat(), top + h / n.toFloat(), edge)
    }
    return out.asImageBitmap()
}

// ------------------------------------------------------------------ the board

private val LightSquare = Color(0xFFF0E3D0)
private val DarkSquare = Color(0xFFC08E66)
private val PlayedSquare = Color(0xFFE8C35A).copy(alpha = 0.62f)
private val PickedSquare = Color(0xFF5E9A5A).copy(alpha = 0.72f)
private val DangerSpot = Color(0xFFD0453A).copy(alpha = 0.75f)
private val MoveDot = Color(0xFF2B2118).copy(alpha = 0.42f)
private val OnLightSquare = Color(0xFF7A4A24)
private val OnDarkSquare = Color(0xFF2B2118)
private val WhitePiece = Color(0xFFFFFAF0)
private val BlackPiece = Color(0xFF34291F)
private val WhiteEdge = Color(0xFF2B2118)
private val BlackEdge = Color(0xFF120C07)

private val PieceOutlines: List<Path> by lazy { ChessShapes.OUTLINES.map(::pathOf) }
private val PieceDetails: List<Path> by lazy { ChessShapes.DETAILS.map(::pathOf) }
private fun pathOf(data: String): Path = if (data.isEmpty()) Path() else PathParser().parsePathString(data).toPath()
private val PieceEdgeLine = Stroke(6f, cap = StrokeCap.Round, join = StrokeJoin.Round)
private val PieceDetailLine = Stroke(3f, cap = StrokeCap.Round, join = StrokeJoin.Round)

internal fun DrawScope.drawPiece(piece: Int, corner: Offset, cell: Float) = withTransform({
    translate(corner.x, corner.y)
    scale(cell / 100, cell / 100, Offset.Zero)
}) {
    val kind = abs(piece)
    val white = piece > 0
    drawPath(PieceOutlines[kind], if (white) WhiteEdge else BlackEdge, style = PieceEdgeLine)
    drawPath(PieceOutlines[kind], if (white) WhitePiece else BlackPiece)
    drawPath(PieceDetails[kind], if (white) WhiteEdge else LightSquare, style = PieceDetailLine)
}

/** The board as the player sees it (their side at the bottom): a move is a touch on the piece then on its square, or a slide of
 *  the piece; it is only asked for ([onAsked]: from, to; null: only to be looked at). */
@Composable
private fun ChessBoardView(run: ChessRun, version: Int, modifier: Modifier, onAsked: ((Int, Int) -> Unit)?) {
    val measurer = rememberTextMeasurer()
    val fromWhite = run.playerIsWhite
    val squares = remember(run, version, run.moves.size) { run.board.squares.copyOf() }
    val last = run.moves.lastOrNull() ?: 0
    val legal = remember(run, version, run.moves.size) { if (run.playerToMove && onAsked != null) run.board.legalMoves() else emptyList() }
    val check = if (run.board.inCheck) run.board.kingSquare(run.board.whiteToMove) else -1
    var picked by remember(run, run.game, run.moves.size) { mutableIntStateOf(-1) }
    var drag by remember(run, run.game, run.moves.size) { mutableStateOf<Offset?>(null) }
    val slide = remember { Animatable(1f) }
    // The last move's piece slides to its square (not when the screen opens).
    var shown by remember { mutableIntStateOf(run.moves.size) }
    val fresh = run.moves.size != shown && run.moves.isNotEmpty()
    LaunchedEffect(run.game, run.moves.size) {
        if (run.moves.size == shown) return@LaunchedEffect
        slide.snapTo(0f)
        shown = run.moves.size
        slide.animateTo(1f, tween(190))
    }
    val moves by rememberUpdatedState(legal)
    val asked by rememberUpdatedState(onAsked)
    fun canGo(from: Int, to: Int) = from >= 0 && moves.any { ChessBoard.from(it) == from && ChessBoard.to(it) == to }
    val touch = if (onAsked == null) Modifier else Modifier.pointerInput(run, run.game, run.moves.size) {
        fun squareAt(p: Offset): Int {
            val f = floor(p.x / (size.width / 8f)).toInt()
            val r = floor(p.y / (size.width / 8f)).toInt()
            if (f !in 0..7 || r !in 0..7) return -1
            return if (fromWhite) (7 - r) * 8 + f else r * 8 + 7 - f
        }
        awaitEachGesture {
            val down = awaitFirstDown()
            down.consume()
            val square = squareAt(down.position)
            if (canGo(picked, square)) { val from = picked; picked = -1; asked?.invoke(from, square); return@awaitEachGesture }
            if (moves.none { ChessBoard.from(it) == square }) { picked = -1; return@awaitEachGesture }
            val now = picked != square
            picked = square
            var at = down.position
            var lifted = false
            while (true) {
                val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                at = change.position
                if ((at - down.position).getDistance() > viewConfiguration.touchSlop) lifted = true
                if (lifted) drag = at
                val up = change.changedToUpIgnoreConsumed()
                change.consume()
                if (up) break
            }
            drag = null
            val end = squareAt(at)
            if (canGo(picked, end)) { val from = picked; picked = -1; asked?.invoke(from, end) }
            else if (!lifted && !now) picked = -1 // a second touch puts it back
        }
    }
    Canvas(modifier.clip(RoundedCornerShape(8.dp)).then(touch)) {
        val cell = size.width / 8
        fun corner(square: Int) = if (fromWhite) Offset(square % 8 * cell, (7 - square / 8) * cell) else Offset((7 - square % 8) * cell, square / 8 * cell)
        for (q in 0 until 64) {
            val at = corner(q)
            val dark = (q / 8 + q % 8) % 2 == 0
            val whole = Size(cell + 0.5f, cell + 0.5f)
            drawRect(if (dark) DarkSquare else LightSquare, at, whole)
            if (last != 0 && (q == ChessBoard.from(last) || q == ChessBoard.to(last))) drawRect(PlayedSquare, at, whole)
            if (q == picked) drawRect(PickedSquare, at, whole)
            if (q == check) drawCircle(DangerSpot, cell * 0.48f, at + Offset(cell / 2, cell / 2))
            if (cell < 34.dp.toPx()) continue
            // The files' letters along the bottom, the ranks' numbers along the left.
            if (q / 8 == (if (fromWhite) 0 else 7)) squareName(measurer, ('a' + q % 8).toString(), dark, at, cell, low = true)
            if (q % 8 == (if (fromWhite) 0 else 7)) squareName(measurer, "${q / 8 + 1}", dark, at, cell, low = false)
        }
        val along = if (fresh) 0f else slide.value
        val moving = if (last != 0 && along < 1f) ChessBoard.to(last) else -1
        for (q in 0 until 64) if (squares[q] != 0 && q != moving && !(q == picked && drag != null)) drawPiece(squares[q], corner(q), cell)
        if (moving >= 0 && squares[moving] != 0) {
            val from = corner(ChessBoard.from(last))
            drawPiece(squares[moving], from + (corner(moving) - from) * along, cell)
        }
        if (picked < 0) return@Canvas
        for (to in legal.filter { ChessBoard.from(it) == picked }.map { ChessBoard.to(it) }.distinct()) {
            val centre = corner(to) + Offset(cell / 2, cell / 2)
            if (squares[to] == 0) drawCircle(MoveDot, cell * 0.15f, centre) else drawCircle(MoveDot, cell * 0.44f, centre, style = Stroke(cell * 0.08f))
        }
        // Lifted above the finger, that hides it.
        drag?.let { drawPiece(squares[picked], Offset(it.x - cell * 0.75f, it.y - cell * 1.35f), cell * 1.5f) }
    }
}

private fun DrawScope.squareName(measurer: TextMeasurer, text: String, dark: Boolean, at: Offset, cell: Float, low: Boolean) {
    val laid = measurer.measure(text, TextStyle(fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = if (dark) OnDarkSquare else OnLightSquare))
    val gap = 2.dp.toPx()
    drawText(laid, topLeft = if (low) Offset(at.x + cell - laid.size.width - gap, at.y + cell - laid.size.height) else Offset(at.x + gap, at.y))
}

/** The pieces taken, small, on as many lines as needed. */
@Composable
private fun PiecesRow(pieces: List<Int>, white: Boolean, version: Int) {
    val sorted = remember(version, pieces.size) { pieces.sortedDescending().map { if (white) it else -it } }
    BoxWithConstraints(Modifier.fillMaxWidth()) {
        val line = maxOf(1, ((maxWidth - 22.dp) / 15.dp).toInt() + 1)
        val lines = maxOf(1, (sorted.size + line - 1) / line)
        Canvas(Modifier.fillMaxWidth().height(22.dp * lines)) {
            sorted.forEachIndexed { i, piece -> drawPiece(piece, Offset((i % line) * 15.dp.toPx(), (i / line) * 22.dp.toPx()), 22.dp.toPx()) }
        }
    }
}
