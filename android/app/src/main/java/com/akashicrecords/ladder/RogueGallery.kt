package com.akashicrecords.ladder

import com.akashicrecords.data.LadderShot
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// The pictures by game, for « Base » (BaseScreen.kt): the stage pictures a run reached (a floor not reached stays a dark
// locked tile, no peeking; the current run shows nothing at or after its floor); enemies are not shown. An older game (before
// the roguelike) shows all its pictures, by « manche ».

/** A tile: a stage and its picture, or locked (null). */
internal class GalleryTile(val stage: Int, val shot: LadderShot?, val name: String, val board: Int = 0, val word: String = "Tableau", val held: Boolean = false, val lot: String = "", val why: String = "") {
    /** « Étage 5 », a conquest's « Tableau 2, rang C », a chess level, or a sale's « Lot 3 ». */
    val label get() = if (lot.isNotEmpty()) lot else if (board == 0) "Étage $stage" else "$word $board, rang ${ConquestRun.rank(board)}"
}

// keptFrom: the first floor the run under way still needs (its floor, and the floor below whose picture the boss
// shows); a picture from there on cannot be deleted. Int.MAX_VALUE for a finished run.
internal class GalleryRun(val key: String, val title: String, val tiles: List<GalleryTile>, val all: List<LadderShot>, val deletable: Boolean, val keptFrom: Int = Int.MAX_VALUE, val old: Boolean = false) {
    val visible: List<GalleryTile> get() = tiles.filter { it.shot != null }
}

/** A picture sold is deleted: the run under way may still need this one (of the collection, the other games never do). */
internal fun neededByRun(picture: CollectedPicture): Boolean {
    val run = (if (picture.game.IsCurrent) RogueRun.fromJson(picture.game.State) else null) ?: return false
    return !run.over && picture.shot.Round == run.runIndex && picture.shot.Stage >= maxOf(1, run.floor - 1)
}

internal suspend fun loadGallery(context: android.content.Context): List<GalleryRun> = withContext(Dispatchers.IO) {
    val out = ArrayList<GalleryRun>()
    ChessLedger.notePictures(context)
    val held = ChessLedger.hostages(context).map { it.second.ImagePath }.toHashSet()
    val stolen = (BaseLedger.find(context)?.stolen ?: emptyList()).map { it.path }.toHashSet()
    val gone = LadderStore.games(context).flatMap { GameState.gone(it.State) }.toHashSet() // out of the collection, the file stays
    val found = LadderStore.games(context).flatMap { GameState.found(it.State) }.toHashSet() // a conquest's or a sale's, got later
    val collectors = LadderStore.held(context).associate { it.path to AuctionTexts.AT[it.who] }
    // The lots still to come of the special sale under way: not deleted meanwhile.
    val offered = AuctionSale.fromJson(LadderStore.currentOf(context, AuctionSale.KIND)?.State)?.takeIf { !it.isOver }?.let { x -> x.finds.drop(x.results.size).map { it.path } }.orEmpty().toHashSet()
    for (game in LadderStore.games(context)) {
        val shots = LadderStore.shots(context, game.Id)
        val stages = LadderStore.stages(context, game.Id)
        val conquest = ConquestRun.fromJson(game.State)
        if (conquest != null) {
            if (shots.isEmpty() && conquest.isOver) continue
            val tiles = (1..ConquestRun.BOARDS).mapNotNull { b ->
                val stage = ConquestRun.stage(b)
                if (!conquest.hasWon(b) && shots.none { it.Stage == stage && it.ImagePath in found }) GalleryTile(stage, null, "", b, why = shots.firstOrNull { it.Stage == stage }?.let { collectors[it.ImagePath] }.orEmpty())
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
            // A special sale's pictures are at their place in their conquests.
            if (!sale.isSpecial && (shots.isNotEmpty() || !sale.isOver)) out.add(auctionRun(game, sale, shots, stages, found, collectors))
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
                if (tiles.isNotEmpty()) out.add(GalleryRun("${game.Id}/$round", "Manche ${round + 1} · ${game.Subject}", tiles, ofRound, true, old = true))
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
        if (r.tiles.none { it.shot != null && it.shot.ImagePath in gone } && r.all.none { it.ImagePath in held || it.ImagePath in stolen || it.ImagePath in offered }) r
        else GalleryRun(r.key, r.title, r.tiles.map { t ->
            if (t.shot == null) t
            else if (t.shot.ImagePath in held) GalleryTile(t.stage, null, "", t.board, t.word, held = true, lot = t.lot)
            else if (t.shot.ImagePath in stolen) GalleryTile(t.stage, null, "", t.board, t.word, lot = t.lot, why = "volée, à retrouver")
            else if (t.shot.ImagePath in gone) GalleryTile(t.stage, null, "", t.board, t.word, lot = t.lot, why = "sortie de ta collection")
            else t
        }, r.all, r.deletable && r.all.none { it.ImagePath in held || it.ImagePath in stolen || it.ImagePath in offered }, r.keptFrom, r.old)
    }
}

// A sale's six lots: those won open, the others dark; a lot not played yet does not tell its rank. The sale under way cannot
// be deleted, nor its pictures.
private fun auctionRun(game: com.akashicrecords.data.LadderGame, sale: AuctionSale, shots: List<LadderShot>, stages: List<com.akashicrecords.data.LadderStage>, found: Set<String>, collectors: Map<String, String>): GalleryRun {
    val tiles = (1..AuctionSale.LOTS).map { l ->
        val stage = sale.stage(l)
        val made = shots.firstOrNull { it.Stage == stage }
        val shot = made?.takeIf { sale.hasWon(l) || it.ImagePath in found }
        val holder = collectors[made?.ImagePath].orEmpty()
        val why = when {
            shot != null -> ""
            holder.isNotEmpty() -> holder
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
