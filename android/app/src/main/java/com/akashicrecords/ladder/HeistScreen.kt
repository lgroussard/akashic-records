package com.akashicrecords.ladder

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextMeasurer
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.drawText
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.media.loadCachedImage
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import kotlin.math.floor

// The break-in on the phone (the PC's LadderView.Heist.cs and HeistView.cs; rules in Heist.kt and docs/echecs/RULES.md). The
// squares lit are those to stay off with the next move. A move is a touch on a square beside the player (on the player: wait).

private val GroundA = Color(0xFF3B3F52)
private val GroundB = Color(0xFF424760)
private val WallTop = Color(0xFF1D1F2B)
private val Lit = Color(0xFFF2B63C).copy(alpha = 0.62f)
private val Beam = Color(0xFF9A6A10)
private val StepDot = Color(0xFF7FD1A0).copy(alpha = 0.55f)
private val DoorClosed = Color(0xFF8A5A2C)
private val Gilt = Color(0xFFD9A441)
private val Veil = Color(0xFF8E2F3A)
private val Label = Color(0xFFFFF7EA)

/** The card that says a door is open: on the levels and at the end of a game. */
@Composable
internal fun HouseDoor(run: ChessRun, onEnter: () -> Unit) {
    val s = LocalSectionStyle.current
    Column(Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(14.dp)).background(s.card).padding(12.dp)) {
        Text("Ton piège a marché !", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
        Text(
            "La porte du niveau ${run.doors[0].level} est restée ouverte. Va reprendre ce qui est à toi, et un peu plus.",
            style = small(s, s.inkSoft), modifier = Modifier.padding(top = 2.dp, bottom = 8.dp),
        )
        PillButton("Entrer chez l'ordi", onClick = onEnter)
    }
}

@Composable
internal fun HouseScreen(run: ChessRun, version: Int, onMove: (Int) -> Unit, onLeave: () -> Unit, onClose: () -> Unit) {
    val house = run.house ?: return
    HousePage(house, run.baits, version, "Chez l'ordi, niveau ${house.level}", "tes images restent en otage chez l'ordi", "Retour aux échecs", onMove, onLeave, onClose)
}

