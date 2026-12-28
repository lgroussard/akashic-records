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

/** « Chez les collectionneurs » (the PC's LadderView.Collectors.cs): the pictures of the special sales they took home, each bought
 *  back for a ransom, or stolen from its house. */
@Composable
internal fun CollectorsPage(held: List<AuctionSale.HeldPicture>, coins: Int, enabled: Boolean, onRansom: (String) -> Unit, onRaid: (Int) -> Unit) {
    val s = LocalSectionStyle.current
    var asked by remember { mutableStateOf<AuctionSale.HeldPicture?>(null) }
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        item {
            Text("Chez les collectionneurs", style = s.displayText(20.sp))
            Text(
                if (held.isEmpty()) "Plus aucune de tes images n'est chez eux."
                else "Ces images leur sont revenues dans des ventes spéciales. Paie la rançon pour en récupérer une à coup sûr, ou achète des outils et va te servir : si un garde te voit, tu repars sans rien.",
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
                for (one in theirs) {
                    val price = AuctionRansom.price(one.rank)
                    Row(Modifier.fillMaxWidth().padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        RankChip(HomeBase.rankIndex(one.rank))
                        Text("« ${one.title} »", style = s.bodyText(s.ink), modifier = Modifier.weight(1f))
                        PillButton("Rançon : $price", primary = false, enabled = enabled && coins >= price, onClick = { asked = one })
                    }
                }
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
