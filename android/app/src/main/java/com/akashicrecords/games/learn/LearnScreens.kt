package com.akashicrecords.games.learn

import android.content.Context
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Launch
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.media.LocalImage
import com.akashicrecords.style.CollectionsStyles
import com.akashicrecords.style.RecipesStyles
import com.akashicrecords.style.isNewLook
import kotlinx.coroutines.launch

/** Opens a recipe of Quotidien → Recettes (« Dans tes recettes : »), as its widget does. */
internal fun openRecipe(context: Context, id: Int) {
    val intent = com.akashicrecords.widgets.W.open(context, "Journaux", "Recipes").apply { putExtra(Launch.EXTRA_ITEM, id) }
    context.startActivity(intent)
}

private sealed interface Step {
    object Loading : Step
    data class Ask(val q: LearnQuestion, val shown: Boolean = false, val picked: String? = null, val right: Boolean? = null) : Step
    /** Nothing more for today ([any]: something can still be practised). */
    data class Done(val any: Boolean) : Step
    /** « Mots »: a word of the dictionary to keep or pass. */
    data class Dictionary(val word: String, val definition: String) : Step
}

/**
 * The play loop every learning game shares: one question at a time, the answer recorded on its LearnCard, then
 * « Suivant ». Choice questions: tap a choice (✓ / ✗ shown, the answer revealed). Recall questions: « Voir », then
 * « Je savais » / « Pas encore ». [interlude]: a step to put in now and then (« Mots »: the dictionary cards), given
 * the steps taken so far and whether the day's work is over and the user chose to go on.
 */
@Composable
private fun QuestionFlow(
    db: AkashicDatabase, game: String, look: LearnLook,
    emptyText: String,
    interlude: (suspend (steps: Int, extra: Boolean) -> Step?)? = null,
    onKeepWord: ((String, String) -> Unit)? = null,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var step by remember { mutableStateOf<Step>(Step.Loading) }
    var recent by remember { mutableStateOf(listOf<String>()) }
    // asked / score: the answers only (Garder / Passer on a dictionary card is not an answer); steps: everything.
    var asked by remember { mutableIntStateOf(0) }
    var score by remember { mutableIntStateOf(0) }
    var steps by remember { mutableIntStateOf(0) }
    var extra by remember { mutableStateOf(false) }

    suspend fun load() {
        interlude?.invoke(steps, extra)?.let { step = it; return }
        val q = LearnData.nextQuestion(context, db, game, recent, extra)
        step = if (q != null) Step.Ask(q) else Step.Done(LearnData.hasContent(context, db, game))
    }
    fun next() { scope.launch { step = Step.Loading; load() } }
    fun record(q: LearnQuestion, right: Boolean) {
        asked++
        steps++
        if (right) score++
        recent = (recent + q.itemKey).takeLast(3)
        // On the app scope: leaving the game right after an answer must not cancel its write.
        com.akashicrecords.journaux.AppScope.launch { LearnData.answer(db, q.game, q.itemKey, right) }
    }
    LaunchedEffect(game) { load() }

    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
        if (asked > 0) Text("$score / $asked juste${if (score > 1) "s" else ""} aujourd'hui", style = look.bodyStyle(look.muted).copy(fontSize = 13.sp))
        when (val s = step) {
            Step.Loading -> {}
            is Step.Done -> {
                if (!s.any) Text(emptyText, style = look.bodyStyle(look.muted))
                else {
                    Text(if (asked > 0) "C'est tout pour aujourd'hui. Ce que tu as manqué reviendra bientôt." else "Rien à revoir aujourd'hui.",
                        style = look.bodyStyle())
                    LearnButton("Continuer quand même", look, primary = false) { extra = true; next() }
                }
            }
            is Step.Dictionary -> {
                Text("Mot du dictionnaire", style = look.bodyStyle(look.muted).copy(fontWeight = FontWeight.SemiBold))
                LearnCardText("${s.word.lowercase()}\n\n${s.definition}", look, large = true)
                Text("Le garder dans tes mots ? Vérifie les accents avant d'enregistrer.", style = look.bodyStyle(look.muted).copy(fontSize = 13.sp))
                LearnButton("Garder", look, primary = true) { onKeepWord?.invoke(s.word, s.definition); steps++; next() }
                LearnButton("Passer", look, primary = false) { LearnData.skipDictionary(context, s.word); steps++; next() }
            }
            is Step.Ask -> AskPane(s, look,
                onPick = { c -> if (s.right == null) { val right = c == s.q.answer; record(s.q, right); step = s.copy(picked = c, right = right) } },
                onShow = { step = s.copy(shown = true) },
                onRecall = { right -> record(s.q, right); step = s.copy(shown = true, right = right) },
                onNext = ::next,
                onLink = { id -> openRecipe(context, id) },
            )
        }
    }
}

