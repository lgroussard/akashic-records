package com.akashicrecords.ladder

import android.content.Context
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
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
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.input.pointer.changedToUpIgnoreConsumed
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.media.ZoomableLocalImage
import com.akashicrecords.media.loadCachedImage
import com.akashicrecords.media.rememberPageZoomState
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.security.SecureRandom
import kotlin.math.abs
import kotlin.math.sin

// « Conquête » on the phone (the PC's LadderView.Conquest.cs; rules in Conquest.kt and docs/conquete/RULES.md). The
// finger steers from the zone under the picture, never over it. The pictures are made by the PC (LadderJobs), one board
// ahead of the play. A board under way is not kept: coming back starts it again with the lives left.

private class ConquestData(val game: LadderGame?, val stored: ConquestRun?, val shots: List<LadderShot>, val written: Boolean, val coins: Int, val slow: Int) {
    fun shot(board: Int) = shots.firstOrNull { it.Stage == ConquestRun.stage(board) }
}

private suspend fun loadConquest(context: Context): ConquestData = withContext(Dispatchers.IO) {
    val game = LadderStore.currentConquest(context)
    ConquestData(
        game, ConquestRun.fromJson(game?.State), game?.let { LadderStore.shots(context, it.Id, 0) } ?: emptyList(),
        game != null && LadderStore.stages(context, game.Id, 0).size >= LadderMath.STAGES, LadderStore.coins(context),
        BaseLedger.bonus(context, HomeBase.SLOW),
    )
}

