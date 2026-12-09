package com.akashicrecords.journaux

import android.media.AudioManager
import android.media.ToneGenerator
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.CookLog
import com.akashicrecords.data.Observation
import com.akashicrecords.media.MediaFiles
import com.akashicrecords.style.*
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Cooking mode, version 2 (mockup mockups-3/Cuisine). Three phases on the same deep brown page:
//   * « Avant de commencer » (from « Passer en cuisine »): portions, the time the steps add up to, what to take out of
//     the cupboard ticked off, « C'est parti », and what is missing sent to the shopping list;
//   * the steps, one at a time in large type, with every running timer in a tray at the top (CookingTimers: they
//     count and ring in notifications, app closed or phone locked, and keep going from one step to the next);
//   * « C'est prêt ! »: the how-many-th time (CookLog, synced with the PC), a word for next time saved as an
//     observation of the recipe, a photo.
// The screen stays on throughout.

internal data class CookingSession(
    val recipeId: Int,
    val title: String,
    val steps: List<String>,
    val ingredientsText: String,
    /** The portions the recipe gives (null: not said, no scaling). */
    val base: Int?,
    val people: Int,
    val start: Int,
    /** Opens on « Avant de commencer » (from « Passer en cuisine »), else straight on step [start]. */
    val prep: Boolean,
)

/** Saves a [CookingSession] as plain values (a rotation recreates the screen). */
internal val CookingSessionSaver = listSaver<CookingSession?, Any>(
    save = { c ->
        if (c == null) emptyList()
        else listOf(c.recipeId, c.title, ArrayList(c.steps), c.ingredientsText, c.base ?: -1, c.people, c.start, c.prep)
    },
    restore = { l ->
        @Suppress("UNCHECKED_CAST")
        if (l.size < 8) null
        else CookingSession(
            l[0] as Int, l[1] as String, l[2] as List<String>, l[3] as String, (l[4] as Int).takeIf { it > 0 },
            l[5] as Int, l[6] as Int, l[7] as Boolean,
        )
    },
)

private const val PHASE_PREP = 0
private const val PHASE_STEPS = 1
private const val PHASE_DONE = 2

/** The quick words of « C'est prêt ! ». */
private val QUICK_NOTES = listOf("Parfaite", "Moins de sel", "Plus d'oignons", "Trop long")

@Composable
internal fun CookingMode(db: AkashicDatabase, c: CookingSession, onExit: () -> Unit) {
    val s = LocalSectionStyle.current
    val context = LocalContext.current
    val view = LocalView.current
    DisposableEffect(view) {
        val was = view.keepScreenOn
        view.keepScreenOn = true
        onDispose { view.keepScreenOn = was }
    }
    LaunchedEffect(Unit) { CookingTimers.load(context.applicationContext) }

    var phase by rememberSaveable { mutableIntStateOf(if (c.prep && c.ingredientsText.isNotBlank()) PHASE_PREP else PHASE_STEPS) }
    var people by rememberSaveable { mutableIntStateOf(c.people) }
    // When « C'est parti » was touched (or the steps opened straight away): the time it took, for the carnet.
    var startedAt by rememberSaveable { mutableLongStateOf(if (phase == PHASE_STEPS) System.currentTimeMillis() else 0L) }
    val factor = if (c.base != null && people > 0) people.toDouble() / c.base else 1.0
    val ingredients = remember(c.ingredientsText, factor) { RecipeText.ingredients(c.ingredientsText, factor) }

    Box(Modifier.fillMaxSize().background(s.deep)) {
        when (phase) {
            PHASE_PREP -> PrepPhase(
                db, c, people, { people = it }, ingredients, factor, onExit,
                onStart = { startedAt = System.currentTimeMillis(); phase = PHASE_STEPS },
            )
            PHASE_STEPS -> StepsPhase(c, ingredients, onExit, onFinish = { phase = PHASE_DONE })
            else -> DonePhase(db, c, startedAt, onExit)
        }
    }
}

