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
    val runs: List<GalleryRun>, val hostages: List<Pair<Int, LadderShot>>, val portraits: List<Portrait>, val whoIs: Map<Int, String>,
) {
    val shown = home.shownIn(portraits)
    val crates = home.crates(collection)
    val portrait = portraits.associateBy { it.picture.shot.ImagePath }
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
    BaseData(home, collection, names, LadderStore.coins(context), loadGallery(context), ChessLedger.hostages(context),
        BaseLedger.portraits(context, collection), LadderStore.games(context).associate { it.Id to MuseumPeople.whoIn(it.Subject).values.joinToString(", ") })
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
    var page by remember { mutableIntStateOf(0) } // 0 the museum, 1 the house, 2 the characters, 3 the pictures
    var room by remember { mutableIntStateOf(0) } // the room visited, 0 the hall
    var meeting by remember { mutableStateOf<Pair<String, Int>?>(null) } // someone met in a room
    var theming by remember { mutableStateOf(false) }
    var naming by remember { mutableStateOf<GalleryRun?>(null) } // the game whose character is being told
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
    // Lines asked from the PC: fetched as they come, the page read again each time a room has its own.
    val unvoiced = data?.home?.people?.sumOf { p -> p.looks.count { !it.voiced } } ?: 0
    LaunchedEffect(unvoiced) {
        while (unvoiced > 0) {
            LadderJobs.kick(context, queue = true)
            kotlinx.coroutines.delay(8_000)
            val now = withContext(Dispatchers.IO) { BaseLedger.find(context)?.people?.sumOf { p -> p.looks.count { !it.voiced } } }
            if (now != unvoiced) { version++; break }
        }
    }
    fun change(change: (HomeBase, Int) -> Boolean) {
        if (busy) return
        busy = true
        rogueSaveScope.launch {
            runCatching { BaseLedger.change(context, change) }
            if (runCatching { BaseLedger.toVoice(context) }.getOrNull() != null) LadderJobs.kick(context, queue = true) // new lines to write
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
    fun name(run: GalleryRun, name: String) {
        if (busy) return
        busy = true
        rogueSaveScope.launch {
            runCatching { BaseLedger.name(context, run.key.substringBefore('/').toInt(), name) }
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
    fun give(mine: CollectedPicture, collection: List<CollectedPicture>) {
        if (busy) return
        busy = true
        rogueSaveScope.launch {
            runCatching { if (BaseLedger.change(context) { b, _ -> b.canGive(mine.rank) && b.give(mine.shot.ImagePath, collection) }) LadderStore.deleteShots(context, listOf(mine.shot)) }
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
            BasePictures(d, shown, shown.indexOf(first).coerceAtLeast(0), !busy, ::change, ::sell, onGive = { give(it, d.collection) }, onDelete = { delete(listOf(it)) }) { picked = null }
            return
        }
    }
    val home = d.home
    meeting?.let { (key, place) ->
        val who = home.people.firstOrNull { it.key == key }
        val look = who?.looks?.firstOrNull { it.room == place }
        val forms = if (who == null) emptyList() else home.forms(who, place, d.shown)
        if (look != null && forms.any { it != null }) {
            BackHandler { meeting = null }
            androidx.compose.runtime.key(key, place) { Meeting(who.name, roomName(home, place), look, forms, onLarge = { row, path -> meeting = null; picked = row to path }) { meeting = null } }
            return
        }
    }
    room = room.coerceIn(0, home.rooms.size)
    val wall = d.collection.filter { it.shot.ImagePath in home.wall }
    val safe = d.collection.filter { it.shot.ImagePath in home.safe }
    val rest = d.collection.filter { home.placeOf(it.shot.ImagePath) == HomeBase.RESERVE && it.shot.ImagePath !in d.crates }
    LazyColumn(Modifier.fillMaxSize(), state = list, contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        item { Text("Pièces : ${d.coins}", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(bottom = 8.dp)) }
        item {
            FlowRow(Modifier.padding(bottom = 10.dp), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                listOf("Musée", "Maison", "Personnages", "Images").forEachIndexed { i, label -> PillChip(label, selected = page == i, onClick = { page = i }) }
            }
        }
        if (page == 0) {
            item { MuseumSummary(home, d.collection) }
            if (home.announced && home.risk > 0) item { Text("Prochaine attaque ${whenText(home.nextAttack, true)} : ${home.risk} % de risque. Tes défenses sont dans « Maison ».", style = small(s, s.ink, 14.sp).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(bottom = 10.dp)) }
            item { MuseumOrder(home, d.collection, !busy, ::change) }
            if (home.events.isNotEmpty()) item { News(home, unread) }
            item {
                Head("Les salles · ${home.rooms.size}", "Choisis une salle pour y entrer. Une image exposée longtemps lasse les visiteurs : elle se repose en réserve ou au coffre. Les voleurs visent d'abord ce qui est exposé.")
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    for (r in 0..home.rooms.size) PillChip(if (r == 0) "Hall" else roomName(home, r), selected = room == r, onClick = { room = r })
                }
            }
            if (room == HomeBase.HALL) {
                item { Head("Le hall · ${wall.size}/${home.hallPlaces}", "Chaque image du hall donne un bonus, plus grand avec son rang. Attrait ${home.roomAppeal(HomeBase.HALL, d.collection)}.") }
                tiles(wall, home.hallPlaces, home, { p -> listOfNotNull(bonusText(p.shot.ImagePath, p.rank), interestText(home, p.shot.ImagePath)).joinToString(" · ") }) { row, path -> picked = row to path }
            } else {
                val there = home.pictures(room, d.collection)
                item { Head("${roomName(home, room)} · ${there.size}/${HomeBase.ROOM_PLACES}", roomText(home, room, d.collection)) }
                for (who in home.inRoom(room)) item { Here(who.name, home.forms(who, room, d.shown).any { it != null }) { meeting = who.key to room } }
                tiles(there, HomeBase.ROOM_PLACES, home, { interestText(home, it.shot.ImagePath) }) { row, path -> picked = row to path }
            }
            item { RoomButtons(home, room, d.collection, d.coins, !busy, ::change) { theming = true } }
            if (home.rooms.size > 1) item { PillButton("Remplir toutes les salles au mieux", modifier = Modifier.padding(top = 10.dp), primary = false, enabled = !busy, onClick = { change { b, _ -> b.fillAll(d.collection) } }) }
            item {
                if (home.roomPrice > 0) {
                    Head("Une salle de plus", "Cinq places, et dix de plus en réserve. Trois images d'une même partie, cinq du même rang ou une série complète de D à S y attirent bien plus de monde. Loyer : ${HomeBase.RENT} par partie finie.")
                    PillButton("Ouvrir la salle ${home.rooms.size + 1} : ${home.roomPrice}", primary = false, enabled = !busy && d.coins >= home.roomPrice, onClick = { change { b, c -> b.buyRoom(c) } })
                } else Head("Une salle de plus", "La maison doit d'abord grandir : chaque niveau permet trois salles de plus.")
            }
            item {
                Head("L'équipe", "Un salaire à chaque partie finie. S'il n'y a plus de quoi payer, tout le monde part.")
                MuseumStaff(home, d.coins, !busy, ::change)
            }
            item {
                Head("Trésors des étages · ${home.relics}/${HomeBase.RELICS_MAX}", "Les 15 étages sont les expéditions du musée : chaque boss vaincu rapporte de 15 à 85 pièces, et chaque montée jusqu'au 15e étage un trésor introuvable ailleurs.")
                MuseumRelics(home)
            }
        }
        if (page == 1) {
            item {
                Head("La maison · niveau ${home.house}", "Chaque niveau ouvre une chambre, trois salles de plus au musée, trois places de plus à acheter au coffre et quatre niveaux de murs. Aujourd'hui : ${home.bedrooms} ${if (home.bedrooms > 1) "chambres" else "chambre"}, " +
                    "${home.roomsAllowed} salles, ${home.safeAllowed} places au coffre et ${home.wallsAllowed} niveaux de murs au plus.")
                if (home.housePrice > 0) PillButton("Agrandir la maison : ${home.housePrice}", primary = false, enabled = !busy && d.coins >= home.housePrice, onClick = { change { b, c -> b.buyHouse(c) } })
                else Text("La maison ne dépasse pas le musée : ouvre d'abord une salle de plus.", style = small(s, s.inkMuted))
                Spacer(Modifier.padding(top = 12.dp))
            }
            item { Attack(d, !busy, ::change) }
            item { Head("Le coffre · ${safe.size}/${home.safeTotal}", "Ici, rien ne peut être volé, même aux échecs, sauf une image piégée. Mais rien ne donne de bonus.") }
            tiles(safe, home.safeTotal, home, null) { row, path -> picked = row to path }
            if (home.safePrice > 0) item { PillButton("Une place de plus : ${home.safePrice}", primary = false, enabled = !busy && d.coins >= home.safePrice, onClick = { change { b, c -> b.buySafe(c) } }) }
            else item { Text("Pour d'autres places au coffre, agrandis la maison.", style = small(s, s.inkMuted)) }
            lost(home, d.hostages)
        }
        if (page == 2) {
            item {
                Head("Ils vivent ici · ${home.people.size}/${home.bedrooms}", if (home.people.isEmpty()) "Personne n'est encore sorti de son cadre. Chaque personnage incarné prend une chambre dans la maison."
                    else "Ils changent de salle après chaque partie finie. Fais un tour au musée pour les croiser.")
            }
            items(home.people.size) { Someone(home, it, d.shown, d.coins, !busy, ::change) }
            val themed = home.themes.count { it.isNotEmpty() }
            item {
                Head("Incarner quelqu'un", "Il faut une image de chaque rang, de D à S, dans ${HomeBase.LOOKS_NEEDED} salles à thème, une chambre libre et ${home.embodyPrice} pièces. Une image compte pour une salle quand son titre partage un mot avec le thème.")
                if (themed < HomeBase.LOOKS_NEEDED) Text("Salles à thème : $themed/${HomeBase.LOOKS_NEEDED}. Le thème d'une salle se choisit au musée.", style = small(s, s.inkMuted), modifier = Modifier.padding(bottom = 8.dp))
            }
            val waiting = d.portraits.flatMap { it.who.entries }.groupBy({ it.key }, { it.value }).filter { (key, _) -> home.people.none { it.key == key } }
                .map { (key, names) -> Triple(key, names[0], names.size) }
                .sortedWith(compareByDescending<Triple<String, String, Int>> { (key) -> (1..home.rooms.size).sumOf { r -> d.shown.of(key, r).count { it.isNotEmpty() } } }.thenByDescending { it.third })
            items(waiting.take(20)) { (key, name, count) -> androidx.compose.runtime.key(key) { Candidate(home, key, name, count, d.shown, d.coins, !busy, ::change) } }
            item {
                if (waiting.isEmpty()) Text("Aucun autre personnage dans ta collection.", style = small(s, s.inkMuted))
                if (d.portraits.any { it.who.isEmpty() }) Text("Des images ne disent pas qui elles montrent. Dans « Images », rangées par partie, tu peux indiquer leur personnage.", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 6.dp))
            }
        }
        if (page == 3) {
            item {
                FlowRow(Modifier.padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp), itemVerticalAlignment = Alignment.CenterVertically) {
                    Text("Ranger les images", style = small(s, s.ink, 14.sp))
                    PillChip("Par rang", selected = !byGame, onClick = { byGame = false })
                    PillChip("Par partie", selected = byGame, onClick = { byGame = true })
                }
            }
            if (byGame) {
                val games = d.runs.filter { !it.old }
                item { Head("Tes parties · ${games.size}", if (games.isEmpty()) "Les images gagnées dans tous les jeux arrivent ici." else "Chaque partie avec ce qu'il y manque encore. Touche une image pour la voir en grand.") }
                for (run in games) game(run, d, { deleteRun = it }, { naming = it }) { row, path -> picked = row to path }
            } else {
                item { Head("La réserve · ${rest.size}/${home.capacity}", if (rest.isEmpty()) "Les images gagnées dans tous les jeux arrivent ici." else "Touche une image pour la voir en grand, l'exposer, la mettre au coffre, la piéger, la vendre ou la supprimer.") }
                tiles(rest, rest.size, home, null) { row, path -> picked = row to path }
                val crates = d.collection.filter { it.shot.ImagePath in d.crates }
                if (crates.isNotEmpty()) {
                    item { Head("En caisses · ${crates.size}", "La réserve est pleine : les images les plus récentes attendent ici. Tu peux les vendre ou les mettre au coffre, pas les exposer. Chaque salle ouverte ou agrandie fait de la place.") }
                    tiles(crates, crates.size, home, null) { row, path -> picked = row to path }
                }
            }
            val old = d.runs.filter { it.old }
            if (old.isNotEmpty()) item { Head("L'ancien jeu", "Ces images ne font pas partie de ta collection : elles sont là pour être regardées ou supprimées.") }
            for (run in old) game(run, d, { deleteRun = it }, null) { row, path -> picked = row to path }
        }
    }
    if (theming && room > 0) ThemeDialog(home, room, d.coins, ::change) { theming = false }
    naming?.let { run ->
        val now = d.whoIs[run.key.substringBefore('/').toIntOrNull()].orEmpty()
        WordsDialog("Qui voit-on dans cette partie ?", "", listOf("Le personnage de toutes ses images"), listOf(now.substringBefore(", ")), "Garder", 80, onDismiss = { naming = null }) { said ->
            naming = null
            if (said[0].trim() != now) name(run, said[0])
        }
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
            if (quiet) "Rien à voler pour l'instant" else "Prochaine attaque " + if (home.announced) whenText(home.nextAttack, true) else "bientôt",
            style = s.displayText(18.sp),
        )
        Text(
            if (quiet) "Les voleurs ne se déplacent que s'il y a au moins trois images hors du coffre."
            else "Elle viendra à son heure, que tu sois là ou pas. Force ${home.force} contre tes défenses : ${home.risk} % de risque qu'elle passe. Si elle passe, tu perds une ou deux images.",
            style = small(s, s.inkSoft), modifier = Modifier.padding(top = 2.dp, bottom = 8.dp),
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            if (home.wallsPrice > 0) PillButton("Renforcer les murs, niveau ${home.walls + 1} : ${home.wallsPrice}", primary = false, enabled = enabled && d.coins >= home.wallsPrice, onClick = { change { b, c -> b.buyWalls(c) } })
            if (home.announced && !quiet && !home.guards)
                PillButton("Payer des gardes pour cette fois : ${home.guardsPrice}", primary = false, enabled = enabled && d.coins >= home.guardsPrice, onClick = { change { b, c -> b.buyGuards(c) } })
        }
        if (home.wallsPrice == 0) Text("Pour des murs plus hauts, agrandis la maison.", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 6.dp))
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
private fun LazyListScope.game(run: GalleryRun, d: BaseData, onDelete: (GalleryRun) -> Unit, onName: ((GalleryRun) -> Unit)?, onPick: (List<String>, String) -> Unit) {
    item {
        val s = LocalSectionStyle.current
        Row(Modifier.fillMaxWidth().padding(top = 10.dp, bottom = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(run.title, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
            if (run.deletable && run.all.isNotEmpty()) TextAction("Supprimer", onClick = { onDelete(run) }, color = s.inkMuted, size = 13.sp)
        }
        if (onName != null && run.all.isNotEmpty()) {
            val who = d.whoIs[run.key.substringBefore('/').toIntOrNull()].orEmpty()
            TextAction(if (who.isEmpty()) "Indiquer le personnage" else "Personnage : $who", onClick = { onName(run) }, size = 13.sp)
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
private fun BasePictures(d: BaseData, row: List<String>, start: Int, enabled: Boolean, change: ((HomeBase, Int) -> Boolean) -> Unit, onSell: (String) -> Unit, onGive: (CollectedPicture) -> Unit, onDelete: (LadderShot) -> Unit, onBack: () -> Unit) {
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
            PictureWords(d, path, enabled, change, onSell = { selling = path }, onGive = onGive, onDelete = { confirm = path }, onBack)
        }
    }
    selling?.let { sold ->
        val mine = d.mine[sold]
        if (mine == null) selling = null // taken since
        else if (neededByRun(mine)) KeptDialog { selling = null }
        else SellDialog(mine.rank, trapped = sold in d.home.traps, onDismiss = { selling = null }) { selling = null; onSell(sold) }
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
private fun PictureWords(d: BaseData, path: String, enabled: Boolean, change: ((HomeBase, Int) -> Boolean) -> Unit, onSell: () -> Unit, onGive: (CollectedPicture) -> Unit, onDelete: () -> Unit, onBack: () -> Unit) {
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
    d.portrait[path]?.let { p ->
        val who = p.who.values.joinToString(" et ")
        val room = home.roomOf(p.title)
        Text(
            if (who.isEmpty()) "Personne n'est indiqué sur cette image : tu peux le faire dans « Images », par partie."
            else if (room == 0) "Personnage : $who. Son titre ne va avec le thème d'aucune salle."
            else "Personnage : $who. Son titre va avec la salle $room, « ${home.themes[room - 1]} ».",
            style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp),
        )
    }
    if (path in d.crates) Text("Elle attend dans une caisse : la réserve est pleine. Vends des images ou agrandis le musée pour pouvoir l'exposer.", style = small(s, s.ink, 14.sp), modifier = Modifier.padding(top = 4.dp))
    FlowRow(Modifier.padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (mine != null) {
            home.asked?.takeIf { home.canGive(mine.rank) }?.let { PillButton("Vendre au collectionneur : ${it.coins} pièces", enabled = enabled, onClick = { giving = true }) }
            // With many rooms, the hall and those with a free place.
            var offered = 0
            if (path !in d.crates) for (to in HomeBase.HALL..home.rooms.size) {
                val hall = to == HomeBase.HALL
                val full = home.pictures(to, d.collection).size >= (if (hall) home.hallPlaces else HomeBase.ROOM_PLACES)
                if (to == place || offered >= 12 || (home.rooms.size > 6 && full && !hall)) continue
                offered++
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
    if (giving && mine != null && neededByRun(mine)) KeptDialog { giving = false }
    else if (giving && mine != null) GiveDialog(home.asked?.coins ?: 0, onDismiss = { giving = false }) {
        giving = false
        onGive(mine)
    }
    if (mine != null) Text(
        if (path in home.traps) "Elle est piégée : si l'ordi te prend une pièce de ce rang aux échecs, c'est elle qu'il emporte, et sa porte s'ouvre à toi."
        else if (HomeBase.canTrap(mine.rank)) "Aux échecs, laisse l'ordi te prendre ${when (mine.rank) { "D" -> "un pion"; "C" -> "un cavalier ou un fou"; "B" -> "une tour"; else -> "ta dame" }} : " +
            "il emporte cette image, et tu entres chez lui la reprendre, avec les siennes. Le piège ne sert qu'une fois."
        else "L'ordi ne prend jamais d'image de rang S aux échecs : elle ne peut pas servir d'appât.",
        style = small(s, s.inkMuted), modifier = Modifier.padding(top = 8.dp),
    )
}
