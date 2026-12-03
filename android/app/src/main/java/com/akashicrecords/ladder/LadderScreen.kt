package com.akashicrecords.ladder

import android.content.Context
import androidx.activity.compose.BackHandler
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
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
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
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot
import com.akashicrecords.data.LadderStage
import com.akashicrecords.data.LadderTool
import com.akashicrecords.media.LocalImage
import com.akashicrecords.media.ZoomableLocalImage
import com.akashicrecords.media.rememberPageZoomState
import com.akashicrecords.media.rememberZoomState
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PhotosStyles
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.ProvideSectionStyle
import com.akashicrecords.style.SectionStyle
import com.akashicrecords.style.StyleTabs
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.TokenTextField
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import com.akashicrecords.slot.ProfileSlot
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// « Jeux » › « Échelle » (profile slot only): an idle game, the phone side of the PC's LadderView. The economy is
// LadderMath, the AI work LadderJobs (done by the PC through the compute box), the rows LadderStore. Three screens: the
// setup (subject of the pictures, theme of the tools, currency), the game (the current picture large and zoomable, the
// score, the tools bought automatically, « Récolter » in the bar at the foot) and the gallery of every round (a zoomable
// viewer). Both looks show it in the Photos personality (Classique reuses the same screen). Nothing is drawn over the
// picture; the pictures are decrypted in memory only (LocalImage / ZoomableLocalImage read the slot files).

private const val SAVE_EVERY_MS = 20_000L
private const val KICK_EVERY_MS = 10_000L
private const val READ_EVERY_MS = 2_000L
private const val LAST_PICTURE_FOR_MS = 15_000L
private const val TICK_MS = 200L

// Saves outlive the screen (leaving it writes the state once more).
private val saveScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

/** Test hook (debug builds): how fast game time runs (1 in normal play). */
internal object LadderClock {
    @Volatile var speed: Double = 1.0
}

/** Everything the screens show of the current game, read together. */
private class LadderData(
    val game: LadderGame?,
    val stages: List<LadderStage>,
    val tools: List<LadderTool>,
    val shots: List<LadderShot>,
) {
    val toolCount = LadderStore.toolCount(tools)
    val firstTierNamed get() = tools.count { it.Tier == 0 }
    val firstTierIcons get() = tools.count { it.Tier == 0 && it.IconPath.isNotEmpty() }
    val firstPicture get() = shots.any { it.Stage == 1 }

    /** [LadderMath.ready] for this game's rows (shots are the current round's). */
    fun ready(state: LadderState) = LadderMath.ready(state, stages.size, firstPicture, firstTierNamed, firstTierIcons)

    /** Brings the state to `nowTicks` when the game is ready; else it waits there. Returns whether it is ready. */
    fun play(state: LadderState, nowTicks: Long): Boolean {
        if (!ready(state)) { LadderMath.wait(state, nowTicks); return false }
        LadderMath.catchUp(state, toolCount, nowTicks, LadderClock.speed)
        return true
    }
}

private suspend fun loadData(context: Context, game: LadderGame?, round: Int): LadderData = withContext(Dispatchers.IO) {
    val g = game?.let { LadderStore.game(context, it.Id) } ?: game
    if (g == null) LadderData(null, emptyList(), emptyList(), emptyList())
    else LadderData(g, LadderStore.stages(context, g.Id), LadderStore.tools(context, g.Id), LadderStore.shots(context, g.Id, round))
}

