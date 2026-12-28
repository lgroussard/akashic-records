package com.akashicrecords.ladder

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculatePan
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shadow
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLifecycleOwner
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.akashicrecords.media.LocalImage
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.SectionStyle
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// The fight and the farm of a run on the phone (mockups fight.png, farm.png, laid out for a portrait screen): the
// picture on top is the click target (only the pink weak point and the damage numbers are drawn over it), the bars,
// skills, gold and the Menace below, the shop (Alliés, Améliorations, Passifs) in a tab area at the foot. The clock
// steps the RogueFight every 50 ms while the screen is in front; the run is written after each enemy (and every few
// seconds after a purchase or a farm kill), the rows read every 2 s, the PC's work looked at every 10 s.

private const val TICK_MS = 50L
private const val READ_EVERY_MS = 2_000L
private const val KICK_EVERY_MS = 10_000L
private const val SAVE_DIRTY_MS = 5_000L
private const val FLOAT_MS = 900L

/** A number floating up from a point of the picture (x, y in 0..1). */
private class FloatNumber(val text: String, val x: Float, val y: Float, val color: Color, val big: Boolean, val born: Long)

@Composable
internal fun RogueGame(
    data: RogueData,
    run: RogueRun,
    away: String?,
    onAwaySeen: () -> Unit,
    onAway: (String) -> Unit,
    onReload: suspend () -> Unit,
    onNewRun: () -> Unit,
    onSetup: () -> Unit,
) {
    val context = LocalContext.current
    val game = data.game ?: return
    var tick by remember { mutableIntStateOf(0) }
    val combat = remember(run) { RogueCombat() }
    val holder = remember(run) { arrayOfNulls<RogueFight>(1) }
    var zone by remember(run) { mutableStateOf<LadderPrompts.Box?>(null) }
    val floats = remember(run) { mutableStateListOf<FloatNumber>() }
    var hurt by remember(run) { mutableStateOf<Pair<String, Long>?>(null) }
    var resumed by remember { mutableStateOf(true) }
    // Placing weak points by hand: the fight pauses, a tap adds or removes a zone, Enregistrer keeps them.
    var placing by remember(run) { mutableStateOf<List<LadderPrompts.Box>?>(null) }
    var placingShot by remember(run) { mutableStateOf<com.akashicrecords.data.LadderShot?>(null) }
    val scope = rememberCoroutineScope()
    var strength by remember { mutableStateOf(0) } // what the wall of the base adds to the clicks
    LaunchedEffect(Unit) {
        strength = withContext(Dispatchers.IO) { runCatching { BaseLedger.bonus(context, HomeBase.STRENGTH) }.getOrDefault(0) }
        holder[0]?.let { it.strength = strength; it.refresh() }
    }
    // Placing the auto-clicker: the next tap on the picture says where it strikes (the fight waits meanwhile).
    var movingAuto by remember(run) { mutableStateOf(false) }
    var movingSecond by remember(run) { mutableStateOf(false) } // Double main's auto-clicker
    // The boss beaten: its new version is revealed before the reward (fought stage, revealed stage, fought one hidden).
    var reveal by remember(run) { mutableStateOf<Triple<Int, Int, Boolean>?>(null) }
    val currentData by rememberUpdatedState(data)
    val events = remember { ArrayList<FightEvent>() }
    val state = remember(run) { object { var dirty = false; var savedAt = 0L } }

    fun save() {
        saveRunSoon(context, game.Id, run)
        state.dirty = false
        state.savedAt = System.currentTimeMillis()
    }

    fun shownStage(): Int = if (run.phase == RogueRun.FARM) RoguePlan.farmStage(run, run.farmKills) else RoguePlan.fightStage(run)

    fun handle(list: List<FightEvent>) {
        val now = System.currentTimeMillis()
        for (e in list) when (e.kind) {
            FightEvent.ZONE_ON -> {
                val zones = LadderPrompts.zones(currentData.shot(shownStage())?.Zones ?: "")
                zone = if (zones.isEmpty()) LadderPrompts.Box(400.0, 400.0, 600.0, 600.0) else zones[kotlin.random.Random.nextInt(zones.size)]
            }
            FightEvent.ZONE_OFF -> zone = null
            FightEvent.ALLY_STRIKE -> floats.add(FloatNumber("−" + RogueTexts.amount(e.amount), 0.25f + kotlin.random.Random.nextFloat() * 0.5f, 0.75f, Color(0xFFF0C46A), false, now))
            FightEvent.HIT -> hurt = ("−" + RogueTexts.amount(e.amount)) to now
            FightEvent.BLOCKED -> hurt = "bloqué" to now
            FightEvent.ENEMY_DOWN -> { floats.add(FloatNumber("+" + RogueTexts.amount(e.amount) + " or", 0.5f, 0.45f, Color(0xFFF2C14E), true, now)); save() }
            FightEvent.FARM_KILL -> { floats.add(FloatNumber("+" + RogueTexts.amount(e.amount) + " or", 0.5f, 0.45f, Color(0xFFF2C14E), true, now)); state.dirty = true }
            FightEvent.WON -> {
                if (holder[0]?.farming == false && run.room == 2)
                    reveal = Triple(RoguePlan.fightStage(run), RoguePlan.revealStage(run), RoguePlan.bossHidden(run))
                zone = null; save()
            }
            FightEvent.DIED -> { zone = null; save() }
            FightEvent.REVIVED -> { floats.add(FloatNumber("Phénix ! La vie revient", 0.5f, 0.4f, RogueColors.rarity[RoguePassives.LEGENDARY], true, now)); save() }
        }
    }

    // One round of auto-clicks: an ordinary click at each auto-clicker's place (two with Double main, on the lit weak point
    // with Viseur), a crit when one sits in the lit weak point.
    fun autoClick(f: RogueFight) {
        val z0 = zone
        val lit = if (z0 != null) ((z0.x1 + z0.x2) / 2).toInt() to ((z0.y1 + z0.y2) / 2).toInt() else null
        for ((ax, ay) in f.autoSpots(lit)) {
            if (f.finished) break
            val px = ax.toDouble()
            val py = ay.toDouble()
            val z = zone
            val inZone = z != null && f.zoneOn && px >= z.x1 - 25 && px <= z.x2 + 25 && py >= z.y1 - 25 && py <= z.y2 + 25
            events.clear()
            val (dealt, crit) = f.click(inZone, events, auto = true)
            if (dealt > 0) floats.add(
                FloatNumber("−" + RogueTexts.amount(dealt) + if (crit) " !" else "", (px / 1000).toFloat(), (py / 1000).toFloat(),
                    if (crit) RogueColors.pink else Color(0xFFE8E0D8), crit, System.currentTimeMillis()),
            )
            handle(events)
        }
    }

    // The fight on screen: made when its pictures are there; a new one for each room, boss, or stay on the farm.
    fun ensureFight() {
        if (run.phase != RogueRun.FIGHT && run.phase != RogueRun.FARM) { holder[0] = null; return }
        val f = holder[0]
        if (f != null && !f.finished && f.farming == (run.phase == RogueRun.FARM)) return
        if (!currentData.ready(run)) return
        holder[0] = RogueFight(run, combat, run.room > 0).also { it.strength = strength; it.refresh() }
        zone = null

    }

    // In front or not: a fight never runs behind the user's back; the farm counts the time away on return.
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    DisposableEffect(lifecycle, run) {
        val observer = LifecycleEventObserver { _, event ->
            when (event) {
                Lifecycle.Event.ON_PAUSE -> { resumed = false; save() }
                Lifecycle.Event.ON_RESUME -> {
                    if (!resumed && run.phase == RogueRun.FARM) {
                        val gold = run.gold
                        val kills = run.catchUp(LadderTime.now(), LadderClock.speed)
                        if (kills > 0) { onAway(awayText(kills, run.gold - gold, run)); holder[0]?.refresh(); save() }
                    }
                    resumed = true
                }
                else -> {}
            }
        }
        lifecycle.addObserver(observer)
        onDispose { lifecycle.removeObserver(observer); save() }
    }

    LaunchedEffect(run) {
        var last = System.nanoTime()
        var readAt = System.currentTimeMillis()
        var kickAt = 0L
        while (true) {
            // Paused (app left, screen off): no ticks at all until it is back, instead of 20 a second doing nothing.
            // The farm counts the time away on return (ON_RESUME above).
            if (!resumed) { androidx.compose.runtime.snapshotFlow { resumed }.first { it }; last = System.nanoTime() }
            delay(TICK_MS)
            val nowN = System.nanoTime()
            val dt = (nowN - last) / 1e9
            last = nowN
            val ms = System.currentTimeMillis()
            if (resumed) {
                ensureFight()
                val f = holder[0]
                if (f != null && !f.finished && placing == null && !movingAuto) {
                    events.clear()
                    f.tick(dt, events)
                    handle(events)
                    repeat(f.autoDue(dt)) { if (!f.finished) autoClick(f) }
                }
                if (state.dirty && ms - state.savedAt >= SAVE_DIRTY_MS) save()
            }
            if (ms - readAt >= READ_EVERY_MS) { readAt = ms; onReload() }
            if (ms - kickAt >= KICK_EVERY_MS) { kickAt = ms; LadderJobs.kick(context, queue = true) }
            floats.removeAll { ms - it.born > FLOAT_MS }
            tick++
        }
    }

    @Suppress("UNUSED_VARIABLE") val version = tick // read here: the screen recomposes with the clock
    val shown = reveal
    if (shown != null && (run.phase == RogueRun.REWARD || run.phase == RogueRun.WON)) {
        RogueReveal(data, shown, after = if (run.phase == RogueRun.WON) "Voir la fin de la run" else "Choisir une compétence") { reveal = null; tick++ }
        return
    }
    when (run.phase) {
        RogueRun.DEAD, RogueRun.WON -> RogueEnd(data, run, onNewRun, onSetup)
        RogueRun.PICK -> RoguePick(run, onPick = { id -> if (run.pickPassive(id)) { save(); tick++ } }, onGiveUp = { run.died(); holder[0] = null; save(); tick++ })
        RogueRun.REWARD -> RogueReward(run, onPick = { sk -> if (run.pickSkill(sk)) { save(); tick++ } }, onGiveUp = { run.died(); holder[0] = null; save(); tick++ })
        else -> {
            val f = holder[0]
            if (!data.ready(run) || f == null) RoguePreparation(data, run, onSetup)
            else RogueFightScreen(
                data = data, run = run, fight = f, zone = zone, floats = floats, hurt = hurt, away = away, onAwaySeen = onAwaySeen,
                placing = placing,
                movingAuto = movingAuto,
                movingSecond = movingSecond,
                onMoveAuto = { second -> if (run.autoLvNow > 0) { movingAuto = true; movingSecond = second; tick++ } },
                onCancelMove = { movingAuto = false; tick++ },
                onPlace = {
                    val shot = data.shot(shownStage())
                    if (shot != null) { placingShot = shot; placing = LadderPrompts.zones(shot.Zones); zone = null; tick++ }
                },
                onPlaced = { keep ->
                    val list = placing
                    val shot = placingShot
                    if (keep && list != null && shot != null && list.isNotEmpty()) {
                        val json = LadderPrompts.cleanZones(list)
                        scope.launch { withContext(Dispatchers.IO) { LadderStore.replaceZones(context, shot.Id, json) }; onReload() }
                    }
                    if (!keep || (list?.isNotEmpty() == true)) { placing = null; placingShot = null }
                    tick++
                },
                onTap = { x, y ->
                    val p = placing
                    if (p != null) { placing = LadderPrompts.toggleZone(p, x * 1000.0, y * 1000.0); tick++ }
                    else if (movingAuto) {
                        val ax = (x * 1000).toInt().coerceIn(0, 1000)
                        val ay = (y * 1000).toInt().coerceIn(0, 1000)
                        if (movingSecond) { run.auto2X = ax; run.auto2Y = ay } else { run.autoX = ax; run.autoY = ay }
                        movingAuto = false; save(); tick++
                    }
                    else if (!f.finished) {
                        val z = zone
                        val grow = f.combat.zoneCatchBonus()
                        val px = x * 1000
                        val py = y * 1000
                        val inZone = z != null && f.zoneOn && run.let {
                            val w = (z.x2 - z.x1) * grow / 2
                            val h = (z.y2 - z.y1) * grow / 2
                            px >= z.x1 - w && px <= z.x2 + w && py >= z.y1 - h && py <= z.y2 + h
                        }
                        events.clear()
                        val (dealt, crit) = f.click(inZone, events)
                        if (dealt > 0) floats.add(
                            FloatNumber("−" + RogueTexts.amount(dealt) + if (crit) " !" else "", x, y, if (crit) RogueColors.pink else Color.White, crit, System.currentTimeMillis()),
                        )
                        handle(events)
                        tick++
                    }
                },
                onSkill = { sk -> events.clear(); if (f.useSkill(sk, events)) { handle(events); tick++ } },
                onBuy = { option -> if (run.buy(option)) { f.refresh(); state.dirty = true; tick++ } },
                onLeave = { run.leaveFarm(); holder[0] = null; save(); tick++ },
                onGiveUp = { run.died(); holder[0] = null; save(); tick++ },
            )
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun RogueFightScreen(
    data: RogueData,
    run: RogueRun,
    fight: RogueFight,
    zone: LadderPrompts.Box?,
    floats: List<FloatNumber>,
    hurt: Pair<String, Long>?,
    away: String?,
    onAwaySeen: () -> Unit,
    placing: List<LadderPrompts.Box>?,
    movingAuto: Boolean,
    movingSecond: Boolean,
    onMoveAuto: (Boolean) -> Unit,
    onCancelMove: () -> Unit,
    onPlace: () -> Unit,
    onPlaced: (Boolean) -> Unit,
    onTap: (Float, Float) -> Unit,
    onSkill: (Int) -> Unit,
    onBuy: (Int) -> Unit,
    onLeave: () -> Unit,
    onGiveUp: () -> Unit,
) {
    val s = LocalSectionStyle.current
    val farming = run.phase == RogueRun.FARM
    var traitsOpen by remember { mutableStateOf(false) }
    var giveUp by remember { mutableStateOf(false) }
    var shopOpen by remember { mutableStateOf(false) }
    val stage = if (farming) RoguePlan.farmStage(run, run.farmKills) else RoguePlan.fightStage(run)
    val shot = data.shot(stage)
    val floorRow = data.stage(run.floor)
    val enemies = LadderPrompts.enemies(floorRow?.Enemies ?: "")
    val enemyName = when {
        run.isBoss && !farming -> (floorRow?.Name ?: "Le boss") + " — boss"
        farming -> enemies[run.farmKills % 2].first + " · ${RogueTexts.ordinal(run.stayKills + 1)} ici"
        else -> enemies[run.room.coerceIn(0, 1)].first + " · ${run.fightCount - run.left + 1}/${run.fightCount}"
    }
    val muted = small(s, s.inkMuted)
    Column(Modifier.fillMaxSize().padding(horizontal = s.base.grid * 2)) {
        // ---- where the run is
        Row(Modifier.fillMaxWidth().padding(top = 2.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("Étage ${run.floor} / ${RogueMath.FLOORS}", style = s.bodyText().copy(fontWeight = FontWeight.SemiBold, fontSize = 15.sp))
            Spacer(Modifier.width(8.dp))
            for (r in 0..2) {
                val label = if (r == 2) "B" else "${r + 1}"
                val done = farming || r < run.room
                val now = !farming && r == run.room
                Box(
                    Modifier.padding(horizontal = 2.dp).size(22.dp).clip(CircleShape)
                        .background(if (done || now) s.accent else s.pageAlt)
                        .border(if (now) 2.dp else 0.dp, if (now) s.ink else Color.Transparent, CircleShape),
                    contentAlignment = Alignment.Center,
                ) { Text(label, style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, fontWeight = FontWeight.Bold, color = if (done || now) s.onAccent else s.inkSoft)) }
            }
            // The traits of the fight and the run's twist: one tap away (the picture keeps the room).
            Text(
                (if (run.legends.isNotEmpty()) "★${run.legends.size} · " else "") +
                    (if (farming) "farm sans danger" else RogueTexts.traitList(run.fightTraits)) + " ⓘ",
                style = small(s, if (farming) RogueColors.greenText else s.inkSoft), maxLines = 1, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f).clickable { traitsOpen = true }.padding(horizontal = 6.dp, vertical = 6.dp),
            )
            if (placing == null && !movingAuto) Box {
                var menu by remember { mutableStateOf(false) }
                TextAction("⋯", onClick = { menu = true }, color = s.ink, size = 20.sp)
                DropdownMenu(expanded = menu, onDismissRequest = { menu = false }, containerColor = s.card) {
                    if (run.autoLvNow > 0) DropdownMenuItem(text = { Text("Placer l'auto-clic", style = s.bodyText()) }, onClick = { menu = false; onMoveAuto(false) })
                    if (run.autoLvNow > 0 && run.has(RogueLegends.DOUBLE_MAIN))
                        DropdownMenuItem(text = { Text("Placer l'auto-clic 2", style = s.bodyText()) }, onClick = { menu = false; onMoveAuto(true) })
                    DropdownMenuItem(text = { Text("Placer les points faibles", style = s.bodyText()) }, onClick = { menu = false; onPlace() })
                    DropdownMenuItem(text = { Text("Traits et variante", style = s.bodyText()) }, onClick = { menu = false; traitsOpen = true })
                    DropdownMenuItem(text = { Text("Abandonner la run", style = s.bodyText(s.inkMuted)) }, onClick = { menu = false; giveUp = true })
                }
            }
        }
        // ---- the enemy
        RogueBar(enemyName, "${RogueTexts.amount(fight.enemyHealth)} / ${RogueTexts.amount(fight.enemyMax)}", fight.enemyHealth / maxOf(1e-9, fight.enemyMax), RogueColors.enemy)
        // ---- the picture: the click target, as large as the screen allows (edge to edge on a phone)
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth().padding(vertical = 4.dp), contentAlignment = Alignment.Center) {
            val wide = maxWidth + s.base.grid * 4
            val side = if (wide < maxHeight) wide else maxHeight
            FightPicture(shot?.ImagePath, zone.takeIf { fight.zoneOn && placing == null }, fight.combat.crit(), floats, Modifier.requiredSize(side), onTap, placing,
                if (run.autoLvNow > 0 && placing == null) fight.autoSpots(zone?.let { ((it.x1 + it.x2) / 2).toInt() to ((it.y1 + it.y2) / 2).toInt() }) else emptyList(),
                shade = !farming && RoguePlan.bossHidden(run))
        }
        if (movingAuto) {
            Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Combat en pause · touche l'image là où " + (if (movingSecond) "le deuxième auto-clic" else "l'auto-clic") + " doit frapper.",
                    style = small(s, s.ink), modifier = Modifier.weight(1f))
                TextAction("Annuler", onClick = onCancelMove, color = s.inkMuted)
            }
        }
        if (placing != null) {
            Text(
                "Combat en pause · touche l'image pour ajouter un point faible, touche un point rose pour l'enlever (${placing.size}/${LadderPrompts.ZONES_MAX})." +
                    if (placing.isEmpty()) " Garde-en au moins un." else "",
                style = small(s, s.ink), modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp),
            )
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                PillButton("Enregistrer", onClick = { onPlaced(true) }, modifier = Modifier.weight(1f))
                TextAction("Annuler", onClick = { onPlaced(false) }, color = s.inkMuted)
            }
            Spacer(Modifier.height(8.dp))
        } else {
        if (away != null && farming) {
            Row(
                Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(s.card).padding(start = 12.dp, top = 6.dp, bottom = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(away, style = small(s, s.ink), modifier = Modifier.weight(1f))
                TextAction("OK", onClick = onAwaySeen)
            }
            Spacer(Modifier.height(6.dp))
        }
        // ---- your life (and when the enemy hits next, in the same row: the picture keeps the room)
        val now = System.currentTimeMillis()
        val h = hurt
        RogueBar(
            if (farming) "Ta vie — le farm te soigne"
            else if (h != null && now - h.second < 1200) "Ta vie  " + h.first
            else (if (run.isBoss) "Ta vie · le boss frappe dans " else "Ta vie · frappe dans ") + LadderNumbers.fixed(fight.hitIn, 1) + " s",
            "${RogueTexts.amount(run.life)} / ${RogueTexts.amount(run.maxLife)}" + if (farming) " · +${RogueTexts.percent(RogueMath.FARM_HEAL)} par ennemi" else "",
            run.life / run.maxLife, RogueColors.life,
        )
        if (!farming) {
            val c = fight.combat
            val extra = buildList {
                if (c.blockCharges > 0) add("Bouclier : ${c.blockCharges} coup${if (c.blockCharges > 1) "s" else ""} bloqué${if (c.blockCharges > 1) "s" else ""}")
                if (c.shield > 0) add("protection ${RogueTexts.amount(c.shield)}")
                if (c.powerArmed) add("coup puissant armé")
                if (c.enemyShield > 0) add("son bouclier ${RogueTexts.amount(c.enemyShield)}")
                if (c.counterArmed) add("contre-coup prêt")
                if (c.lootArmed) add("butin armé")
            }
            if (extra.isNotEmpty()) Text(extra.joinToString(" · "), style = muted, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(top = 2.dp))
            SkillRow(run, fight, onSkill)
        } else {
            SkillRow(run, fight, onSkill) // the farm too: Frénésie and Frappe puissante speed it up
            FarmGauge(run, onLeave)
        }
        // ---- gold, Menace
        Row(Modifier.fillMaxWidth().padding(top = 4.dp), verticalAlignment = Alignment.Bottom) {
            Text(RogueTexts.amount(run.gold), style = s.displayText(21.sp).copy(fontWeight = FontWeight.SemiBold))
            Text(
                " or · clic ${RogueTexts.amount(fight.combat.clickValue())} · alliés ${RogueTexts.amount(fight.combat.allyDamagePerSecond(false))}/s",
                style = muted, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(start = 4.dp, bottom = 4.dp).weight(1f),
            )
            PillButton("Boutique", onClick = { shopOpen = true }, modifier = Modifier.padding(start = 6.dp, bottom = 2.dp))
        }
        Spacer(Modifier.height(6.dp))
        }
    }

    if (shopOpen) ModalBottomSheet(onDismissRequest = { shopOpen = false }, containerColor = s.page) {
        Column(Modifier.padding(horizontal = s.base.grid * 2).padding(bottom = 16.dp)) {
            Text(
                "${RogueTexts.amount(run.gold)} or" + if (!farming) "  ·  Menace ×${LadderNumbers.fixed(run.menace, 2)}" else "",
                style = s.bodyText().copy(fontWeight = FontWeight.SemiBold),
            )
            RogueShop(data, run, onBuy, Modifier.fillMaxWidth().height(420.dp))
        }
    }
    if (traitsOpen) TraitsDialog(run) { traitsOpen = false }
    if (giveUp) AlertDialog(
        onDismissRequest = { giveUp = false },
        containerColor = s.card,
        title = { Text("Abandonner la run ?", style = s.displayText(20.sp)) },
        text = { Text("Elle s'arrête ici : seules les images atteintes restent dans ta base.", style = s.bodyText(s.inkSoft)) },
        confirmButton = { TextAction("Abandonner", onClick = { giveUp = false; onGiveUp() }) },
        dismissButton = { TextAction("Continuer", onClick = { giveUp = false }, color = s.inkMuted) },
    )
}