/** A break-in, at the computer's or at a collector's; [baits]: the player's own pictures, shown in their frames. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun HousePage(house: Heist, baits: List<String>, version: Int, title: String, caught: String, back: String, onMove: (Int) -> Unit, onLeave: () -> Unit, onClose: () -> Unit) {
    val s = LocalSectionStyle.current
    @Suppress("UNUSED_EXPRESSION") version
    Column(Modifier.fillMaxSize().padding(horizontal = 12.dp, vertical = 4.dp)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(
                if (house.caught) "Attrapé !" else if (house.out) "Te voilà dehors" else title,
                style = s.displayText(20.sp()), maxLines = 1, modifier = Modifier.weight(1f),
            )
            if (!house.over) Text("Gardes debout : ${house.guardsUp(house.alarm)}", style = small(s, s.ink).copy(fontWeight = FontWeight.SemiBold))
        }
        HouseView(house, baits, version, Modifier.fillMaxWidth().weight(1f).padding(vertical = 6.dp), onMove)
        Column(Modifier.fillMaxWidth().weight(0.42f, fill = false).verticalScroll(rememberScrollState())) {
            Text(
                if (house.caught) "Un garde t'a vu. Tu lâches tout et tu files : $caught."
                else if (house.out) (if (house.taken.isEmpty()) "Tu ressors les mains vides, mais entier." else "Tout ce que tu portais est à toi, et de retour dans ta collection.")
                else "Touche une case voisine pour avancer, ou toi pour attendre. Ne finis jamais ton tour sur une case éclairée. La porte est toujours sûre. " +
                    "Chaque image prise réveille un garde ; celle du coffre, deux.",
                style = small(s, s.inkSoft),
            )
            FlowRow(Modifier.padding(vertical = 8.dp), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                house.loot.forEachIndexed { i, rank ->
                    val got = i in house.taken
                    Box(Modifier.clip(RoundedCornerShape(8.dp)).background(if (got) Color(0xFFDCEAD8) else s.accentSoft).padding(horizontal = 8.dp, vertical = 2.dp)) {
                        Text((if (got) "✓ " else "") + if (rank == 0) "La tienne" else "Rang ${ChessRun.rank(rank)}", style = small(s, if (got) Color(0xFF2C5A2A) else s.accentInk))
                    }
                }
            }
            if (house.over) PillButton(back, onClick = onClose)
            else PillButton(
                if (!house.atDoor) "Reviens à la porte pour sortir" else if (house.taken.isEmpty()) "Ressortir les mains vides" else "Sortir avec le butin",
                primary = house.taken.isNotEmpty(), enabled = house.atDoor, onClick = onLeave,
            )
        }
    }
}

private fun Int.sp() = androidx.compose.ui.unit.TextUnit(toFloat(), androidx.compose.ui.unit.TextUnitType.Sp)

@Composable
private fun HouseView(house: Heist, baits: List<String>, version: Int, modifier: Modifier, onMove: (Int) -> Unit) {
    val context = LocalContext.current
    val measurer = rememberTextMeasurer()
    val move by rememberUpdatedState(onMove)
    var pictures by remember(house) { mutableStateOf<Map<Int, ImageBitmap>>(emptyMap()) } // the player's own, by loot
    LaunchedEffect(house) {
        pictures = baits.indices.mapNotNull { i -> loadCachedImage(baits[i], 300) { MediaFiles.resolve(context, baits[i]) }?.let { i to it } }.toMap()
    }
    val touch = Modifier.pointerInput(house) {
        detectTapGestures { p ->
            val cell = minOf(size.width / house.width.toFloat(), size.height / house.height.toFloat())
            val x = floor((p.x - (size.width - cell * house.width) / 2) / cell).toInt()
            val y = floor((p.y - (size.height - cell * house.height) / 2) / cell).toInt()
            if (house.over || house.cell(x, y) == Heist.WALL) return@detectTapGestures
            (Heist.WAIT..Heist.LEFT).firstOrNull { house.to(house.at, it) == y * house.width + x }?.let { move(it) }
        }
    }
    Canvas(modifier.then(touch)) {
        @Suppress("UNUSED_EXPRESSION") version // drawn again at each move: the house's fields are not states
        val cell = minOf(size.width / house.width, size.height / house.height)
        val origin = Offset((size.width - cell * house.width) / 2, (size.height - cell * house.height) / 2)
        fun at(c: Int) = Rect(origin + Offset(c % house.width * cell, c / house.width * cell), Size(cell + 0.5f, cell + 0.5f))
        // Once caught, what is lit is what saw the player.
        val up = house.guardsUp(house.alarm)
        val lit = if (house.caught) house.watched(house.turn, up) else house.danger()
        for (c in 0 until house.width * house.height) {
            val x = c % house.width
            val y = c / house.width
            val wall = house.cell(x, y) == Heist.WALL
            val r = at(c)
            drawRect(if (wall) WallTop else if ((x + y) % 2 == 0) GroundA else GroundB, r.topLeft, r.size)
            if (wall || !lit[c]) continue
            drawRect(Lit, r.topLeft, r.size)
            // Stripes too: the lit squares do not rest on colour alone.
            drawLine(Beam, r.topLeft + Offset(cell * 0.15f, cell * 0.85f), r.topLeft + Offset(cell * 0.85f, cell * 0.15f), 1.5.dp.toPx())
        }
        val loaded = house.taken.isNotEmpty()
        val door = at(house.door).deflate(cell * 0.08f)
        drawRoundRect(if (loaded) Gilt else DoorClosed, door.topLeft, door.size, CornerRadius(6.dp.toPx()))
        write(measurer, "Porte", door, cell * 0.26f, if (loaded) WallTop else Label)
        if (!house.over) for (m in Heist.UP..Heist.LEFT) {
            val to = house.to(house.at, m)
            if (to >= 0 && !lit[to]) drawCircle(StepDot, cell * 0.12f, at(to).topLeft + Offset(cell / 2, cell / 2))
        }
        for (i in house.places.indices) {
            if (i in house.taken) continue
            val box = at(house.places[i]).deflate(cell * 0.17f)
            val mine = if (house.loot[i] == 0) pictures[i] else null
            if (mine == null) drawRect(Veil, box.topLeft, box.size)
            else {
                val side = minOf(mine.width, mine.height)
                drawImage(
                    mine, IntOffset((mine.width - side) / 2, (mine.height - side) / 2), IntSize(side, side),
                    IntOffset(box.left.toInt(), box.top.toInt()), IntSize(box.width.toInt(), box.height.toInt()),
                )
            }
            drawRect(Gilt, box.topLeft, box.size, style = Stroke(2.dp.toPx()))
            if (house.loot[i] > 0) write(measurer, ChessRun.rank(house.loot[i]), box, cell * 0.4f, Label)
        }
        for (g in 0 until up) drawPiece(-house.guards[g].piece, at(house.guards[g].at(house.turn)).topLeft + Offset(cell * 0.08f, cell * 0.08f), cell * 0.84f)
        val me = at(house.at).topLeft
        val centre = me + Offset(cell / 2, cell / 2)
        drawCircle(if (house.caught) Color(0xFFE0564A) else Color(0xFF5FC58C), cell * 0.27f, centre)
        drawCircle(Color(0xFF14301F), cell * 0.27f, centre, style = Stroke(1.5.dp.toPx()))
        drawCircle(WallTop, cell * 0.04f, me + Offset(cell * 0.42f, cell * 0.46f))
        drawCircle(WallTop, cell * 0.04f, me + Offset(cell * 0.58f, cell * 0.46f))
    }
}

private fun DrawScope.write(measurer: TextMeasurer, text: String, box: Rect, height: Float, ink: Color) {
    val laid = measurer.measure(text, TextStyle(fontSize = height.toSp(), fontWeight = FontWeight.Bold, color = ink), softWrap = false)
    drawText(laid, topLeft = Offset(box.center.x - laid.size.width / 2f, box.center.y - laid.size.height / 2f))
}