@Composable
fun LadderSection(onExit: () -> Unit) {
    BackHandler(onBack = onExit)
    val context = LocalContext.current
    if (!ProfileSlot.active) return
    com.akashicrecords.TintBottomBar(PhotosStyles)
    ProvideSectionStyle(PhotosStyles) {
        val s = LocalSectionStyle.current
        var loaded by remember { mutableStateOf(false) }
        var data by remember { mutableStateOf(LadderData(null, emptyList(), emptyList(), emptyList())) }
        var state by remember { mutableStateOf<LadderState?>(null) }
        var tab by remember { mutableStateOf("game") }
        var setupAgain by remember { mutableStateOf(false) }

        LaunchedEffect(Unit) {
            val game = withContext(Dispatchers.IO) { LadderStore.current(context) }
            val st = game?.let { LadderState.fromJson(it.State, LadderTime.now()) }
            data = loadData(context, game, st?.round ?: 0)
            if (st != null && game != null) {
                // Offline progress: the time since the state was last written, at most LadderMath.OFFLINE_CAP; none
                // while the game is still being prepared.
                data.play(st, LadderTime.now())
                withContext(Dispatchers.IO) { LadderStore.saveState(context, game.Id, st) }
            }
            state = st
            loaded = true
            LadderJobs.kick(context, queue = true)
        }

        Column(Modifier.fillMaxSize().background(s.page)) {
            Row(Modifier.fillMaxWidth().padding(start = s.base.grid, end = s.base.grid, top = s.base.grid), verticalAlignment = Alignment.CenterVertically) {
                TextAction("‹ Jeux", onClick = onExit, color = s.inkMuted)
                Text("Échelle", style = s.displayText(26.sp), modifier = Modifier.padding(start = s.base.grid))
            }
            StyleTabs(listOf("Partie" to "game", "Galerie" to "gallery"), tab) { tab = it }
            Box(Modifier.weight(1f).fillMaxWidth()) {
                when {
                    !loaded -> {}
                    tab == "gallery" -> LadderGallery()
                    data.game == null || setupAgain -> LadderSetup(
                        existing = data.game.takeIf { setupAgain },
                        onCancel = { setupAgain = false },
                        onStart = { subject, theme, currency ->
                            saveScope.launch {
                                val old = data.game
                                val oldState = state
                                if (old != null && oldState != null) runCatching { LadderStore.saveState(context, old.Id, oldState) }
                                val fresh = LadderState.new(LadderTime.now())
                                val id = LadderStore.startGame(context, subject, theme, currency, fresh)
                                val game = LadderStore.game(context, id)
                                val d = loadData(context, game, 0)
                                withContext(Dispatchers.Main) {
                                    data = d
                                    state = LadderState.fromJson(game?.State, LadderTime.now())
                                    setupAgain = false
                                }
                                LadderJobs.kick(context, queue = true)
                            }
                        },
                    )
                    else -> state?.let { st ->
                        LadderGameScreen(
                            data = data, state = st,
                            onReload = { round -> data = loadData(context, data.game, round) },
                            onNewGame = { setupAgain = true },
                            onRename = { name ->
                                data.game?.let { g ->
                                    saveScope.launch {
                                        LadderStore.setCurrency(context, g.Id, name)
                                        val d = loadData(context, g, st.round)
                                        withContext(Dispatchers.Main) { data = d }
                                    }
                                }
                            },
                        )
                    }
                }
            }
        }
    }
}

// ------------------------------------------------------------------ setup

@Composable
private fun LadderSetup(existing: LadderGame?, onCancel: () -> Unit, onStart: (String, String, String) -> Unit) {
    val s = LocalSectionStyle.current
    var subject by remember { mutableStateOf(existing?.Subject ?: "") }
    var theme by remember { mutableStateOf(existing?.ToolTheme ?: "") }
    var currency by remember { mutableStateOf(existing?.Currency ?: "") }
    var error by remember { mutableStateOf("") }
    var starting by remember { mutableStateOf(false) }
    val small = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.inkMuted, lineHeight = 19.sp)
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        // On the page itself: the filled fields stand out from it (a card would hide them, being the same tint).
        Column(Modifier.fillMaxWidth()) {
            Text(if (existing == null) "Nouvelle partie" else "Recommencer avec un autre thème", style = s.displayText(22.sp))
            Text(
                "Un jeu qui avance tout seul : des outils rapportent de la monnaie, la monnaie achète d'autres outils, et une image se dévoile " +
                    "à chaque palier. Tu peux aussi toucher « Récolter » pour aller plus vite, mais rien ne l'exige.",
                style = small, modifier = Modifier.padding(top = 6.dp, bottom = 16.dp),
            )
            TokenTextField(
                subject, { subject = it; error = "" }, label = "Ce que montrent les images : un sujet et comment il évolue",
                placeholder = "Par exemple : un gâteau, du simple biscuit à la pièce montée de concours", minLines = 2,
                modifier = Modifier.padding(bottom = 14.dp),
            )
            TokenTextField(
                theme, { theme = it; error = "" }, label = "Thème des outils",
                placeholder = "Par exemple : cuisine, de la petite cuillère au grand chef", minLines = 2,
                modifier = Modifier.padding(bottom = 14.dp),
            )
            TokenTextField(
                currency, { currency = it }, label = "Nom de la monnaie (vide : l'IA en propose un)", singleLine = true,
                modifier = Modifier.padding(bottom = 14.dp),
            )
            Text(
                "15 images par manche : la première est dessinée à partir de ta phrase, chacune des suivantes transforme la précédente. " +
                    "Après la 15e, une nouvelle manche repart de la première étape, le score continue, et chaque manche rapporte de la « Mémoire » " +
                    "(un bonus sur les revenus) et une nouvelle série d'outils plus puissants. Les images se préparent sur le PC.",
                style = small, modifier = Modifier.padding(bottom = 16.dp),
            )
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
                PillButton("Commencer", enabled = !starting, onClick = {
                    if (subject.trim().length < 3 || theme.trim().length < 3) error = "Écris le sujet des images et le thème des outils."
                    else {
                        starting = true
                        onStart(subject, theme, currency)
                    }
                })
                if (existing != null) PillButton("Annuler", primary = false, onClick = onCancel)
            }
            if (error.isNotEmpty()) Text(error, style = s.bodyText(s.accentInk), modifier = Modifier.padding(top = 10.dp))
            if (existing != null) Text("Les images des parties précédentes restent dans la galerie.", style = small, modifier = Modifier.padding(top = 10.dp))
        }
    }
}