/** The picture large and square; a tap anywhere hits, a tap in the pink weak point crits. */
@Composable
private fun FightPicture(
    path: String?, zone: LadderPrompts.Box?, crit: Double, floats: List<FloatNumber>, modifier: Modifier, onTap: (Float, Float) -> Unit,
    placing: List<LadderPrompts.Box>? = null,
    autoAt: List<Pair<Int, Int>> = emptyList(),
    shade: Boolean = false,
) {
    val s = LocalSectionStyle.current
    var size by remember { mutableStateOf(IntSize(1, 1)) }
    val tap by rememberUpdatedState(onTap)
    val density = LocalDensity.current
    // Zoom (two fingers: pinch, and move while zoomed), reset for each new picture. One finger always hits at once,
    // where it lands in the picture (mapped back through the zoom); the weak point and the numbers zoom with it.
    var scale by remember(path) { mutableFloatStateOf(1f) }
    var pan by remember(path) { mutableStateOf(Offset.Zero) }
    Box(
        modifier.clip(RoundedCornerShape(s.base.photoRadius)).background(s.pageAlt)
            .onSizeChanged { size = it }
            .pointerInput(path) {
                awaitEachGesture {
                    val down = awaitFirstDown(requireUnconsumed = false)
                    val (x, y) = FightZoom.toPicture(down.position.x, down.position.y, size.width.toFloat(), size.height.toFloat(), scale, pan.x, pan.y)
                    tap(x, y)
                    down.consume()
                    while (true) {
                        val event = awaitPointerEvent()
                        if (event.changes.none { it.pressed }) break
                        if (event.changes.count { it.pressed } >= 2) {
                            val next = (scale * event.calculateZoom()).coerceIn(1f, FightZoom.MAX)
                            val moved = pan + event.calculatePan()
                            scale = if (next < 1.02f) 1f else next
                            pan = if (scale == 1f) Offset.Zero else Offset(
                                FightZoom.clamp(moved.x, size.width.toFloat(), scale), FightZoom.clamp(moved.y, size.height.toFloat(), scale),
                            )
                            event.changes.forEach { it.consume() }
                        }
                    }
                }
            },
    ) {
        Box(Modifier.fillMaxSize().graphicsLayer { scaleX = scale; scaleY = scale; translationX = pan.x; translationY = pan.y }) {
        if (path != null) LocalImage(path, Modifier.fillMaxSize(), maxSide = 1024)
        // Floor 1's boss: its own picture as a dark silhouette until it is beaten.
        if (shade) Box(Modifier.fillMaxSize().background(Color(0xD80A0807)))
        if (placing != null) Canvas(Modifier.fillMaxSize()) {
            for (z in placing) {
                val l = (z.x1 / 1000 * this.size.width).toFloat()
                val t = (z.y1 / 1000 * this.size.height).toFloat()
                val sz = Size(((z.x2 - z.x1) / 1000 * this.size.width).toFloat(), ((z.y2 - z.y1) / 1000 * this.size.height).toFloat())
                drawOval(RogueColors.pinkFill, Offset(l, t), sz)
                drawOval(RogueColors.pink, Offset(l, t), sz, style = Stroke(width = 3.dp.toPx()))
            }
        }
        for (spot in autoAt) {
            val ax = with(density) { (spot.first / 1000f * size.width).toDp() } - 14.dp
            val ay = with(density) { (spot.second / 1000f * size.height).toDp() } - 14.dp
            // A target: two rings, a red centre, a cross reaching past the rings.
            Canvas(Modifier.offset(x = ax - 4.dp, y = ay - 4.dp).size(36.dp)) {
                val c = Offset(this.size.width / 2, this.size.height / 2)
                val u = this.size.width / 36f
                val red = Color(0xFFE53935)
                drawCircle(Color(0x40000000), 15 * u, c)
                drawCircle(Color.White, 15 * u, c, style = Stroke(3 * u))
                drawCircle(red, 8 * u, c, style = Stroke(3 * u))
                drawCircle(red, 2.5f * u, c)
                drawLine(Color.White, Offset(c.x, 0f), Offset(c.x, 9 * u), 2 * u)
                drawLine(Color.White, Offset(c.x, 27 * u), Offset(c.x, 36 * u), 2 * u)
                drawLine(Color.White, Offset(0f, c.y), Offset(9 * u, c.y), 2 * u)
                drawLine(Color.White, Offset(27 * u, c.y), Offset(36 * u, c.y), 2 * u)
            }
        }
        if (zone != null) {
            Canvas(Modifier.fillMaxSize()) {
                val l = (zone.x1 / 1000 * this.size.width).toFloat()
                val t = (zone.y1 / 1000 * this.size.height).toFloat()
                val w = ((zone.x2 - zone.x1) / 1000 * this.size.width).toFloat()
                val h = ((zone.y2 - zone.y1) / 1000 * this.size.height).toFloat()
                drawOval(RogueColors.pinkFill, Offset(l, t), Size(w, h))
                drawOval(RogueColors.pink, Offset(l, t), Size(w, h), style = Stroke(width = 3.dp.toPx()))
            }
            val chipX = with(density) { (zone.x1 / 1000 * size.width).toFloat().toDp() }
            val chipY = with(density) { (zone.y1 / 1000 * size.height).toFloat().toDp() } - 24.dp
            Box(
                Modifier.offset(x = chipX, y = maxOf(0.dp, chipY)).clip(RoundedCornerShape(8.dp)).background(RogueColors.pinkChip).padding(horizontal = 6.dp, vertical = 2.dp),
            ) { Text("Point faible ×${RogueTexts.number(crit)}", style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, fontWeight = FontWeight.Bold, color = Color.White)) }
        }
        val now = System.currentTimeMillis()
        for (f in floats) {
            val p = ((now - f.born).toFloat() / FLOAT_MS).coerceIn(0f, 1f)
            val x = with(density) { (f.x * size.width).toDp() } - 30.dp
            val y = with(density) { (f.y * size.height).toDp() } - 20.dp - 46.dp * p
            Text(
                f.text,
                style = TextStyle(
                    fontFamily = s.base.body, fontSize = if (f.big) 22.sp else 15.sp, fontWeight = FontWeight.Bold, color = f.color,
                    shadow = Shadow(Color.Black, Offset(0f, 2f), 6f),
                ),
                maxLines = 1,
                modifier = Modifier.offset(x = x, y = y).alpha(1f - p * p),
            )
        }
        }
    }
}

