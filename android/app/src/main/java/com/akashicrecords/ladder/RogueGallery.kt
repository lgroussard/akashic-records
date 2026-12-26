package com.akashicrecords.ladder

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.data.LadderShot
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.ZoomableLocalImage
import com.akashicrecords.media.rememberPageZoomState
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// The gallery of every game and run: the stage pictures a run reached (a floor not reached stays a dark locked tile,
// no peeking; the current run shows nothing at or after its floor); enemies are not shown. A picture opens large
// (zoom and pan), one swipe from the run's others; one picture or a whole finished run can be deleted for good, after
// a confirmation. An older game (before the roguelike) shows all its pictures, by « manche ».

/** A tile: a stage and its picture, or locked (null). */
private class GalleryTile(val stage: Int, val shot: LadderShot?, val name: String, val board: Int = 0, val word: String = "Tableau", val held: Boolean = false, val lot: String = "", val why: String = "") {
    /** « Étage 5 », a conquest's « Tableau 2, rang C », a chess level, or a sale's « Lot 3 ». */
    val label get() = if (lot.isNotEmpty()) lot else if (board == 0) "Étage $stage" else "$word $board, rang ${ConquestRun.rank(board)}"
}

// keptFrom: the first floor the run under way still needs (its floor, and the floor below whose picture the boss
// shows); a picture from there on cannot be deleted. Int.MAX_VALUE for a finished run.
private class GalleryRun(val key: String, val title: String, val tiles: List<GalleryTile>, val all: List<LadderShot>, val deletable: Boolean, val keptFrom: Int = Int.MAX_VALUE) {
    val visible: List<GalleryTile> get() = tiles.filter { it.shot != null }
}

private suspend fun loadGallery(context: android.content.Context): List<GalleryRun> = withContext(Dispatchers.IO) {
    val out = ArrayList<GalleryRun>()
    ChessLedger.notePictures(context)
    val held = ChessLedger.hostages(context).map { it.second.ImagePath }.toHashSet()
    val stolen = (BaseLedger.find(context)?.stolen ?: emptyList()).map { it.path }.toHashSet()
    val gone = LadderStore.games(context).flatMap { GameState.gone(it.State) }.toHashSet() // out of the collection, the file stays
    for (game in LadderStore.games(context)) {
        val shots = LadderStore.shots(context, game.Id)
        val stages = LadderStore.stages(context, game.Id)
        val conquest = ConquestRun.fromJson(game.State)
        if (conquest != null) {
            if (shots.isEmpty() && conquest.isOver) continue
            val tiles = (1..ConquestRun.BOARDS).mapNotNull { b ->
                val stage = ConquestRun.stage(b)
                if (!conquest.hasWon(b)) GalleryTile(stage, null, "", b)
                else shots.firstOrNull { it.Stage == stage }?.let { shot -> GalleryTile(stage, shot, stages.firstOrNull { it.Position == stage }?.Name ?: "", b) }
            }
            if (tiles.isNotEmpty()) out.add(GalleryRun("${game.Id}/0", "Conquête" + (if (conquest.isOver) "" else " (en cours)") + " · " + LadderCriteria.split(game.Subject).first, tiles, shots, conquest.isOver,
                if (conquest.isOver) Int.MAX_VALUE else ConquestRun.stage(conquest.board)))
            continue
        }
        val chess = ChessRun.fromJson(game.State)
        if (chess != null) {
            if (shots.isEmpty() && !game.IsCurrent) continue
            val tiles = (1..ChessRun.LEVELS).mapNotNull { l ->
                val stage = ChessRun.stage(l)
                if (!chess.hasWon(l)) GalleryTile(stage, null, "", l, "Niveau")
                else shots.firstOrNull { it.Stage == stage }?.let { shot -> GalleryTile(stage, shot, stages.firstOrNull { it.Position == stage }?.Name ?: "", l, "Niveau") }
            }
            if (tiles.isNotEmpty()) out.add(GalleryRun("${game.Id}/0", "Échecs" + (if (game.IsCurrent) " (en cours)" else "") + " · " + LadderCriteria.split(game.Subject).first, tiles, shots, !game.IsCurrent))
            continue
        }
        val sale = AuctionSale.fromJson(game.State)
        if (sale != null) {
            if (shots.isNotEmpty() || !sale.isOver) out.add(auctionRun(game, sale, shots, stages))
            continue
        }
        val run = RogueRun.fromJson(game.State)
        fun name(round: Int, k: Int) = stages.firstOrNull { it.Round == round && it.Position == k }?.Name
            ?: stages.firstOrNull { it.Position == k && run == null }?.Name ?: ""
        val rounds = (shots.map { it.Round } + listOfNotNull(run?.runIndex)).toSortedSet(compareByDescending { it })
        for (round in rounds) {
            val ofRound = shots.filter { it.Round == round }
            if (run == null) {
                val tiles = ofRound.filter { it.Stage in 1..LadderMath.STAGES }.sortedBy { it.Stage }.map { GalleryTile(it.Stage, it, name(round, it.Stage)) }
                if (tiles.isNotEmpty()) out.add(GalleryRun("${game.Id}/$round", "Manche ${round + 1} · ${game.Subject}", tiles, ofRound, true))
                continue
            }
            val current = round == run.runIndex && !run.over
            var limit = run.reached.getOrElse(round) { 0 }
            if (current) limit = minOf(limit, run.floor - 1)
            val tiles = (1..LadderMath.STAGES).mapNotNull { k ->
                if (k > limit) GalleryTile(k, null, "")
                else ofRound.firstOrNull { it.Stage == k }?.let { GalleryTile(k, it, name(round, k)) }
            }
            if (ofRound.isEmpty() && !current) continue
            out.add(GalleryRun("${game.Id}/$round", "Run ${round + 1}" + (if (current) " (en cours)" else "") + " · " + LadderCriteria.split(game.Subject).first, tiles, ofRound, !current,
                if (current) maxOf(1, run.floor - 1) else Int.MAX_VALUE))
        }
    }
    // The pictures the chess keep hostage: neither seen nor deleted. A picture sold leaves its place dark.
    out.map { r ->
        if (r.tiles.none { it.shot != null && it.shot.ImagePath in gone } && r.all.none { it.ImagePath in held || it.ImagePath in stolen }) r
        else GalleryRun(r.key, r.title, r.tiles.map { t ->
            if (t.shot == null) t
            else if (t.shot.ImagePath in held) GalleryTile(t.stage, null, "", t.board, t.word, held = true, lot = t.lot)
            else if (t.shot.ImagePath in stolen) GalleryTile(t.stage, null, "", t.board, t.word, lot = t.lot, why = "volée, à retrouver")
            else if (t.shot.ImagePath in gone) GalleryTile(t.stage, null, "", t.board, t.word, lot = t.lot, why = "sortie de ta collection")
            else t
        }, r.all, r.deletable && r.all.none { it.ImagePath in held || it.ImagePath in stolen }, r.keptFrom)
    }
}