// ------------------------------------------------------------------ preparation (before the game starts)

/** Shown instead of the game until [LadderData.ready]: what is made already, what the PC is making now. */
@Composable
private fun LadderPreparation(data: LadderData, work: LadderJobs.Status, onNewGame: () -> Unit) {
    val s = LocalSectionStyle.current
    val muted = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.inkMuted, lineHeight = 19.sp)
    val named = data.firstTierNamed
    val icons = minOf(data.firstTierIcons, LadderMath.TIER_SIZE)
    val rows = listOf(
        (data.stages.size >= LadderMath.STAGES) to "Les ${LadderMath.STAGES} étapes du sujet",
        (named >= LadderMath.TIER_SIZE) to "Les ${LadderMath.TIER_SIZE} premiers outils",
        (icons >= LadderMath.TIER_SIZE) to "Leurs icônes ($icons/${LadderMath.TIER_SIZE})",
        data.firstPicture to "La première image",
    )
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        Text("Préparation de la partie…", style = s.displayText(22.sp))
        Text(
            "La partie commence quand la première image et tous les premiers outils sont prêts. D'ici là, rien ne s'accumule. " +
                "Les images se préparent sur le PC.",
            style = muted, modifier = Modifier.padding(top = 6.dp, bottom = 16.dp),
        )
        rows.forEach { (done, label) ->
            Row(Modifier.padding(vertical = 5.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(if (done) "✓" else "…", style = s.bodyText(if (done) s.accentInk else s.inkMuted).copy(fontWeight = FontWeight.SemiBold),
                    modifier = Modifier.width(28.dp))
                Text(label, style = s.bodyText(if (done) s.ink else s.inkMuted))
            }
        }
        val workLine = work.error ?: work.text
        if (workLine.isNotEmpty()) Text(workLine, style = muted, modifier = Modifier.padding(top = 14.dp))
        Row(Modifier.padding(top = 22.dp)) { TextAction("Nouvelle partie", onClick = onNewGame) }
    }
}

// ------------------------------------------------------------------ game