// ---- 1 · Avant de commencer

@Composable
private fun PrepPhase(
    db: AkashicDatabase,
    c: CookingSession,
    people: Int,
    onPeople: (Int) -> Unit,
    ingredients: List<RecipeText.Ingredient>,
    factor: Double,
    onExit: () -> Unit,
    onStart: () -> Unit,
) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    // Ticked lines, by index in [ingredients] (the same order whatever the portions).
    var tickedText by rememberSaveable { mutableStateOf("") }
    val ticked = tickedText.split(',').mapNotNull { it.toIntOrNull() }.toSet()
    var status by remember { mutableStateOf<String?>(null) }
    val countable = ingredients.indices.filter { !ingredients[it].heading }
    val total = RecipeText.totalMinutes(c.steps)
    val muted = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepMuted)

    Column(Modifier.fillMaxSize().padding(horizontal = s.base.gutter)) {
        TopLine(onExit, "‹ Quitter", "Mode cuisine")
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState())) {
            Spacer(Modifier.height(g * 2.5f))
            Text("AVANT DE COMMENCER", style = muted.copy(letterSpacing = 0.12.em))
            Text(
                c.title.ifBlank { "Sans titre" },
                style = s.displayText(s.base.headingSize * 1.4f, color = s.deepInk),
                modifier = Modifier.padding(top = g),
            )
            Row(Modifier.padding(top = g * 2), horizontalArrangement = Arrangement.spacedBy(g * 1.25f), verticalAlignment = Alignment.CenterVertically) {
                if (c.base != null) DeepStepper(people, onPeople)
                val time = listOfNotNull(total?.let { "≈ ${RecipeText.formatMinutes(it)}" }, "${c.steps.size} étape${if (c.steps.size > 1) "s" else ""}")
                Text(
                    time.joinToString(" · "),
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepRaisedInk),
                    modifier = Modifier.clip(s.pillShape).background(s.deepRaised).padding(horizontal = g * 1.75f, vertical = g * 1.1f),
                )
            }
            Spacer(Modifier.height(g * 3))
            Row {
                Text("À sortir · ", style = muted)
                Text("${countable.count { it in ticked }} sur ${countable.size}", style = muted.copy(color = s.deepInk, fontWeight = FontWeight.SemiBold))
            }
            Spacer(Modifier.height(g))
            ingredients.forEachIndexed { i, ing ->
                if (ing.heading) {
                    Text(ing.name.uppercase(), style = muted.copy(letterSpacing = 0.1.em), modifier = Modifier.padding(top = g * 1.5f, bottom = g / 2))
                } else {
                    PrepRow(ing, i in ticked) {
                        tickedText = (if (i in ticked) ticked - i else ticked + i).sorted().joinToString(",")
                    }
                }
            }
            Spacer(Modifier.height(g * 2))
        }
        Box(Modifier.fillMaxWidth().height(1.dp).background(s.deepTrack))
        Column(Modifier.fillMaxWidth().padding(top = g * 2, bottom = g * 2.5f), horizontalAlignment = Alignment.CenterHorizontally) {
            BigButton("C'est parti", s.deepLight, s.deep, Modifier.fillMaxWidth().height(s.base.heroButtonHeight), onStart)
            val missing = countable.filter { it !in ticked }
            if (missing.isNotEmpty()) {
                TextAction(
                    "Pas tout ? Ajouter le reste aux courses",
                    {
                        val lines = RecipeText.sourceLines(c.ingredientsText)
                        val text = missing.mapNotNull { lines.getOrNull(it) }.joinToString("\n")
                        scope.launch {
                            withContext(Dispatchers.IO) { addIngredientsToList(db, c.title, text, factor) }
                            if (!com.akashicrecords.slot.ProfileSlot.active) runCatching { com.akashicrecords.widgets.Widgets.refreshShopping(context.applicationContext) }
                            status = "${missing.size} ajouté${if (missing.size > 1) "s" else ""} aux courses."
                        }
                    },
                    Modifier.padding(top = g / 2), color = s.deepMuted, size = s.base.chipText,
                )
            }
            status?.let { Text(it, style = muted) }
        }
    }
}

