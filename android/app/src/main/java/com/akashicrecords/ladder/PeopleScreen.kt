package com.akashicrecords.ladder

import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.media.LocalImage
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.PillButton
import com.akashicrecords.style.TextAction
import com.akashicrecords.style.TokenTextField
import com.akashicrecords.style.bodyText
import com.akashicrecords.style.displayText

// The characters out of their frames (the PC's LadderView.People.cs; rules in HomeBase.kt and docs/base/RULES.md): who can come, who is
// there, what they say, and meeting them in a room.

internal fun roomName(home: HomeBase, room: Int) = home.themes[room - 1].let { if (it.isEmpty()) "Salle $room" else "Salle $room · $it" }

@Composable
private fun PeopleCard(content: @Composable ColumnScope.() -> Unit) {
    val s = LocalSectionStyle.current
    Column(Modifier.padding(bottom = 10.dp).fillMaxWidth().clip(RoundedCornerShape(14.dp)).background(s.card).padding(14.dp), content = content)
}

/** D C B A S, lit when there is one. */
@Composable
private fun Ranks(have: List<Boolean>) {
    val s = LocalSectionStyle.current
    Row(horizontalArrangement = Arrangement.spacedBy(4.dp), verticalAlignment = Alignment.CenterVertically) {
        have.forEachIndexed { r, there -> if (there) RankChip(r) else Text("${"DCBAS"[r]} manque", style = small(s, s.inkMuted, 12.sp), modifier = Modifier.padding(horizontal = 3.dp)) }
    }
}

/** A few fields to fill in, then done. */
@Composable
internal fun WordsDialog(title: String, note: String, labels: List<String>, start: List<String>, action: String, most: Int, refusal: (List<String>) -> String? = { null }, onDismiss: () -> Unit, onDone: (List<String>) -> Unit) {
    val s = LocalSectionStyle.current
    val texts = remember { mutableStateListOf(*start.toTypedArray()) }
    var wrong by remember { mutableStateOf<String?>(null) }
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = s.card,
        title = { Text(title, style = s.displayText(20.sp)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                if (note.isNotEmpty()) Text(note, style = small(s, s.inkSoft, 14.sp), modifier = Modifier.padding(bottom = 10.dp))
                texts.forEachIndexed { i, text -> TokenTextField(text, { texts[i] = it.take(most); wrong = null }, label = labels.getOrNull(i), minLines = 2, modifier = Modifier.padding(bottom = 10.dp)) }
                wrong?.let { Text(it, style = small(s, s.ink, 14.sp).copy(fontWeight = FontWeight.SemiBold)) }
            }
        },
        confirmButton = { TextAction(action, onClick = { wrong = refusal(texts.toList()); if (wrong == null) onDone(texts.toList()) }) },
        dismissButton = { TextAction("Annuler", onClick = onDismiss, color = s.inkMuted) },
    )
}

@Composable
internal fun ThemeDialog(home: HomeBase, room: Int, coins: Int, change: BaseChange, onDismiss: () -> Unit) = WordsDialog(
    "Le thème de la salle $room",
    "Un à ${MuseumPeople.THEME_WORDS} mots, par exemple « plage mer sable ». Une image va avec la salle quand son titre partage un de ces mots. Deux salles ne peuvent pas avoir le même mot." +
        if (home.themeCost(room) > 0) " En changer coûte ${HomeBase.THEME_PRICE} pièces." else " Le premier thème est gratuit, en changer coûtera ${HomeBase.THEME_PRICE} pièces.",
    emptyList(), listOf(home.themes[room - 1]), "Choisir", 60,
    refusal = {
        when (home.themeRefusal(room, it[0])) {
            "empty" -> "Écris au moins un mot de trois lettres."
            "taken" -> "Une autre salle a déjà un de ces mots."
            "lived" -> "Quelqu'un vit déjà dans cette salle : son thème ne change plus."
            else -> if (home.themeCost(room) > coins) "Il te faut ${HomeBase.THEME_PRICE} pièces." else null
        }
    },
    onDismiss = onDismiss,
) { words -> onDismiss(); change { b, c -> b.setTheme(room, words[0], c) } }