@Composable
internal fun ConquestSection() {
    val context = LocalContext.current
    val s = LocalSectionStyle.current
    var data by remember { mutableStateOf<ConquestData?>(null) }
    var run by remember { mutableStateOf<ConquestRun?>(null) }
    var version by remember { mutableIntStateOf(0) } // the run changed (its fields are not states)
    var setup by remember { mutableStateOf(false) }

    suspend fun reload() {
        val d = loadConquest(context)
        val mine = run
        // The run on screen stays unless the stored one is another game, or further (played on the PC).
        if (mine == null || d.game?.Id != data?.game?.Id || (d.stored != null && ConquestRun.isAhead(d.stored, mine))) run = d.stored
        data = d
    }
    LaunchedEffect(Unit) {
        while (true) {
            reload()
            LadderJobs.kick(context, queue = true)
            delay(4000)
        }
    }
    DisposableEffect(Unit) {
        LadderJobs.conquestFirst = true
        onDispose { LadderJobs.conquestFirst = false }
    }
    fun changed() {
        val g = data?.game ?: return
        val r = run ?: return
        version++
        val json = r.toJson()
        rogueSaveScope.launch {
            runCatching { LadderStore.saveConquest(context, g.Id, json) }
            withContext(Dispatchers.Main) { reload() }
            LadderJobs.kick(context, queue = true)
        }
    }
    fun start(subject: String) {
        val old = run
        val oldId = data?.game?.Id
        rogueSaveScope.launch {
            if (old != null && oldId != null && !old.isOver) {
                old.stop()
                LadderStore.saveConquest(context, oldId, old.toJson())
            }
            LadderStore.startConquest(context, subject, ConquestRun.new(SecureRandom().nextLong()))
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
    when {
        d.game == null || r == null || setup -> RogueSetup(
            existing = d.game, older = false, canCancel = setup, onCancel = { setup = false }, conquest = true, onStart = { subject, _, _ -> start(subject) },
        )
        r.phase == ConquestRun.WON -> ConquestPicturePage(d, r.board) {
            Text("Image gagnée, rang ${ConquestRun.rank(r.board)}", style = s.displayText(22.sp))
            Text("Elle est dans ta base.", style = small(s, s.inkMuted), modifier = Modifier.padding(bottom = 8.dp))
            WinTable(r.wins.last())
            Ranks(r, Modifier.padding(vertical = 10.dp))
            Text(
                "Tableau suivant : le ${r.board + 1}, rang ${ConquestRun.rank(r.board + 1)}. " +
                    (if (r.lives < ConquestRun.MAX_LIVES) "Tu récupères une vie. " else "") +
                    "Si tu perds toutes tes vies, tu gardes les images et les pièces déjà gagnées.",
                style = small(s, s.inkMuted), modifier = Modifier.padding(bottom = 12.dp),
            )
            Row(horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
                PillButton("Tableau suivant", onClick = { r.goOn(); changed() })
                PillButton("M'arrêter là", primary = false, onClick = { r.stop(); changed() })
            }
        }
        r.isOver -> {
            // The last picture won, if it is still in the gallery.
            val last = r.wins.map { it.board }.lastOrNull { d.shot(it) != null } ?: 0
            ConquestPicturePage(d, last) {
                Text(
                    if (r.complete) "Les cinq tableaux sont à toi !" else if (r.lives == 0) "Plus de vies au tableau ${r.board}" else "Partie arrêtée",
                    style = s.displayText(22.sp),
                )
                Text(
                    if (r.wins.isEmpty()) "Aucune image gagnée cette fois."
                    else "${r.wins.size} ${if (r.wins.size == 1) "image gagnée" else "images gagnées"}, +${r.coins} pièces. Les images sont dans ta base.",
                    style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp, bottom = 8.dp),
                )
                if (r.complete) WinTable(r.wins.last())
                Ranks(r, Modifier.padding(vertical = 10.dp))
                if (!r.complete) Text(AuctionTexts.DROPPED, style = small(s, s.inkMuted), modifier = Modifier.padding(bottom = 10.dp))
                Text("Pièces en tout : ${d.coins}", style = s.bodyText(s.ink), modifier = Modifier.padding(bottom = 12.dp))
                Row(horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
                    PillButton("Nouvelle partie", onClick = { start(d.game.Subject) })
                    PillButton("Changer de sujet", primary = false, onClick = { setup = true })
                }
            }
        }
        d.shot(r.board) == null -> ConquestPreparation(d, r) { setup = true }
        else -> ConquestPlay(d, r, d.shot(r.board)!!.ImagePath, onChanged = ::changed, onNew = { setup = true })
    }
}

@Composable
private fun ConquestPreparation(data: ConquestData, run: ConquestRun, onSetup: () -> Unit) {
    val s = LocalSectionStyle.current
    val context = LocalContext.current
    val work by LadderJobs.status.collectAsState()
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        Text("Le tableau ${run.board} se prépare…", style = s.displayText(22.sp))
        Text(
            "La partie commence dès que son image est prête. La première fois, compte quelques minutes : les cinq tableaux sont d'abord écrits. " +
                "Ensuite, chaque image se prépare sur le PC pendant que tu joues.",
            style = small(s, s.inkMuted), modifier = Modifier.padding(top = 6.dp, bottom = 12.dp),
        )
        for ((done, label) in listOf(data.written to "Les ${ConquestRun.BOARDS} tableaux de la partie", false to "L'image du tableau ${run.board}, rang ${ConquestRun.rank(run.board)}"))
            Row(Modifier.padding(vertical = 5.dp)) {
                Text(if (done) "✓" else "…", style = s.bodyText(if (done) s.accentInk else s.inkMuted), modifier = Modifier.width(28.dp))
                Text(label, style = s.bodyText(if (done) s.ink else s.inkMuted))
            }
        val line = work.error ?: work.text
        if (line.isNotEmpty()) Text(line, style = small(s, s.inkMuted), modifier = Modifier.padding(top = 14.dp))
        Row(Modifier.padding(top = 22.dp), horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
            if (work.error != null) TextAction("Réessayer", onClick = { LadderJobs.retry(context) })
            TextAction("Nouvelle partie", onClick = onSetup)
        }
    }
}

/** A won picture (zoom and pan) above [words]. */
@Composable
private fun ConquestPicturePage(data: ConquestData, board: Int, words: @Composable () -> Unit) {
    val s = LocalSectionStyle.current
    Column(Modifier.fillMaxSize()) {
        val shot = data.shot(board)
        if (shot != null) {
            val zoom = rememberPageZoomState(true) { }
            Box(Modifier.fillMaxWidth().weight(1f).background(s.deep)) { ZoomableLocalImage(shot.ImagePath, zoom, Modifier.fillMaxSize()) }
        }
        Column(Modifier.fillMaxWidth().weight(1f, fill = false).verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = 14.dp)) { words() }
    }
}

