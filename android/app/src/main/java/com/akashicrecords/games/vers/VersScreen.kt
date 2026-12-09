package com.akashicrecords.games.vers

import android.content.Context
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.style.PoetryStyles
import com.akashicrecords.style.cardShape
import com.akashicrecords.style.isNewLook
import com.akashicrecords.style.pillShape
import com.akashicrecords.style.rememberSectionStyle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * The colours and fonts of the game: Nouveau = the poetry section's tokens (« Encre de nuit » / « Vélin »),
 * Classique = the app's Palette. Every text sits on [page] or [card] in [ink] / [muted] (≥ 4.5:1 in both looks):
 * right and wrong are said with ✓ / ✗ and a border, never with coloured text alone.
 */
private data class VersLook(
    val page: Color, val card: Color, val ink: Color, val muted: Color,
    val accent: Color, val onAccent: Color, val mark: Color,
    val serif: FontFamily, val body: FontFamily, val italic: Boolean,
    val buttonShape: Shape, val cardShape: Shape,
)

@Composable
private fun rememberVersLook(): VersLook =
    if (isNewLook()) {
        val s = rememberSectionStyle(PoetryStyles)
        VersLook(
            page = s.page, card = s.card, ink = s.ink, muted = s.inkMuted,
            accent = s.accent, onAccent = s.onAccent, mark = s.accentInk,
            serif = s.display, body = s.base.body, italic = true,
            buttonShape = s.pillShape, cardShape = s.cardShape,
        )
    } else VersLook(
        page = Palette.AppBg, card = Palette.Surface2, ink = Palette.Text, muted = Palette.TextMuted,
        // White on the blue accent is under 4.5:1: the dark page colour reads on it instead.
        accent = Palette.Accent, onAccent = Palette.AppBg, mark = Palette.Accent,
        serif = FontFamily.Serif, body = FontFamily.Default, italic = false,
        buttonShape = RoundedCornerShape(12.dp), cardShape = RoundedCornerShape(12.dp),
    )

/** The game's own memory on this phone: the last mode. The poems' state is in the synced LearnCard table (Game « vers »). */
private object VersPrefs {
    private fun prefs(context: Context) = context.applicationContext.getSharedPreferences("akashic_vers", Context.MODE_PRIVATE)
    fun freeMode(context: Context) = prefs(context).getBoolean("FreeMode", false)
    fun saveFreeMode(context: Context, free: Boolean) = prefs(context).edit().putBoolean("FreeMode", free).apply()
}

private enum class Phase { Start, Asking, Revealed, End }