// A sale's six lots: those won open, the others dark; a lot not played yet does not tell its rank. The sale under way cannot
// be deleted, nor its pictures.
private fun auctionRun(game: com.akashicrecords.data.LadderGame, sale: AuctionSale, shots: List<LadderShot>, stages: List<com.akashicrecords.data.LadderStage>): GalleryRun {
    val tiles = (1..AuctionSale.LOTS).map { l ->
        val stage = sale.stage(l)
        val shot = if (sale.hasWon(l)) shots.firstOrNull { it.Stage == stage } else null
        val why = when {
            shot != null -> ""
            l > sale.results.size -> if (sale.isOver) "pas vendu" else "encore voilé"
            else -> when (sale.results[l - 1].buyer) {
                AuctionSale.BARONESS -> "chez la Baronne"
                AuctionSale.COLONEL -> "chez le Colonel"
                AuctionSale.MISER -> "chez Grippesou"
                AuctionSale.ME -> if (l == sale.lentLot) "rendue à ta collection" else "image supprimée"
                else -> "invendu"
            }
        }
        GalleryTile(stage, shot, if (shot == null) "" else stages.firstOrNull { it.Position == stage }?.Name ?: "", lot = if (l > sale.results.size) "Lot $l" else "Lot $l, rang ${sale.rank(l)}", why = why)
    }
    return GalleryRun("${game.Id}/0", "Enchères" + (if (sale.isOver) "" else " (en cours)") + " · " + LadderCriteria.split(game.Subject).first, tiles, shots, sale.isOver, if (sale.isOver) Int.MAX_VALUE else 0)
}

