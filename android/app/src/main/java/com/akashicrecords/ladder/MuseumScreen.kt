package com.akashicrecords.ladder

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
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

// The museum part of « Base » on the phone (the PC's LadderView.Museum.cs; rules in HomeBase.kt and docs/base/RULES.md).

internal typealias BaseChange = ((HomeBase, Int) -> Boolean) -> Unit

private val STAFF = listOf(
    "Gardien" to "−${HomeBase.GUARD_FORCE} % de risque à chaque attaque", "Guide" to "+30 % de visiteurs",
    "Enquêteur" to "retrouve une image volée toutes les ${HomeBase.HUNT_GAMES} parties finies", "Faussaire" to "une fois sur deux, les voleurs partent avec une copie",
)
private val RELICS = listOf(
    "Le cadre doré : une place de plus dans le hall", "Le cadenas ancien : deux places de plus au coffre", "La lanterne : +20 % de visiteurs",
    "Le lion de pierre : −10 % de risque à chaque attaque", "La plaque d'honneur : une étoile de plus",
)

internal fun placeText(place: Int) = when (place) {
    HomeBase.HALL -> "Hall"
    HomeBase.IN_SAFE -> "Au coffre"
    HomeBase.RESERVE -> "En réserve"
    else -> "Salle $place"
}

internal fun interestText(home: HomeBase, path: String): String? = home.freshness(path).let { if (it < 100) "intérêt $it %" else null }

internal fun newsText(e: HomeBase.Event): String = when (e.what) {
    HomeBase.HELD -> "Une attaque a échoué : rien n'a bougé."
    HomeBase.LOST -> "Des voleurs ont emporté une image de rang ${e.rank}."
    HomeBase.VISITED -> e.path.split('/').let { p ->
        if (p.size < 3) "" else "${if (p[0] == "1") "Une partie finie" else p[0] + " parties finies"} : ${p[1]} pièces de visiteurs, ${p[2]} de frais."
    }
    HomeBase.LEFT -> "Plus de quoi payer les salaires : toute l'équipe est partie."
    HomeBase.EXPIRED -> "Une commande est partie sans réponse."
    HomeBase.RELIC -> "Trésor des 15 étages : ${RELICS[(e.path.toIntOrNull() ?: 0).coerceIn(RELICS.indices)]}."
    HomeBase.CLIMBED -> "L'expédition aux étages a rapporté ${e.path} pièces."
    HomeBase.SALE_MISSED -> "Une vente spéciale est passée sans toi : ${if (e.path == "1") "une image y était" else e.path + " images y étaient"}, et les collectionneurs se sont servis."
    HomeBase.EMBODIED -> "${e.path} a quitté son cadre et vit maintenant chez toi."
    HomeBase.COPIED -> "Des voleurs ont emporté une copie : ton image de rang ${e.rank} est toujours là."
    else -> "Une image de rang ${e.rank} est revenue chez toi."
}

@Composable
private fun MuseumCard(content: @Composable ColumnScope.() -> Unit) {
    val s = LocalSectionStyle.current
    Column(Modifier.padding(bottom = 10.dp).fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(s.card).padding(14.dp), content = content)
}

@Composable
internal fun MuseumSummary(home: HomeBase, collection: List<CollectedPicture>) = MuseumCard {
    val s = LocalSectionStyle.current
    val visits = home.visits(collection)
    val left = visits - home.wagesTotal
    Text("Ton musée  " + (if (home.stars <= 5) "★".repeat(home.stars) + "☆".repeat(5 - home.stars) else "★ ${home.stars}"), style = s.displayText(18.sp))
    Text("À chaque partie finie : +$visits pièces de visiteurs, −${home.wagesTotal} de frais, soit ${if (left > 0) "+$left" else if (left < 0) "−${-left}" else "0"}.", style = small(s, s.ink, 14.sp), modifier = Modifier.padding(top = 4.dp))
    Text(
        "Réputation ${home.reputation}, prochaine étoile à ${home.nextStar}. Chaque étoile amène 5 % de visiteurs en plus et des commandes mieux payées.",
        style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp),
    )
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun MuseumOrder(home: HomeBase, collection: List<CollectedPicture>, enabled: Boolean, change: BaseChange) {
    val order = home.asked ?: return
    MuseumCard {
        val s = LocalSectionStyle.current
        Text("Commande", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
        Text(
            when (order.kind) {
                HomeBase.BUYS -> "Un collectionneur achète ${order.count} images de rang ${order.rank}, ${order.coins} pièces chacune (la boutique en donne ${AuctionResale.price(order.rank)}). Déjà vendues : ${home.delivered}."
                HomeBase.SEES -> "Un visiteur de marque veut voir ${order.count} images de rang ${order.rank}${if (order.rank == "S") "" else " ou mieux"} exposées. Récompense : ${order.coins} pièces."
                HomeBase.WANTS_RANK -> "Un critique veut une salle de cinq images du même rang. Récompense : ${order.coins} pièces."
                else -> "Un critique veut une salle avec une série complète, de D à S. Récompense : ${order.coins} pièces."
            },
            style = small(s, s.ink, 14.sp), modifier = Modifier.padding(top = 4.dp),
        )
        Text(
            (if (order.kind == HomeBase.BUYS) "Pour vendre, ouvre une image de ce rang. " else "") + "Elle attend encore ${home.orderLeft} ${if (home.orderLeft > 1) "parties finies" else "partie finie"}.",
            style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp, bottom = 8.dp),
        )
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            if (order.kind != HomeBase.BUYS) PillButton("Recevoir ${order.coins} pièces", enabled = enabled && home.orderReady(collection), onClick = { change { b, _ -> b.takeReward(collection) } })
            PillButton("Refuser", primary = false, enabled = enabled, onClick = { change { b, _ -> b.refuse() } })
        }
    }
}