@Composable
private fun LadderGameScreen(
    data: LadderData,
    state: LadderState,
    onReload: suspend (round: Int) -> Unit,
    onNewGame: () -> Unit,
    onRename: (String) -> Unit,
) {
    val context = LocalContext.current
    val s = LocalSectionStyle.current
    val game = data.game ?: return
    var tick by remember { mutableIntStateOf(0) }
    var notice by remember { mutableStateOf("") }
    var renaming by remember { mutableStateOf(false) }
    val work by LadderJobs.status.collectAsState()
    val currentData by androidx.compose.runtime.rememberUpdatedState(data)

    fun save() {
        val copy = state.copy()
        saveScope.launch { runCatching { LadderStore.saveState(context, game.Id, copy) } }
    }

    // The clock: income every 200 ms, the round closed once its last picture has been on screen a moment, the state
    // written every 20 s and whenever what the PC must make moves on, the PC's work looked at every 10 s, the rows read every 2 s.
    LaunchedEffect(game.Id) {
        var savedAt = System.currentTimeMillis()
        var kickedAt = 0L
        var readAt = System.currentTimeMillis()
        var lastSince: Long? = null
        var savedNeeds = -1 to -1
        while (true) {
            delay(TICK_MS)
            val d = currentData
            val now = System.currentTimeMillis()
            if (!d.play(state, LadderTime.now())) {
                // Being prepared: nothing plays; the rows are read and the PC asked as usual.
                if (now - readAt >= READ_EVERY_MS) { readAt = now; onReload(state.round) }
                if (now - kickedAt >= KICK_EVERY_MS) {
                    kickedAt = now
                    withContext(Dispatchers.IO) { runCatching { LadderStore.saveState(context, game.Id, state.copy()) } }
                    savedAt = now
                    LadderJobs.kick(context, queue = true)
                }
                tick++
                continue
            }
            val lastReady = d.shots.any { it.Stage == LadderMath.STAGES && it.Round == state.round }
            if (LadderMath.roundComplete(state, lastReady)) {
                val since = lastSince ?: now.also { lastSince = it }
                if (now - since >= (LAST_PICTURE_FOR_MS / maxOf(1.0, LadderClock.speed)).toLong()) {
                    val gain = LadderMath.closeRound(state)
                    notice = "Manche terminée : +$gain Mémoire"
                    lastSince = null
                    save()
                    savedAt = now
                    onReload(state.round)
                }
            } else lastSince = null
            if (now - savedAt >= SAVE_EVERY_MS) { save(); savedAt = now }
            // What the PC made (filed by LadderJobs, or synced): the rows read again every 2 s.
            if (now - readAt >= READ_EVERY_MS) { readAt = now; onReload(state.round) }
            if (now - kickedAt >= KICK_EVERY_MS) {
                kickedAt = now
                // LadderJobs reads the state from the database: written first when what it needs moved on.
                val needs = state.round to LadderMath.stageReached(state)
                if (needs != savedNeeds) {
                    withContext(Dispatchers.IO) { runCatching { LadderStore.saveState(context, game.Id, state.copy()) } }
                    savedNeeds = needs
                    savedAt = now
                }
                LadderJobs.kick(context, queue = true)
            }
            tick++
        }
    }
    DisposableEffect(game.Id) { onDispose { save() } }

    val version = tick // read here: the screen recomposes with the clock (the state itself is a plain object)
    if (!data.ready(state)) {
        LadderPreparation(data, work, onNewGame)
        return
    }
    val toolCount = data.toolCount
    val income = LadderMath.income(state, toolCount)
    val currency = game.Currency.ifEmpty { "points" }
    val ready = data.shots.filter { it.Round == state.round }.map { it.Stage }.toSet()
    val reached = LadderMath.stageReached(state)
    val shown = LadderMath.shownStage(state, ready)
    val shot = data.shots.firstOrNull { it.Stage == shown && it.Round == state.round }
    val stageName = data.stages.firstOrNull { it.Position == maxOf(1, shown) }?.Name ?: ""
    val muted = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.inkMuted, lineHeight = 18.sp)
    // The texts that move with the clock, read here (the lazy items below only see values, not the plain state object).
    val balanceText = LadderMath.format(state.balance)
    val rateText = "${LadderMath.format(income)} par seconde · score ${LadderMath.format(state.earned)}"
    val roundText = "Manche ${state.round + 1} · Mémoire ${state.memoire} (revenus ×${LadderNumbers.fixed(LadderMath.multiplier(state), 2)})"
    val stageLine = if (shown == 0) "Manche ${state.round + 1}" else "Étape $shown/${LadderMath.STAGES} · $stageName"
    val progress = if (reached >= LadderMath.STAGES) 1.0 else LadderMath.stageProgress(state)
    var line = when {
        reached > shown && shown > 0 -> "Étape ${shown + 1} atteinte : son image est en préparation…"
        reached >= LadderMath.STAGES -> "Dernière étape : la manche suivante va commencer."
        else -> "Prochaine image : ${(LadderMath.stageProgress(state) * 100).toInt()} %"
    }
    if (notice.isNotEmpty()) line = "$notice  ·  $line"
    val moreTools = data.tools.isNotEmpty() && toolCount < LadderMath.TIER_SIZE * LadderMath.tiersWanted(state)

    Column(Modifier.fillMaxSize()) {
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
            item("score") {
                Row(verticalAlignment = Alignment.Bottom) {
                    Text(balanceText, style = s.displayText(34.sp).copy(fontWeight = FontWeight.SemiBold))
                    Text(" $currency", style = s.bodyText(s.inkSoft), modifier = Modifier.padding(start = 6.dp, bottom = 6.dp).weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                Text(rateText, style = muted)
                Text(
                    roundText,
                    style = muted, modifier = Modifier.padding(bottom = 10.dp),
                )
            }
            item("picture") {
                Text(
                    stageLine,
                    style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(bottom = 6.dp),
                )
                Box(
                    Modifier.fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)).background(s.pageAlt),
                    contentAlignment = Alignment.Center,
                ) {
                    if (shot != null) {
                        val zoom = rememberZoomState(shot.ImagePath)
                        ZoomableLocalImage(shot.ImagePath, zoom, Modifier.fillMaxSize())
                    } else {
                        Text(
                            if (data.stages.isEmpty()) "Les étapes sont en cours d'écriture…" else "La première image est en préparation…",
                            style = s.bodyText(s.inkMuted), textAlign = TextAlign.Center, modifier = Modifier.padding(24.dp),
                        )
                    }
                }
                Box(Modifier.padding(top = 10.dp).fillMaxWidth().height(8.dp).clip(RoundedCornerShape(4.dp)).background(s.deepTrack)) {
                    Box(Modifier.fillMaxWidth(progress.toFloat()).height(8.dp).background(s.accent))
                }
                Text(line, style = muted, modifier = Modifier.padding(top = 6.dp))
                val workLine = work.error ?: work.text
                if (workLine.isNotEmpty()) Text(workLine, style = muted)
                Text(
                    "Outils · achats automatiques", style = s.bodyText().copy(fontWeight = FontWeight.SemiBold),
                    modifier = Modifier.padding(top = 18.dp, bottom = 6.dp),
                )
                if (data.tools.isEmpty()) Text("Les premiers outils sont en cours d'écriture…", style = muted)
            }
            items(data.tools.filter { it.index < toolCount }.sortedBy { it.index }, key = { "tool" + it.Id }) { tool ->
                ToolRow(tool, state, version, s) {
                    LadderMath.buy(state, tool.index)
                    tick++
                }
            }
            item("more") {
                if (moreTools)
                    Text("Une nouvelle série d'outils est en cours d'écriture…", style = muted, modifier = Modifier.padding(top = 6.dp))
                Row(Modifier.padding(top = 18.dp), horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
                    TextAction("Renommer la monnaie", onClick = { renaming = true })
                    TextAction("Nouvelle partie", onClick = { save(); onNewGame() })
                }
            }
        }
        // « Récolter »: in the bar at the foot of the screen, never over the picture.
        Box(
            Modifier.fillMaxWidth().background(s.bar).padding(horizontal = s.base.grid * 2, vertical = s.base.grid),
        ) {
            Box(
                Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(s.base.barRadius)).background(s.accent)
                    .clickable { LadderMath.click(state, toolCount); tick++ },
                contentAlignment = Alignment.Center,
            ) {
                Text(
                    "Récolter  +${LadderMath.format(LadderMath.clickValue(state, toolCount))}",
                    style = TextStyle(fontFamily = s.base.body, fontSize = 17.sp, fontWeight = FontWeight.SemiBold, color = s.onAccent),
                )
            }
        }
    }

    if (renaming) RenameDialog(game.Currency, onDismiss = { renaming = false }) { name ->
        renaming = false
        onRename(name)
    }
}