/** Someone who lives here: where they are, their rooms, their lines. [voice]: their lines are to be asked for. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun Someone(home: HomeBase, index: Int, shown: HomeBase.Shown, coins: Int, enabled: Boolean, change: BaseChange) = PeopleCard {
    val s = LocalSectionStyle.current
    val who = home.people[index]
    var lines by remember { mutableStateOf<HomeBase.Look?>(null) }
    var about by remember { mutableStateOf(false) }
    Text(who.name, style = s.displayText(18.sp))
    Text("Aperçu dans la salle au thème « ${home.themes[home.whereIs(index) - 1]} ».", style = small(s, s.ink, 14.sp), modifier = Modifier.padding(top = 2.dp))
    if (who.looks.any { !it.voiced }) Text("Le PC lui cherche sa voix : ses répliques vont changer.", style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp))
    for (look in who.looks) {
        Text(roomName(home, look.room), style = small(s, s.ink, 14.sp).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 10.dp))
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.SpaceBetween) {
            Ranks(shown.of(who.key, look.room).map { it.isNotEmpty() })
            TextAction("Répliques", onClick = { lines = look }, enabled = enabled)
        }
    }
    FlowRow(Modifier.padding(top = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        val price = HomeBase.lookPrice(who)
        for (room in home.fullRooms(who.key, shown).filter { r -> who.looks.none { it.room == r } })
            PillButton("Lui ouvrir la salle $room « ${home.themes[room - 1]} » : $price", primary = false, enabled = enabled && coins >= price, onClick = { change { b, c -> b.addLook(index, room, shown, c) } })
        PillButton("Changer sa description", primary = false, enabled = enabled, onClick = { about = true })
    }
    lines?.let { look ->
        WordsDialog("${who.name}, ${roomName(home, look.room).lowercase()}", "", "DCBAS".map { "Rang $it" }, look.lines.toList(), "Garder", MuseumPeople.LINE_LENGTH, onDismiss = { lines = null }) { said ->
            lines = null
            change { b, _ -> said.indices.map { b.setLine(index, look.room, it, said[it]) }.any { it } }
        }
    }
    if (about) WordsDialog("Qui est ${who.name} ?", "Toutes ses répliques seront réécrites, celles que tu as changées aussi.", emptyList(), listOf(who.about), "Réécrire", MuseumPeople.ABOUT_LENGTH, onDismiss = { about = false }) { said ->
        about = false
        change { b, _ -> b.rewrite(index, said[0]) }
    }
}

/** Someone still in their frames: what is there, what is missing. */
@Composable
internal fun Candidate(home: HomeBase, who: String, name: String, count: Int, shown: HomeBase.Shown, coins: Int, enabled: Boolean, change: BaseChange) = PeopleCard {
    val s = LocalSectionStyle.current
    var asking by remember { mutableStateOf(false) }
    Text(name, style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
    Text("$count ${if (count > 1) "images" else "image"} dans ta collection.", style = small(s, s.inkMuted))
    for (room in home.themes.indices.map { it + 1 }.filter { home.themes[it - 1].isNotEmpty() }.sortedByDescending { r -> shown.of(who, r).count { it.isNotEmpty() } }.take(6)) {
        Text(roomName(home, room), style = small(s, s.ink, 14.sp), modifier = Modifier.padding(top = 8.dp, bottom = 3.dp))
        Ranks(shown.of(who, room).map { it.isNotEmpty() })
    }
    val full = home.fullRooms(who, shown).size
    val why = if (full < HomeBase.LOOKS_NEEDED) "Séries complètes : $full/${HomeBase.LOOKS_NEEDED}." else if (home.people.size >= home.bedrooms) "Il manque une chambre : agrandis la maison." else if (coins < home.embodyPrice) "Tu n'as pas assez de pièces." else ""
    PillButton("Incarner : ${home.embodyPrice} pièces", modifier = Modifier.padding(top = 12.dp), enabled = enabled && why.isEmpty(), onClick = { asking = true })
    if (why.isNotEmpty()) Text(why, style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp))
    if (asking) WordsDialog(
        "Incarner $name ?", "$name sort de son cadre et s'installe dans ta maison, pour ${home.embodyPrice} pièces.",
        listOf("Qui est-ce ? Deux ou trois phrases aident l'IA à lui donner sa voix (facultatif)."), listOf(""), "Incarner", MuseumPeople.ABOUT_LENGTH, onDismiss = { asking = false },
    ) { said ->
        asking = false
        change { b, c -> b.embody(who, name, said[0], shown, c) }
    }
}

/** Someone is in the room. */
@Composable
internal fun Here(name: String, there: Boolean, onTalk: () -> Unit) = PeopleCard {
    val s = LocalSectionStyle.current
    Text(if (there) "$name est ici." else "$name est ici, mais aucune de ses images de cette salle ne te reste.", style = s.bodyText(s.ink).copy(fontWeight = FontWeight.SemiBold))
    if (there) PillButton("Aller lui parler", modifier = Modifier.padding(top = 10.dp), onClick = onTalk)
}

