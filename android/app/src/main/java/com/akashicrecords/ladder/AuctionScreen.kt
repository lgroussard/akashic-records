package com.akashicrecords.ladder

import android.content.Context
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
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
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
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
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.graphics.drawscope.translate
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot
import com.akashicrecords.data.LadderStage
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.ZoomableLocalImage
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

// « Enchères » on the phone (the PC's LadderView.Auction.cs; rules in Auction.kt and docs/encheres/RULES.md): six veiled lots
// against three collectors, and the shop where pictures of the collection are sold. Every choice is made on a copy, written,
// and only then shown, one answer at a time. The buttons sit under the picture, never over it.

internal const val AUCTION_INTRO =
    "Six images voilées sont vendues une par une : deux de rang D, une C, une B, une A et une S, dans le désordre (le S n'est jamais dans les trois premiers lots). " +
        "Tu ne connais que leur titre, qui donne un indice sur l'image, et l'endroit d'où elles viennent. En face, trois collectionneurs insupportables, avec leurs manies et une bourse pour toute la vente : " +
        "fais-les monter sur une croûte, ils n'auront plus rien quand le S arrivera. Tu mises tes pièces, gagnées dans les autres jeux ou en revendant tes images."

private class AuctionData(val game: LadderGame?, val stored: AuctionSale?, val shots: List<LadderShot>, val stages: Map<Int, LadderStage>, val coins: Int,
    /** The pictures found again for a special sale (0 without one, or while one is under way), its hours; what the collectors hold; the break-in under way. */
    val waiting: Int, val opens: Long, val closes: Long, val held: List<AuctionSale.HeldPicture>, val raid: Pair<Int, Raid>?, val plan: List<HomeBase.SaleSlot>) {
    val specialOpen get() = waiting > 0 && opens <= System.currentTimeMillis() / 1000
    fun shot(sale: AuctionSale, lot: Int) = shots.firstOrNull { it.Stage == sale.stage(lot) }
    fun name(sale: AuctionSale, lot: Int) = stages[sale.stage(lot)]?.Name ?: ""
    fun title(sale: AuctionSale, lot: Int) = if (lot == sale.lentLot) "Une de tes images perdues" else sale.title(lot, LadderPrompts.lotTitle(stages[sale.stage(lot)]?.Enemies ?: ""))
}

private suspend fun loadAuction(context: Context): AuctionData = withContext(Dispatchers.IO) {
    val game = LadderStore.currentOf(context, AuctionSale.KIND)
    // A picture won here and sold since is no longer shown.
    val gone = LadderStore.games(context).flatMap { GameState.gone(it.State) }.toHashSet()
    val sale = AuctionSale.fromJson(game?.State)
    val shots = (game?.let { g -> LadderStore.shots(context, g.Id, 0).filter { it.ImagePath !in gone } } ?: emptyList()) +
        // The lost picture among the lots is another game's: its file, at this lot's place.
        (if (game != null && sale != null && sale.lentLot > 0) listOf(LadderShot(GameId = game.Id, Round = 0, Stage = sale.stage(sale.lentLot), ImagePath = sale.lent, CreatedAt = "")) else emptyList()) +
        // A special sale's lots are the conquests' pictures, each at its lot's place.
        (if (game != null && sale != null) sale.finds.mapIndexed { i, f -> LadderShot(GameId = game.Id, Round = 0, Stage = sale.stage(i + 1), ImagePath = f.path, CreatedAt = "") }.filter { it.ImagePath !in gone } else emptyList())
    var home = BaseLedger.find(context)
    if (home != null && home.saleCloses in 1..System.currentTimeMillis() / 1000) { BaseLedger.settle(context); home = BaseLedger.find(context) } // it closed while this page was there
    val finds = if (home == null || home.saleOpens == 0L) 0 else LadderStore.finds(context).size
    val waiting = if (sale != null && sale.isSpecial && !sale.isOver) 0 else finds
    val raid = LadderStore.currentOf(context, Raid.KIND)?.let { g -> Raid.fromJson(g.State)?.takeIf { !it.closed }?.let { g.Id to it } }
    AuctionData(
        game, sale, shots, game?.let { g -> LadderStore.stages(context, g.Id, 0).associateBy { it.Position } } ?: emptyMap(), LadderStore.coins(context),
        waiting, home?.saleOpens ?: 0, home?.saleCloses ?: 0, LadderStore.held(context), raid, home?.upcoming(finds).orEmpty(),
    )
}

/** The answers to the choice just made: how many are shown, and where the bidding and the coins stood before it. */
private data class Playback(val seen: Int, val price: Int, val holder: Int, val coins: Int)