@Composable
private fun PrepRow(ing: RecipeText.Ingredient, checked: Boolean, onToggle: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val done = if (checked) TextDecoration.LineThrough else null
    Row(
        Modifier.fillMaxWidth().clickable(onClick = onToggle).padding(vertical = g * 1.25f),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            Modifier.size(g * 3.25f).clip(RoundedCornerShape(g)).then(
                if (checked) Modifier.background(s.accent) else Modifier.border(2.dp, s.deepTrack, RoundedCornerShape(g)),
            ),
            contentAlignment = Alignment.Center,
        ) {
            if (checked) Text("✓", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = FontWeight.Bold, color = s.onAccent))
        }
        Spacer(Modifier.width(g * 1.75f))
        Text(
            ing.amount,
            style = TextStyle(
                fontFamily = s.base.body, fontSize = s.base.chipText, textDecoration = done,
                fontWeight = if (checked) FontWeight.Normal else FontWeight.SemiBold,
                color = if (checked) s.deepMuted.copy(alpha = 0.6f) else s.accentSoft,
            ),
            modifier = Modifier.width(g * 10),
        )
        Text(
            ing.name,
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, textDecoration = done, color = if (checked) s.deepMuted.copy(alpha = 0.6f) else s.deepInk),
            modifier = Modifier.weight(1f),
        )
    }
    Box(Modifier.fillMaxWidth().height(1.dp).background(s.deepTrack))
}

@Composable
private fun DeepStepper(value: Int, onChange: (Int) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(
        Modifier.clip(s.pillShape).background(s.deepRaised).padding(horizontal = g * 0.75f, vertical = g * 0.6f),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(g * 1.5f),
    ) {
        listOf("−" to -1, "+" to 1).forEachIndexed { i, (sign, d) ->
            val enabled = value + d in 1..99
            if (i == 1) Text("$value pers.", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, fontWeight = FontWeight.SemiBold, color = s.deepInk))
            TapTarget({ onChange(value + d) }, enabled = enabled, visual = Modifier.size(g * 4).background(s.deepTrack)) {
                Text(sign, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.headingSize * 0.8f, color = if (enabled) s.deepRaisedInk else s.deepMuted.copy(alpha = 0.4f)))
            }
        }
    }
}

// ---- 2 · The steps, and the timers

