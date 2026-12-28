package com.akashicrecords.ladder

import android.content.Context
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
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
import com.akashicrecords.data.LadderShot
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.ZoomableLocalImage
import com.akashicrecords.media.rememberPageZoomState
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.PillChip
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// « Base » on the phone (the PC's LadderView.Base.cs; rules in HomeBase.kt and docs/base/RULES.md): the museum (MuseumScreen.kt),
// the hall and its bonuses, the safe, the lost pictures, the reserve (or every game with what it lacks), the next attack, what was lost and found. A
// picture opens large, the others of its row one swipe away. BaseLedger reads and writes it at once.

private class BaseData(
    val home: HomeBase, val collection: List<CollectedPicture>, val names: Map<String, String>, val coins: Int,
    val runs: List<GalleryRun>, val hostages: List<Pair<Int, LadderShot>>,
) {
    val mine = collection.associateBy { it.shot.ImagePath }
    private val tiles = runs.flatMap { r -> r.visible.map { it.shot!!.ImagePath to it } }.toMap()
    private val runOf = runs.flatMap { r -> r.all.map { it.ImagePath to r } }.toMap()
    fun shot(path: String): LadderShot? = mine[path]?.shot ?: tiles[path]?.shot
    fun run(path: String): GalleryRun? = runOf[path]
    fun name(path: String): String = names[path].orEmpty().ifEmpty { tiles[path]?.name.orEmpty() }.ifEmpty { "Une image de ta collection" }
    fun from(path: String): String = listOfNotNull(tiles[path]?.label, runOf[path]?.title).joinToString(" · ")
    /** The game under way still needs it. */
    fun kept(path: String): Boolean = (shot(path)?.Stage ?: 0) >= (runOf[path]?.keptFrom ?: Int.MAX_VALUE)
}

/** Read again; opened if it never was. [unread] news are told apart until the screen is left. */
private suspend fun loadBase(context: Context, unread: (Int) -> Unit): BaseData? = withContext(Dispatchers.IO) {
    BaseLedger.settle(context)
    var home = BaseLedger.find(context) ?: return@withContext null
    if (!home.opened || home.unread > 0) {
        unread(home.unread)
        BaseLedger.change(context) { b, _ -> b.open(); true }
        home = BaseLedger.find(context) ?: return@withContext null
    }
    val collection = LadderStore.collection(context).sortedByDescending { HomeBase.rankIndex(it.rank) }
    val stages = collection.map { it.game.Id }.distinct().associateWith { LadderStore.stages(context, it) }
    val names = collection.associate { p -> p.shot.ImagePath to (stages[p.game.Id]?.firstOrNull { it.Round == p.shot.Round && it.Position == p.shot.Stage }?.Name ?: "") }
    BaseData(home, collection, names, LadderStore.coins(context), loadGallery(context), ChessLedger.hostages(context))
}

