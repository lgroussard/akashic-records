package com.akashicrecords.ladder

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.material3.AlertDialog
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText

// The choices of a run (mockup bonus.png, as a list on the phone): a passive after each room (« Relancer » from palier
// 2), a skill after each boss.

@Composable
internal fun RoguePick(run: RogueRun, onPick: (Int) -> Unit, onGiveUp: () -> Unit) {
    val s = LocalSectionStyle.current
    var version by remember { mutableIntStateOf(0) }
    if (version < 0) return // read: a reroll recomposes the cards
    var selected by remember(version) { mutableStateOf<Int?>(null) }
    val unlocked = choiceUnlocked()
    val counts = RogueTexts.tagCounts(run.passives)
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        Text("Salle ${run.room + 1} nettoyée — choisis un bonus", style = s.displayText(22.sp))
        val tags = (0 until RoguePassives.TAGS).filter { counts[it] > 0 }.joinToString(" · ") { "${RoguePassives.TAG_NAMES[it]} ${counts[it]}" }
        Text(
            "Vie ${RogueTexts.amount(run.life)} / ${RogueTexts.amount(run.maxLife)}" + if (tags.isNotEmpty()) " · tes bonus : $tags" else "",
            style = small(s, s.inkSoft), modifier = Modifier.padding(top = 4.dp, bottom = 12.dp),
        )
        for (id in run.offer) {
            if (RogueLegends.isLegend(id)) {
                LegendCard(id, selected == id, unlocked) { selected = id }
                continue
            }
            val p = RoguePassives.ALL[id]
            val owned = run.passives.count { it == id }
            Column(
                Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(14.dp)).background(s.card)
                    .border(if (selected == id) 3.dp else 1.dp, if (selected == id) s.accent else RogueColors.rarity[p.rarity].copy(alpha = 0.5f), RoundedCornerShape(14.dp))
                    .alpha(if (unlocked) 1f else 0.55f)
                    .clickable(enabled = unlocked) { selected = id }.padding(14.dp),
            ) {
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                    RogueChip("${RoguePassives.TAG_NAMES[p.tag]} ${counts[p.tag] + 1}", RogueColors.tags[p.tag])
                    RogueChip(RoguePassives.RARITY_NAMES[p.rarity], RogueColors.rarity[p.rarity])
                }
                Text(p.name, style = s.displayText(19.sp).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 8.dp))
                Text(p.text, style = s.bodyText(s.inkSoft), modifier = Modifier.padding(top = 4.dp))
                if (owned > 0) Text("Déjà pris ×$owned : ils s'additionnent.", style = small(s, s.inkMuted, 12.sp), modifier = Modifier.padding(top = 6.dp))
                else if (!RoguePassives.repeatable(p)) Text("Une seule fois par run.", style = small(s, s.inkMuted, 12.sp), modifier = Modifier.padding(top = 6.dp))
            }
        }
        PillButton("Choisir", onClick = { selected?.let(onPick) }, modifier = Modifier.fillMaxWidth().padding(top = 4.dp), enabled = selected != null)
        if (run.rerolls > 0) TextAction("Relancer le choix (${run.rerolls})", onClick = { if (run.reroll()) version++ })
        Text("Tes bonus durent jusqu'à la fin de la run.", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 8.dp))
        Text("Tes bonus", style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 16.dp))
        PassivesTab(run)
        GiveUpAction(onGiveUp)
    }
}