private class Heart(val id: Int, val at: Offset, val size: Int)

@Composable
private fun Flying(heart: Heart, onGone: () -> Unit) {
    val time = remember { Animatable(0f) }
    LaunchedEffect(Unit) { time.animateTo(1f, tween(900)); onGone() }
    Text("♥", color = Color(0xFFE64980), fontSize = heart.size.sp, modifier = Modifier.offset { IntOffset((heart.at.x - 14.dp.toPx()).toInt(), (heart.at.y - 40.dp.toPx() - 110.dp.toPx() * time.value).toInt()) }.alpha(1f - time.value))
}

/** Meeting someone: each touch is a heart; enough of them, and the next shape comes with its line, from D to S. Nothing to win or to lose.
 *  [onLarge]: all their shapes seen, one is opened large. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun Meeting(name: String, place: String, look: HomeBase.Look, forms: List<CollectedPicture?>, onLarge: (List<String>, String) -> Unit, onBack: () -> Unit) {
    val s = LocalSectionStyle.current
    val ranks = forms.indices.filter { forms[it] != null }
    var at by remember { mutableIntStateOf(0) }
    var hearts by remember { mutableIntStateOf(0) }
    var seenAll by remember { mutableStateOf(false) }
    val flying = remember { mutableStateListOf<Heart>() }
    var sent by remember { mutableIntStateOf(0) }
    if (ranks.isEmpty()) return
    val rank = ranks[at.coerceIn(ranks.indices)]
    Column(Modifier.fillMaxSize()) {
        Box(
            Modifier.fillMaxWidth().weight(1f).background(s.deep).clipToBounds().pointerInput(ranks) {
                detectTapGestures { where ->
                    if (flying.size < 40) flying.add(Heart(sent++, where, 26 + (sent * 7) % 18))
                    if (!seenAll && ++hearts >= HomeBase.hearts(ranks[at.coerceIn(ranks.indices)])) {
                        hearts = 0
                        if (at + 1 < ranks.size) at++ else seenAll = true
                    }
                }
            },
        ) {
            Crossfade(forms[rank]!!.shot.ImagePath, animationSpec = tween(350), label = "form") { LocalImage(it, Modifier.fillMaxSize(), crop = false) }
            for (heart in flying) key(heart.id) { Flying(heart) { flying.remove(heart) } }
        }
        Column(Modifier.fillMaxWidth().padding(horizontal = s.base.grid * 2, vertical = 12.dp)) {
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), itemVerticalAlignment = Alignment.CenterVertically) {
                Text(name, style = s.displayText(20.sp))
                Text(place, style = small(s, s.inkMuted))
            }
            Row(Modifier.padding(top = 6.dp), horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                ranks.forEachIndexed { i, r -> if (i <= at || seenAll) RankChip(r) else Text("?", style = small(s, s.inkMuted, 14.sp), modifier = Modifier.padding(horizontal = 6.dp)) }
            }
            Text("« ${look.lines[rank]} »", style = s.bodyText(s.ink).copy(fontSize = 17.sp), minLines = 3, modifier = Modifier.padding(vertical = 10.dp))
            val need = HomeBase.hearts(rank)
            Box(Modifier.fillMaxWidth().height(12.dp).clip(RoundedCornerShape(6.dp)).background(s.accentSoft)) {
                Box(Modifier.fillMaxWidth(if (seenAll) 1f else hearts / need.toFloat()).fillMaxHeight().background(Color(0xFFD6336C)))
            }
            Text(
                if (seenAll) "Tu as vu toutes ses formes de cette salle." + (if (ranks.size < 5) " Il en manque : retrouve une image de ces rangs." else "") else "♥ $hearts/$need · touche l'image pour lui envoyer des cœurs.",
                style = small(s, s.inkMuted), modifier = Modifier.padding(top = 4.dp, bottom = 8.dp),
            )
            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (seenAll) {
                    PillButton("‹ Forme d'avant", primary = false, enabled = at > 0, onClick = { at-- })
                    PillButton("Forme suivante ›", primary = false, enabled = at + 1 < ranks.size, onClick = { at++ })
                    PillButton("Voir en grand", primary = false, onClick = { onLarge(ranks.map { forms[it]!!.shot.ImagePath }, forms[rank]!!.shot.ImagePath) })
                }
                PillButton("Revenir au musée", primary = false, onClick = onBack)
            }
        }
    }
}
