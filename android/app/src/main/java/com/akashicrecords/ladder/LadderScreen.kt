package com.akashicrecords.ladder

import android.content.Context
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.ui.text.style.TextOverflow
import com.akashicrecords.data.LadderPreset
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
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
import com.akashicrecords.data.LadderGame
import com.akashicrecords.data.LadderShot
import com.akashicrecords.data.LadderStage
import com.akashicrecords.data.LadderTool
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PhotosStyles
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.PillChip
import com.akashicrecords.style.ProvideSectionStyle
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.TokenTextField
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.security.SecureRandom

// « Jeux » › « Échelle » (profile slot only): the roguelike clicker, the phone side of the PC's LadderView
// (docs/ladder-rogue/RULES.md, mockups fight/farm/bonus.png adapted to a phone). The run is RogueRun (saved as JSON in
// LadderGame.State after each enemy, so the PC carries on from the last kill), the fight RogueFight, the AI work
// LadderJobs (done by the PC through the compute box), the rows LadderStore. Screens: the setup, the preparation card
// (until RoguePlan.fightReady), the fight and the farm (RogueFightScreen.kt), the picks (RogueChoiceScreen.kt), the end
// of a run, and the base with every picture won (BaseScreen.kt). An older game (its state not a run) cannot be played: the setup shows,
// its pictures stay in the gallery. Controls sit in bars; only the pink weak point and the damage numbers are drawn
// over the picture. Pictures are decrypted in memory only (LocalImage / ZoomableLocalImage read the slot files).

// Saves outlive the screen (leaving it writes the run once more).
internal val rogueSaveScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

/** Test hook (debug builds): how fast game time runs while away (1 in normal play). */
internal object LadderClock {
    @Volatile var speed: Double = 1.0
}

/** Everything the screens show of the current game, read together: this run's stages and pictures, all tools. */
internal class RogueData(
    val game: LadderGame?,
    val stages: List<LadderStage>,
    val tools: List<LadderTool>,
    val shots: List<LadderShot>,
) {
    val toolCount = LadderStore.toolCount(tools)
    val planShots = shots.map { RoguePlan.Shot(it.Stage, it.Zones.isNotEmpty()) }
    fun shot(stage: Int): LadderShot? = shots.firstOrNull { it.Stage == stage }
    fun stage(position: Int): LadderStage? = stages.firstOrNull { it.Position == position }
    fun ready(run: RogueRun) = RoguePlan.fightReady(run, planShots, toolCount)

    companion object {
        val EMPTY = RogueData(null, emptyList(), emptyList(), emptyList())
    }
}

internal suspend fun loadRogueData(context: Context, gameId: Int?, round: Int): RogueData = withContext(Dispatchers.IO) {
    val g = gameId?.let { LadderStore.game(context, it) }
    if (g == null) RogueData.EMPTY
    else RogueData(g, LadderStore.stages(context, g.Id, round), LadderStore.tools(context, g.Id), LadderStore.shots(context, g.Id, round))
}