@Composable
internal fun RogueGallery() {
    val context = LocalContext.current
    val s = LocalSectionStyle.current
    val scope = rememberCoroutineScope()
    var version by remember { mutableIntStateOf(0) }
    var runs by remember { mutableStateOf<List<GalleryRun>?>(null) }
    var viewing by remember { mutableStateOf<Pair<GalleryRun, Int>?>(null) }
    var deleteRun by remember { mutableStateOf<GalleryRun?>(null) }
    // Reloaded after its own deletions and after each sync that brought changes (a picture deleted on the PC goes).
    val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    LaunchedEffect(version, synced) { runs = loadGallery(context) }
    fun delete(shots: List<LadderShot>) {
        scope.launch {
            withContext(Dispatchers.IO) { LadderStore.deleteShots(context, shots) }
            version++
        }
    }
    val list = runs ?: return
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        if (list.isEmpty()) item { Text("Les images gagnées apparaîtront ici, partie après partie.", style = s.bodyText(s.inkMuted)) }
        for (run in list) {
            item(run.key) {
                Row(Modifier.fillMaxWidth().padding(top = 10.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(run.title, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                    if (run.deletable && run.all.isNotEmpty()) TextAction("Supprimer", onClick = { deleteRun = run }, color = s.inkMuted, size = 13.sp)
                }
            }
            items(run.tiles.chunked(3), key = { run.key + "/" + it.first().stage }) { row ->
                Row(Modifier.fillMaxWidth().padding(bottom = 10.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    for (tile in row) {
                        val shot = tile.shot
                        Column(Modifier.weight(1f).let { m -> if (shot != null) m.clickable { viewing = run to run.visible.indexOf(tile) } else m }) {
                            if (shot != null) LocalImage(shot.ImagePath, Modifier.fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)), maxSide = 400)
                            else Box(
                                Modifier.fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)).background(RogueColors.locked),
                                contentAlignment = Alignment.Center,
                            ) { Text(if (tile.held) "${tile.label}\nen otage aux échecs" else if (tile.why.isNotEmpty()) "${tile.label}\n${tile.why}" else if (tile.board > 0) "${tile.label}\npas gagné" else "Étage ${tile.stage}\nverrouillé", style = small(s, s.inkMuted, 12.sp), textAlign = TextAlign.Center) }
                            Text(
                                if (shot == null) " " else if (tile.lot.isNotEmpty()) "${tile.label} · ${tile.name}" else if (tile.board > 0) "${ConquestRun.rank(tile.board)} · ${tile.name}" else "${tile.stage}. ${tile.name}",
                                style = small(s, s.inkMuted, 12.sp), maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(top = 4.dp),
                            )
                        }
                    }
                    repeat(3 - row.size) { Spacer(Modifier.weight(1f)) }
                }
            }
        }
    }
    viewing?.let { (run, at) ->
        if (run.visible.isEmpty()) viewing = null
        else GalleryViewer(run, at.coerceIn(0, run.visible.size - 1), onClose = { viewing = null }) { shot ->
            viewing = null
            delete(listOf(shot))
        }
    }
    deleteRun?.let { run ->
        AlertDialog(
            onDismissRequest = { deleteRun = null },
            containerColor = s.card,
            title = { Text("Supprimer cette partie ?", style = s.displayText(20.sp)) },
            text = { Text("Ses ${run.all.size} images seront effacées pour de bon.", style = s.bodyText(s.inkSoft)) },
            confirmButton = { TextAction("Supprimer", onClick = { deleteRun = null; delete(run.all) }) },
            dismissButton = { TextAction("Annuler", onClick = { deleteRun = null }, color = s.inkMuted) },
        )
    }
}

/** A picture large, zoomable and pannable, the run's other pictures one swipe away (when not zoomed). */
@Composable
private fun GalleryViewer(run: GalleryRun, start: Int, onClose: () -> Unit, onDelete: (LadderShot) -> Unit) {
    val s = LocalSectionStyle.current
    val tiles = run.visible
    val pager = rememberPagerState(initialPage = start) { tiles.size }
    var zoomed by remember { mutableStateOf(false) }
    var confirm by remember { mutableStateOf<LadderShot?>(null) }
    var blocked by remember { mutableStateOf(false) }
    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(s.deep)) {
            Row(Modifier.fillMaxWidth().background(s.bar).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextAction("Fermer", onClick = onClose)
                Text(
                    "${pager.currentPage + 1} / ${tiles.size}", style = small(s, s.inkMuted),
                    textAlign = TextAlign.Center, modifier = Modifier.weight(1f),
                )
                TextAction("Supprimer", onClick = {
                    val current = tiles[pager.currentPage]
                    if (current.stage >= run.keptFrom) blocked = true else confirm = current.shot
                }, color = s.inkMuted)
            }
            HorizontalPager(state = pager, modifier = Modifier.fillMaxWidth().weight(1f), userScrollEnabled = !zoomed) { page ->
                val zoom = rememberPageZoomState(page == pager.currentPage) { zoomed = it }
                ZoomableLocalImage(tiles[page].shot?.ImagePath, zoom, Modifier.fillMaxSize())
            }
            val tile = tiles[pager.currentPage.coerceIn(0, tiles.size - 1)]
            Text(
                "${tile.label} · ${tile.name}",
                style = s.bodyText(s.ink), maxLines = 2, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.fillMaxWidth().background(s.bar).padding(horizontal = 16.dp, vertical = 14.dp),
            )
        }
        confirm?.let { shot ->
            AlertDialog(
                onDismissRequest = { confirm = null },
                containerColor = s.card,
                title = { Text("Supprimer cette image ?", style = s.displayText(20.sp)) },
                text = { Text("Elle sera effacée pour de bon.", style = s.bodyText(s.inkSoft)) },
                confirmButton = { TextAction("Supprimer", onClick = { confirm = null; onDelete(shot) }) },
                dismissButton = { TextAction("Annuler", onClick = { confirm = null }, color = s.inkMuted) },
            )
        }
        if (blocked) AlertDialog(
            onDismissRequest = { blocked = false },
            containerColor = s.card,
            title = { Text("Cette image doit rester", style = s.displayText(20.sp)) },
            text = { Text("La partie en cours a encore besoin de cette image : elle pourra être supprimée plus tard.", style = s.bodyText(s.inkSoft)) },
            confirmButton = { TextAction("OK", onClick = { blocked = false }) },
        )
    }
}