@Composable
internal fun AuctionSection() {
    val context = LocalContext.current
    val s = LocalSectionStyle.current
    var data by remember { mutableStateOf<AuctionData?>(null) }
    var sale by remember { mutableStateOf<AuctionSale?>(null) } // replaced at each choice, never changed in place
    var setup by remember { mutableStateOf(false) }
    var shop by remember { mutableStateOf(false) }
    var play by remember { mutableStateOf<Playback?>(null) }
    var plays by remember { mutableIntStateOf(0) } // one more at each playback
    var busy by remember { mutableStateOf(false) } // a choice is being written
    var held by remember { mutableStateOf(false) } // « Chez les collectionneurs » is open
    var planning by remember { mutableStateOf(false) } // « Planning » is open
    var raid by remember { mutableStateOf<Pair<Int, Raid>?>(null) }
    var steps by remember { mutableIntStateOf(0) } // one more at each move in a house
    var asking by remember { mutableStateOf<String?>(null) } // « home », « new » or « special »
    var starting by remember { mutableStateOf(false) } // a sale is being written
    var failed by remember { mutableStateOf<String?>(null) }

    suspend fun reload() {
        val d = loadAuction(context)
        if (busy || play != null) return // read again right after
        val mine = sale
        // The sale on screen stays unless the stored one is another, or further (played on the PC).
        val inside = raid
        val there = d.raid
        if (inside == null || (there != null && (there.first != inside.first || Raid.isAhead(there.second, inside.second)))) raid = there
        if (mine == null || d.game?.Id != data?.game?.Id || (d.stored != null && AuctionSale.isAhead(d.stored, mine))) sale = d.stored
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
        LadderJobs.auctionFirst = true
        onDispose { LadderJobs.auctionFirst = false }
    }
    LaunchedEffect(plays) {
        val wait = if ((sale?.happened?.size ?: 0) > 8) 280L else 620L
        while (true) {
            val p = play ?: break
            delay(wait)
            if (p.seen < (sale?.happened?.size ?: 0)) play = p.copy(seen = p.seen + 1)
            else { play = null; reload() }
        }
    }
    fun choose(choice: (AuctionSale, Int) -> Unit) {
        val game = data?.game ?: return
        val before = sale ?: return
        if (busy || play != null) return
        busy = true
        rogueSaveScope.launch {
            val after = before.copy()
            var coins = 0
            val written = runCatching {
                coins = LadderStore.coins(context)
                choice(after, coins)
                LadderStore.saveAuction(context, game.Id, after.toJson())
            }
            withContext(Dispatchers.Main) {
                busy = false
                if (written.getOrDefault(false)) {
                    val bidding = before.phase == AuctionSale.BIDDING
                    sale = after
                    if (after.happened.isNotEmpty()) {
                        play = Playback(1, if (bidding) before.price else 0, if (bidding) before.holder else AuctionSale.NOBODY, coins)
                        plays++
                    }
                    else reload()
                } else {
                    written.exceptionOrNull()?.let { failed = it.message ?: it.javaClass.simpleName }
                    reload()
                }
            }
            LadderJobs.kick(context, queue = true)
        }
    }
    fun start(subject: String, special: Boolean = false) {
        if (starting) return
        starting = true
        val old = sale
        val oldId = data?.game?.Id
        rogueSaveScope.launch {
            try {
                if (old != null && oldId != null && !old.isOver) {
                    val last = old.copy()
                    if (last.phase == AuctionSale.BIDDING) last.leave() // the lot under way is left to the others
                    last.stop()
                    LadderStore.saveAuction(context, oldId, last.toJson())
                }
                if (!special) LadderStore.startOfKind(context, subject, AuctionSale.new(SecureRandom().nextLong(), BaseLedger.missing(context).map { it.path to it.rank }).toJson())
                else BaseLedger.startSpecial(context, subject)
                withContext(Dispatchers.Main) {
                    sale = null
                    play = null
                    reload()
                    setup = false
                }
            } finally { withContext(Dispatchers.Main) { starting = false } }
            LadderJobs.kick(context, queue = true)
        }
    }

    // A ransom, or the way into a house: written, then read again.
    fun visit(change: suspend () -> Boolean) {
        if (starting) return
        starting = true
        rogueSaveScope.launch {
            val done = runCatching { change() }
            withContext(Dispatchers.Main) {
                starting = false
                done.exceptionOrNull()?.let { failed = it.message ?: it.javaClass.simpleName }
                reload()
            }
        }
    }
    fun raidMoved(id: Int, x: Raid) {
        steps++
        val json = x.toJson()
        rogueSaveScope.launch {
            runCatching { LadderStore.saveRaid(context, id, json) }
            if (x.closed) withContext(Dispatchers.Main) { raid = null; reload() }
        }
    }

    val d = data ?: return
    val now = sale
    raid?.takeIf { !it.second.closed }?.let { (id, x) ->
        HousePage(
            x.house, emptyList(), steps, AuctionTexts.AT[x.who].replaceFirstChar { it.uppercase() }, "les images restent sur ses murs", "Retour aux enchères",
            onMove = { if (x.house.move(it)) raidMoved(id, x) }, onLeave = { if (x.house.leave()) raidMoved(id, x) }, onClose = { x.close(); raidMoved(id, x) },
        )
        return
    }
    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = s.base.grid * 2), verticalAlignment = Alignment.CenterVertically) {
            Text("Pièces : ${play?.coins ?: d.coins}", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.weight(1f))
            if (!shop && !held && !planning && now != null && !now.isOver && !setup) TextAction("Nouvelle vente", onClick = { asking = "new" }, color = s.inkMuted, size = 14.sp)
            TextAction(if (shop) "Fermer la boutique" else "Revendre", onClick = { shop = !shop; held = false; planning = false }, size = 14.sp)
        }
        val under = now != null && !now.isOver
        if (!shop && play == null) Row(Modifier.fillMaxWidth().padding(horizontal = s.base.grid * 2), verticalAlignment = Alignment.CenterVertically) {
            if (held || planning) TextAction("‹ Retour à la vente", onClick = { held = false; planning = false }, size = 14.sp)
            else {
                TextAction("Planning", onClick = { planning = true }, size = 14.sp)
                if (d.held.isNotEmpty()) TextAction("Collectionneurs (${d.held.size})", onClick = { held = true }, size = 14.sp)
                Spacer(Modifier.weight(1f))
                if (d.specialOpen && under) TextAction("Vente spéciale", onClick = { asking = "special" }, size = 14.sp)
            }
        }
        // Without a sale under way: the special one, when there is one. Its subject stays for the next ordinary sale.
        val invited = !shop && !held && !planning && play == null && d.waiting > 0 && (now == null || now.isOver)
        if (invited && !d.specialOpen) {
            Text("Prochaine vente spéciale ${whenText(d.opens, false)}.", style = small(s, s.inkMuted, 14.sp), modifier = Modifier.padding(horizontal = s.base.grid * 2, vertical = 6.dp))
        } else if (invited) Column(
            Modifier.fillMaxWidth().padding(horizontal = s.base.grid * 2, vertical = 6.dp).clip(RoundedCornerShape(12.dp)).background(s.card).border(1.dp, s.divider, RoundedCornerShape(12.dp)).padding(12.dp),
        ) {
            Text("Vente spéciale, ouverte jusqu'à " + whenText(d.closes, false).removePrefix("aujourd'hui à "), style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
            Text(AuctionTexts.invite(d.waiting), style = small(s, s.inkSoft, 14.sp), modifier = Modifier.padding(top = 2.dp, bottom = 8.dp))
            PillButton("Aller à la vente spéciale", enabled = !starting, onClick = { start(d.game?.Subject ?: "", special = true) })
        }
        Box(Modifier.weight(1f).fillMaxWidth()) {
            when {
                planning -> PlanPage(d.plan, enabled = !starting, onGo = if (!d.specialOpen) null else ({ if (under) asking = "special" else { planning = false; start(d.game?.Subject ?: "", special = true) } }))
                held -> CollectorsPage(d.held, d.coins, enabled = !starting, onRansom = { path -> visit { LadderStore.payRansom(context, path) } }, onRaid = { who -> visit { LadderStore.startRaid(context, who) } })
                shop -> AuctionShop(onSold = { rogueSaveScope.launch { withContext(Dispatchers.Main) { reload() } } })
                d.game == null || now == null || setup -> RogueSetup(
                    existing = d.game, older = false, canCancel = setup, onCancel = { setup = false }, conquest = true, auction = true, onStart = { subject, _, _ -> start(subject) },
                )
                play == null && now.phase == AuctionSale.SOLD -> AuctionSold(d, now, enabled = !busy, onNext = { choose { x, _ -> x.goOn() } }, onHome = { asking = "home" })
                play == null && now.isOver -> AuctionOver(d, now, onAgain = { if (d.game.Subject.isEmpty()) setup = true else start(d.game.Subject) }, onSetup = { setup = true })
                else -> AuctionBidding(d, now, play, busy, ::choose) { asking = "home" }
            }
        }
    }
    asking?.let { what ->
        AlertDialog(
            onDismissRequest = { asking = null },
            containerColor = s.card,
            title = { Text(if (what == "home") "Rentrer chez toi ?" else "Quitter cette vente ?", style = s.displayText(20.sp)) },
            text = { Text(AuctionTexts.leaving(sale?.isSpecial == true), style = s.bodyText(s.inkSoft)) },
            confirmButton = {
                TextAction(if (what == "home") "Rentrer" else if (what == "special") "Vente spéciale" else "Nouvelle vente", onClick = {
                    asking = null
                    if (what == "home") choose { x, _ -> x.stop() } else if (what == "special") { planning = false; start(d.game?.Subject ?: "", special = true) } else setup = true
                })
            },
            dismissButton = { TextAction("Annuler", onClick = { asking = null }, color = s.inkMuted) },
        )
    }
    failed?.let { why ->
        AlertDialog(
            onDismissRequest = { failed = null },
            containerColor = s.card,
            title = { Text("Ce choix n'a pas pu être enregistré", style = s.displayText(20.sp)) },
            text = { Text(why, style = s.bodyText(s.inkSoft)) },
            confirmButton = { TextAction("OK", onClick = { failed = null }) },
        )
    }
}