@Composable
private fun WinTable(win: ConquestRun.Win) {
    val s = LocalSectionStyle.current
    for ((name, coins) in listOf(
        "Surface : ${win.percent} %" to win.surfaceCoins, "Plus gros morceau : ${win.biggest} %" to win.biggestCoins, "Vies restantes : ${win.lives}" to win.livesCoins,
    )) Row(Modifier.fillMaxWidth().padding(vertical = 3.dp)) {
        Text(name, style = s.bodyText(s.ink), modifier = Modifier.weight(1f))
        Text("+$coins pièces", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.Bold))
    }
}

@Composable
private fun Ranks(run: ConquestRun, modifier: Modifier = Modifier) {
    val s = LocalSectionStyle.current
    Row(modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        for (b in 1..ConquestRun.BOARDS) {
            val current = b == run.board && !run.isOver && !run.hasWon(b)
            Box(
                Modifier.weight(1f).clip(RoundedCornerShape(8.dp)).background(if (current) s.accent else s.pageAlt).padding(vertical = 6.dp),
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    ConquestRun.rank(b) + if (run.hasWon(b)) " ✓" else "",
                    style = small(s, if (current) s.onAccent else if (run.hasWon(b)) s.accentInk else s.inkMuted, 14.sp).copy(fontWeight = FontWeight.Bold),
                )
            }
        }
    }
}

// ------------------------------------------------------------------ the board

private val HiddenFill = Color(0xFF3A2C26)
private val HiddenStripe = Color(0xFF463730)
private val EdgeColor = Color(0xFFFFF1DC)
private val LineColor = Color(0xFFFFB03B)
private val BlobColor = Color(0xFFC94752)
private val PlayerRing = Color(0xFFB05D16)

/** What the finger asks and the drawing's own state, changed every frame outside of the composition. */
private class Playing {
    var direction = ConquestBoard.NONE
    var moving = false // nothing moves before the first direction, nor after a hit
    var px = 0f
    var py = 0f
    var time = 0.0
    var hidden = Path()
    var hiddenVersion = -1
}