/** What a room gathers, its appeal and its rent. */
internal fun roomText(home: HomeBase, room: Int, collection: List<CollectedPicture>): String {
    val there = home.pictures(room, collection)
    val set = if (there.isEmpty()) "Salle vide." else when (HomeBase.gathers(there)) {
        HomeBase.SERIES -> "Série complète : attrait × 2,5."
        HomeBase.SAME_RANK -> "Cinq images du même rang : attrait × 2."
        HomeBase.SAME_GAME -> "Images d'une même partie : attrait × 1,5."
        else -> "Rien ne va ensemble : attrait simple."
    }
    val level = home.levels[room - 1]
    return "$set Attrait ${home.roomAppeal(room, collection)}${if (level > 0) ", agrandie $level fois" else ""}, loyer ${HomeBase.RENT + HomeBase.LEVEL_RENT * level}."
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun RoomButtons(home: HomeBase, room: Int, collection: List<CollectedPicture>, coins: Int, enabled: Boolean, change: BaseChange, onTheme: () -> Unit) =
    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        PillButton("Remplir au mieux", primary = false, enabled = enabled, onClick = { change { b, _ -> b.fill(room, collection) } })
        val price = home.levelPrice(room)
        if (price > 0) PillButton("Agrandir (+10 % d'attrait) : $price", primary = false, enabled = enabled && coins >= price, onClick = { change { b, c -> b.enlarge(room, c) } })
        if (room > 0 && home.people.none { p -> p.looks.any { it.room == room } }) PillButton(if (home.themes[room - 1].isEmpty()) "Choisir un thème" else "Changer le thème", primary = false, enabled = enabled, onClick = onTheme)
    }

@Composable
internal fun MuseumStaff(home: HomeBase, coins: Int, enabled: Boolean, change: BaseChange) = MuseumCard {
    val s = LocalSectionStyle.current
    STAFF.forEachIndexed { who, (name, does) ->
        val here = who in home.staff
        val price = HomeBase.hirePrice(who)
        Row(Modifier.fillMaxWidth().padding(top = if (who == 0) 0.dp else 10.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            Text(
                "$name${if (here) " (dans l'équipe)" else ""} : $does. Salaire ${HomeBase.WAGES[who]}.",
                style = small(s, s.ink, 14.sp).copy(fontWeight = if (here) FontWeight.SemiBold else FontWeight.Normal), modifier = Modifier.weight(1f),
            )
            if (here) PillButton("Renvoyer", primary = false, enabled = enabled, onClick = { change { b, _ -> b.dismiss(who) } })
            else PillButton("Engager : $price", primary = false, enabled = enabled && coins >= price, onClick = { change { b, c -> b.hire(who, c) } })
        }
    }
}

@Composable
internal fun MuseumRelics(home: HomeBase) = MuseumCard {
    val s = LocalSectionStyle.current
    RELICS.forEachIndexed { i, relic ->
        Text(if (i < home.relics) "✓ $relic" else "À trouver : $relic", style = small(s, if (i < home.relics) s.ink else s.inkMuted, 14.sp), modifier = Modifier.padding(top = if (i == 0) 0.dp else 6.dp))
    }
}

/** Asked before a picture goes to the collector. */
@Composable
internal fun GiveDialog(coins: Int, onDismiss: () -> Unit, onGive: () -> Unit) {
    val s = LocalSectionStyle.current
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = s.card,
        title = { Text("Vendre au collectionneur ?", style = s.displayText(20.sp)) },
        text = { Text("Elle sort de ta collection, contre $coins pièces. Son fichier n'est pas effacé, mais tu ne pourras pas annuler la vente.", style = s.bodyText(s.inkSoft)) },
        confirmButton = { TextAction("Vendre", onClick = onGive) },
        dismissButton = { TextAction("Annuler", onClick = onDismiss, color = s.inkMuted) },
    )
}