/** Plus → Jeux → « Vers manquant »: reread your poems and find the hidden line. Phone only, never in a profile slot. */
@Composable
fun VersSection(db: AkashicDatabase, onExit: () -> Unit) {
    val context = LocalContext.current
    val look = rememberVersLook()
    if (isNewLook()) com.akashicrecords.TintBottomBar(PoetryStyles)
    val game = remember { VersRound() }
    val scope = rememberCoroutineScope()
    // Each poem's LearnCard (ItemKey = its CreatedAt): how much it wants to come back (LearnScheduler.urgency).
    var cards by remember { mutableStateOf<Map<String, com.akashicrecords.data.LearnCard>>(emptyMap()) }
    var poems by remember { mutableStateOf<List<VersPoem>?>(null) }
    LaunchedEffect(Unit) {
        poems = if (com.akashicrecords.slot.ProfileSlot.active) emptyList()
        else withContext(Dispatchers.IO) {
            com.akashicrecords.games.learn.LearnData.migrateVers(context, db)
            cards = com.akashicrecords.games.learn.LearnData.cards(db, com.akashicrecords.games.learn.LearnGame.VERS)
            com.akashicrecords.games.learn.LearnData.poems(db)
        }
    }
    var phase by remember { mutableStateOf(Phase.Start) }
    var free by remember { mutableStateOf(VersPrefs.freeMode(context)) }
    var questions by remember { mutableStateOf(emptyList<VersQuestion>()) }
    var index by remember { mutableIntStateOf(0) }
    var picked by remember { mutableStateOf<String?>(null) }
    var score by remember { mutableIntStateOf(0) }

    fun start() {
        val all = poems ?: return
        val today = com.akashicrecords.games.learn.LearnData.today()
        val weights = all.associate { it.id to com.akashicrecords.games.learn.LearnScheduler.urgency(cards[it.key], today) }
        questions = game.round(all, weights)
        index = 0; score = 0; picked = null
        phase = if (questions.isEmpty()) Phase.Start else Phase.Asking
    }
    fun answer(right: Boolean) {
        val q = questions[index]
        val key = poems?.firstOrNull { it.id == q.poemId }?.key?.takeIf { it.isNotBlank() }
        if (key != null) scope.launch {
            val card = com.akashicrecords.games.learn.LearnData.answer(db, com.akashicrecords.games.learn.LearnGame.VERS, key, right)
            cards = cards + (key to card)
        }
        if (right) score++
    }
    fun next() {
        picked = null
        if (index + 1 < questions.size) { index++; phase = Phase.Asking } else phase = Phase.End
    }

    BackHandler { if (phase == Phase.Start) onExit() else phase = Phase.Start }

    Column(Modifier.fillMaxSize().background(look.page)) {
        // Top bar, in the layout: back, the game's name, where the round stands.
        Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            BarText(if (phase == Phase.Start) "‹ Jeux" else "‹ Arrêter", look) { if (phase == Phase.Start) onExit() else phase = Phase.Start }
            Spacer(Modifier.weight(1f))
            if (phase == Phase.Asking || phase == Phase.Revealed) {
                Text("${index + 1} / ${questions.size}", style = TextStyle(fontFamily = look.body, fontSize = 14.sp, color = look.muted), modifier = Modifier.padding(end = 12.dp))
            }
        }
        val list = poems
        Column(
            Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 24.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text("Vers manquant", style = TextStyle(fontFamily = look.serif, fontSize = 32.sp, fontStyle = if (look.italic) FontStyle.Italic else FontStyle.Normal, fontWeight = FontWeight.SemiBold, color = look.ink))
            when {
                list == null -> {}
                !VersRound.canPlay(list) -> {
                    Text("Écris quelques poèmes pour jouer", style = TextStyle(fontFamily = look.serif, fontSize = 22.sp, color = look.ink))
                    Text(
                        "Il faut au moins ${VersRound.MIN_POEMS} poèmes d'au moins ${VersRound.MIN_LINES} vers chacun (les vers très courts ne comptent pas).",
                        style = bodyStyle(look, look.muted),
                    )
                }
                phase == Phase.Start -> StartPane(look, free, onFree = { free = it; VersPrefs.saveFreeMode(context, it) }, onStart = ::start)
                phase == Phase.End -> {
                    Text("${score} / ${questions.size}", style = TextStyle(fontFamily = look.serif, fontSize = 56.sp, color = look.ink), modifier = Modifier.padding(top = 24.dp))
                    Text(
                        when {
                            score == questions.size -> "Tout juste. Tes poèmes sont bien là."
                            score * 2 >= questions.size -> "Joli. Ceux qui ont manqué reviendront plus souvent."
                            else -> "Ceux qui ont manqué reviendront plus souvent : c'est comme ça qu'on les retient."
                        },
                        style = bodyStyle(look, look.muted),
                    )
                    WideButton("Rejouer", look, primary = true, onClick = ::start)
                    WideButton("Retour aux jeux", look, primary = false, onClick = onExit)
                }
                else -> {
                    val q = questions[index]
                    val revealed = phase == Phase.Revealed
                    PoemCard(q, revealed, look)
                    if (!free) {
                        if (revealed) {
                            val right = picked == q.answer
                            Text(if (right) "✓ Juste !" else "✗ Ce n'était pas celui-là.", style = bodyStyle(look, look.ink).copy(fontWeight = FontWeight.SemiBold))
                        } else Text("Quel vers manque ?", style = bodyStyle(look, look.muted))
                        q.choices.forEach { c ->
                            ChoiceButton(c, look, state = when {
                                !revealed -> ChoiceState.Open
                                c == q.answer -> ChoiceState.Right
                                c == picked -> ChoiceState.Wrong
                                else -> ChoiceState.Other
                            }) {
                                if (!revealed) { picked = c; answer(c == q.answer); phase = Phase.Revealed }
                            }
                        }
                        if (revealed) WideButton(if (index + 1 < questions.size) "Suivant" else "Voir le score", look, primary = true, onClick = ::next)
                    } else if (!revealed) {
                        Text("Retrouve-le de tête, puis regarde.", style = bodyStyle(look, look.muted))
                        WideButton("Voir", look, primary = true) { phase = Phase.Revealed }
                    } else {
                        Text("Tu l'avais ?", style = bodyStyle(look, look.muted))
                        WideButton("Je l'avais", look, primary = true) { answer(true); next() }
                        WideButton("Pas encore", look, primary = false) { answer(false); next() }
                    }
                }
            }
            Spacer(Modifier.height(16.dp))
        }
    }
}