/** Writes the run (its JSON taken now, on the caller's thread: the screen keeps changing the object). */
internal fun saveRunSoon(context: Context, gameId: Int, run: RogueRun) {
    run.asOf = LadderTime.now()
    val json = run.toJson()
    rogueSaveScope.launch { runCatching { LadderStore.saveRunJson(context, gameId, json) } }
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
        var data by remember { mutableStateOf(RogueData.EMPTY) }
        var run by remember { mutableStateOf<RogueRun?>(null) }
        var away by remember { mutableStateOf<String?>(null) }
        var tab by remember { mutableStateOf("game") }
        var setupAgain by remember { mutableStateOf(false) }
        var told by remember { mutableStateOf(0) } // the base's news not read yet
        var special by remember { mutableStateOf(false) } // a special sale is open
        // Each change of tab counts what was played: attacks, pictures found again.
        LaunchedEffect(tab) {
            told = withContext(Dispatchers.IO) { runCatching {
                BaseLedger.settle(context)
                val home = BaseLedger.find(context)
                special = home?.saleIsOpen(System.currentTimeMillis() / 1000) == true
                home?.unread ?: 0
            }.getOrDefault(0) }
        }

        LaunchedEffect(Unit) {
            val game = withContext(Dispatchers.IO) { LadderStore.current(context) }
            val r = RogueRun.fromJson(game?.State)
            if (game != null && r != null) {
                // The farm while away: the time since the run was last written (at most a day); a fight waits.
                val gold = r.gold
                val kills = r.catchUp(LadderTime.now(), LadderClock.speed)
                // Written only when the farm moved: opening the game must not date an old copy as the newest edit.
                if (kills > 0) { away = awayText(kills, r.gold - gold, r); saveRunSoon(context, game.Id, r) }
            }
            data = loadRogueData(context, game?.Id, r?.runIndex ?: 0)
            run = r
            loaded = true
            LadderJobs.kick(context, queue = true)
        }

        Column(Modifier.fillMaxSize().background(s.page)) {
            // Every tab is seen at once, on a second row when they do not fit (sliding, the last ones were never found).
            Row(Modifier.fillMaxWidth().padding(horizontal = s.base.grid, vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextAction("‹ Jeux", onClick = onExit, color = s.inkMuted)
                FlowRow(Modifier.weight(1f), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    for ((label, key) in listOf("Étages" to "game", "Conquête" to "conquest", "Échecs" to "chess", "Enchères" to "auction", "Base" to "base"))
                        PillChip(if (key == "base" && told > 0 && tab != "base") "$label ($told)" else if (key == "auction" && special) "$label (vente spéciale)" else label, selected = tab == key, onClick = { tab = key })
                }
            }
            // What the PC is preparing, one line that keeps its place (never over the picture); a failure offers « Réessayer ».
            Row(Modifier.fillMaxWidth().heightIn(min = 18.dp).padding(horizontal = s.base.grid * 2), verticalAlignment = Alignment.CenterVertically) {
                val work by LadderJobs.status.collectAsState()
                Text(
                    work.error ?: work.text, style = small(s, if (work.error != null) s.accentInk else s.inkMuted, 12.sp),
                    maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f),
                )
                if (work.error != null) TextAction("Réessayer", onClick = { LadderJobs.retry(context) }, size = 13.sp)
            }
            Box(Modifier.weight(1f).fillMaxWidth()) {
                val current = run
                when {
                    !loaded -> {}
                    tab == "conquest" -> ConquestSection()
                    tab == "chess" -> ChessSection()
                    tab == "auction" -> AuctionSection()
                    tab == "base" -> BaseSection(onSeen = { told = 0 })
                    data.game == null || current == null || setupAgain -> RogueSetup(
                        existing = data.game,
                        older = data.game != null && current == null,
                        canCancel = setupAgain,
                        onCancel = { setupAgain = false },
                        onStart = { subject, theme, hint ->
                            rogueSaveScope.launch {
                                val fresh = RogueRun.new(0, 0, SecureRandom().nextLong(), emptyList(), LadderTime.now(), hint)
                                val id = LadderStore.startRunGame(context, subject, theme, fresh)
                                val d = loadRogueData(context, id, 0)
                                withContext(Dispatchers.Main) {
                                    data = d
                                    run = fresh
                                    away = null
                                    setupAgain = false
                                }
                                LadderJobs.kick(context, queue = true)
                            }
                        },
                    )
                    else -> RogueGame(
                        data = data, run = current, away = away,
                        onAwaySeen = { away = null },
                        onAway = { away = it },
                        onReload = {
                            val d = loadRogueData(context, data.game?.Id, current.runIndex)
                            // The PC played on (the sync brought its run): take it, the older copy here is never written over it.
                            val there = RogueRun.fromJson(d.game?.State)
                            if (there != null && RogueRun.isAhead(there, current)) {
                                data = loadRogueData(context, d.game?.Id, there.runIndex)
                                away = "Partie reprise là où tu l'as laissée sur l'autre appareil."
                                run = there
                            } else data = d
                        },
                        onNewRun = {
                            val g = data.game ?: return@RogueGame
                            val next = current.next(LadderTime.now())
                            saveRunSoon(context, g.Id, next)
                            run = next
                            away = null
                            rogueSaveScope.launch {
                                val d = loadRogueData(context, g.Id, next.runIndex)
                                withContext(Dispatchers.Main) { data = d }
                                LadderJobs.kick(context, queue = true)
                            }
                        },
                        onSetup = { setupAgain = true },
                    )
                }
            }
        }
    }
}