@Composable
@OptIn(ExperimentalLayoutApi::class)
private fun StepsPhase(c: CookingSession, ingredients: List<RecipeText.Ingredient>, onExit: () -> Unit, onFinish: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val context = LocalContext.current
    val app = context.applicationContext
    var step by rememberSaveable { mutableIntStateOf(c.start.coerceIn(0, (c.steps.size - 1).coerceAtLeast(0))) }
    var showIngredients by rememberSaveable { mutableStateOf(false) }
    var selected by rememberSaveable { mutableStateOf<Int?>(null) } // the pastille touched: its Arrêter / + 1 min
    val timers by CookingTimers.timers.collectAsState()
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    val beeped = remember { mutableSetOf<Int>() }
    LaunchedEffect(timers.isNotEmpty()) {
        while (timers.isNotEmpty()) {
            now = System.currentTimeMillis()
            for (t in CookingTimers.timers.value) {
                // The alarm may come a little late (or not at all after a restart): the screen rings it as soon as it sees it.
                if (!t.ringing && t.endAt <= now) CookingTimers.fire(app, t.id)
                if ((t.ringing || t.endAt <= now) && t.id !in beeped && !CookingTimers.notificationsOn(app)) {
                    beeped += t.id
                    runCatching {
                        val tone = ToneGenerator(AudioManager.STREAM_ALARM, 90)
                        repeat(3) { tone.startTone(ToneGenerator.TONE_PROP_BEEP2, 400); delay(700) }
                        tone.release()
                    }
                }
            }
            delay(250)
        }
    }

    val text = c.steps.getOrNull(step) ?: ""
    val minutes = RecipeText.timerMinutes(text)
    val name = RecipeText.timerName(text, step + 1, ingredients)
    val mine = timers.firstOrNull { it.title == c.title && it.step == step }
    val timerLabel = when {
        mine?.ringing == true -> "« ${mine.label} » terminé · Arrêter"
        mine != null -> "« ${mine.label} » · ${clock(mine.leftMs(now))} · Arrêter"
        minutes != null -> "Lancer « $name » · ${RecipeText.formatMinutes(minutes)}"
        else -> null
    }
    val onTimer = {
        if (mine != null) CookingTimers.stop(app, mine.id)
        else if (minutes != null) CookingTimers.start(app, name, minutes, c.title, step)
    }
    val last = step >= c.steps.size - 1

    @Composable
    fun StepContent(modifier: Modifier, top: Dp) {
        Column(modifier.padding(top = top).verticalScroll(rememberScrollState())) {
            if (showIngredients) {
                Text("INGRÉDIENTS", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, letterSpacing = 0.1.em, color = s.deepMuted))
                Spacer(Modifier.height(g))
                ingredients.forEach { ing ->
                    if (ing.heading) Text(ing.name.uppercase(), style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, letterSpacing = 0.1.em, color = s.deepMuted), modifier = Modifier.padding(top = g * 1.5f))
                    else Row(Modifier.padding(vertical = g * 0.75f)) {
                        Text(ing.amount, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, fontWeight = FontWeight.SemiBold, color = s.accentSoft), modifier = Modifier.width(g * 11))
                        Text(ing.name, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, color = s.deepInk), modifier = Modifier.weight(1f))
                    }
                }
                Spacer(Modifier.height(g * 2))
                return@Column
            }
            Text(
                "Étape ${step + 1} sur ${c.steps.size}".uppercase(),
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, letterSpacing = 0.1.em, color = s.deepMuted),
            )
            Text(
                text,
                style = s.displayText(s.immersiveSize, color = s.deepInk).copy(lineHeight = s.immersiveLineHeight),
                modifier = Modifier.padding(top = g * 1.5f),
            )
            val used = RecipeText.mentionedIn(text, ingredients)
            if (used.isNotEmpty()) {
                Spacer(Modifier.height(g * 2.5f))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(g), verticalArrangement = Arrangement.spacedBy(g)) {
                    used.forEach { ing ->
                        Text(
                            ing.label,
                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, color = s.deepRaisedInk),
                            modifier = Modifier.clip(s.pillShape).background(s.deepRaised).padding(horizontal = g * 1.5f, vertical = g * 0.75f),
                        )
                    }
                }
            }
            Spacer(Modifier.height(g * 2))
        }
    }

    @Composable
    fun TimerButton(modifier: Modifier) {
        val ringing = mine?.ringing == true
        BigButton(timerLabel ?: "", if (ringing) s.deepLight else s.accent, if (ringing) s.deep else s.onAccent, modifier) { onTimer() }
    }

    @Composable
    fun StepButtons() {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(g * 1.5f)) {
            StepButton("Précédente", s.deepRaised, s.deepRaisedInk, enabled = step > 0, bold = false) { step--; showIngredients = false }
            StepButton(if (last) "Terminer" else "Suivante", s.deepLight, s.deep, enabled = true, bold = true) {
                showIngredients = false
                if (last) onFinish() else step++
            }
        }
    }

    BoxWithConstraints(Modifier.fillMaxSize()) {
        val landscape = maxWidth > maxHeight
        Column(Modifier.fillMaxSize().padding(horizontal = s.base.gutter)) {
            TopLine(onExit, "‹ Quitter", c.title, if (showIngredients) "Étape" else "Ingrédients") { showIngredients = !showIngredients }
            if (timers.isNotEmpty()) {
                TimerTray(timers, now, selected, onSelect = { selected = if (selected == it) null else it }, Modifier.padding(top = g * 1.5f))
                timers.firstOrNull { it.id == selected }?.let { t ->
                    Row(Modifier.padding(top = g), horizontalArrangement = Arrangement.spacedBy(g), verticalAlignment = Alignment.CenterVertically) {
                        Text(t.label, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepMuted), modifier = Modifier.weight(1f))
                        SmallDeepButton("Arrêter", s.deepLight, s.deep) { CookingTimers.stop(app, t.id); selected = null }
                        SmallDeepButton(if (t.ringing) "+ 2 min" else "+ 1 min", s.deepRaised, s.deepRaisedInk) {
                            CookingTimers.addMinutes(app, t.id, if (t.ringing) 2 else 1)
                        }
                    }
                }
            }
            Row(Modifier.fillMaxWidth().padding(top = if (landscape) g * 0.5f else g * 1.5f), horizontalArrangement = Arrangement.spacedBy(g * 0.75f)) {
                c.steps.indices.forEach { i ->
                    Box(Modifier.weight(1f).height(g / 2).clip(s.pillShape).background(if (i <= step) s.accent else s.deepTrack))
                }
            }
            if (landscape) {
                Row(Modifier.weight(1f).fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(g * 3)) {
                    StepContent(Modifier.weight(1.6f).fillMaxHeight(), top = g * 1.5f)
                    Column(
                        Modifier.weight(1f).fillMaxHeight().padding(vertical = g * 1.5f),
                        verticalArrangement = Arrangement.spacedBy(g * 1.5f, Alignment.Bottom),
                    ) {
                        if (timerLabel != null) TimerButton(Modifier.fillMaxWidth().height(s.base.stepButtonHeight))
                        StepButtons()
                    }
                }
            } else {
                StepContent(Modifier.weight(1f).fillMaxWidth(), top = g * 3)
                Box(Modifier.fillMaxWidth().height(1.dp).background(s.deepTrack))
                Column(Modifier.fillMaxWidth().padding(top = g * 1.75f, bottom = g * 2.5f), verticalArrangement = Arrangement.spacedBy(g * 1.75f)) {
                    if (timerLabel != null) TimerButton(Modifier.fillMaxWidth().height(s.base.heroButtonHeight))
                    StepButtons()
                }
            }
        }
    }
}

