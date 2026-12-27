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
import androidx.compose.foundation.shape.RoundedCornerShape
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
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.media.LocalImage
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// « Base » on the phone (the PC's LadderView.Base.cs; rules in HomeBase.kt and docs/base/RULES.md): the wall and its bonuses,
// the safe, the reserve, the next attack, what was lost and found. BaseLedger reads and writes it at once.

private class BaseData(val home: HomeBase, val collection: List<CollectedPicture>, val names: Map<String, String>, val coins: Int)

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
    BaseData(home, collection, names, LadderStore.coins(context))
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

@Composable
internal fun BaseSection(onSeen: () -> Unit) {
    val context = LocalContext.current
    val s = LocalSectionStyle.current
    var data by remember { mutableStateOf<BaseData?>(null) }
    var failed by remember { mutableStateOf(false) }
    var unread by remember { mutableIntStateOf(0) }
    var version by remember { mutableIntStateOf(0) }
    var picked by remember { mutableStateOf<String?>(null) }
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
    val d = data
    if (d == null) {
        if (failed) Text("La base n'a pas pu s'ouvrir. Change d'onglet et reviens.", style = s.bodyText(s.ink), modifier = Modifier.padding(s.base.grid * 2))
        return
    }
    val mine = d.collection.firstOrNull { it.shot.ImagePath == picked }
    if (mine != null) {
        BackHandler { picked = null }
        BasePicture(d, mine, !busy, ::change) { picked = null }
        return
    }
    val home = d.home
    val wall = d.collection.filter { it.shot.ImagePath in home.wall }
    val safe = d.collection.filter { it.shot.ImagePath in home.safe }
    val rest = d.collection.filter { it.shot.ImagePath !in home.wall && it.shot.ImagePath !in home.safe }
    LazyColumn(Modifier.fillMaxSize(), state = list, contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        item { Text("Pièces : ${d.coins}", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(bottom = 8.dp)) }
        item { Attack(d, !busy, ::change) }
        if (home.events.isNotEmpty()) item { News(home, unread) }
        item { Head("Le mur · ${wall.size}/${HomeBase.WALL_PLACES}", "Chaque image accrochée donne un bonus, plus grand avec son rang. C'est aussi ce que les voleurs visent d'abord.") }
        tiles(wall, HomeBase.WALL_PLACES, home, { bonusText(it.shot.ImagePath, it.rank) }) { picked = it }
        item { Head("Le coffre · ${safe.size}/${home.safePlaces}", "Ici, rien ne peut être volé, même aux échecs, sauf une image piégée. Mais rien ne donne de bonus.") }
        tiles(safe, home.safePlaces, home, null) { picked = it }
        if (home.safePrice > 0) item { PillButton("Une place de plus : ${home.safePrice}", primary = false, enabled = !busy && d.coins >= home.safePrice, onClick = { change { b, c -> b.buySafe(c) } }) }
        if (home.stolen.isNotEmpty()) item { Stolen(home) }
        item { Head("La réserve · ${rest.size}", if (rest.isEmpty()) "Les images gagnées dans tous les jeux arrivent ici." else "Touche une image pour l'accrocher, la mettre au coffre ou la piéger.") }
        tiles(rest, rest.size, home, null) { picked = it }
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
        if (home.walls > 0 || home.guards) Text(
            "Murs niveau ${home.walls} : −${home.walls * HomeBase.WALLS_FORCE} % de risque" + if (home.guards) " · gardes en place : −${HomeBase.GUARDS_FORCE} %" else "",
            style = small(s, s.inkMuted), modifier = Modifier.padding(top = 8.dp),
        )
    }
}