@Composable
internal fun RogueReward(run: RogueRun, onPick: (Int) -> Unit, onGiveUp: () -> Unit) {
    val s = LocalSectionStyle.current
    var selected by remember { mutableStateOf<Int?>(null) }
    val unlocked = choiceUnlocked()
    Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        Text("Boss vaincu — choisis une compétence", style = s.displayText(22.sp))
        Text(
            "+${RogueTexts.percent(RogueMath.BOSS_HEAL)} de vie rendus : vie ${RogueTexts.amount(run.life)} / ${RogueTexts.amount(run.maxLife)}. " +
                "Ensuite, tu peux farmer cet étage sans danger avant de monter.",
            style = small(s, s.inkSoft), modifier = Modifier.padding(top = 4.dp, bottom = 12.dp),
        )
        for (sk in run.offer) {
            if (RogueLegends.isLegend(sk)) {
                LegendCard(sk, selected == sk, unlocked) { selected = sk }
                continue
            }
            val level = run.skills[sk]
            Column(
                Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(14.dp)).background(s.card)
                    .border(if (selected == sk) 3.dp else 0.dp, if (selected == sk) s.accent else s.card, RoundedCornerShape(14.dp))
                    .alpha(if (unlocked) 1f else 0.55f)
                    .clickable(enabled = unlocked) { selected = sk }.padding(14.dp),
            ) {
                RogueChip(if (level == 0) "Nouvelle" else "Niveau $level → ${level + 1}", if (level == 0) s.accentInk else RogueColors.greenText)
                Text(RogueTexts.SKILL_NAMES[sk], style = s.displayText(19.sp).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 8.dp))
                Text(RogueTexts.skillEffect(sk) + " · " + RogueTexts.skillCooldownText(sk, level + 1), style = s.bodyText(s.inkSoft), modifier = Modifier.padding(top = 4.dp))
                if (level == 0) Text("Prend un emplacement (${run.skillsHeld}/${RogueMath.MAX_SKILLS}).", style = small(s, s.inkMuted, 12.sp), modifier = Modifier.padding(top = 6.dp))
            }
        }
        PillButton("Choisir", onClick = { selected?.let(onPick) }, modifier = Modifier.fillMaxWidth().padding(top = 4.dp), enabled = selected != null)
        Text("Tu gardes ${RogueMath.MAX_SKILLS} compétences au plus : une fois pleines, seuls des niveaux sont proposés.", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 8.dp))
        GiveUpAction(onGiveUp)
    }
}

/** A legendary's card (any choice may hold one): kept for the rest of the run, in gold (as on the PC). */
@Composable
private fun LegendCard(offer: Int, isSelected: Boolean, unlocked: Boolean, onSelect: () -> Unit) {
    val s = LocalSectionStyle.current
    val (name, text) = RogueLegends.ALL[offer - RogueLegends.OFFER_BASE]
    val gold = RogueColors.rarity[RoguePassives.LEGENDARY]
    Column(
        Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(14.dp)).background(s.card)
            .border(if (isSelected) 3.dp else 2.dp, if (isSelected) s.accent else gold, RoundedCornerShape(14.dp))
            .alpha(if (unlocked) 1f else 0.55f)
            .clickable(enabled = unlocked) { onSelect() }.padding(14.dp),
    ) {
        RogueChip("★ Légendaire · très rare, pour toute la run", gold)
        Text("★ $name", style = s.displayText(19.sp).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 8.dp))
        Text(text, style = s.bodyText(s.inkSoft), modifier = Modifier.padding(top = 4.dp))
    }
}

/** Choices appear right under a tap still going: the cards wait CHOICE_LOCK_MS, then a tap only selects one and
 *  « Choisir » takes it (as on the PC, ChooseThenConfirm). */
private const val CHOICE_LOCK_MS = 1200L

@Composable
private fun choiceUnlocked(): Boolean {
    var unlocked by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { kotlinx.coroutines.delay(CHOICE_LOCK_MS); unlocked = true }
    return unlocked
}

/** « Abandonner la run », at the foot of a choice (as in the fight's menu), after a confirmation. */
@Composable
internal fun GiveUpAction(onGiveUp: () -> Unit) {
    val s = LocalSectionStyle.current
    var asking by remember { mutableStateOf(false) }
    TextAction("Abandonner la run", onClick = { asking = true }, color = s.inkMuted, modifier = Modifier.padding(top = 12.dp, bottom = 8.dp))
    if (asking) AlertDialog(
        onDismissRequest = { asking = false },
        containerColor = s.card,
        title = { Text("Abandonner la run ?", style = s.displayText(20.sp)) },
        text = { Text("Elle s'arrête ici : seules les images atteintes restent dans la galerie.", style = s.bodyText(s.inkSoft)) },
        confirmButton = { TextAction("Abandonner", onClick = { asking = false; onGiveUp() }) },
        dismissButton = { TextAction("Continuer", onClick = { asking = false }, color = s.inkMuted) },
    )
}