/** The fight picture's zoom: scale about the centre, then a pan kept inside the picture. Pure (tested). */
internal object FightZoom {
    const val MAX = 4f

    /** Where a touch at (x, y) of the w × h view falls in the picture, in 0..1. */
    fun toPicture(x: Float, y: Float, w: Float, h: Float, scale: Float, panX: Float, panY: Float): Pair<Float, Float> {
        val px = (w / 2 + (x - w / 2 - panX) / scale) / w
        val py = (h / 2 + (y - h / 2 - panY) / scale) / h
        return px.coerceIn(0f, 1f) to py.coerceIn(0f, 1f)
    }

    /** A pan that keeps the zoomed picture covering the view. */
    fun clamp(pan: Float, side: Float, scale: Float): Float {
        val max = (scale - 1f) * side / 2
        return pan.coerceIn(-max, max)
    }
}

@Composable
private fun SkillRow(run: RogueRun, fight: RogueFight, onSkill: (Int) -> Unit) {
    val s = LocalSectionStyle.current
    val c = fight.combat
    Row(Modifier.fillMaxWidth().padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        val held = (0 until RogueMath.SKILLS).filter { run.skills[it] > 0 }
        for (slot in 0 until maxOf(RogueMath.MAX_SKILLS, held.size)) {
            if (slot >= held.size) {
                Box(
                    Modifier.weight(1f).heightIn(min = 44.dp).clip(RoundedCornerShape(10.dp)).border(1.dp, s.outline, RoundedCornerShape(10.dp)).padding(4.dp),
                    contentAlignment = Alignment.Center,
                ) {
                    Text("Emplacement libre\naprès un boss", style = small(s, s.inkMuted, 12.sp), textAlign = TextAlign.Center)
                }
                continue
            }
            val sk = held[slot]
            val level = run.skills[sk]
            val ready = c.skillReadyNow(sk) || (sk == RogueMath.SKILL_COUNTER && c.counterArmed)
            val active = (sk == RogueMath.SKILL_SHIELD && c.blockCharges > 0) || (sk == RogueMath.SKILL_FRENZY && c.time < c.frenzyUntil) ||
                (sk == RogueMath.SKILL_POWER_STRIKE && c.powerArmed) || (sk == RogueMath.SKILL_OVERDRIVE && c.time < c.overdriveUntil) ||
                (sk == RogueMath.SKILL_COMMAND && c.time < c.commandUntil) || (sk == RogueMath.SKILL_LOOT && c.lootArmed)
            val status = when {
                sk == RogueMath.SKILL_COUNTER -> if (c.counterArmed) "prêt : frappe" else "${c.counterCount}/${RogueMath.COUNTER_HITS} coups"
                active -> "actif"
                ready -> "prêt"
                else -> RogueTexts.seconds(c.skillReady[sk] - c.time)
            }
            Column(
                Modifier.weight(1f).heightIn(min = 44.dp).clip(RoundedCornerShape(10.dp)).background(if (ready) s.accent else s.card)
                    .clickable(enabled = ready && sk != RogueMath.SKILL_COUNTER) { onSkill(sk) }.padding(4.dp),
                horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center,
            ) {
                val ink = if (ready) s.onAccent else s.ink
                Text(RogueTexts.SKILL_NAMES[sk], style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, fontWeight = FontWeight.SemiBold, color = ink),
                    maxLines = 1, overflow = TextOverflow.Ellipsis, textAlign = TextAlign.Center)
                Text((if (level > 1) "niv. $level · " else "") + status, style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = if (ready) s.onAccent else s.inkSoft), maxLines = 1)
            }
        }
    }
}