// ------------------------------------------------------------------ the bidding

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun AuctionBidding(data: AuctionData, sale: AuctionSale, play: Playback?, busy: Boolean, choose: ((AuctionSale, Int) -> Unit) -> Unit, onHome: () -> Unit) {
    val s = LocalSectionStyle.current
    val work by LadderJobs.status.collectAsState()
    var open by remember { mutableIntStateOf(-1) } // the collector whose reputation is shown
    val show = sale.phase == AuctionSale.SHOW
    val shown = if (play != null) sale.happened.take(play.seen) else sale.happened.toList()
    val lastBid = shown.lastOrNull { it.what == AuctionSale.RAISE || it.what == AuctionSale.JUMP }
    val price = if (play == null) sale.price else lastBid?.price ?: play.price
    val holder = if (play == null) sale.holder else lastBid?.who ?: play.holder
    val fell = play != null && shown.lastOrNull()?.what == AuctionSale.HAMMER
    val coins = play?.coins ?: data.coins
    val free = play == null && !busy
    Column(Modifier.fillMaxSize()) {
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2)) {
            Text((if (sale.isSpecial) "Vente spéciale · " else "") + "Lot ${sale.lot} sur ${sale.count}", style = small(s, s.inkMuted))
            Text(if (data.stages.isEmpty() && !sale.isSpecial) "Le titre s'écrit…" else "« ${data.title(sale, sale.lot)} »", style = s.displayText(20.sp))
            Text(sale.origin(sale.lot), style = small(s, s.inkMuted, 14.sp))
            RanksLeft(sale, if (play != null && sale.phase == AuctionSale.SOLD) sale.results.size - 1 else sale.results.size, Modifier.padding(vertical = 6.dp))
            Veil("Lot ${sale.lot}", "", Modifier.fillMaxWidth().height(170.dp).clip(RoundedCornerShape(12.dp)))
            Text("Touche quelqu'un pour connaître ses manies.", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 8.dp, bottom = 4.dp))
            for (r in 0 until AuctionSale.RIVALS) {
                val last = shown.lastOrNull { it.who == r && it.what != AuctionSale.HAMMER }
                val still = play != null && sale.happened.drop(shown.size).any { it.who == r && it.what != AuctionSale.HAMMER }
                val left = !show && (last?.what == AuctionSale.OUT || (!sale.stillIn[r] && !still))
                val sold = sale.results.lastOrNull()
                // Sold just now: the purse still shows what it held during the bidding.
                val purse = sale.purses[r] + (if (play != null && sale.phase == AuctionSale.SOLD && sold?.buyer == r) sold.price else 0)
                val says = when {
                    show -> sale.words(r)
                    last?.what == AuctionSale.RAISE -> AuctionTexts.RAISES[r]
                    last?.what == AuctionSale.JUMP -> AuctionTexts.JUMPS[r]
                    left -> AuctionTexts.OUTS[r]
                    else -> "…"
                }
                Collector(r, says, purse, if (show) "" else if (holder == r) "mène" else if (left) "a lâché" else "", holder == r && !show, open == r) { open = if (open == r) -1 else r }
            }
        }
        // The bar: who leads, and what the player can do.
        Column(Modifier.fillMaxWidth().background(s.bar).padding(horizontal = s.base.grid * 2, vertical = 10.dp)) {
            Text(
                when {
                    show -> "Rien n'est encore misé."
                    fell -> if (holder == AuctionSale.NOBODY) "Personne n'en veut. Le marteau tombe tristement." else "$price pièces. Une fois, deux fois… adjugé !"
                    holder == AuctionSale.NOBODY -> "Personne n'a encore misé."
                    else -> "$price pièces, ${if (holder == AuctionSale.ME) "à toi" else AuctionTexts.TO[holder]}"
                },
                style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold),
            )
            FlowRow(Modifier.padding(top = 8.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                if (show) {
                    PillButton("Ouvrir les enchères", enabled = free && data.shot(sale, sale.lot) != null, onClick = { choose { x, _ -> x.open() } })
                    PillButton("Rentrer chez moi", primary = false, enabled = free, onClick = onHome)
                } else {
                    val bidding = sale.phase == AuctionSale.BIDDING
                    PillButton("Miser ${if (bidding) sale.nextPrice else price}", enabled = free && sale.canRaise(coins, false), onClick = { choose { x, c -> x.raise(c, false) } })
                    PillButton("Frapper fort : ${if (bidding) sale.jumpPrice else price}", primary = false, enabled = free && sale.canRaise(coins, true), onClick = { choose { x, c -> x.raise(c, true) } })
                    if (sale.othersIn) PillButton("Attendre", primary = false, enabled = free, onClick = { choose { x, _ -> x.waitOut() } })
                    PillButton("Laisser filer", primary = false, enabled = free, onClick = { choose { x, _ -> x.leave() } })
                }
            }
            val help = when {
                show && data.shot(sale, sale.lot) == null -> "Le lot arrive des réserves : les enchères ouvrent dès que son image est prête. " + (work.error ?: work.text)
                show -> "Écoute-les bien, puis ouvre les enchères. Regarder ne coûte rien."
                play != null -> " "
                sale.nextPrice > coins -> "Ta bourse ne suit plus. Les autres jeux et la revente de tes images la remplissent."
                sale.othersIn -> "Si personne ne monte après toi, l'image est à toi, et le prix aussi. Attendre : si personne ne monte, le lot est vendu."
                else -> "Si personne ne monte après toi, l'image est à toi, et le prix aussi."
            }
            Text(help, style = small(s, s.inkMuted), minLines = 2, modifier = Modifier.padding(top = 6.dp))
        }
    }
}