@Composable
private fun ToolRow(tool: LadderTool, state: LadderState, @Suppress("UNUSED_PARAMETER") version: Int, s: SectionStyle, onBuy: () -> Unit) {
    val owned = state.ownedOf(tool.index)
    val price = LadderMath.cost(tool.index, owned)
    val affordable = state.balance >= price
    Row(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(RoundedCornerShape(10.dp)).clickable(onClick = onBuy).padding(vertical = 4.dp, horizontal = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(Modifier.size(44.dp).clip(RoundedCornerShape(8.dp)).background(s.card), contentAlignment = Alignment.Center) {
            if (tool.IconPath.isNotEmpty()) LocalImage(tool.IconPath, Modifier.fillMaxSize(), maxSide = 192)
            else Text(tool.Name.take(1).uppercase(), style = s.bodyText().copy(fontWeight = FontWeight.SemiBold, fontSize = 17.sp))
        }
        Column(Modifier.weight(1f).padding(start = 12.dp)) {
            Text(tool.Name, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(
                "${LadderMath.format(price)} · +${LadderMath.format(LadderMath.output(tool.index) * LadderMath.multiplier(state))}/s",
                style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = if (affordable) s.inkSoft else s.inkMuted),
            )
        }
        Text(owned.toString(), style = s.bodyText().copy(fontWeight = FontWeight.SemiBold, fontSize = 19.sp), modifier = Modifier.padding(start = 8.dp, end = 4.dp))
    }
}

@Composable
private fun RenameDialog(current: String, onDismiss: () -> Unit, onSave: (String) -> Unit) {
    val s = LocalSectionStyle.current
    var name by remember { mutableStateOf(current) }
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = s.card,
        title = { Text("Monnaie", style = s.displayText(20.sp)) },
        text = { TokenTextField(name, { name = it }, label = "Nom de la monnaie", singleLine = true) },
        confirmButton = { TextAction("Enregistrer", enabled = name.isNotBlank(), onClick = { onSave(name.trim()) }) },
        dismissButton = { TextAction("Annuler", onClick = onDismiss, color = s.inkMuted) },
    )
}