@Composable
private fun FarmGauge(run: RogueRun, onLeave: () -> Unit) {
    val s = LocalSectionStyle.current
    val ratio = run.gaugeRatio
    val level = run.gaugeLevel
    val labels = arrayOf("ça rapporte", "ça ralentit", "tu te fais rattraper")
    val colors = arrayOf(RogueColors.greenText, RogueColors.orangeText, RogueColors.redText)
    // Marker: green third for ratio 2 → 1, orange 1 → 0.5, red 0.5 → 0.
    val p = when (level) {
        0 -> (2 - ratio).coerceIn(0.0, 1.0) / 3
        1 -> 1.0 / 3 + (1 - ratio) / 0.5 / 3
        else -> 2.0 / 3 + ((0.5 - ratio) / 0.5).coerceIn(0.0, 1.0) / 3
    }
    Column(Modifier.fillMaxWidth().padding(top = 6.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text("Menace ×${LadderNumbers.fixed(run.menace, 2)}", style = small(s, s.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.weight(1f))
            Text(labels[level], style = small(s, colors[level]).copy(fontWeight = FontWeight.SemiBold))
        }
        BoxWithConstraints(Modifier.fillMaxWidth().height(14.dp).padding(vertical = 3.dp)) {
            Row(Modifier.fillMaxSize().clip(RoundedCornerShape(4.dp))) {
                Box(Modifier.weight(1f).fillMaxHeight().background(RogueColors.green))
                Box(Modifier.weight(1f).fillMaxHeight().background(RogueColors.orange))
                Box(Modifier.weight(1f).fillMaxHeight().background(RogueColors.red))
            }
            Box(Modifier.offset(x = maxWidth * p.toFloat() - 2.dp, y = (-3).dp).width(4.dp).height(14.dp).background(s.ink))
        }
        val healed = minOf(RogueMath.farmHealAmount(run.maxLife), maxOf(0.0, run.maxLife - run.life))
        val missing = maxOf(0.0, run.maxLife - run.life)
        Text(
            "Le prochain ennemi ici : +${RogueTexts.amount(healed)} vie" + (if (missing > 0) " (encore ${RogueTexts.amount(missing)} à récupérer)" else "") +
                " · +${RogueTexts.amount(run.farmGoldNow)} or · tous les ennemis restants +${RogueTexts.percent(RogueMath.MENACE_STEP - 1)}, boss compris",
            style = small(s, s.inkSoft), maxLines = 2, overflow = TextOverflow.Ellipsis,
        )
        PillButton("Continuer vers l'étage ${run.floor + 1} →", onClick = onLeave, modifier = Modifier.padding(top = 6.dp).fillMaxWidth())
    }
}

/** The shop and the run's passives, in tabs at the foot of the screen. */
@Composable
private fun RogueShop(data: RogueData, run: RogueRun, onBuy: (Int) -> Unit, modifier: Modifier) {
    val s = LocalSectionStyle.current
    var tab by remember { mutableStateOf(0) }
    Column(modifier.padding(top = 6.dp)) {
        Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(s.pageAlt).padding(3.dp)) {
            listOf("Alliés", "Améliorations", "Passifs").forEachIndexed { i, label ->
                Box(
                    Modifier.weight(1f).heightIn(min = 36.dp).clip(RoundedCornerShape(8.dp)).background(if (tab == i) s.card else Color.Transparent)
                        .clickable { tab = i },
                    contentAlignment = Alignment.Center,
                ) { Text(label, style = small(s, if (tab == i) s.ink else s.inkSoft, 14.sp).copy(fontWeight = FontWeight.SemiBold)) }
            }
        }
        Column(Modifier.fillMaxWidth().weight(1f).verticalScroll(rememberScrollState()).padding(top = 4.dp)) {
            when (tab) {
                0 -> AlliesTab(data, run, onBuy)
                1 -> UpgradesTab(run, onBuy)
                else -> PassivesTab(run)
            }
        }
    }
}

