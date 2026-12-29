package com.akashicrecords.ladder

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.temporal.ChronoUnit

/** « demain à 18 h 40 »: an hour of the clock (Unix time, seconds), said from now. */
internal fun whenText(time: Long, about: Boolean): String {
    val at = Instant.ofEpochSecond(time).atZone(ZoneId.systemDefault())
    return AuctionTexts.at(ChronoUnit.DAYS.between(LocalDate.now(), at.toLocalDate()).toInt(), at.dayOfWeek.value % 7, at.hour, at.minute, about)
}

/** « Planning » (the PC's BuildPlan): the special sales to come, their day and their hours. [onGo]: null when the one open cannot be gone to now. */
@Composable
internal fun PlanPage(plan: List<HomeBase.SaleSlot>, enabled: Boolean, onGo: (() -> Unit)?) {
    val s = LocalSectionStyle.current
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        item {
            Text("Planning des ventes spéciales", style = s.displayText(20.sp))
            Text(if (plan.isEmpty()) AuctionTexts.NO_PLAN else AuctionTexts.PLAN, style = small(s, s.inkSoft, 14.sp), modifier = Modifier.padding(top = 4.dp, bottom = 12.dp))
        }
        items(plan) { slot ->
            val from = Instant.ofEpochSecond(slot.opens).atZone(ZoneId.systemDefault())
            val to = Instant.ofEpochSecond(slot.closes).atZone(ZoneId.systemDefault())
            val open = slot.opens <= System.currentTimeMillis() / 1000
            val lots = if (slot.lots == 1) "1 œuvre" else "${slot.lots} œuvres"
            Column(Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(14.dp)).background(s.card).padding(14.dp)) {
                Text(
                    if (open) "Ouverte maintenant, jusqu'à " + whenText(slot.closes, false).removePrefix("aujourd'hui à ") else planDay(from.toLocalDate()),
                    style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold),
                )
                Text((if (open) "" else AuctionTexts.slot(from.hour, from.minute, to.hour, to.minute, to.toLocalDate() > from.toLocalDate()) + " · ") + lots, style = small(s, s.inkSoft, 14.sp))
                if (open && onGo != null) PillButton("Aller à la vente spéciale", enabled = enabled, onClick = onGo, modifier = Modifier.padding(top = 10.dp))
            }
        }
    }
}

// « Demain, mardi 30 décembre ».
private fun planDay(at: LocalDate): String {
    val day = at.format(java.time.format.DateTimeFormatter.ofPattern("EEEE d MMMM", java.util.Locale.FRENCH))
    return when (ChronoUnit.DAYS.between(LocalDate.now(), at)) {
        0L -> "Aujourd'hui, $day"
        1L -> "Demain, $day"
        else -> day.replaceFirstChar { it.uppercase() }
    }
}

private const val HELD_FIRST = 6 // the best ones of each, until all are asked for

/** « Chez les collectionneurs » (the PC's LadderView.Collectors.cs): the pictures they took home from the sales, each bought
 *  back for a ransom, or stolen from its house. */
@Composable
internal fun CollectorsPage(held: List<AuctionSale.HeldPicture>, coins: Int, enabled: Boolean, onRansom: (String) -> Unit, onRaid: (Int) -> Unit) {
    val s = LocalSectionStyle.current
    var all by remember { mutableStateOf(false) }
    var asked by remember { mutableStateOf<AuctionSale.HeldPicture?>(null) }
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        item {
            Text("Chez les collectionneurs", style = s.displayText(20.sp))
            Text(
                if (held.isEmpty()) "Plus aucune de tes images n'est chez eux."
                else "Ces images leur sont revenues aux enchères. Paie la rançon pour en récupérer une à coup sûr, ou achète des outils et va te servir : si un garde te voit, tu repars sans rien.",
                style = small(s, s.inkSoft, 14.sp), modifier = Modifier.padding(top = 4.dp, bottom = 12.dp),
            )
        }
        items((0 until AuctionSale.RIVALS).filter { who -> held.any { it.who == who } }) { who ->
            val theirs = held.filter { it.who == who }.sortedWith(compareByDescending<AuctionSale.HeldPicture> { HomeBase.rankIndex(it.rank) }.thenBy { it.path })
            val level = Raid.level(Raid.loot(held, who))
            Column(Modifier.fillMaxWidth().padding(bottom = 12.dp).clip(RoundedCornerShape(14.dp)).background(s.card).padding(14.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    Face(who, Modifier.size(44.dp))
                    Column(Modifier.weight(1f)) {
                        Text(AuctionTexts.NAMES[who], style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
                        Text("Maison de niveau $level" + if (theirs.size > Raid.MOST) ", les ${Raid.MOST} plus belles y sont exposées" else "", style = small(s, s.inkMuted))
                    }
                }
                for (one in if (all) theirs else theirs.take(HELD_FIRST)) {
                    val price = AuctionRansom.price(one.rank)
                    Row(Modifier.fillMaxWidth().padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        RankChip(HomeBase.rankIndex(one.rank))
                        Text("« ${one.title} »", style = s.bodyText(s.ink), modifier = Modifier.weight(1f))
                        PillButton("Rançon : $price", primary = false, enabled = enabled && coins >= price, onClick = { asked = one })
                    }
                }
                if (!all && theirs.size > HELD_FIRST) TextAction(if (theirs.size == HELD_FIRST + 1) "Voir la dernière" else "Voir les ${theirs.size - HELD_FIRST} autres", onClick = { all = true })
                val tools = Raid.price(level)
                PillButton("Aller les voler : $tools pièces d'outils", enabled = enabled && coins >= tools, onClick = { onRaid(who) }, modifier = Modifier.padding(top = 12.dp))
            }
        }
    }
    asked?.let { one ->
        AlertDialog(
            onDismissRequest = { asked = null },
            containerColor = s.card,
            title = { Text("Payer la rançon ?", style = s.displayText(20.sp)) },
            text = { Text("L'image rejoint ta collection, contre ${AuctionRansom.price(one.rank)} pièces.", style = s.bodyText(s.inkSoft)) },
            confirmButton = { TextAction("Payer", onClick = { asked = null; onRansom(one.path) }) },
            dismissButton = { TextAction("Annuler", onClick = { asked = null }, color = s.inkMuted) },
        )
    }
}