@Composable
private fun Collector(who: Int, says: String, purse: Int, state: String, holds: Boolean, open: Boolean, onTap: () -> Unit) {
    val s = LocalSectionStyle.current
    Column(
        Modifier.fillMaxWidth().padding(vertical = 4.dp).clip(RoundedCornerShape(12.dp)).background(s.card)
            .border(if (holds) 2.dp else 1.dp, if (holds) s.accent else s.divider, RoundedCornerShape(12.dp)).clickable(onClick = onTap).padding(10.dp),
    ) {
        Row {
            Face(who, Modifier.padding(end = 10.dp).size(48.dp).clip(RoundedCornerShape(8.dp)))
            Column(Modifier.weight(1f)) {
                Row(Modifier.fillMaxWidth()) {
                    Text(AuctionTexts.NAMES[who], style = small(s, s.ink, 14.sp).copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                    Text(state, style = small(s, if (holds) s.accentInk else s.inkMuted).copy(fontWeight = FontWeight.SemiBold))
                }
                Text("« $says »", style = small(s, s.inkSoft, 14.sp), minLines = 2)
            }
        }
        RogueBar("Sa bourse", "$purse pièces", purse.toDouble() / AuctionSale.START_PURSES[who], s.accent, Modifier.padding(top = 4.dp), height = 6)
        if (open) Text(AuctionTexts.RUMOURS[who], style = small(s, s.inkMuted), modifier = Modifier.padding(top = 8.dp))
    }
}

// (background, letter) of the ranks D to S, the same on every page; each reads at 4.5:1 or more.
private val RankColours = listOf(
    Color(0xFFE6DCD1) to Color(0xFF5E5145), Color(0xFFE2F1E7) to Color(0xFF23633A), Color(0xFFE3EDF7) to Color(0xFF24527F),
    Color(0xFFECE2F5) to Color(0xFF5B2E8A), Color(0xFFFBE7B8) to Color(0xFF6E4A0E),
)

@Composable
internal fun RankChip(rank: Int, text: String = LadderPrompts.RANKS[rank].letter, sold: Boolean = false) {
    val s = LocalSectionStyle.current
    Box(Modifier.clip(RoundedCornerShape(8.dp)).background(if (sold) Color.Transparent else RankColours[rank].first).padding(horizontal = 8.dp, vertical = 2.dp)) {
        Text(text, style = small(s, if (sold) s.inkMuted else RankColours[rank].second, 14.sp).copy(fontWeight = FontWeight.Bold, textDecoration = if (sold) TextDecoration.LineThrough else null))
    }
}

/** Which ranks are still to be sold: those of the first [known] lots are struck through. */
@Composable
private fun RanksLeft(sale: AuctionSale, known: Int, modifier: Modifier = Modifier) {
    val s = LocalSectionStyle.current
    val gone = (1..known).map { sale.rankIndex(it) }.toMutableList()
    Row(modifier, horizontalArrangement = Arrangement.spacedBy(5.dp), verticalAlignment = Alignment.CenterVertically) {
        Text("Encore à vendre :", style = small(s, s.inkMuted))
        for (rank in (1..sale.count).map { sale.rankIndex(it) }.sorted()) RankChip(rank, sold = gone.remove(rank))
    }
}

// ------------------------------------------------------------------ the hammer fell, the end

/** A picture (zoom and pan), or a veil, above [words]. */
@Composable
internal fun AuctionPage(shot: LadderShot?, veil: Pair<String, String>?, words: @Composable () -> Unit) {
    val s = LocalSectionStyle.current
    Column(Modifier.fillMaxSize()) {
        if (shot != null) {
            val zoom = rememberPageZoomState(true) { }
            Box(Modifier.fillMaxWidth().weight(1f).background(s.deep)) { ZoomableLocalImage(shot.ImagePath, zoom, Modifier.fillMaxSize()) }
        } else if (veil != null) Veil(veil.first, veil.second, Modifier.fillMaxWidth().weight(1f))
        Column(Modifier.fillMaxWidth().weight(1f, fill = false).verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = 14.dp)) { words() }
    }
}