@Composable
private fun ShopRow(s: SectionStyle, icon: (@Composable () -> Unit)?, title: String, line: String, price: String, enabled: Boolean, onClick: () -> Unit) {
    Row(Modifier.fillMaxWidth().heightIn(min = 52.dp).padding(vertical = 3.dp), verticalAlignment = Alignment.CenterVertically) {
        if (icon != null) {
            Box(Modifier.size(40.dp).clip(RoundedCornerShape(8.dp)).background(s.card), contentAlignment = Alignment.Center) { icon() }
            Spacer(Modifier.width(10.dp))
        }
        Column(Modifier.weight(1f)) {
            Text(title, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold, fontSize = 14.sp), maxLines = 1, overflow = TextOverflow.Ellipsis)
            Text(line, style = small(s, s.inkSoft, 12.sp), maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        Spacer(Modifier.width(8.dp))
        PriceButton(price, enabled, onClick)
    }
}

@Composable
private fun AlliesTab(data: RogueData, run: RogueRun, onBuy: (Int) -> Unit) {
    val s = LocalSectionStyle.current
    val open = RogueMath.alliesOpen(run.floor)
    for (i in 0 until open) {
        val tool = data.tools.firstOrNull { it.index == i }
        ShopRow(
            s,
            icon = {
                if (tool != null && tool.IconPath.isNotEmpty()) LocalImage(tool.IconPath, Modifier.fillMaxSize(), maxSide = 192)
                else Text((tool?.Name ?: "${i + 1}").take(1).uppercase(), style = s.bodyText().copy(fontWeight = FontWeight.SemiBold))
            },
            title = tool?.Name ?: "Allié en préparation…",
            line = run.owned[i].let { n ->
                val next = RogueMath.nextAllyMilestone(n)
                "$n · ${RogueTexts.amount(RogueMath.allyRate(i) * RogueMath.allyMilestoneMult(n))} dégâts/s chacun" + if (next > 0) " · ×2 à $next" else ""
            },
            price = RogueTexts.amount(run.cost(i)), enabled = run.canBuy(i),
        ) { onBuy(i) }
    }
    Text(
        "Tes alliés : ${RogueTexts.amount(run.allyBase)} dégâts/s, et +${RogueTexts.amount(RogueMath.CLICK_SHARE * run.allyBase)} à chacun de tes coups (et de l'auto-clic). " +
            "À ${RogueMath.ALLY_MILESTONES.joinToString(", ")} exemplaires, un allié frappe deux fois plus fort.",
        style = small(s, s.inkMuted), modifier = Modifier.padding(vertical = 6.dp),
    )
    for (t in 0 until RogueMath.ALLY_TIERS) if (RogueMath.tierOpensAt(t) > run.floor)
        Text("Série ${t + 1} : à partir de l'étage ${RogueMath.tierOpensAt(t)}", style = small(s, s.inkMuted), modifier = Modifier.padding(vertical = 6.dp))
}

@Composable
private fun UpgradesTab(run: RogueRun, onBuy: (Int) -> Unit) {
    val s = LocalSectionStyle.current
    ShopRow(
        s, null, "Auto-clic",
        if (run.autoLvNow == 0) "Clique tout seul, 1 fois/s, là où tu le places"
        else "Niveau ${run.autoLvNow} : ${RogueTexts.number(run.autoRateNow)} clics/s · « ⋯ » en haut pour le placer",
        RogueTexts.amount(run.cost(RogueRun.BUY_AUTO)), run.canBuy(RogueRun.BUY_AUTO),
    ) { onBuy(RogueRun.BUY_AUTO) }
    ShopRow(s, null, "Coup", "${RogueTexts.amount(RogueMath.click(run.clickLv))} → ${RogueTexts.amount(RogueMath.click(run.clickLv + 1))} (sans les alliés)",
        RogueTexts.amount(run.cost(RogueRun.BUY_CLICK)), run.canBuy(RogueRun.BUY_CLICK)) { onBuy(RogueRun.BUY_CLICK) }
    ShopRow(s, null, "Vie max", "${RogueTexts.amount(RogueMath.maxLife(run.lifeLv))} → ${RogueTexts.amount(RogueMath.maxLife(run.lifeLv + 1))}",
        RogueTexts.amount(run.cost(RogueRun.BUY_LIFE)), run.canBuy(RogueRun.BUY_LIFE)) { onBuy(RogueRun.BUY_LIFE) }
    ShopRow(s, null, "Critique", "×${RogueTexts.number(RogueMath.critMultiplier(run.critLv))} → ×${RogueTexts.number(RogueMath.critMultiplier(run.critLv + 1))}",
        RogueTexts.amount(run.cost(RogueRun.BUY_CRIT)), run.canBuy(RogueRun.BUY_CRIT)) { onBuy(RogueRun.BUY_CRIT) }
}

@Composable
internal fun PassivesTab(run: RogueRun) {
    val s = LocalSectionStyle.current
    val counts = RogueTexts.tagCounts(run.passives)
    if (run.passives.isEmpty()) {
        Text("Aucun bonus pour l'instant : tu en choisis un après chaque salle.", style = small(s, s.inkMuted), modifier = Modifier.padding(vertical = 6.dp))
        return
    }
    Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        for (t in 0 until RoguePassives.TAGS) if (counts[t] > 0) RogueChip("${RoguePassives.TAG_NAMES[t]} ${counts[t]}", RogueColors.tags[t])
    }
    for ((id, n) in run.passives.groupingBy { it }.eachCount()) {
        val p = RoguePassives.ALL[id]
        Column(Modifier.fillMaxWidth().padding(vertical = 4.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(p.name + if (n > 1) " ×$n" else "", style = s.bodyText().copy(fontWeight = FontWeight.SemiBold, fontSize = 14.sp), modifier = Modifier.weight(1f))
                RogueChip(RoguePassives.RARITY_NAMES[p.rarity], RogueColors.rarity[p.rarity])
            }
            Text(p.text, style = small(s, s.inkSoft, 12.sp))
        }
    }
}