@Composable
private fun News(home: HomeBase, unread: Int) {
    val s = LocalSectionStyle.current
    Column(Modifier.padding(top = 10.dp).fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(s.card).padding(14.dp)) {
        Text("Ce qui s'est passé", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
        home.events.reversed().take(maxOf(3, unread)).forEachIndexed { i, e ->
            Text(
                when (e.what) {
                    HomeBase.HELD -> "Une attaque a échoué : rien n'a bougé."
                    HomeBase.LOST -> "Des voleurs ont emporté une image de rang ${e.rank}."
                    else -> "Une image de rang ${e.rank} est revenue chez toi."
                },
                style = small(s, s.ink).copy(fontWeight = if (i < unread) FontWeight.SemiBold else FontWeight.Normal), modifier = Modifier.padding(top = 3.dp),
            )
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Stolen(home: HomeBase) {
    Head(
        if (home.stolen.size == 1) "1 image volée" else "${home.stolen.size} images volées",
        "Gagne un tableau de conquête ou bats un boss d'étage : une image perdue de ce rang au plus revient. Certaines passent aussi aux enchères.",
    )
    FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        for ((rank, all) in home.stolen.groupBy { HomeBase.rankIndex(it.rank) }.toSortedMap(compareByDescending { it })) RankChip(rank, "Rang ${"DCBAS"[rank]} : ${all.size}")
    }
}

private fun LazyListScope.tiles(pictures: List<CollectedPicture>, places: Int, home: HomeBase, about: ((CollectedPicture) -> String)?, onPick: (String) -> Unit) =
    items((0 until places).chunked(3)) { row ->
        val s = LocalSectionStyle.current
        Row(Modifier.fillMaxWidth().padding(bottom = 10.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            for (i in row) {
                val p = pictures.getOrNull(i)
                if (p == null) Box(Modifier.weight(1f).aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)).background(s.accentSoft), contentAlignment = Alignment.Center) {
                    Text("Libre", style = small(s, s.accentInk))
                }
                else Column(Modifier.weight(1f).clickable { onPick(p.shot.ImagePath) }) {
                    LocalImage(p.shot.ImagePath, Modifier.fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)), maxSide = 400)
                    Row(Modifier.padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        RankChip(HomeBase.rankIndex(p.rank))
                        if (p.shot.ImagePath in home.traps) Text("Piégée", style = small(s, s.accentInk).copy(fontWeight = FontWeight.SemiBold))
                    }
                    if (about != null) Text(about(p), style = small(s, s.ink, 12.sp))
                }
            }
            repeat(3 - row.size) { Spacer(Modifier.weight(1f)) }
        }
    }

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun BasePicture(d: BaseData, mine: CollectedPicture, enabled: Boolean, change: ((HomeBase, Int) -> Boolean) -> Unit, onBack: () -> Unit) {
    val s = LocalSectionStyle.current
    val home = d.home
    val path = mine.shot.ImagePath
    val onWall = path in home.wall
    val inSafe = path in home.safe
    val wallFull = d.collection.count { it.shot.ImagePath in home.wall } >= HomeBase.WALL_PLACES
    val safeFull = d.collection.count { it.shot.ImagePath in home.safe } >= home.safePlaces
    fun put(wall: Boolean, safe: Boolean) = change { b, _ -> b.put(path, wall, safe, d.collection) }
    AuctionPage(mine.shot, null) {
        Text(d.names[path].orEmpty().ifEmpty { "Une image de ta collection" }, style = s.displayText(20.sp))
        Row(Modifier.padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            RankChip(HomeBase.rankIndex(mine.rank), "Rang ${mine.rank}")
            Text(if (onWall) "Au mur" else if (inSafe) "Au coffre" else "En réserve", style = s.bodyText(s.ink))
        }
        Text("Au mur, elle donne : ${bonusText(path, mine.rank)}.", style = small(s, s.ink, 14.sp))
        FlowRow(Modifier.padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            if (!onWall) PillButton(if (wallFull) "Mur plein" else "Accrocher au mur", enabled = enabled && !wallFull, onClick = { put(wall = true, safe = false) })
            if (!inSafe) PillButton(if (safeFull) "Coffre plein" else "Mettre au coffre", primary = false, enabled = enabled && !safeFull, onClick = { put(wall = false, safe = true) })
            if (onWall || inSafe) PillButton("Remettre en réserve", primary = false, enabled = enabled, onClick = { put(wall = false, safe = false) })
            if (path !in home.traps && HomeBase.canTrap(mine.rank)) HomeBase.trapPrice(mine.rank).let { price ->
                PillButton("Piéger : $price pièces", primary = false, enabled = enabled && d.coins >= price, onClick = { change { b, c -> b.buyTrap(path, mine.rank, c) } })
            }
            PillButton("Retour à la base", primary = false, onClick = onBack)
        }
        Text(
            if (path in home.traps) "Elle est piégée : si l'ordi te prend une pièce de ce rang aux échecs, c'est elle qu'il emporte, et sa porte s'ouvre à toi."
            else if (HomeBase.canTrap(mine.rank)) "Aux échecs, laisse l'ordi te prendre ${when (mine.rank) { "D" -> "un pion"; "C" -> "un cavalier ou un fou"; "B" -> "une tour"; else -> "ta dame" }} : " +
                "il emporte cette image, et tu entres chez lui la reprendre, avec les siennes. Le piège ne sert qu'une fois."
            else "L'ordi ne prend jamais d'image de rang S aux échecs : elle ne peut pas servir d'appât.",
            style = small(s, s.inkMuted), modifier = Modifier.padding(top = 8.dp),
        )
    }
}