@Composable
private fun ConquestPlay(data: ConquestData, run: ConquestRun, picturePath: String, onChanged: () -> Unit, onNew: () -> Unit) {
    val s = LocalSectionStyle.current
    val context = LocalContext.current
    val board = remember(data.game?.Id, run.board, run.seed) { ConquestBoard(run.board, run.seed + run.lives * 104729L, data.slow) }
    val play = remember(board) { Playing().apply { px = board.x.toFloat(); py = board.y.toFloat() } }
    var frame by remember { mutableIntStateOf(0) } // read by the drawing only
    var percent by remember(board) { mutableIntStateOf(board.percent) }
    var lives by remember(board) { mutableIntStateOf(run.lives) }
    var message by remember(board) { mutableStateOf("Si une tache touche ton trait, tu perds une vie.") }
    var paused by remember(board) { mutableStateOf(false) }
    var asking by remember { mutableStateOf(false) }
    var picture by remember(picturePath) { mutableStateOf<ImageBitmap?>(null) }
    val changed by rememberUpdatedState(onChanged)
    LaunchedEffect(picturePath) { picture = loadCachedImage(picturePath, 1024) { MediaFiles.resolve(context, picturePath) } }

    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle, board) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_PAUSE && play.moving) { paused = true; play.direction = ConquestBoard.NONE }
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer) }
    }
    LaunchedEffect(board, paused, asking, picture != null) {
        if (paused || asking || picture == null) return@LaunchedEffect
        var last = 0L
        var late = 0.0
        while (true) {
            val now = withFrameNanos { it }
            val dt = if (last == 0L) 0.0 else ((now - last) / 1e9).coerceIn(0.0, 0.1)
            last = now
            if (!play.moving) continue
            play.time += dt
            late += dt
            while (late >= ConquestBoard.STEP) {
                late -= ConquestBoard.STEP
                when (board.tick(play.direction)) {
                    ConquestBoard.Event.NOTHING -> continue
                    ConquestBoard.Event.PIECE ->
                        message = "Dernier morceau : ${ConquestBoard.percentOf(board.lastPieceCells)} % d'un coup. Ton plus gros (${ConquestBoard.percentOf(board.biggestCells)} %) rapporte 3 pièces par %."
                    ConquestBoard.Event.HIT -> {
                        run.loseLife()
                        lives = run.lives
                        message = "Touché : ton trait est effacé, une vie en moins."
                        play.direction = ConquestBoard.NONE // waits for the next move of the finger
                        play.moving = false
                        play.px = board.x.toFloat(); play.py = board.y.toFloat()
                        late = 0.0
                        changed()
                    }
                    ConquestBoard.Event.WON -> {
                        percent = board.percent
                        run.winBoard(board.percent, ConquestBoard.percentOf(board.biggestCells))
                        changed()
                        return@LaunchedEffect
                    }
                }
                percent = board.percent
            }
            val glide = minOf(1.0, dt * 30).toFloat() // from cell to cell
            play.px += (board.x - play.px) * glide
            play.py += (board.y - play.py) * glide
            frame++
        }
    }

    Column(Modifier.fillMaxSize().padding(horizontal = 12.dp, vertical = 4.dp)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text("Tableau ${run.board} · rang ${ConquestRun.rank(run.board)}", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.weight(1f))
            Text("Pièces : ${data.coins}", style = s.bodyText(s.ink))
        }
        BoxWithConstraints(Modifier.fillMaxWidth().weight(1f, fill = false).padding(top = 6.dp), contentAlignment = Alignment.TopCenter) {
            val side = minOf(maxWidth, maxHeight)
            Canvas(Modifier.size(side).aspectRatio(1f).clip(RoundedCornerShape(10.dp))) {
                @Suppress("UNUSED_EXPRESSION") frame
                drawBoard(board, play, picture)
            }
        }
        Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("$percent % sur ${ConquestBoard.GOAL} %", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.weight(1f))
            Text("Vies : $lives sur ${ConquestRun.MAX_LIVES}", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
        }
        // The bar, with the goal's mark.
        BoxWithConstraints(Modifier.fillMaxWidth().padding(vertical = 6.dp).height(18.dp), contentAlignment = Alignment.CenterStart) {
            val full = maxWidth
            Box(Modifier.fillMaxWidth().height(12.dp).clip(RoundedCornerShape(6.dp)).background(s.deepTrack)) {
                Box(Modifier.fillMaxWidth(percent / 100f).height(12.dp).background(s.accent))
            }
            Box(Modifier.offset(x = full * (ConquestBoard.GOAL / 100f)).width(3.dp).height(18.dp).background(s.ink))
        }
        Text(message, style = small(s, s.inkMuted), minLines = 2, maxLines = 2)
        // The finger's zone: a slide gives the direction, kept while the finger stays down.
        Box(
            Modifier.fillMaxWidth().weight(0.7f).padding(vertical = 6.dp).clip(RoundedCornerShape(18.dp)).background(s.pageAlt)
                .border(1.dp, s.inkMuted.copy(alpha = 0.6f), RoundedCornerShape(18.dp))
                .pointerInput(board) {
                    val reach = 12.dp.toPx()
                    awaitEachGesture {
                        val down = awaitFirstDown()
                        var from = down.position
                        while (true) {
                            val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                            if (change.changedToUpIgnoreConsumed()) break
                            val by = change.position - from
                            if (maxOf(abs(by.x), abs(by.y)) >= reach) {
                                play.direction = if (abs(by.x) > abs(by.y)) (if (by.x > 0) ConquestBoard.RIGHT else ConquestBoard.LEFT)
                                else (if (by.y > 0) ConquestBoard.DOWN else ConquestBoard.UP)
                                play.moving = true
                                paused = false
                                from = change.position
                            }
                            change.consume()
                        }
                        play.direction = ConquestBoard.NONE
                    }
                },
            contentAlignment = Alignment.Center,
        ) {
            Column(horizontalAlignment = Alignment.CenterHorizontally, modifier = Modifier.padding(12.dp)) {
                Text(if (paused) "En pause" else "Glisse ton doigt ici", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
                Text(
                    if (paused) "Glisse ton doigt pour reprendre." else "Le trait suit ton doigt tant qu'il reste posé.",
                    style = small(s, s.inkMuted), textAlign = TextAlign.Center,
                )
            }
        }
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            TextAction(if (paused) "Reprendre" else "Pause", onClick = { paused = !paused; play.direction = ConquestBoard.NONE })
            TextAction("Nouvelle partie", onClick = { asking = true }, color = s.inkMuted)
        }
    }
    if (asking) AlertDialog(
        onDismissRequest = { asking = false },
        containerColor = s.card,
        title = { Text("Commencer une nouvelle partie ?", style = s.displayText(20.sp)) },
        text = { Text("La conquête en cours s'arrête. Ses images et ses pièces gagnées restent.", style = s.bodyText(s.inkSoft)) },
        confirmButton = { TextAction("Nouvelle partie", onClick = { asking = false; onNew() }) },
        dismissButton = { TextAction("Annuler", onClick = { asking = false }, color = s.inkMuted) },
    )
}