/** The running timers, side by side (scrolling past three): a pie of the time gone, the name, mm:ss. */
@Composable
private fun TimerTray(timers: List<CookTimer>, now: Long, selected: Int?, onSelect: (Int) -> Unit, modifier: Modifier) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val many = timers.size > 3
    Row(
        modifier.fillMaxWidth().then(if (many) Modifier.horizontalScroll(rememberScrollState()) else Modifier),
        horizontalArrangement = Arrangement.spacedBy(g),
    ) {
        timers.forEach { t ->
            val left = t.leftMs(now)
            val ringing = t.ringing || left == 0L
            val bg = when {
                ringing -> s.accent
                t.id == selected -> s.deepTrack
                else -> s.deepRaised
            }
            val fg = if (ringing) s.onAccent else s.deepInk
            Row(
                Modifier.then(if (many) Modifier.width(g * 17) else Modifier.weight(1f)).height(g * 6.5f)
                    .clip(RoundedCornerShape(g * 2)).background(bg).clickable { onSelect(t.id) }.padding(horizontal = g * 1.5f),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(g * 1.25f),
            ) {
                val done = if (t.totalMs > 0) 1f - left.toFloat() / t.totalMs else 1f
                val mark = if (ringing) s.onAccent else s.accentSoft
                val track = if (ringing) s.onAccent.copy(alpha = 0.3f) else s.deepTrack
                Canvas(Modifier.size(g * 3.75f)) {
                    drawCircle(track)
                    drawArc(mark, -90f, 360f * done.coerceIn(0f, 1f), useCenter = true, topLeft = Offset.Zero, size = Size(size.width, size.height))
                }
                Column(Modifier.weight(1f)) {
                    Text(t.label, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = if (ringing) s.onAccent else s.deepMuted), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Text(
                        if (ringing) "Terminé" else clock(left),
                        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, fontWeight = FontWeight.Bold, color = fg),
                        maxLines = 1,
                    )
                }
            }
        }
    }
}