internal fun awayText(kills: Int, gold: Double, run: RogueRun): String =
    "Pendant ton absence, tes alliés ont vaincu $kills ennemi${if (kills > 1) "s" else ""} : +${RogueTexts.amount(gold)} or, " +
        "vie ${RogueTexts.amount(run.life)} / ${RogueTexts.amount(run.maxLife)}, Menace ×${LadderNumbers.fixed(run.menace, 2)}."

// ------------------------------------------------------------------ setup

/** The settings of a new game; [conquest]: « La conquête », which has neither allies nor weak points; [chess] (with [conquest]): the chess, that ask the same;
 *  [auction] with it: « La vente aux enchères », the same with its own words. */
@Composable
internal fun RogueSetup(existing: LadderGame?, older: Boolean, canCancel: Boolean, onCancel: () -> Unit, conquest: Boolean = false, chess: Boolean = false, auction: Boolean = false, onStart: (String, String, String) -> Unit) {
    val s = LocalSectionStyle.current
    val stored = remember { LadderCriteria.split(existing?.Subject ?: "") }
    var subject by remember { mutableStateOf(stored.first) }
    var criteria by remember { mutableStateOf(stored.second.ifEmpty { listOf("" to "") }) } // « Ce qui évolue » : (from, to), one per row
    // « Les personnes » : none at first, added one by one, as text (LadderCriteria.personOf)
    var people by remember { mutableStateOf(LadderCriteria.people(existing?.Subject ?: "")) }
    var place by remember { mutableStateOf(LadderCriteria.placeOf(existing?.Subject ?: "")) }
    var kept by remember { mutableStateOf(LadderCriteria.fixedOf(existing?.Subject ?: "")) } // « Ce qui ne change pas »
    fun full() = LadderCriteria.withFixed(LadderCriteria.withPlace(LadderCriteria.join(subject, criteria, people), place), kept)
    val everywhere = if (auction) "sur toutes les images" else if (chess) "à tous les niveaux" else if (conquest) "sur tous les tableaux" else "à tous les étages"
    val half = criteria.any { it.first.isBlank() != it.second.isBlank() }
    val halfText = "Une ligne de « Ce qui évolue » n'a que la moitié : écris le départ et l'arrivée, ou enlève-la."
    var theme by remember { mutableStateOf(existing?.ToolTheme ?: "") }
    var hint by remember { mutableStateOf(RogueRun.fromJson(existing?.State)?.hint ?: "") }
    var error by remember { mutableStateOf("") }
    var starting by remember { mutableStateOf(false) }
    fun incomplete() = subject.trim().length < 3 || (!conquest && theme.trim().length < 3)
    val asked = if (conquest) "Écris ce que montrent les images" else "Écris le sujet des images et le thème des alliés"
    val muted = small(s, s.inkMuted)
    val context = LocalContext.current
    var presets by remember { mutableStateOf<List<LadderPreset>>(emptyList()) }
    var presetsSeen by remember { mutableStateOf(0) } // bumped after a save or a delete: the list is read again
    var naming by remember { mutableStateOf<String?>(null) } // the save dialog's name, while it is open
    var presetName by remember { mutableStateOf("") } // the saved game last filled in or saved
    var removing by remember { mutableStateOf<LadderPreset?>(null) }
    LaunchedEffect(presetsSeen) { presets = withContext(Dispatchers.IO) { LadderStore.presets(context) } }
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        Text("Nouvelle partie", style = s.displayText(22.sp))
        Text(
            if (auction) AUCTION_INTRO
            else if (chess) "Une série de cinq niveaux, avec une image cachée chacun, de plus en plus riche. Joue aux échecs contre l'ordi : chaque pièce prise " +
                "en découvre un bout, le mat la gagne. Quand il te prend une pièce, il peut garder une image de ta collection en otage ; bats-le pour la récupérer."
            else if (conquest) "Cinq tableaux cachent chacun une image, de plus en plus riche. Trace un trait depuis le bord et reviens au bord : " +
                "le morceau découpé est à toi. À 75 %, l'image est gagnée. Si une tache touche ton trait avant, tu perds une vie ; tu en as trois. " +
                "Tu gardes toujours les images et les pièces gagnées."
            else "Un jeu de combat au toucher : grimpe 15 étages (deux salles puis un boss), touche l'image pour frapper, " +
                "vise le point faible rose pour un coup critique, recrute des alliés et choisis un bonus après chaque salle. " +
                "Si ta vie tombe à zéro, la run s'arrête : seules les images atteintes restent dans ta base.",
            style = muted, modifier = Modifier.padding(top = 6.dp, bottom = 16.dp),
        )
        if (older) Text(
            "La partie en cours vient de l'ancien jeu : elle ne se joue plus, ses images restent dans ta base.",
            style = small(s, s.inkSoft), modifier = Modifier.padding(bottom = 14.dp),
        )
        if (presets.isNotEmpty()) {
            Text("Parties enregistrées", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
            Text(
                "Jouer lance la partie telle quelle ; toucher le nom remplit les champs, pour la changer avant.",
                style = muted, modifier = Modifier.padding(top = 2.dp, bottom = 8.dp),
            )
            for (p in presets) {
                fun fill() {
                    val (sentence, rows) = LadderCriteria.split(p.Subject)
                    people = LadderCriteria.people(p.Subject)
                    place = LadderCriteria.placeOf(p.Subject)
                    kept = LadderCriteria.fixedOf(p.Subject)
                    subject = sentence; criteria = rows.ifEmpty { listOf("" to "") }; theme = p.ToolTheme; hint = p.Hint; presetName = p.Name; error = ""
                }
                Row(Modifier.fillMaxWidth().padding(bottom = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Column(
                        Modifier.weight(1f).clip(RoundedCornerShape(8.dp)).clickable(onClick = ::fill).padding(vertical = 4.dp, horizontal = 2.dp),
                    ) {
                        Text(p.Name, style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(
                            LadderCriteria.line(p.Subject) + (if (conquest || p.ToolTheme.isEmpty()) "" else " · alliés : " + p.ToolTheme) + (if (!conquest && p.Hint.isNotEmpty()) " · points faibles : " + p.Hint else ""),
                            style = muted, maxLines = 1, overflow = TextOverflow.Ellipsis,
                        )
                    }
                    PillButton("Jouer", enabled = !starting, onClick = {
                        // Saved from a conquest: the allies are still to be chosen.
                        if (!conquest && p.ToolTheme.trim().length < 3) { fill(); error = "Écris le thème des alliés pour lancer cette partie." }
                        else { starting = true; onStart(p.Subject, p.ToolTheme, p.Hint) }
                    })
                    TextAction("✕", onClick = { removing = p }, color = s.inkMuted)
                }
            }
            Spacer(Modifier.padding(bottom = 8.dp))
        }
        TokenTextField(
            subject, { subject = it; error = "" }, label = "Ce que montrent les images : un sujet et comment il évolue",
            placeholder = "Par exemple : un gâteau, du simple biscuit à la pièce montée de concours", minLines = 2,
            modifier = Modifier.padding(bottom = 14.dp),
        )
        Text("Où ça se passe, pareil " + everywhere + " (facultatif)", style = small(s, s.inkSoft), modifier = Modifier.padding(bottom = 2.dp))
        Text(
            "Un lieu précis ou un type de lieu, avec deux ou trois détails : l'image n'en sort jamais, et la variante tirée au sort n'en change que l'ambiance. Vide : l'IA invente un lieu par image.",
            style = muted, modifier = Modifier.padding(bottom = 6.dp),
        )
        TokenTextField(place, { place = it }, placeholder = "un vieux phare, murs de pierre ronds, escalier en colimaçon", modifier = Modifier.padding(bottom = 14.dp))
        Text("Qui est dans l'image, pareil " + everywhere + " (facultatif)", style = small(s, s.inkSoft), modifier = Modifier.padding(bottom = 2.dp))
        Text(
            "Décris ici qui est dans l'image : ta phrase garde la scène. Sans rien ici, ta phrase ou un style décide seul.",
            style = muted, modifier = Modifier.padding(bottom = 4.dp),
        )
        people.forEachIndexed { i, one ->
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Text(if (people.size == 1) "La personne" else "Personne ${i + 1}", style = small(s, s.inkSoft), modifier = Modifier.weight(1f))
                TextAction("✕", onClick = { people = people.filterIndexed { at, _ -> at != i } }, color = s.inkMuted)
            }
            PersonFields(one) { changed -> people = people.toMutableList().also { it[i] = changed } }
        }
        if (people.size < LadderCriteria.MAX_PEOPLE) TextAction(if (people.isEmpty()) "+ Décrire la personne" else "+ Ajouter une autre personne", onClick = { people = people + "" })
        Spacer(Modifier.padding(bottom = 14.dp))
        Text("Ce qui évolue en plus, " + (if (auction) "du rang D au rang S" else if (chess) "du niveau 1 au niveau 5" else if (conquest) "du premier au dernier tableau" else "de l'étage 1 à l'étage 15") + " (facultatif)", style = small(s, s.inkSoft), modifier = Modifier.padding(bottom = 4.dp))
        criteria.forEachIndexed { i, c ->
            fun change(row: Pair<String, String>) { criteria = criteria.toMutableList().also { it[i] = row }; error = "" }
            Row(Modifier.fillMaxWidth().padding(bottom = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                TokenTextField(c.first, { change(it to c.second) }, placeholder = "pas de sourire", modifier = Modifier.weight(1f))
                Text("→", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(horizontal = 8.dp))
                TokenTextField(c.second, { change(c.first to it) }, placeholder = "souriante", modifier = Modifier.weight(1f))
                TextAction("✕", onClick = { criteria = criteria.filterIndexed { at, _ -> at != i }; error = "" }, color = s.inkMuted)
            }
        }
        if (criteria.size < LadderCriteria.MAX) TextAction("+ Ajouter", onClick = { criteria = criteria + ("" to "") })
        Spacer(Modifier.padding(bottom = 14.dp))
        Text("Ce qui ne change pas, pareil " + everywhere + " (facultatif)", style = small(s, s.inkSoft), modifier = Modifier.padding(bottom = 2.dp))
        Text(
            "Ce qui garde la même couleur, la même forme et la même matière pendant que le reste évolue. Sans détail de ta part, l'IA en choisit un et s'y tient.",
            style = muted, modifier = Modifier.padding(bottom = 6.dp),
        )
        TokenTextField(kept, { kept = it }, placeholder = "le tronc de l'arbre, son écorce brune", modifier = Modifier.padding(bottom = 14.dp))
        if (!conquest) TokenTextField(
            theme, { theme = it; error = "" }, label = "Thème des alliés",
            placeholder = "Par exemple : cuisine, de la petite cuillère au grand chef", minLines = 2,
            modifier = Modifier.padding(bottom = 14.dp),
        )
        if (!conquest) TokenTextField(
            hint, { hint = it }, label = "Points faibles (facultatif)",
            placeholder = "Par exemple : les poignées des ustensiles. Vide : l'IA choisit.", singleLine = true,
            modifier = Modifier.padding(bottom = 14.dp),
        )
        Text(
            if (conquest) "Chaque partie a ses propres images, avec une variante tirée au sort (saison, époque, matière…). Elles se préparent sur le PC."
            else "Chaque run a sa variante (saison, époque, matière…) : les 15 étages et leurs ennemis sont redessinés à chaque fois. " +
                "Les images sont de plus en plus riches : très simples au début, spectaculaires à la fin. " +
                "Les images se préparent sur le PC, un peu avant que tu les atteignes.",
            style = muted, modifier = Modifier.padding(bottom = 16.dp),
        )
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
            PillButton("Commencer", enabled = !starting, onClick = {
                if (incomplete()) error = "$asked."
                else if (half) error = halfText
                else {
                    starting = true
                    onStart(full(), theme, hint)
                }
            })
            if (canCancel) PillButton("Annuler", primary = false, onClick = onCancel)
        }
        TextAction("Enregistrer ces réglages", onClick = {
            if (incomplete()) error = "$asked avant d'enregistrer."
            else if (half) error = halfText
            else naming = presetName.ifEmpty { presetNameOf(subject) }
        }, modifier = Modifier.padding(top = 6.dp))
        if (error.isNotEmpty()) Text(error, style = s.bodyText(s.accentInk), modifier = Modifier.padding(top = 10.dp))
        if (existing != null) Text("Les images des parties précédentes restent dans ta base.", style = muted, modifier = Modifier.padding(top = 10.dp))
    }
    naming?.let { name ->
        AlertDialog(
            onDismissRequest = { naming = null },
            containerColor = s.card,
            title = { Text("Enregistrer la partie", style = s.displayText(20.sp)) },
            text = { TokenTextField(name, { naming = it }, label = "Nom (le même nom remplace l'ancienne)", singleLine = true) },
            confirmButton = {
                TextAction("Enregistrer", onClick = {
                    val n = name.trim()
                    if (n.isNotEmpty()) {
                        naming = null
                        presetName = n
                        rogueSaveScope.launch {
                            LadderStore.savePreset(context, n, full(), theme, hint)
                            withContext(Dispatchers.Main) { presetsSeen++ }
                        }
                    }
                })
            },
            dismissButton = { TextAction("Annuler", onClick = { naming = null }, color = s.inkMuted) },
        )
    }
    removing?.let { p ->
        AlertDialog(
            onDismissRequest = { removing = null },
            containerColor = s.card,
            title = { Text("Supprimer « ${p.Name} » ?", style = s.displayText(20.sp)) },
            text = { Text("Seuls ces réglages s'en vont : les images des parties jouées restent dans ta base.", style = s.bodyText(s.inkSoft)) },
            confirmButton = {
                TextAction("Supprimer", onClick = {
                    removing = null
                    if (presetName == p.Name) presetName = ""
                    rogueSaveScope.launch {
                        LadderStore.deletePreset(context, p.Id)
                        withContext(Dispatchers.Main) { presetsSeen++ }
                    }
                })
            },
            dismissButton = { TextAction("Annuler", onClick = { removing = null }, color = s.inkMuted) },
        )
    }
}

/** One person's fields (as on the PC, PersonBlock): one chip per kind of trait, the choices of the open kind under them (a
 *  second tap turns one off), and the player's own words. [person] = the whole as text, "" when everything is off. */
@OptIn(androidx.compose.foundation.layout.ExperimentalLayoutApi::class)
@Composable
private fun PersonFields(person: String, onChange: (String) -> Unit) {
    val s = LocalSectionStyle.current
    var open by remember { mutableStateOf(-1) }
    // The words are kept as typed (a comma or a space at the end would go in the round trip through the text).
    var traits by remember { mutableStateOf(LadderCriteria.personParts(person).first) }
    var own by remember { mutableStateOf(LadderCriteria.personParts(person).second) }
    var character by remember { mutableStateOf(LadderCriteria.characterOf(person)) }
    LaunchedEffect(person) {
        if (person != LadderCriteria.personOf(traits, own, character)) { // filled from a saved game
            val parts = LadderCriteria.personParts(person)
            traits = parts.first; own = parts.second; character = LadderCriteria.characterOf(person); open = -1
        }
    }
    Text("Personnage ou personne connue", style = small(s, s.inkMuted))
    TokenTextField(
        character, { character = it; onChange(LadderCriteria.personOf(traits, own, character)) }, placeholder = "Tracer d'Overwatch",
        singleLine = true, modifier = Modifier.padding(top = 4.dp, bottom = 8.dp),
    )
    FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        LadderCriteria.PERSON_KINDS.forEachIndexed { i, (name, _) ->
            PillChip(traits[i].ifEmpty { name } + (if (open == i) " ▴" else " ▾"), selected = traits[i].isNotEmpty(), onClick = { open = if (open == i) -1 else i })
        }
    }
    if (open >= 0) FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.padding(start = 12.dp)) {
        for (choice in LadderCriteria.PERSON_KINDS[open].second) {
            PillChip(choice, selected = traits[open] == choice, onClick = {
                traits = traits.toMutableList().also { it[open] = if (it[open] == choice) "" else choice }
                open = -1
                onChange(LadderCriteria.personOf(traits, own, character))
            })
        }
    }
    TokenTextField(
        own, { own = it; onChange(LadderCriteria.personOf(traits, own, character)) }, placeholder = "grain de beauté sur la joue, chapeau pointu noir",
        singleLine = true, modifier = Modifier.padding(top = 4.dp, bottom = 8.dp),
    )
}