@Composable
private fun AuctionSold(data: AuctionData, sale: AuctionSale, enabled: Boolean, onNext: () -> Unit, onHome: () -> Unit) {
    val s = LocalSectionStyle.current
    val (buyer, price) = sale.results.last()
    val rank = sale.rankIndex(sale.lot)
    val mine = buyer == AuctionSale.ME
    val nobody = buyer == AuctionSale.NOBODY
    AuctionPage(if (mine) data.shot(sale, sale.lot) else null, "Rang ${sale.rank(sale.lot)}" to (if (nobody) "INVENDU" else "VENDU")) {
        Text(if (mine) "Adjugé, c'est à toi !" else if (nobody) "Invendu" else "Adjugé ${AuctionTexts.TO[buyer]}", style = s.displayText(22.sp))
        Row(Modifier.padding(vertical = 6.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            RankChip(rank, "Rang ${sale.rank(sale.lot)}")
            Text(if (nobody) (if (sale.lot == sale.lentLot) "Elle retourne dans les réserves, vexée." else AuctionTexts.UNSOLD) else "${if (mine) "Tu paies" else "Payé"} $price pièces.", style = s.bodyText(s.ink), modifier = Modifier.weight(1f))
        }
        if (!nobody) Text(if (mine) AuctionTexts.verdict(rank, price) else "« ${AuctionTexts.takes(buyer, rank)} »", style = s.bodyText(s.ink))
        val real = data.name(sale, sale.lot)
        if (mine) Text((if (real.isNotEmpty()) "Sous le voile : $real. " else "") + "Elle est dans ta base.", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp))
        else if (!nobody) Text("Il reste ${sale.purses[buyer]} pièces dans sa bourse.", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp))
        if (sale.lot != sale.lentLot && !mine && !nobody) Text(AuctionTexts.TAKEN, style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp))
        RanksLeft(sale, sale.results.size, Modifier.padding(vertical = 12.dp))
        Row(horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
            PillButton(if (sale.lot < sale.count) "Lot suivant" else "Voir le bilan", enabled = enabled, onClick = onNext)
            if (sale.lot < sale.count) PillButton("Rentrer chez moi", primary = false, enabled = enabled, onClick = onHome)
        }
    }
}