private fun clock(ms: Long): String {
    val sec = (ms + 999) / 1000
    return if (sec >= 3600) "%d:%02d:%02d".format(sec / 3600, sec / 60 % 60, sec % 60) else "%02d:%02d".format(sec / 60, sec % 60)
}

// ---- 3 · C'est prêt !

@Composable
@OptIn(ExperimentalLayoutApi::class)
private fun DonePhase(db: AkashicDatabase, c: CookingSession, startedAt: Long, onExit: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    // Written once (a rotation comes back here with logged = true and only reads).
    var logged by rememberSaveable { mutableStateOf(false) }
    val minutes = rememberSaveable { if (startedAt > 0) ((System.currentTimeMillis() - startedAt) / 60_000).toInt().coerceAtLeast(1) else 0 }
    var log by remember { mutableStateOf<List<CookLog>?>(null) }
    LaunchedEffect(Unit) {
        log = withContext(Dispatchers.IO) {
            if (!logged && c.recipeId > 0) {
                db.cookLogDao().add(CookLog(RecipeId = c.recipeId, CookedAt = nowIso(), Minutes = minutes, CreatedAt = nowIso()))
            }
            if (c.recipeId > 0) db.cookLogDao().forRecipe(c.recipeId) else emptyList()
        }
        logged = true
    }
    var chosenText by rememberSaveable { mutableStateOf("") }
    val chosen = chosenText.split('|').filter { it.isNotEmpty() }
    var note by rememberSaveable { mutableStateOf("") }
    var photo by rememberSaveable { mutableStateOf<String?>(null) }
    // The picture taken at the end becomes the recipe's photo, never silently over an existing one: with a cover
    // already there, « Remplacer la couverture ? » asks first (no, and the new file is let go; the cover stays).
    var askReplace by rememberSaveable { mutableStateOf<String?>(null) } // the imported file waiting for the answer
    suspend fun setCover(rel: String) {
        withContext(Dispatchers.IO) {
            val r = db.recipeDao().getById(c.recipeId) ?: return@withContext
            db.recipeDao().update(r.copy(CoverImagePath = rel))
            if (!r.CoverImagePath.isNullOrBlank() && r.CoverImagePath != rel)
                MediaFiles.delete(context, r.CoverImagePath) // only after the DB points at the new file
        }
        photo = "Photo de la recette changée ✓"
    }
    val pick = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null && c.recipeId > 0) scope.launch {
            val (rel, hasCover) = withContext(Dispatchers.IO) {
                MediaFiles.import(context, uri, "recipes") to !db.recipeDao().getById(c.recipeId)?.CoverImagePath.isNullOrBlank()
            }
            if (hasCover) askReplace = rel else setCover(rel)
        }
    }
    askReplace?.let { rel ->
        androidx.compose.material3.AlertDialog(
            onDismissRequest = { askReplace = null; AppScope.launch { MediaFiles.delete(context, rel) } },
            title = { Text("Remplacer la couverture ?") },
            text = { Text("La recette a déjà une photo. La nouvelle peut prendre sa place (l'ancienne est alors supprimée).") },
            confirmButton = { androidx.compose.material3.TextButton(onClick = { askReplace = null; scope.launch { setCover(rel) } }) { Text("Remplacer") } },
            dismissButton = {
                androidx.compose.material3.TextButton(onClick = {
                    askReplace = null; photo = "Couverture gardée"
                    AppScope.launch { MediaFiles.delete(context, rel) }
                }) { Text("Garder l'ancienne") }
            },
        )
    }
    val muted = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepMuted)

    Column(Modifier.fillMaxSize().padding(horizontal = s.base.gutter)) {
        TopLine(onExit, "Fermer", "")
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()), horizontalAlignment = Alignment.CenterHorizontally) {
            Spacer(Modifier.height(g * 3))
            Text("🍲", style = TextStyle(fontSize = s.base.headingSize * 2.4f))
            Text("C'est prêt !", style = s.displayText(s.base.headingSize * 1.6f, color = s.deepInk), modifier = Modifier.padding(top = g))
            Text("${c.title} · bon appétit", style = muted, textAlign = TextAlign.Center, modifier = Modifier.padding(top = g / 2))
            log?.let { l ->
                val facts = listOfNotNull(
                    l.size.takeIf { it > 0 }?.let { if (it == 1) "1ʳᵉ fois" else "${it}ᵉ fois" },
                    l.getOrNull(1)?.let { "la dernière : ${cookDate(it.CookedAt)}" },
                    minutes.takeIf { it > 0 }?.let { RecipeText.formatMinutes(it) },
                )
                FlowRow(Modifier.padding(top = g * 2), horizontalArrangement = Arrangement.spacedBy(g, Alignment.CenterHorizontally), verticalArrangement = Arrangement.spacedBy(g)) {
                    facts.forEach {
                        Text(
                            it, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepRaisedInk),
                            modifier = Modifier.clip(s.pillShape).background(s.deepRaised).padding(horizontal = g * 1.5f, vertical = g * 0.9f),
                        )
                    }
                }
            }
            Spacer(Modifier.height(g * 4))
            Column(Modifier.fillMaxWidth()) {
                Text("Un mot pour la prochaine fois ?", style = muted.copy(color = s.deepInk, fontSize = s.base.buttonText))
                FlowRow(Modifier.padding(top = g * 1.5f), horizontalArrangement = Arrangement.spacedBy(g), verticalArrangement = Arrangement.spacedBy(g)) {
                    QUICK_NOTES.forEach { q ->
                        val on = q in chosen
                        TapTarget(
                            { chosenText = (if (on) chosen - q else chosen + q).joinToString("|") },
                            shape = s.pillShape,
                            visual = Modifier.background(if (on) s.accent else s.deepRaised).padding(horizontal = g * 1.75f, vertical = g),
                        ) {
                            Text(q, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = if (on) s.onAccent else s.deepRaisedInk))
                        }
                    }
                }
                Spacer(Modifier.height(g * 1.5f))
                Box(Modifier.fillMaxWidth().heightIn(min = g * 11).clip(RoundedCornerShape(g * 2)).background(s.deepRaised).padding(g * 1.75f)) {
                    if (note.isEmpty()) Text("Une note pour toi…", style = muted)
                    BasicTextField(
                        note, { note = it },
                        textStyle = TextStyle(fontFamily = s.base.body, fontSize = s.base.bodySize, color = s.deepInk),
                        cursorBrush = SolidColor(s.deepInk),
                        modifier = Modifier.fillMaxWidth(),
                    )
                }
                if (c.recipeId > 0) {
                    TextAction(
                        "📷 Ajouter une photo",
                        { pick.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly)) },
                        Modifier.offset(x = -g).padding(top = g), color = s.deepRaisedInk, size = s.base.chipText,
                    )
                    photo?.let { Text(it, style = muted) }
                }
            }
            Spacer(Modifier.height(g * 2))
        }
        Box(Modifier.fillMaxWidth().height(1.dp).background(s.deepTrack))
        val words = (chosen + note.trim()).filter { it.isNotEmpty() }
        BigButton(
            if (words.isEmpty()) "Fermer" else "Enregistrer", s.deepLight, s.deep,
            Modifier.padding(top = g * 2, bottom = g * 2.5f).fillMaxWidth().height(s.base.heroButtonHeight),
        ) {
            if (words.isEmpty() || c.recipeId <= 0) { onExit(); return@BigButton }
            // Saved off the screen's scope: the screen closes at once.
            AppScope.launch {
                db.observationDao().add(
                    Observation(
                        ArtworkId = 0, Subject = "$COOK_NOTE_SUBJECT · ${cookDate(nowIso())}",
                        Content = words.joinToString(". ") { it.trimEnd('.') } + ".", CreatedAt = nowIso(),
                        OwnerKind = "Recipe", OwnerId = c.recipeId,
                    ),
                )
            }
            onExit()
        }
    }
}