// ------------------------------------------------------------------ gallery

@Composable
private fun LadderGallery() {
    val context = LocalContext.current
    val s = LocalSectionStyle.current
    var rounds by remember { mutableStateOf<List<Triple<String, List<LadderShot>, List<LadderStage>>>?>(null) }
    var viewing by remember { mutableStateOf<Pair<Triple<String, List<LadderShot>, List<LadderStage>>, Int>?>(null) }
    LaunchedEffect(Unit) {
        rounds = withContext(Dispatchers.IO) {
            LadderStore.gallery(context).flatMap { (game, shots) ->
                val stages = LadderStore.stages(context, game.Id)
                shots.groupBy { it.Round }.toSortedMap(compareByDescending { it }).map { (round, list) ->
                    Triple("Manche ${round + 1} · ${game.Subject}", list.sortedBy { it.Stage }, stages)
                }
            }
        }
    }
    val list = rounds ?: return
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        if (list.isEmpty()) item { Text("Les images apparaîtront ici au fil des manches.", style = s.bodyText(s.inkMuted)) }
        for (round in list) {
            item(round.first + round.second.first().Id) {
                Text(round.first, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), maxLines = 2, overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(top = 10.dp, bottom = 8.dp))
            }
            items(round.second.chunked(3), key = { "row" + it.first().Id }) { row ->
                Row(Modifier.fillMaxWidth().padding(bottom = 10.dp), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    for (shot in row) {
                        Column(Modifier.weight(1f).clickable { viewing = round to round.second.indexOf(shot) }) {
                            LocalImage(shot.ImagePath, Modifier.fillMaxWidth().aspectRatio(1f).clip(RoundedCornerShape(s.base.photoRadius)), maxSide = 400)
                            Text(
                                "${shot.Stage}. ${round.third.firstOrNull { it.Position == shot.Stage }?.Name ?: ""}",
                                style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = s.inkMuted),
                                maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(top = 4.dp),
                            )
                        }
                    }
                    repeat(3 - row.size) { Spacer(Modifier.weight(1f)) }
                }
            }
        }
    }
    viewing?.let { (round, at) -> LadderViewer(round.second, round.third, at) { viewing = null } }
}

/** A picture of the gallery large, zoomable, the round's other pictures one swipe away (when not zoomed). */
@Composable
private fun LadderViewer(shots: List<LadderShot>, stages: List<LadderStage>, start: Int, onClose: () -> Unit) {
    val s = LocalSectionStyle.current
    val pager = rememberPagerState(initialPage = start) { shots.size }
    var zoomed by remember { mutableStateOf(false) }
    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(s.deep)) {
            Row(Modifier.fillMaxWidth().background(s.bar).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextAction("Fermer", onClick = onClose)
                Text(
                    "${pager.currentPage + 1} / ${shots.size}", style = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, color = s.inkMuted),
                    textAlign = TextAlign.Center, modifier = Modifier.weight(1f),
                )
                Spacer(Modifier.width(72.dp))
            }
            HorizontalPager(state = pager, modifier = Modifier.fillMaxWidth().weight(1f), userScrollEnabled = !zoomed) { page ->
                val zoom = rememberPageZoomState(page == pager.currentPage) { zoomed = it }
                ZoomableLocalImage(shots[page].ImagePath, zoom, Modifier.fillMaxSize())
            }
            val shot = shots[pager.currentPage]
            Text(
                "Étape ${shot.Stage}/${LadderMath.STAGES} · ${stages.firstOrNull { it.Position == shot.Stage }?.Name ?: ""}",
                style = s.bodyText(s.ink), maxLines = 2, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.fillMaxWidth().background(s.bar).padding(horizontal = 16.dp, vertical = 14.dp),
            )
        }
    }
}