@Composable
private fun TraitsDialog(run: RogueRun, onDismiss: () -> Unit) {
    val s = LocalSectionStyle.current
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = s.card,
        title = { Text("Traits des ennemis", style = s.displayText(20.sp)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                fun section(title: String, mask: Int): @Composable () -> Unit = {
                    Text(title, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 8.dp))
                    if (mask == 0) Text("Aucun trait.", style = small(s, s.inkSoft))
                    for (t in 0 until RoguePassives.TRAITS) if (RoguePassives.has(mask, t))
                        Text("${RoguePassives.TRAIT_NAMES[t]} : ${RoguePassives.TRAIT_TEXTS[t]}", style = small(s, s.inkSoft), modifier = Modifier.padding(top = 2.dp))
                }
                section(if (run.phase == RogueRun.FARM) "Le farm de l'étage ${run.floor}" else "Ce combat", if (run.phase == RogueRun.FARM) run.traits[run.floor] and (1 shl RoguePassives.NUEE).inv() else run.fightTraits)()
                if (!run.isBoss && run.bossTraits[run.floor] != 0 && run.phase == RogueRun.FIGHT) section("Le boss de cet étage, en plus", run.bossTraits[run.floor])()
                if (run.floor < RogueMath.FLOORS) section("L'étage ${run.floor + 1}", run.traits[run.floor + 1])()
                if (run.legends.isNotEmpty()) {
                    Text("Tes légendaires", style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 8.dp))
                    for (l in run.legends) Text("★ ${RogueLegends.ALL[l].first} : ${RogueLegends.ALL[l].second}", style = small(s, s.inkSoft), modifier = Modifier.padding(top = 2.dp))
                }
            }
        },
        confirmButton = { TextAction("Fermer", onClick = onDismiss) },
    )
}