private fun DrawScope.drawBoard(board: ConquestBoard, play: Playing, picture: ImageBitmap?) {
    if (picture != null) {
        // The picture's middle square, whatever its shape.
        val square = minOf(picture.width, picture.height)
        drawImage(
            picture, srcOffset = IntOffset((picture.width - square) / 2, (picture.height - square) / 2), srcSize = IntSize(square, square),
            dstSize = IntSize(size.width.toInt(), size.height.toInt()),
        )
    }
    if (play.hiddenVersion != board.version) {
        play.hidden = Path().apply {
            fillType = PathFillType.EvenOdd
            for (loop in board.outlines()) {
                loop.forEachIndexed { i, (x, y) -> if (i == 0) moveTo(x.toFloat(), y.toFloat()) else lineTo(x.toFloat(), y.toFloat()) }
                close()
            }
        }
        play.hiddenVersion = board.version
    }
    val side = ConquestBoard.SIDE.toFloat()
    scale(size.width / side, size.height / side, pivot = Offset.Zero) {
        clipPath(play.hidden) {
            drawRect(HiddenFill, size = Size(side, side))
            for (i in 4 until ConquestBoard.SIDE * 2 step 6) drawLine(HiddenStripe, Offset(i.toFloat(), 0f), Offset(i - side, side), strokeWidth = 1.6f)
        }
        drawPath(play.hidden, EdgeColor, style = Stroke(0.5f, join = StrokeJoin.Round))
        val trail = board.trail
        if (trail.isNotEmpty()) {
            val line = Path()
            trail.forEachIndexed { i, cell ->
                val x = cell % ConquestBoard.SIDE + 0.5f
                val y = cell / ConquestBoard.SIDE + 0.5f
                if (i == 0) { moveToAndDot(line, x, y) } else line.lineTo(x, y)
            }
            drawPath(line, LineColor, style = Stroke(0.85f, cap = StrokeCap.Round, join = StrokeJoin.Round))
        }
        board.blobs.forEachIndexed { i, b -> drawBlob(b, play.time, i) }
        val player = Offset(play.px + 0.5f, play.py + 0.5f)
        drawCircle(PlayerRing, 1.8f, player)
        drawCircle(Color.White, 1.15f, player)
    }
}

// A line of one cell still shows (a round dot).
private fun moveToAndDot(line: Path, x: Float, y: Float) {
    line.moveTo(x, y)
    line.lineTo(x, y)
}

// A soft body of four lobes that breathes, with two eyes looking where it goes (as on the PC).
private fun DrawScope.drawBlob(b: ConquestBoard.Blob, time: Double, index: Int) {
    val r = b.radius.toFloat()
    val x = b.x.toFloat()
    val y = b.y.toFloat()
    val breath = (1 + 0.05 * sin(time * 5 + index * 2)).toFloat()
    val rx = r * 0.62f * breath
    val ry = r * 0.62f / breath
    for ((dx, dy) in LOBES) drawOval(BlobColor, Offset(x + dx * r - rx, y + dy * r - ry), Size(rx * 2, ry * 2))
    for (side in EYES) {
        val eye = Offset(x + side * r, y - 0.2f * r)
        drawCircle(Color.White, r * 0.23f, eye)
        drawCircle(Color.Black, r * 0.11f, Offset(eye.x + b.dx.toFloat() * r * 0.09f, eye.y + b.dy.toFloat() * r * 0.09f))
    }
}

private val LOBES = listOf(-0.4f to -0.38f, 0.4f to -0.38f, -0.42f to 0.4f, 0.4f to 0.42f)
private val EYES = floatArrayOf(-0.33f, 0.33f)