/** A name for new settings: the subject's first words (as the PC's PresetName). */
internal fun presetNameOf(subject: String): String {
    val name = subject.trim().split(Regex("\\s+")).filter { it.isNotEmpty() }.take(5).joinToString(" ").trimEnd(',', '.', ';', ':')
    return name.replaceFirstChar { it.uppercase() }
}

// ------------------------------------------------------------------ preparation (before a fight can start)

/** Shown instead of a fight until [RoguePlan.fightReady]: what is made already, what the PC is making now. */
@Composable
internal fun RoguePreparation(data: RogueData, run: RogueRun, onSetup: () -> Unit) {
    val s = LocalSectionStyle.current
    val work by LadderJobs.status.collectAsState()
    val muted = small(s, s.inkMuted)
    val f = run.floor
    val e0 = data.shot(LadderPrompts.enemyStage(f, 0))
    val e1 = data.shot(LadderPrompts.enemyStage(f, 1))
    val boss = data.shot(f)
    val rows = listOf(
        (data.stages.size >= LadderMath.STAGES) to "Les ${LadderMath.STAGES} étages de la run",
        (data.toolCount >= RogueMath.ALLY_TIER_SIZE) to "Les ${RogueMath.ALLY_TIER_SIZE} premiers alliés",
        (e0 != null) to "Le premier ennemi de l'étage $f",
        (e1 != null) to "Le second ennemi de l'étage $f",
        (boss != null) to "L'image du boss de l'étage $f",
        (listOfNotNull(e0, e1, boss).count { it.Zones.isNotEmpty() } == 3) to "Leurs points faibles",
    )
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        Text(if (run.isBoss && run.phase == RogueRun.FIGHT) "Le boss approche…" else if (f == 1 && run.room == 0 && run.phase == RogueRun.FIGHT) "Préparation de la run…" else "Le combat approche…", style = s.displayText(22.sp))
        Text(
            "Le combat commence quand son image et ses points faibles sont prêts. D'ici là, rien ne bouge : " +
                "les ennemis attendent. Les images se préparent sur le PC.",
            style = muted, modifier = Modifier.padding(top = 6.dp, bottom = 12.dp),
        )
        Text("Variante de la run : ${LadderPrompts.TWISTS[run.twist].first}", style = small(s, s.inkSoft), modifier = Modifier.padding(bottom = 10.dp))
        rows.forEach { (done, label) ->
            Row(Modifier.padding(vertical = 5.dp), verticalAlignment = Alignment.CenterVertically) {
                Text(if (done) "✓" else "…", style = s.bodyText(if (done) s.accentInk else s.inkMuted).copy(fontWeight = FontWeight.SemiBold),
                    modifier = Modifier.width(28.dp))
                Text(label, style = s.bodyText(if (done) s.ink else s.inkMuted))
            }
        }
        val workLine = work.error ?: work.text
        if (workLine.isNotEmpty()) Text(workLine, style = muted, modifier = Modifier.padding(top = 14.dp))
        val context = LocalContext.current
        Row(Modifier.padding(top = 22.dp), horizontalArrangement = Arrangement.spacedBy(s.base.grid)) {
            if (work.error != null) TextAction("Réessayer", onClick = { LadderJobs.retry(context) })
            TextAction("Nouvelle partie", onClick = onSetup)
        }
    }
}