private fun bonusText(path: String, rank: String): String {
    val n = HomeBase.bonusSize(path, rank)
    return when (HomeBase.bonusKind(path)) {
        HomeBase.LUCK -> "+$n % de chance de S aux échecs"
        HomeBase.SLOW -> "taches $n % plus lentes en conquête"
        HomeBase.STRENGTH -> "clics $n % plus forts aux étages"
        else -> "+$n pièces par partie finie"
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun BaseSection(onSeen: () -> Unit) {
    val context = LocalContext.current
    val s = LocalSectionStyle.current
    var data by remember { mutableStateOf<BaseData?>(null) }
    var failed by remember { mutableStateOf(false) }
    var unread by remember { mutableIntStateOf(0) }
    var version by remember { mutableIntStateOf(0) }
    var picked by remember { mutableStateOf<Pair<List<String>, String>?>(null) } // a row, and the picture opened
    var byGame by remember { mutableStateOf(false) }
    var deleteRun by remember { mutableStateOf<GalleryRun?>(null) }
    var busy by remember { mutableStateOf(false) } // a change is being written
    val list = rememberLazyListState()
    val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    LaunchedEffect(version, synced) {
        var fresh = 0
        val d = loadBase(context) { fresh = it }
        if (d != null) { data = d; onSeen() } else failed = true
        if (fresh > 0) unread = fresh
    }
    fun change(change: (HomeBase, Int) -> Boolean) {
        if (busy) return
        busy = true
        rogueSaveScope.launch {
            runCatching { BaseLedger.change(context, change) }
            withContext(Dispatchers.Main) { busy = false; version++ }
        }
    }
    fun delete(shots: List<LadderShot>) {
        if (busy) return
        busy = true
        rogueSaveScope.launch {
            runCatching { LadderStore.deleteShots(context, shots) }
            withContext(Dispatchers.Main) { busy = false; version++ }
        }
    }
    fun sell(path: String) {
        if (busy) return
        busy = true
        rogueSaveScope.launch {
            runCatching { LadderStore.sellPicture(context, path) }
            withContext(Dispatchers.Main) { busy = false; version++ }
        }
    }
    val d = data
    if (d == null) {
        if (failed) Text("La base n'a pas pu s'ouvrir. Change d'onglet et reviens.", style = s.bodyText(s.ink), modifier = Modifier.padding(s.base.grid * 2))
        return
    }
    picked?.let { (row, first) ->
        val shown = row.filter { d.shot(it) != null } // one deleted or taken since is gone
        if (shown.isNotEmpty()) {
            BackHandler { picked = null }
            BasePictures(d, shown, shown.indexOf(first).coerceAtLeast(0), !busy, ::change, ::sell, onDelete = { delete(listOf(it)) }) { picked = null }
            return
        }
    }
    val home = d.home
    val wall = d.collection.filter { it.shot.ImagePath in home.wall }
    val safe = d.collection.filter { it.shot.ImagePath in home.safe }
    val rest = d.collection.filter { home.placeOf(it.shot.ImagePath) == HomeBase.RESERVE }
    LazyColumn(Modifier.fillMaxSize(), state = list, contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        item { Text("Pièces : ${d.coins}", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(bottom = 8.dp)) }
        item { MuseumSummary(home, d.collection) }
        item { MuseumOrder(home, d.collection, !busy, ::change) }
        item { Attack(d, !busy, ::change) }
        if (home.events.isNotEmpty()) item { News(home, unread) }
        item { Head("Le hall · ${wall.size}/${home.hallPlaces}", "Chaque image du hall donne un bonus, plus grand avec son rang. Attrait ${home.roomAppeal(HomeBase.HALL, d.collection)}. Une image exposée longtemps lasse les visiteurs : elle se repose en réserve ou au coffre. Les voleurs visent d'abord ce qui est exposé.") }
        tiles(wall, home.hallPlaces, home, { p -> listOfNotNull(bonusText(p.shot.ImagePath, p.rank), interestText(home, p.shot.ImagePath)).joinToString(" · ") }) { row, path -> picked = row to path }
        item { RoomButtons(home, HomeBase.HALL, d.collection, d.coins, !busy, ::change) }
        for (room in 1..home.rooms.size) {
            val there = home.pictures(room, d.collection)
            item { Head("Salle $room · ${there.size}/${HomeBase.ROOM_PLACES}", roomText(home, room, d.collection)) }
            tiles(there, HomeBase.ROOM_PLACES, home, { interestText(home, it.shot.ImagePath) }) { row, path -> picked = row to path }
            item { RoomButtons(home, room, d.collection, d.coins, !busy, ::change) }
        }
        if (home.roomPrice > 0) item {
            Head("Une salle de plus", "Cinq places. Trois images d'une même partie, cinq du même rang ou une série complète de D à S y attirent bien plus de monde. Loyer : ${HomeBase.RENT} par partie finie.")
            PillButton("Ouvrir la salle ${home.rooms.size + 1} : ${home.roomPrice}", primary = false, enabled = !busy && d.coins >= home.roomPrice, onClick = { change { b, c -> b.buyRoom(c) } })
        }
        item {
            Head("L'équipe", "Un salaire à chaque partie finie. S'il n'y a plus de quoi payer, tout le monde part.")
            MuseumStaff(home, d.coins, !busy, ::change)
        }
        item {
            Head("Trésors des étages · ${home.relics}/${HomeBase.RELICS_MAX}", "Les 15 étages sont les expéditions du musée : chaque boss vaincu rapporte de 15 à 85 pièces, et chaque montée jusqu'au 15e étage un trésor introuvable ailleurs.")
            MuseumRelics(home)
        }
        item { Head("Le coffre · ${safe.size}/${home.safeTotal}", "Ici, rien ne peut être volé, même aux échecs, sauf une image piégée. Mais rien ne donne de bonus.") }
        tiles(safe, home.safeTotal, home, null) { row, path -> picked = row to path }
        if (home.safePrice > 0) item { PillButton("Une place de plus : ${home.safePrice}", primary = false, enabled = !busy && d.coins >= home.safePrice, onClick = { change { b, c -> b.buySafe(c) } }) }
        lost(home, d.hostages)
        item {
            FlowRow(Modifier.padding(top = 22.dp), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp), itemVerticalAlignment = Alignment.CenterVertically) {
                Text("Ranger les images", style = small(s, s.ink, 14.sp))
                PillChip("Par rang", selected = !byGame, onClick = { byGame = false })
                PillChip("Par partie", selected = byGame, onClick = { byGame = true })
            }
        }
        if (byGame) {
            val games = d.runs.filter { !it.old }
            item { Head("Tes parties · ${games.size}", if (games.isEmpty()) "Les images gagnées dans tous les jeux arrivent ici." else "Chaque partie avec ce qu'il y manque encore. Touche une image pour la voir en grand.") }
            for (run in games) game(run, d, { deleteRun = it }) { row, path -> picked = row to path }
        } else {
            item { Head("La réserve · ${rest.size}", if (rest.isEmpty()) "Les images gagnées dans tous les jeux arrivent ici." else "Touche une image pour la voir en grand, l'exposer, la mettre au coffre, la piéger, la vendre ou la supprimer.") }
            tiles(rest, rest.size, home, null) { row, path -> picked = row to path }
        }
        val old = d.runs.filter { it.old }
        if (old.isNotEmpty()) item { Head("L'ancien jeu", "Ces images ne font pas partie de ta collection : elles sont là pour être regardées ou supprimées.") }
        for (run in old) game(run, d, { deleteRun = it }) { row, path -> picked = row to path }
    }
    deleteRun?.let { run ->
        val trapped = run.all.count { it.ImagePath in home.traps }
        AlertDialog(
            onDismissRequest = { deleteRun = null },
            containerColor = s.card,
            title = { Text("Supprimer cette partie ?", style = s.displayText(20.sp)) },
            text = { Text("Ses ${run.all.size} images seront effacées pour de bon." + if (trapped > 0) " Les pièges posés dessus sont perdus avec elles." else "", style = s.bodyText(s.inkSoft)) },
            confirmButton = { TextAction("Supprimer", onClick = { deleteRun = null; delete(run.all) }) },
            dismissButton = { TextAction("Annuler", onClick = { deleteRun = null }, color = s.inkMuted) },
        )
    }
}

@Composable
private fun Head(title: String, note: String) {
    val s = LocalSectionStyle.current
    Text(title, style = s.displayText(18.sp), modifier = Modifier.padding(top = 18.dp))
    Text(note, style = small(s, s.inkMuted), modifier = Modifier.padding(top = 2.dp, bottom = 8.dp))
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Attack(d: BaseData, enabled: Boolean, change: ((HomeBase, Int) -> Boolean) -> Unit) {
    val s = LocalSectionStyle.current
    val home = d.home
    val quiet = d.collection.count { it.shot.ImagePath !in home.safe } < HomeBase.LEAST_EXPOSED
    Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(s.card).padding(14.dp)) {
        Text(
            if (quiet) "Rien à voler pour l'instant" else if (home.announced) "Attaque après ta prochaine partie !" else "Prochaine attaque dans ${home.toGo} parties finies",
            style = s.displayText(18.sp),
        )
        Text(
            if (quiet) "Les voleurs ne se déplacent que s'il y a au moins trois images hors du coffre."
            else if (home.announced) "Force ${home.force} contre tes défenses : ${home.risk} % de risque qu'elle passe. Si elle passe, tu perds une ou deux images."
            else "Tu sauras sa force une partie avant.",
            style = small(s, s.inkSoft), modifier = Modifier.padding(top = 2.dp, bottom = 8.dp),
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            if (home.wallsPrice > 0) PillButton("Renforcer les murs, niveau ${home.walls + 1} : ${home.wallsPrice}", primary = false, enabled = enabled && d.coins >= home.wallsPrice, onClick = { change { b, c -> b.buyWalls(c) } })
            if (home.announced && !quiet && !home.guards)
                PillButton("Payer des gardes pour cette fois : ${HomeBase.GUARDS_PRICE}", primary = false, enabled = enabled && d.coins >= HomeBase.GUARDS_PRICE, onClick = { change { b, c -> b.buyGuards(c) } })
        }
        if (home.walls > 0 || home.guards || HomeBase.GUARD in home.staff || home.relics > 3) Text(
            "Murs niveau ${home.walls} : −${home.walls * HomeBase.WALLS_FORCE} % de risque" + (if (HomeBase.GUARD in home.staff) " · gardien : −${HomeBase.GUARD_FORCE} %" else "") +
                (if (home.relics > 3) " · lion de pierre : −${HomeBase.RELIC_FORCE} %" else "") + (if (home.guards) " · gardes en place : −${HomeBase.GUARDS_FORCE} %" else ""),
            style = small(s, s.inkMuted), modifier = Modifier.padding(top = 8.dp),
        )
    }
}

@Composable
private fun News(home: HomeBase, unread: Int) {
    val s = LocalSectionStyle.current
    Column(Modifier.padding(top = 10.dp).fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(s.card).padding(14.dp)) {
        Text("Ce qui s'est passé", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
        val shown = home.events.reversed().take(maxOf(4, unread + 2))
        // Visitors and expeditions are told but never counted as news.
        fun counted(e: HomeBase.Event) = e.what != HomeBase.VISITED && e.what != HomeBase.CLIMBED
        shown.forEachIndexed { i, e ->
            Text(
                newsText(e),
                style = small(s, s.ink).copy(fontWeight = if (counted(e) && shown.take(i).count(::counted) < unread) FontWeight.SemiBold else FontWeight.Normal), modifier = Modifier.padding(top = 3.dp),
            )
        }
    }
}

/** The pictures thieves took and those the chess hold: dark, with who has them. */
private fun LazyListScope.lost(home: HomeBase, hostages: List<Pair<Int, LadderShot>>) {
    val all = home.stolen.sortedByDescending { HomeBase.rankIndex(it.rank) }.map { Triple("Rang ${it.rank}", "emportée par des voleurs", "") } + hostages.map { (level, shot) ->
        val rank = LadderPrompts.RANKS[LadderPrompts.rankOf(shot.Stage)].letter
        Triple("Rang $rank", "en otage aux échecs, niveau $level", "Rançon : ${ChessRun.ransomPrice(rank)} pièces")
    }
    if (all.isEmpty()) return
    item {
        Head(
            "Images perdues · ${all.size}",
            "Gagne un tableau de conquête ou bats un boss d'étage : une image perdue de ce rang au plus revient. Certaines passent aussi aux enchères." +
                if (hostages.isNotEmpty()) " Celles en otage se rachètent ou se reprennent aussi dans l'onglet Échecs." else "",
        )
    }
    items(all.chunked(3)) { row ->
        Row(Modifier.fillMaxWidth().padding(bottom = 10.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            for ((label, why, under) in row) Dark(label, why, under, Modifier.weight(1f))
            repeat(3 - row.size) { Spacer(Modifier.weight(1f)) }
        }
    }
}

/** A picture that cannot be seen. */
@Composable
private fun Dark(label: String, why: String, under: String, modifier: Modifier) {
    val s = LocalSectionStyle.current
    Column(modifier) {
        Box(Modifier.fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)).background(RogueColors.locked).padding(4.dp), contentAlignment = Alignment.Center) {
            Text("$label\n$why", style = small(s, s.inkMuted, 12.sp), textAlign = TextAlign.Center)
        }
        if (under.isNotEmpty()) Text(under, style = small(s, s.ink, 12.sp), modifier = Modifier.padding(top = 4.dp))
    }
}

/** A game: its title, its pictures, and dark places for those it lacks (the old game has none). */
private fun LazyListScope.game(run: GalleryRun, d: BaseData, onDelete: (GalleryRun) -> Unit, onPick: (List<String>, String) -> Unit) {
    item {
        val s = LocalSectionStyle.current
        Row(Modifier.fillMaxWidth().padding(top = 10.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(run.title, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
            if (run.deletable && run.all.isNotEmpty()) TextAction("Supprimer", onClick = { onDelete(run) }, color = s.inkMuted, size = 13.sp)
        }
    }
    val row = run.visible.map { it.shot!!.ImagePath }
    items((if (run.old) run.visible else run.tiles).chunked(3)) { line ->
        val s = LocalSectionStyle.current
        Row(Modifier.fillMaxWidth().padding(bottom = 10.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            for (tile in line) {
                val path = tile.shot?.ImagePath
                if (path == null) Dark(tile.label, if (tile.held) "en otage aux échecs" else tile.why.ifEmpty { if (tile.board > 0) "pas gagné" else "pas encore atteint" }, "", Modifier.weight(1f))
                else Tile(path, d.mine[path]?.rank, d.home, tile.label, places = true, Modifier.weight(1f)) { onPick(row, path) }
            }
            repeat(3 - line.size) { Spacer(Modifier.weight(1f)) }
        }
    }
}

/** A picture of the base; [rank] null: not in the collection (the old game). */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Tile(path: String, rank: String?, home: HomeBase, about: String?, places: Boolean, modifier: Modifier, onPick: () -> Unit) {
    val s = LocalSectionStyle.current
    Column(modifier.clickable(onClick = onPick)) {
        LocalImage(path, Modifier.fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)), maxSide = 400)
        FlowRow(Modifier.padding(top = 4.dp), horizontalArrangement = Arrangement.spacedBy(6.dp), itemVerticalAlignment = Alignment.CenterVertically) {
            if (rank != null) RankChip(HomeBase.rankIndex(rank))
            if (places && home.placeOf(path) != HomeBase.RESERVE) Text(placeText(home.placeOf(path)), style = small(s, s.ink, 12.sp))
            if (path in home.traps) Text("Piégée", style = small(s, s.accentInk).copy(fontWeight = FontWeight.SemiBold))
        }
        if (about != null) Text(about, style = small(s, s.ink, 12.sp))
    }
}

private fun LazyListScope.tiles(pictures: List<CollectedPicture>, places: Int, home: HomeBase, about: ((CollectedPicture) -> String?)?, onPick: (List<String>, String) -> Unit) =
    items((0 until places).chunked(3)) { row ->
        val s = LocalSectionStyle.current
        Row(Modifier.fillMaxWidth().padding(bottom = 10.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            for (i in row) {
                val p = pictures.getOrNull(i)
                if (p == null) Box(Modifier.weight(1f).aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)).background(s.accentSoft), contentAlignment = Alignment.Center) {
                    Text("Libre", style = small(s, s.accentInk))
                }
                else Tile(p.shot.ImagePath, p.rank, home, about?.invoke(p), places = false, Modifier.weight(1f)) { onPick(pictures.map { it.shot.ImagePath }, p.shot.ImagePath) }
            }
            repeat(3 - row.size) { Spacer(Modifier.weight(1f)) }
        }
    }

/** A picture large (zoom and pan), the row's others one swipe away when not zoomed; a tap leaves the picture alone on the screen. */
@Composable
private fun BasePictures(d: BaseData, row: List<String>, start: Int, enabled: Boolean, change: ((HomeBase, Int) -> Boolean) -> Unit, onSell: (String) -> Unit, onDelete: (LadderShot) -> Unit, onBack: () -> Unit) {
    val s = LocalSectionStyle.current
    val pager = rememberPagerState(initialPage = start) { row.size }
    var zoomed by remember { mutableStateOf(false) }
    var alone by remember { mutableStateOf(false) }
    var confirm by remember { mutableStateOf<String?>(null) }
    var selling by remember { mutableStateOf<String?>(null) }
    val path = row[pager.currentPage.coerceIn(0, row.size - 1)]
    Column(Modifier.fillMaxSize()) {
        HorizontalPager(state = pager, modifier = Modifier.fillMaxWidth().weight(1f).background(s.deep), userScrollEnabled = !zoomed, key = { row.getOrElse(it) { _ -> "" } }) { page ->
            val zoom = rememberPageZoomState(page == pager.currentPage) { zoomed = it }
            ZoomableLocalImage(row.getOrNull(page), zoom, Modifier.fillMaxSize(), onTap = { alone = !alone })
        }
        if (!alone) Column(Modifier.fillMaxWidth().weight(1f, fill = false).verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = 14.dp)) {
            Text(
                (if (row.size > 1) "${pager.currentPage + 1} / ${row.size} · glisse pour la suivante, touche" else "Touche") + " l'image pour la voir seule",
                style = small(s, s.inkMuted, 12.sp), modifier = Modifier.padding(bottom = 6.dp),
            )
            PictureWords(d, path, enabled, change, onSell = { selling = path }, onDelete = { confirm = path }, onBack)
        }
    }
    selling?.let { sold ->
        val rank = d.mine[sold]?.rank
        if (rank == null) selling = null // taken since
        else SellDialog(rank, trapped = sold in d.home.traps, onDismiss = { selling = null }) { selling = null; onSell(sold) }
    }
    confirm?.let { gone ->
        val kept = d.kept(gone)
        AlertDialog(
            onDismissRequest = { confirm = null },
            containerColor = s.card,
            title = { Text(if (kept) "Cette image doit rester" else "Supprimer cette image ?", style = s.displayText(20.sp)) },
            text = {
                Text(
                    if (kept) "La partie en cours a encore besoin de cette image : elle pourra être supprimée plus tard."
                    else "Elle sera effacée pour de bon." + if (gone in d.home.traps) " Son piège est perdu avec elle." else "",
                    style = s.bodyText(s.inkSoft),
                )
            },
            confirmButton = { TextAction(if (kept) "OK" else "Supprimer", onClick = { confirm = null; if (!kept) d.shot(gone)?.let(onDelete) }) },
            dismissButton = { if (!kept) TextAction("Annuler", onClick = { confirm = null }, color = s.inkMuted) },
        )
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun PictureWords(d: BaseData, path: String, enabled: Boolean, change: ((HomeBase, Int) -> Boolean) -> Unit, onSell: () -> Unit, onDelete: () -> Unit, onBack: () -> Unit) {
    val s = LocalSectionStyle.current
    val home = d.home
    val mine = d.mine[path]
    val place = home.placeOf(path)
    val safeFull = d.collection.count { it.shot.ImagePath in home.safe } >= home.safeTotal
    var giving by remember(path) { mutableStateOf(false) }
    fun put(to: Int) = change { b, _ -> b.put(path, to, d.collection) }
    Text(d.name(path), style = s.displayText(20.sp))
    Text(d.from(path), style = small(s, s.inkMuted), modifier = Modifier.padding(top = 2.dp))
    if (mine != null) {
        Row(Modifier.padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            RankChip(HomeBase.rankIndex(mine.rank), "Rang ${mine.rank}")
            Text(placeText(place), style = s.bodyText(s.ink))
        }
        Text("Dans le hall, elle donne : ${bonusText(path, mine.rank)}.", style = small(s, s.ink, 14.sp))
        interestText(home, path)?.let { Text("Les visiteurs s'en lassent ($it) : hors des salles, elle se repose à chaque partie finie.", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp)) }
    }
    FlowRow(Modifier.padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (mine != null) {
            home.asked?.takeIf { home.canGive(mine.rank) }?.let { PillButton("Vendre au collectionneur : ${it.coins} pièces", enabled = enabled, onClick = { giving = true }) }
            for (to in HomeBase.HALL..home.rooms.size) {
                if (to == place) continue
                val hall = to == HomeBase.HALL
                val full = home.pictures(to, d.collection).size >= (if (hall) home.hallPlaces else HomeBase.ROOM_PLACES)
                PillButton(
                    if (hall) { if (full) "Hall plein" else "Exposer dans le hall" } else if (full) "Salle $to pleine" else "Exposer en salle $to",
                    primary = hall, enabled = enabled && !full, onClick = { put(to) },
                )
            }
            if (place != HomeBase.IN_SAFE) PillButton(if (safeFull) "Coffre plein" else "Mettre au coffre", primary = false, enabled = enabled && !safeFull, onClick = { put(HomeBase.IN_SAFE) })
            if (place != HomeBase.RESERVE) PillButton("Remettre en réserve", primary = false, enabled = enabled, onClick = { put(HomeBase.RESERVE) })
            if (path !in home.traps && HomeBase.canTrap(mine.rank)) HomeBase.trapPrice(mine.rank).let { price ->
                PillButton("Piéger : $price pièces", primary = false, enabled = enabled && d.coins >= price, onClick = { change { b, c -> b.buyTrap(path, mine.rank, c) } })
            }
            PillButton("Vendre : ${AuctionResale.price(mine.rank)} pièces", primary = false, enabled = enabled, onClick = onSell)
        }
        PillButton("Supprimer", primary = false, enabled = enabled, onClick = onDelete)
        PillButton("Retour à la base", primary = false, onClick = onBack)
    }
    if (giving && mine != null) GiveDialog(home.asked?.coins ?: 0, onDismiss = { giving = false }) {
        giving = false
        change { b, _ -> b.canGive(mine.rank) && b.give(path, d.collection) }
    }
    if (mine != null) Text(
        if (path in home.traps) "Elle est piégée : si l'ordi te prend une pièce de ce rang aux échecs, c'est elle qu'il emporte, et sa porte s'ouvre à toi."
        else if (HomeBase.canTrap(mine.rank)) "Aux échecs, laisse l'ordi te prendre ${when (mine.rank) { "D" -> "un pion"; "C" -> "un cavalier ou un fou"; "B" -> "une tour"; else -> "ta dame" }} : " +
            "il emporte cette image, et tu entres chez lui la reprendre, avec les siennes. Le piège ne sert qu'une fois."
        else "L'ordi ne prend jamais d'image de rang S aux échecs : elle ne peut pas servir d'appât.",
        style = small(s, s.inkMuted), modifier = Modifier.padding(top = 8.dp),
    )
}