@Composable
private fun AuctionOver(data: AuctionData, sale: AuctionSale, onAgain: () -> Unit, onSetup: () -> Unit) {
    val s = LocalSectionStyle.current
    val won = (1..sale.results.size).filter { sale.hasWon(it) }
    // The best picture won, if it is still there.
    val best = won.filter { data.shot(sale, it) != null }.maxByOrNull { sale.rankIndex(it) }
    AuctionPage(best?.let { data.shot(sale, it) }, null) {
        Text(if (sale.results.size < sale.count) "Tu as quitté la vente" else "La vente est finie", style = s.displayText(22.sp))
        Text(
            if (won.isEmpty()) "Tu repars les mains vides, mais la bourse pleine." else "${won.size} ${if (won.size == 1) "image gagnée" else "images gagnées"} pour ${sale.spent} pièces.",
            style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp, bottom = 8.dp),
        )
        sale.results.forEachIndexed { i, (buyer, price) ->
            Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                RankChip(sale.rankIndex(i + 1))
                Column(Modifier.weight(1f)) {
                    Text(data.title(sale, i + 1), style = small(s, s.ink, 14.sp).copy(fontWeight = if (buyer == AuctionSale.ME) FontWeight.SemiBold else FontWeight.Normal))
                    Text(
                        if (buyer == AuctionSale.NOBODY) "invendu" else "${if (buyer == AuctionSale.ME) "Toi" else AuctionTexts.NAMES[buyer]}, $price pièces",
                        style = small(s, s.inkMuted),
                    )
                }
            }
        }
        Row(Modifier.padding(top = 12.dp), horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
            PillButton("Nouvelle vente", onClick = onAgain)
            PillButton("Changer de sujet", primary = false, onClick = onSetup)
        }
    }
}