/** The subject of the observations « C'est prêt ! » writes (the recipe page shows the last one at the top). */
internal const val COOK_NOTE_SUBJECT = "En cuisine"

private val SHORT_DATE = DateTimeFormatter.ofPattern("d MMM", Locale.FRENCH)
private val SHORT_DATE_YEAR = DateTimeFormatter.ofPattern("d MMM yyyy", Locale.FRENCH)

/** « 14 nov. » (with the year when it is not this one) from an ISO date-time. */
internal fun cookDate(iso: String, today: LocalDate = LocalDate.now()): String {
    val d = runCatching { LocalDateTime.parse(iso.take(19)).toLocalDate() }.getOrNull() ?: return iso.take(10)
    return d.format(if (d.year == today.year) SHORT_DATE else SHORT_DATE_YEAR)
}

// ---- Shared bits

@Composable
private fun TopLine(onExit: () -> Unit, exit: String, middle: String, right: String? = null, onRight: (() -> Unit)? = null) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(Modifier.fillMaxWidth().padding(top = g), verticalAlignment = Alignment.CenterVertically) {
        TextAction(exit, onExit, Modifier.offset(x = -g), color = s.deepMuted, size = s.base.chipText)
        Text(
            middle, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepMuted),
            maxLines = 1, overflow = TextOverflow.Ellipsis, textAlign = TextAlign.Center, modifier = Modifier.weight(1f),
        )
        if (right != null && onRight != null) TextAction(right, onRight, Modifier.offset(x = g), color = s.deepMuted, size = s.base.chipText)
        else Text("Écran allumé", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.deepMuted))
    }
}