@Composable
private fun AskPane(
    s: Step.Ask, look: LearnLook,
    onPick: (String) -> Unit, onShow: () -> Unit, onRecall: (Boolean) -> Unit, onNext: () -> Unit, onLink: (Int) -> Unit,
) {
    val q = s.q
    Text(q.prompt, style = look.bodyStyle().copy(fontSize = 18.sp, fontWeight = FontWeight.SemiBold))
    q.body?.let { LearnCardText(it, look, large = q.game == LearnGame.OBSERVATIONS || q.game == LearnGame.VERS) }
    val answered = s.right != null
    if (!q.isRecall) {
        q.choices.forEachIndexed { i, c ->
            val cover = q.choiceImages?.getOrNull(i)
            LearnChoice(c, look, state = when {
                !answered -> ChoiceState.Open
                c == q.answer -> ChoiceState.Right
                c == s.picked -> ChoiceState.Wrong
                else -> ChoiceState.Other
            }, leading = if (q.choiceImages != null) ({
                Box(Modifier.size(width = 36.dp, height = 52.dp).clip(look.cardShape)) { LocalImage(cover, Modifier.fillMaxSize(), maxSide = 200) }
            }) else null) { onPick(c) }
        }
    } else if (!s.shown) {
        LearnButton("Voir", look, primary = true, onClick = onShow)
    } else if (!answered) {
        LearnCardText(q.reveal ?: q.answer, look)
        Text("Tu le savais ?", style = look.bodyStyle(look.muted))
        LearnButton("Je savais", look, primary = true) { onRecall(true) }
        LearnButton("Pas encore", look, primary = false) { onRecall(false) }
    }
    if (answered) {
        Text(when {
            q.isRecall && s.right == true -> "✓ Noté : il reviendra plus tard."
            q.isRecall -> "✗ Il reviendra bientôt."
            s.right == true -> "✓ Juste !"
            else -> "✗ La bonne réponse est en évidence."
        }, style = look.bodyStyle().copy(fontWeight = FontWeight.SemiBold))
        if (!q.isRecall) q.reveal?.let { LearnCardText(it, look) }
        if (q.linkId != null && q.linkTitle != null) {
            Text("Dans tes recettes :", style = look.bodyStyle(look.muted))
            LearnButton(q.linkTitle, look, primary = false) { onLink(q.linkId) }
        }
        LearnButton("Suivant", look, primary = true, onClick = onNext)
    }
}

/** The frame of a learning game: a top bar in the layout (back, [tabs]), then the scrolling page. */
@Composable
internal fun LearnFrame(
    look: LearnLook, title: String, onExit: () -> Unit,
    tabs: List<Pair<String, String>> = emptyList(), tab: String? = null, onTab: (String) -> Unit = {},
    content: @Composable ColumnScope.() -> Unit,
) {
    BackHandler { onExit() }
    Column(Modifier.fillMaxSize().background(look.page)) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            LearnBarText("‹ Jeux", look, onClick = onExit)
            Spacer(Modifier.weight(1f))
            tabs.forEach { (key, label) -> LearnBarText(label, look, selected = key == tab) { onTab(key) } }
        }
        Column(
            Modifier.weight(1f).fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            LearnTitle(title, look)
            content()
            Spacer(Modifier.height(16.dp))
        }
    }
}

/** Plus → Jeux → « Cuisine »: the words of the kitchen, and the user's recipes that use them. */
@Composable
fun CuisineSection(db: AkashicDatabase, onExit: () -> Unit) {
    val look = rememberLearnLook(RecipesStyles)
    if (isNewLook()) com.akashicrecords.TintBottomBar(RecipesStyles)
    LearnFrame(look, "Cuisine", onExit) {
        Text("Techniques, ustensiles, ingrédients, plats libanais et cuisine végétale : un mot à la fois. Ceux qui t'échappent reviennent plus souvent.",
            style = look.bodyStyle(look.muted))
        QuestionFlow(db, LearnGame.CUISINE, look, emptyText = "Le lexique de cuisine n'a pas pu être lu.")
    }
}

/** Plus → Jeux → « Mes observations »: what you wrote about a work, and which work it was. */
@Composable
fun ObservationsSection(db: AkashicDatabase, onExit: () -> Unit) {
    val look = rememberLearnLook(CollectionsStyles)
    if (isNewLook()) com.akashicrecords.TintBottomBar(CollectionsStyles)
    LearnFrame(look, "Mes observations", onExit) {
        Text("Une de tes observations des Collections : retrouve de quelle œuvre tu parlais.", style = look.bodyStyle(look.muted))
        QuestionFlow(db, LearnGame.OBSERVATIONS, look,
            emptyText = "Écris quelques observations sur tes œuvres dans les Collections pour jouer (au moins ${LearnQuestions.MIN_OBSERVATION_CHARS} caractères chacune, et deux œuvres).")
    }
}

/** « Mots » → Jouer (the dictionary cards come in when few of your own words are left for today). */
@Composable
internal fun MotsPlay(db: AkashicDatabase, look: LearnLook, onKeep: (String, String) -> Unit) {
    val context = LocalContext.current
    QuestionFlow(
        db, LearnGame.MOTS, look,
        emptyText = "Ajoute des mots (« Mes mots » ou « Importer ») pour jouer.",
        interlude = { steps, extra ->
            val words = LearnData.words(db)
            val left = LearnPicker.leftToday(words.map { it.key }, LearnData.cards(db, LearnGame.MOTS), LearnData.today())
            if (!LearnPicker.dictionaryTurn(words.size, left, steps, extra, LearnData.LOW_WORDS)) null else kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                LearnData.dictionaryCard(context, words)?.let { (w, d) -> Step.Dictionary(w, d) }
            }
        },
        onKeepWord = onKeep,
    )
}