// ------------------------------------------------------------------ the shop

@Composable
private fun AuctionShop(onSold: () -> Unit) {
    val context = LocalContext.current
    val s = LocalSectionStyle.current
    var version by remember { mutableIntStateOf(0) }
    var pictures by remember { mutableStateOf<List<CollectedPicture>?>(null) }
    var looking by remember { mutableStateOf<CollectedPicture?>(null) }
    var confirm by remember { mutableStateOf(false) }
    var selling by remember { mutableStateOf(false) }
    var traps by remember { mutableStateOf<Collection<String>>(emptyList()) }
    val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    LaunchedEffect(version, synced) {
        traps = withContext(Dispatchers.IO) { BaseLedger.find(context)?.traps.orEmpty() }
        pictures = withContext(Dispatchers.IO) { LadderStore.collection(context) }.sortedByDescending { "DCBAS".indexOf(it.rank) }
    }
    val list = pictures ?: return
    val mine = looking?.takeIf { l -> list.any { it.shot.ImagePath == l.shot.ImagePath } }
    if (mine == null) LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        item {
            Text("Revendre mes images", style = s.displayText(20.sp))
            Text(
                if (list.isEmpty()) "Ta collection est vide : les images gagnées dans tous les jeux arrivent ici."
                else "Toute ta collection, tous jeux confondus. Touche une image pour la voir en grand et la vendre. Une image vendue est effacée pour de bon.",
                style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp, bottom = 12.dp),
            )
        }
        items(list.chunked(3)) { row ->
            Row(Modifier.fillMaxWidth().padding(bottom = 10.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                for (p in row) Column(Modifier.weight(1f).clickable { looking = p }) {
                    LocalImage(p.shot.ImagePath, Modifier.fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)), maxSide = 400)
                    Row(Modifier.padding(top = 4.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        RankChip("DCBAS".indexOf(p.rank).coerceAtLeast(0))
                        Text("${AuctionResale.price(p.rank)} pièces", style = small(s, s.ink), maxLines = 1)
                    }
                }
                repeat(3 - row.size) { Spacer(Modifier.weight(1f)) }
            }
        }
    }
    else AuctionPage(mine.shot, null) {
        val coins = AuctionResale.price(mine.rank)
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            RankChip("DCBAS".indexOf(mine.rank).coerceAtLeast(0), "Rang ${mine.rank}")
            Text("La boutique t'en donne $coins pièces, sans discuter.", style = s.bodyText(s.ink), modifier = Modifier.weight(1f))
        }
        Row(Modifier.padding(top = 12.dp), horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
            PillButton("Vendre pour $coins pièces", enabled = !selling, onClick = { confirm = true })
            PillButton("Garder", primary = false, onClick = { looking = null })
        }
        if (confirm && neededByRun(mine)) KeptDialog { confirm = false }
        else if (confirm) SellDialog(mine.rank, trapped = mine.shot.ImagePath in traps, onDismiss = { confirm = false }) {
            confirm = false
            if (!selling) {
                selling = true
                rogueSaveScope.launch {
                    runCatching { LadderStore.sellPicture(context, mine.shot.ImagePath) }
                    withContext(Dispatchers.Main) { selling = false; looking = null; version++; onSold() }
                }
            }
        }
    }
}

/** Instead of a sale, when the run under way still needs the picture ([neededByRun]). */
@Composable
internal fun KeptDialog(onDismiss: () -> Unit) {
    val s = LocalSectionStyle.current
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = s.card,
        title = { Text("Cette image doit rester", style = s.displayText(20.sp)) },
        text = { Text("La run en cours en a encore besoin : tu pourras la vendre quand la run sera montée plus haut ou finie.", style = s.bodyText(s.inkSoft)) },
        confirmButton = { TextAction("OK", onClick = onDismiss) },
    )
}