@Composable
private fun BigButton(text: String, bg: Color, fg: Color, modifier: Modifier, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Box(modifier.clip(RoundedCornerShape(s.base.heroButtonRadius)).background(bg).clickable(onClick = onClick), contentAlignment = Alignment.Center) {
        Text(
            text, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.heroButtonText, fontWeight = FontWeight.SemiBold, color = fg),
            maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(horizontal = s.base.grid * 2),
        )
    }
}

@Composable
private fun SmallDeepButton(text: String, bg: Color, fg: Color, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    TapTarget(onClick, shape = s.pillShape, visual = Modifier.background(bg).padding(horizontal = s.base.grid * 2, vertical = s.base.grid)) {
        Text(text, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = FontWeight.SemiBold, color = fg))
    }
}

@Composable
private fun RowScope.StepButton(text: String, bg: Color, fg: Color, enabled: Boolean, bold: Boolean, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    Box(
        Modifier.weight(1f).height(s.base.stepButtonHeight).clip(RoundedCornerShape(s.base.stepButtonRadius))
            .background(if (enabled) bg else bg.copy(alpha = 0.4f)).clickable(enabled = enabled, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            text,
            style = TextStyle(
                fontFamily = s.base.body, fontSize = s.base.stepButtonText,
                fontWeight = if (bold) FontWeight.SemiBold else FontWeight.Normal, color = if (enabled) fg else fg.copy(alpha = 0.5f),
            ),
        )
    }
}