/** The boss beaten: the version fought swells and flashes white, the new version appears from the light, then its name
 *  (as on the PC, LadderView.Reveal). A tap skips to the end; the button goes on. */
@Composable
private fun RogueReveal(data: RogueData, reveal: Triple<Int, Int, Boolean>, after: String, onDone: () -> Unit) {
    val s = LocalSectionStyle.current
    val (from, to, hidden) = reveal
    val time = remember { androidx.compose.animation.core.Animatable(0f) }
    val scope = rememberCoroutineScope()
    LaunchedEffect(Unit) { time.animateTo(2.7f, androidx.compose.animation.core.tween(2700, easing = androidx.compose.animation.core.LinearEasing)) }
    val t = time.value
    fun part(begin: Float, length: Float) = ((t - begin) / length).coerceIn(0f, 1f)
    fun easeOut(x: Float) = 1 - (1 - x) * (1 - x) * (1 - x)
    val swapped = t >= 0.75f
    val flash = if (!swapped) part(0.45f, 0.3f) else 1 - easeOut(part(0.75f, 0.85f))
    Column(
        Modifier.fillMaxSize().background(Color(0xFF1E1A17)).pointerInput(Unit) {
            awaitEachGesture { awaitFirstDown(requireUnconsumed = false); if (time.value < 2.7f) scope.launch { time.snapTo(2.7f) } }
        },
    ) {
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.Center) {
            val side = if (maxWidth < maxHeight) maxWidth else maxHeight
            Box(Modifier.size(side)) {
                if (!swapped) {
                    val grow = 1 + 0.1f * part(0f, 0.75f) * part(0f, 0.75f)
                    Box(Modifier.fillMaxSize().graphicsLayer { scaleX = grow; scaleY = grow }) {
                        data.shot(from)?.let { LocalImage(it.ImagePath, Modifier.fillMaxSize(), maxSide = 1024) }
                        if (hidden) Box(Modifier.fillMaxSize().background(Color(0xD80A0807)))
                    }
                } else {
                    val shrink = 1.18f - 0.18f * easeOut(part(0.75f, 1.25f))
                    Box(Modifier.fillMaxSize().graphicsLayer { scaleX = shrink; scaleY = shrink }) {
                        data.shot(to)?.let { LocalImage(it.ImagePath, Modifier.fillMaxSize(), maxSide = 1024) }
                    }
                }
            }
            Box(Modifier.fillMaxSize().alpha(flash).background(Color.White))
        }
        Column(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp).alpha(easeOut(part(1.7f, 0.6f))), horizontalAlignment = Alignment.CenterHorizontally) {
            Text("Boss vaincu · étage $to · +${HomeBase.floorCoins(to)} pièces", style = small(s, Color(0xFFCFC4B8), 13.sp).copy(fontWeight = FontWeight.SemiBold))
            val name = data.stage(to)?.Name ?: ""
            Text(
                if (name.isNotEmpty()) "Nouvelle version : $name" else "Nouvelle version débloquée",
                style = s.displayText(22.sp).copy(color = Color.White, fontWeight = FontWeight.SemiBold), textAlign = TextAlign.Center,
                modifier = Modifier.padding(top = 4.dp),
            )
        }
        PillButton(after, onClick = { if (time.value >= 2.7f) onDone() }, modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp).padding(bottom = 16.dp).alpha(easeOut(part(2.3f, 0.4f))))
    }
}