@Composable
private fun StartPane(look: VersLook, free: Boolean, onFree: (Boolean) -> Unit, onStart: () -> Unit) {
    Text(
        "Un de tes poèmes, un vers caché : retrouve-le. ${VersRound.ROUND_SIZE} poèmes par partie ; ceux qui t'échappent reviennent plus souvent.",
        style = bodyStyle(look, look.muted),
    )
    Text("Mode", style = bodyStyle(look, look.ink).copy(fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(top = 8.dp))
    ModeRow("Avec choix", "Trois vers proposés, un seul est le bon.", selected = !free, look) { onFree(false) }
    ModeRow("Sans choix", "Tu le retrouves de tête, puis tu dis si tu l'avais.", selected = free, look) { onFree(true) }
    Spacer(Modifier.height(4.dp))
    WideButton("Commencer", look, primary = true, onClick = onStart)
}

@Composable
private fun ModeRow(title: String, detail: String, selected: Boolean, look: VersLook, onClick: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(look.cardShape).background(look.card)
            .border(if (selected) 2.dp else 0.dp, if (selected) look.accent else Color.Transparent, look.cardShape)
            .clickable(role = Role.RadioButton, onClick = onClick).padding(horizontal = 16.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Text(if (selected) "●" else "○", style = TextStyle(fontSize = 18.sp, color = if (selected) look.mark else look.muted), modifier = Modifier.padding(end = 12.dp))
        Column {
            Text(title, style = bodyStyle(look, look.ink).copy(fontWeight = FontWeight.SemiBold))
            Text(detail, style = TextStyle(fontFamily = look.body, fontSize = 13.sp, color = look.muted))
        }
    }
}

/** The poem: its title, its lines (stanza gaps kept); the hidden line is a blank to fill, then shown highlighted. */
@Composable
private fun PoemCard(q: VersQuestion, revealed: Boolean, look: VersLook) {
    val verse = TextStyle(fontFamily = look.serif, fontSize = 20.sp, lineHeight = 30.sp, fontStyle = if (look.italic) FontStyle.Italic else FontStyle.Normal, color = look.ink)
    Column(Modifier.fillMaxWidth().clip(look.cardShape).background(look.card).padding(16.dp)) {
        Text(q.title.ifBlank { "Sans titre" }, style = verse.copy(fontSize = 24.sp, fontWeight = FontWeight.SemiBold), modifier = Modifier.padding(bottom = 10.dp))
        q.lines.forEachIndexed { i, line ->
            when {
                i != q.hidden -> Text(line.ifBlank { " " }, style = verse)
                !revealed -> Text("……………………", style = verse.copy(color = look.muted), modifier = Modifier.clearAndSetSemantics { contentDescription = "Vers caché" })
                else -> {
                    val mark = look.mark
                    Text(
                        line.trim(), style = verse.copy(fontWeight = FontWeight.SemiBold),
                        modifier = Modifier.fillMaxWidth().drawBehind { drawRect(mark, size = androidx.compose.ui.geometry.Size(3.dp.toPx(), size.height)) }.padding(start = 10.dp),
                    )
                }
            }
        }
    }
}


private enum class ChoiceState { Open, Right, Wrong, Other }

/** A choice: full width, at least 56 dp high, the line in the poem's serif. After the answer: ✓ / ✗ and a border. */
@Composable
private fun ChoiceButton(text: String, look: VersLook, state: ChoiceState, onClick: () -> Unit) {
    val border = when (state) {
        ChoiceState.Right -> look.accent
        ChoiceState.Wrong -> look.muted
        else -> Color.Transparent
    }
    val prefix = when (state) {
        ChoiceState.Right -> "✓  "
        ChoiceState.Wrong -> "✗  "
        else -> ""
    }
    Box(
        Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(look.cardShape).background(look.card)
            .border(if (border == Color.Transparent) 0.dp else 2.dp, border, look.cardShape)
            .clickable(enabled = state == ChoiceState.Open, role = Role.Button, onClick = onClick)
            .padding(horizontal = 16.dp, vertical = 12.dp),
        contentAlignment = Alignment.CenterStart,
    ) {
        Text(
            prefix + text,
            style = TextStyle(
                fontFamily = look.serif, fontSize = 18.sp, lineHeight = 24.sp, color = look.ink,
                fontStyle = if (look.italic) FontStyle.Italic else FontStyle.Normal,
                fontWeight = if (state == ChoiceState.Right) FontWeight.SemiBold else FontWeight.Normal,
            ),
        )
    }
}

/** A full-width button in the flow (« Commencer », « Suivant », « Voir »…), 52 dp high. */
@Composable
private fun WideButton(text: String, look: VersLook, primary: Boolean, onClick: () -> Unit) {
    Box(
        Modifier.fillMaxWidth().heightIn(min = 52.dp).clip(look.buttonShape)
            .background(if (primary) look.accent else look.card)
            .clickable(role = Role.Button, onClick = onClick).padding(horizontal = 16.dp, vertical = 12.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text, textAlign = TextAlign.Center,
            style = TextStyle(fontFamily = look.body, fontSize = 16.sp, fontWeight = FontWeight.SemiBold, color = if (primary) look.onAccent else look.ink),
        )
    }
}

/** A text action of the top bar, 48 dp high to touch. */
@Composable
private fun BarText(text: String, look: VersLook, onClick: () -> Unit) {
    Box(
        Modifier.heightIn(min = 48.dp).clip(look.buttonShape).clickable(role = Role.Button, onClick = onClick).padding(horizontal = 12.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, style = TextStyle(fontFamily = look.body, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = look.muted))
    }
}

private fun bodyStyle(look: VersLook, color: Color) = TextStyle(fontFamily = look.body, fontSize = 15.sp, lineHeight = 22.sp, color = color)