/** Asked before a picture is sold, from the shop or from the base. */
@Composable
internal fun SellDialog(rank: String, trapped: Boolean, onDismiss: () -> Unit, onSell: () -> Unit) {
    val s = LocalSectionStyle.current
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = s.card,
        title = { Text("Vendre cette image ?", style = s.displayText(20.sp)) },
        text = {
            Text(
                "Tu reçois ${AuctionResale.price(rank)} pièces, et l'image est effacée pour de bon." + (if (trapped) " Son piège est perdu avec elle." else "") +
                    " Ce ne pourra pas être annulé.",
                style = s.bodyText(s.inkSoft),
            )
        },
        confirmButton = { TextAction("Vendre", onClick = onSell) },
        dismissButton = { TextAction("Annuler", onClick = onDismiss, color = s.inkMuted) },
    )
}

// ------------------------------------------------------------------ drawings

private val Cloth = Color(0xFF8E2F3A)
private val LabelInk = Color(0xFF2B2118)

/** A lot on its easel under a cloth (the PC's AuctionVeil), with a label: its number, or its rank and a stamp. */
@Composable
private fun Veil(label: String, stamp: String, modifier: Modifier) {
    val s = LocalSectionStyle.current
    Box(modifier.background(Color(0xFF4A433D)), contentAlignment = Alignment.Center) {
        Canvas(Modifier.fillMaxSize()) {
            val u = minOf(size.width, size.height) / 100f
            translate(size.width / 2 - 50 * u, size.height / 2 - 50 * u) {
                scale(u, u, pivot = Offset.Zero) {
                    val wood = Color(0xFF8A5A2C)
                    drawLine(wood, Offset(50f, 4f), Offset(20f, 98f), 3f, StrokeCap.Round)
                    drawLine(wood, Offset(50f, 4f), Offset(80f, 98f), 3f, StrokeCap.Round)
                    drawRect(wood, Offset(17f, 84f), Size(66f, 3.5f))
                    drawRect(Color(0xFFA87420), Offset(18f, 14f), Size(64f, 70f))
                    drawRect(Color(0xFFD9A441), Offset(20f, 16f), Size(60f, 66f))
                    // The cloth: over the top, down in folds, one corner of the frame showing.
                    drawPath(Path().apply {
                        moveTo(15f, 12f); quadraticTo(50f, 7f, 85f, 12f); lineTo(87f, 80f)
                        quadraticTo(80f, 85f, 74f, 79f); quadraticTo(67f, 87f, 60f, 80f); quadraticTo(52f, 88f, 45f, 80f)
                        quadraticTo(38f, 87f, 31f, 79f); quadraticTo(26f, 83f, 23f, 72f); lineTo(14f, 66f); close()
                    }, Cloth)
                    for ((x, y) in listOf(30f to 76f, 45f to 78f, 60f to 78f, 74f to 77f)) drawPath(Path().apply {
                        moveTo(x, y); quadraticTo(x - 3, 45f, x + 1, 13f); quadraticTo(x + 3, 45f, x, y); close()
                    }, Color(0xFF742530))
                    for (x in listOf(22f, 38f, 53f, 68f, 81f)) drawPath(Path().apply {
                        moveTo(x, 66f); quadraticTo(x - 1, 40f, x, 14f); quadraticTo(x + 2, 40f, x, 66f); close()
                    }, Color(0xFFA63E4A))
                }
            }
        }
        Column(
            Modifier.clip(RoundedCornerShape(6.dp)).background(Color(0xFFFFF7EA)).padding(horizontal = 14.dp, vertical = 6.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            Text(label, style = small(s, LabelInk, 18.sp).copy(fontWeight = FontWeight.SemiBold))
            if (stamp.isNotEmpty()) Text(stamp, style = small(s, Cloth, 14.sp).copy(fontWeight = FontWeight.Bold))
        }
    }
}

@Composable
internal fun Face(who: Int, modifier: Modifier) {
    Canvas(modifier.background(Color(0xFFF4ECE3))) {
        scale(size.width / 100f, size.height / 100f, pivot = Offset.Zero) {
            for (f in AuctionFaces.ALL[who]) {
                val colour = Color(0xFF000000L or f.rgb)
                if (f.box) drawRect(colour, Offset(f.x.toFloat(), f.y.toFloat()), Size(f.w.toFloat(), f.h.toFloat()))
                else drawOval(colour, Offset((f.x - f.w).toFloat(), (f.y - f.h).toFloat()), Size(f.w * 2f, f.h * 2f))
            }
        }
    }
}