// ------------------------------------------------------------------ the end of a run

@Composable
internal fun RogueEnd(data: RogueData, run: RogueRun, onNewRun: () -> Unit, onSetup: () -> Unit) {
    val s = LocalSectionStyle.current
    val won = run.phase == RogueRun.WON
    val reached = run.reached.getOrElse(run.runIndex) { 0 }
    val nextPalier = RogueMath.nextPalier(run.palier, won)
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = s.base.grid * 2)) {
        Text(if (won) "Victoire !" else "La run s'arrête", style = s.displayText(28.sp))
        Text(
            if (won) "Les ${RogueMath.FLOORS} étages sont franchis : le boss du dernier étage est tombé."
            else "Ta vie est tombée à zéro à l'étage ${run.floor}" + (if (run.isBoss) ", face au boss." else ", salle ${run.room + 1}."),
            style = s.bodyText(s.inkSoft), modifier = Modifier.padding(top = 8.dp, bottom = 16.dp),
        )
        Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(s.card).padding(16.dp)) {
            val line = small(s, s.ink, 14.sp)
            Text("Variante : ${LadderPrompts.TWISTS[run.twist].first} · palier ${run.palier}", style = line)
            Text("Or gagné pendant la run : ${RogueTexts.amount(run.earned)}", style = line, modifier = Modifier.padding(top = 4.dp))
            Text("Bonus choisis : ${run.passives.size} · ennemis farmés : ${run.farmKills}", style = line, modifier = Modifier.padding(top = 4.dp))
            Text(
                if (reached > 0) "Images gagnées : les étages 1 à $reached restent dans ta base." else "Aucune image de boss atteinte cette fois.",
                style = line, modifier = Modifier.padding(top = 4.dp),
            )
        }
        Text(
            if (won && nextPalier > run.palier) "La prochaine run passe au palier $nextPalier : des ennemis plus coriaces, des bonus plus rares plus souvent."
            else "Rien d'autre n'est gardé : la prochaine run repart de l'étage 1, avec une nouvelle variante.",
            style = small(s, s.inkMuted), modifier = Modifier.padding(top = 14.dp, bottom = 18.dp),
        )
        Row(horizontalArrangement = Arrangement.spacedBy(s.base.grid), verticalAlignment = Alignment.CenterVertically) {
            PillButton("Nouvelle run", onClick = onNewRun)
            PillButton("Changer de sujet", primary = false, onClick = onSetup)
        }
        if (data.game != null) Text("Sujet : ${LadderCriteria.line(data.game.Subject)}", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 14.dp))
    }
}
