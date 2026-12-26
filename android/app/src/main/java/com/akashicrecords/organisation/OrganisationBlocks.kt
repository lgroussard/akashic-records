package com.akashicrecords.organisation

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ProjectTask
import com.akashicrecords.data.TransitionStep
import com.akashicrecords.journaux.datePart
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.style.ExtraFonts
import com.akashicrecords.style.LocalSectionStyle
import com.akashicrecords.style.cardShape
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

// The frame Organisation gives, shared by both looks (OrganisationNew.kt, OrganisationScreen.kt), each with its own
// colours (OrgSkin): a project cut into stages (the whole on top, below it only the stage on show, its next task marked)
// and a transition's levels (held since when, the current one, those ahead). Rules: ProjectStages.kt and Paliers.kt.

/** The colours and fonts of these blocks in one look. */
internal data class OrgSkin(
    val ink: Color, val muted: Color, val surface: Color, val line: Color, val track: Color,
    val accent: Color, val onAccent: Color, val accentInk: Color,
    val tint: Color, val tintLine: Color, val tintInk: Color, val ring: Color,
    val body: FontFamily, val mono: FontFamily, val shape: Shape,
) {
    fun text(size: Int = 15, color: Color = ink, bold: Boolean = false) =
        TextStyle(fontFamily = body, fontSize = size.sp, lineHeight = (size * 1.4f).sp, color = color, fontWeight = if (bold) FontWeight.SemiBold else FontWeight.Normal)
    fun caps(color: Color = muted) = TextStyle(fontFamily = mono, fontSize = 12.sp, letterSpacing = 0.6.sp, color = color)
}

@Composable
internal fun newOrgSkin(): OrgSkin {
    val s = LocalSectionStyle.current
    return OrgSkin(
        ink = s.ink, muted = s.inkMuted, surface = s.card, line = s.divider, track = s.divider,
        accent = s.accent, onAccent = s.onAccent, accentInk = s.accentInk,
        tint = s.accentSoft, tintLine = s.accent.copy(alpha = 0.3f), tintInk = s.inkSoft, ring = s.inkFaint,
        body = s.base.body, mono = ExtraFonts.mono, shape = s.cardShape,
    )
}

internal val ClassicOrgSkin = OrgSkin(
    ink = Palette.Text, muted = Palette.TextMuted, surface = Palette.Surface1, line = Palette.Surface3, track = Palette.Surface3,
    accent = Palette.Accent, onAccent = Palette.AppBg, accentInk = Palette.Accent,
    tint = Palette.Surface3, tintLine = Palette.Accent, tintInk = Palette.Text, ring = Palette.TextFaint,
    body = FontFamily.Default, mono = FontFamily.Default, shape = RoundedCornerShape(12.dp),
)

// ---- Small pieces ----

@Composable
internal fun OrgLink(text: String, skin: OrgSkin, modifier: Modifier = Modifier, color: Color = skin.accentInk, onClick: () -> Unit) {
    Box(modifier.heightIn(min = 48.dp).clip(RoundedCornerShape(24.dp)).clickable(role = Role.Button, onClick = onClick).padding(horizontal = 8.dp), contentAlignment = Alignment.CenterStart) {
        Text(text, style = skin.text(14, color, bold = true))
    }
}

@Composable
internal fun OrgPill(text: String, skin: OrgSkin, chosen: Boolean = false, onClick: () -> Unit) {
    // 48 dp to touch, the pill itself a little lower.
    Box(Modifier.heightIn(min = 48.dp).clickable(role = Role.Button, onClick = onClick), contentAlignment = Alignment.Center) {
        Box(
            Modifier.clip(RoundedCornerShape(20.dp)).background(if (chosen) skin.accent else skin.surface)
                .border(1.dp, if (chosen) skin.accent else skin.tintLine, RoundedCornerShape(20.dp)).padding(horizontal = 14.dp, vertical = 9.dp),
        ) { Text(text, style = skin.text(14, if (chosen) skin.onAccent else skin.accentInk, bold = true)) }
    }
}

@Composable
private fun OrgBar(share: Float, skin: OrgSkin) {
    Box(Modifier.fillMaxWidth().padding(top = 5.dp).height(5.dp).clip(RoundedCornerShape(3.dp)).background(skin.track)) {
        Box(Modifier.fillMaxWidth(share.coerceIn(0f, 1f)).fillMaxHeight().clip(RoundedCornerShape(3.dp)).background(skin.accent))
    }
}

@Composable
private fun More(what: String, skin: OrgSkin, onClick: () -> Unit) {
    Box(Modifier.size(48.dp).clip(CircleShape).clickable(onClickLabel = "Modifier $what", role = Role.Button, onClick = onClick), contentAlignment = Alignment.Center) {
        Text("⋯", style = skin.text(18, skin.muted, bold = true))
    }
}

/** « + Tâche »: a tap opens the field, which stays open to type several in a row. */
@Composable
private fun OrgAdd(label: String, hint: String, skin: OrgSkin, onAdd: (String) -> Unit) {
    var open by rememberSaveable(label) { mutableStateOf(false) }
    if (!open) { OrgLink("+ $label", skin) { open = true }; return }
    var text by rememberSaveable(label) { mutableStateOf("") }
    fun add() { text.trim().takeIf { it.isNotEmpty() }?.let(onAdd); text = "" }
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        OrgField(text, { text = it }, hint, skin, Modifier.weight(1f), focus = true) { if (text.isBlank()) open = false else add() }
        OrgLink("Ajouter", skin) { if (text.isBlank()) open = false else add() }
    }
}

@Composable
private fun OrgField(value: String, onChange: (String) -> Unit, hint: String, skin: OrgSkin, modifier: Modifier = Modifier, focus: Boolean = false, onDone: () -> Unit) {
    val requester = remember { FocusRequester() }
    if (focus) LaunchedEffect(Unit) { runCatching { requester.requestFocus() } }
    BasicTextField(
        value, onChange, textStyle = skin.text(), cursorBrush = SolidColor(skin.accentInk),
        modifier = modifier.focusRequester(requester),
        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Done),
        keyboardActions = KeyboardActions(onDone = { onDone() }), singleLine = true,
        decorationBox = { inner ->
            Box(
                Modifier.fillMaxWidth().heightIn(min = 48.dp).clip(skin.shape).background(skin.surface).border(1.dp, skin.line, skin.shape).padding(horizontal = 12.dp),
                contentAlignment = Alignment.CenterStart,
            ) {
                if (value.isEmpty()) Text(hint, style = skin.text(color = skin.muted), maxLines = 1)
                inner()
            }
        },
    )
}

/** « ⋯ » of a line: its name, its place, the bin. */
@Composable
private fun LineDialog(
    title: String, text: String, skin: OrgSkin, canGoUp: Boolean, canGoDown: Boolean, onMove: (Int) -> Unit,
    onRename: (String) -> Unit, onDelete: () -> Unit, onClose: () -> Unit, extra: Pair<String, () -> Unit>? = null,
) {
    var name by rememberSaveable { mutableStateOf(text) }
    fun save() { if (name.isNotBlank() && name.trim() != text) onRename(name.trim()); onClose() }
    AlertDialog(
        onDismissRequest = onClose, containerColor = skin.surface,
        title = { Text(title, style = skin.text(17, bold = true)) },
        text = {
            Column {
                OrgField(name, { name = it }, "Nom", skin) { save() }
                Row {
                    if (canGoUp) OrgLink("↑ Monter", skin) { onMove(-1) }
                    if (canGoDown) OrgLink("↓ Descendre", skin) { onMove(1) }
                }
                extra?.let { (label, action) -> OrgLink(label, skin) { action(); onClose() } }
                OrgLink("Supprimer", skin, color = skin.muted) { onDelete(); onClose() }
            }
        },
        confirmButton = { OrgLink("Enregistrer", skin) { save() } },
        dismissButton = { OrgLink("Annuler", skin, color = skin.muted, onClick = onClose) },
    )
}

/** « ▸ Détails : description, échéance »: what a page keeps folded, and says it holds. */
@Composable
internal fun OrgFold(holds: List<String>, startOpen: Boolean, skin: OrgSkin, content: @Composable ColumnScope.() -> Unit) {
    var open by rememberSaveable { mutableStateOf(startOpen) }
    OrgLink((if (open) "▾  Détails" else "▸  Détails") + if (!open && holds.isNotEmpty()) " : ${holds.joinToString(", ")}" else "", skin, Modifier.padding(top = 12.dp).offset(x = (-8).dp), color = skin.muted) { open = !open }
    if (open) Column(content = content)
}

// ---- A project ----

private val SHORT_DAY = DateTimeFormatter.ofPattern("d MMM", Locale.FRENCH)

/** Writes the lines' order as given (only those whose place changed). */
private suspend fun saveOrder(db: AkashicDatabase, lines: List<ProjectTask>) = withContext(Dispatchers.IO) {
    lines.forEachIndexed { i, line -> if (line.SortOrder != i) db.projectTaskDao().update(line.copy(SortOrder = i)) }
}

private fun <T> List<T>.moved(from: Int, delta: Int): List<T>? {
    val to = from + delta
    if (from !in indices || to !in indices) return null
    return toMutableList().apply { add(to, removeAt(from)) }
}

/** The stages and the tasks of the one on show; [onFinish] offers to close the project once everything is done. */
@Composable
internal fun ProjectBlock(db: AkashicDatabase, projectId: Int, skin: OrgSkin, onFinish: (() -> Unit)?) {
    val scope = rememberCoroutineScope()
    val synced = com.akashicrecords.LocalShownSync.current
    var lines by remember { mutableStateOf<List<ProjectTask>?>(null) }
    var picked by rememberSaveable { mutableStateOf<Int?>(null) } // a stage chosen by hand; otherwise the current one
    var editing by remember { mutableStateOf<ProjectTask?>(null) }
    var showDone by rememberSaveable { mutableStateOf(false) }
    suspend fun reload() { lines = withContext(Dispatchers.IO) { db.projectTaskDao().forProject(projectId) } }
    LaunchedEffect(projectId, synced) { reload() }
    fun act(block: suspend () -> Unit) { scope.launch { block(); reload() } }
    val all = lines ?: return

    val stages = ProjectStages.of(all)
    val current = ProjectStages.current(stages)
    val shown = if (stages.isEmpty()) -1 else stages.indexOfFirst { it.head.Id == picked }.takeIf { it >= 0 } ?: if (current < 0) stages.lastIndex else current
    val next = ProjectStages.next(all)?.Id

    if (stages.isNotEmpty()) {
        Column(Modifier.fillMaxWidth().padding(top = 8.dp).clip(skin.shape).background(skin.surface).border(1.dp, skin.line, skin.shape).padding(vertical = 6.dp)) {
            stages.forEachIndexed { i, stage ->
                Column(
                    Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable(onClickLabel = "Voir les tâches de cette étape") { picked = stage.head.Id }
                        .padding(horizontal = 14.dp, vertical = 8.dp),
                    verticalArrangement = Arrangement.Center,
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text("${i + 1}. ${stage.head.Text}", style = skin.text(15, if (i == shown || stage.isFinished) skin.ink else skin.muted, bold = i == shown), modifier = Modifier.weight(1f))
                        Text(stage.progress, style = skin.text(13, if (stage.isFinished || i == current) skin.accentInk else skin.muted), modifier = Modifier.padding(start = 8.dp))
                    }
                    if (!stage.isUncut) OrgBar(stage.done.toFloat() / stage.tasks.size, skin)
                }
            }
        }
        Row(Modifier.padding(top = 10.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("ÉTAPE ${shown + 1} · ${stages[shown].head.Text.uppercase()}", style = skin.caps(), maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
            More("l'étape", skin) { editing = stages[shown].head }
        }
    } else Spacer(Modifier.height(12.dp))

    val tasks = if (shown < 0) all.sortedWith(compareBy({ it.SortOrder }, { it.Id })) else stages[shown].tasks
    val (done, left) = tasks.partition { it.IsDone }
    if (shown >= 0 && tasks.isEmpty())
        Text("Pas encore découpé. Ajoute la première petite tâche quand tu y arrives, pas avant.", style = skin.text(14, skin.muted), modifier = Modifier.padding(bottom = 6.dp))
    left.forEach { t ->
        TaskRow(t, t.Id == next, skin, onToggle = { act { setTaskDone(db, t, true) } }, onMore = { editing = t })
    }
    Row(verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.weight(1f)) {
            OrgAdd("Tâche", "Nouvelle tâche", skin) { text ->
                act {
                    withContext(Dispatchers.IO) {
                        db.projectTaskDao().add(ProjectTask(ProjectId = projectId, Text = text, IsDone = false, SortOrder = (all.maxOfOrNull { it.SortOrder } ?: -1) + 1, StageId = if (shown < 0) null else stages[shown].head.Id))
                    }
                }
            }
        }
        if (done.isNotEmpty()) OrgLink(if (done.size == 1) "1 faite ${if (showDone) "▴" else "▾"}" else "${done.size} faites ${if (showDone) "▴" else "▾"}", skin, color = skin.muted) { showDone = !showDone }
    }
    if (showDone) done.forEach { t -> TaskRow(t, false, skin, onToggle = { act { setTaskDone(db, t, false) } }, onMore = { editing = t }) }
    OrgAdd("Étape", "Nouvelle étape", skin) { text ->
        act {
            picked = withContext(Dispatchers.IO) {
                db.projectTaskDao().add(ProjectTask(ProjectId = projectId, Text = text, IsDone = false, SortOrder = (all.maxOfOrNull { it.SortOrder } ?: -1) + 1, IsStage = true)).toInt()
            }
        }
    }

    val finished = if (stages.isEmpty()) all.isNotEmpty() && all.all { it.IsDone } else current < 0
    if (finished && onFinish != null) {
        Row(Modifier.fillMaxWidth().padding(top = 8.dp).clip(skin.shape).background(skin.tint).border(1.dp, skin.tintLine, skin.shape).padding(horizontal = 14.dp, vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("Tout est fait.", style = skin.text(15, skin.tintInk), modifier = Modifier.weight(1f))
            OrgPill("Marquer terminé", skin, onClick = onFinish)
        }
    }

    editing?.let { line ->
        val list = if (line.IsStage) stages.map { it.head } else tasks
        val at = list.indexOfFirst { it.Id == line.Id }
        LineDialog(
            if (line.IsStage) "L'étape" else "La tâche", line.Text, skin, canGoUp = at > 0, canGoDown = at in 0 until list.lastIndex,
            onMove = { delta ->
                list.moved(at, delta)?.let { order ->
                    act {
                        // The tasks without a stage of their own live in the first one: settled there before another takes its place.
                        if (line.IsStage) settleTasks(db, stages)
                        saveOrder(db, order)
                    }
                }
            },
            onRename = { act { renameLine(db, line, it) } },
            onDelete = {
                act {
                    if (line.IsStage) {
                        // The last stage left: only the cutting goes, its tasks stay as the project's plain list.
                        if (stages.size == 1) withContext(Dispatchers.IO) { stages[0].tasks.filter { it.StageId != null }.forEach { db.projectTaskDao().update(it.copy(StageId = null)) } }
                        else settleTasks(db, stages)
                    }
                    com.akashicrecords.corbeille.BinUndo.put(db, "ProjectTask", line.Id)
                    if (line.IsStage) picked = null
                }
            },
            onClose = { editing = null },
        )
    }
}

private suspend fun settleTasks(db: AkashicDatabase, stages: List<ProjectStage>) = withContext(Dispatchers.IO) {
    stages.forEach { s -> s.tasks.filter { it.StageId != s.head.Id }.forEach { db.projectTaskDao().update(it.copy(StageId = s.head.Id)) } }
}

@Composable
private fun TaskRow(t: ProjectTask, isNext: Boolean, skin: OrgSkin, onToggle: () -> Unit, onMore: () -> Unit) {
    Row(
        Modifier.fillMaxWidth().padding(vertical = 4.dp).clip(skin.shape).background(if (isNext) skin.tint else skin.surface)
            .border(1.dp, if (isNext) skin.tintLine else skin.line, skin.shape).clickable(role = Role.Checkbox, onClick = onToggle).padding(start = 14.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            Modifier.size(20.dp).clip(RoundedCornerShape(5.dp)).then(if (t.IsDone) Modifier.background(skin.accent) else Modifier.border(2.dp, skin.accent, RoundedCornerShape(5.dp))),
            contentAlignment = Alignment.Center,
        ) { if (t.IsDone) Text("✓", style = skin.text(12, skin.onAccent, bold = true)) }
        Column(Modifier.weight(1f).padding(horizontal = 12.dp, vertical = 10.dp)) {
            if (isNext) Text("LA PROCHAINE", style = skin.caps(skin.tintInk))
            Text(t.Text, style = skin.text(15, if (t.IsDone) skin.muted else skin.ink, bold = isNext).copy(textDecoration = if (t.IsDone) TextDecoration.LineThrough else null))
        }
        if (t.IsDone) t.DoneAt?.let(::datePart)?.let { Text(it.format(SHORT_DAY), style = skin.text(13, skin.muted)) }
        More("la tâche", skin, onMore)
    }
}

// ---- A transition ----

/** « Au travail, depuis 3 semaines », under the transition's title in the lists. */
internal fun whereOf(steps: List<TransitionStep>): String {
    if (steps.isEmpty()) return "Aucun palier"
    val current = Paliers.current(steps) ?: return "Tous les paliers sont tenus"
    return listOfNotNull(current.Text, Paliers.forHowLong(Paliers.startedAt(steps, current), LocalDate.now())).joinToString(", ")
}

@Composable
internal fun PaliersBlock(db: AkashicDatabase, transitionId: Int, skin: OrgSkin) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val synced = com.akashicrecords.LocalShownSync.current
    var rows by remember { mutableStateOf<List<TransitionStep>?>(null) }
    var editing by remember { mutableStateOf<TransitionStep?>(null) }
    suspend fun reload() {
        rows = withContext(Dispatchers.IO) { db.transitionStepDao().forTransition(transitionId).sortedWith(compareBy({ it.SortOrder }, { it.Id })) }
        PalierCard.refresh(db)
    }
    LaunchedEffect(transitionId, synced) { reload() }
    fun act(block: suspend () -> Unit) { scope.launch { block(); reload() } }
    val steps = rows ?: return
    val today = LocalDate.now()
    val current = Paliers.current(steps)

    Column(Modifier.padding(top = 12.dp)) {
        steps.forEachIndexed { i, st ->
            val isCurrent = st.Id == current?.Id
            val isLast = i == steps.lastIndex
            Row(
                Modifier.fillMaxWidth().drawBehind {
                    if (!isLast) drawLine(skin.track, Offset(12.dp.toPx(), 24.dp.toPx()), Offset(12.dp.toPx(), size.height + 14.dp.toPx()), 2.dp.toPx())
                },
            ) {
                // The stop: a tap holds the level, or comes back to it (neither is a failure).
                Box(
                    Modifier.width(36.dp).heightIn(min = 48.dp).clickable(onClickLabel = if (st.IsDone) "Revenir à ce palier" else "Ce palier est tenu", role = Role.Button) { act { setStepDone(db, st, !st.IsDone) } }
                        .padding(top = if (isCurrent) 14.dp else 2.dp),
                ) {
                    Box(
                        Modifier.size(24.dp).clip(CircleShape).background(if (st.IsDone) skin.accent else skin.surface)
                            .border(if (isCurrent) 7.dp else 2.dp, if (st.IsDone || isCurrent) skin.accent else skin.ring, CircleShape),
                        contentAlignment = Alignment.Center,
                    ) { if (st.IsDone) Text("✓", style = skin.text(12, skin.onAccent, bold = true)) }
                }
                if (isCurrent) CurrentPalier(steps, st, today, skin, onMore = { editing = st }, act = ::act, db = db)
                else Row(Modifier.weight(1f).padding(bottom = 14.dp)) {
                    Column(Modifier.weight(1f).padding(top = 3.dp)) {
                        Text(st.Text, style = skin.text(16, if (st.IsDone) skin.ink else skin.muted))
                        if (st.IsDone) Paliers.heldSince(TransitionSteps.doneDay(st), today)?.let { held ->
                            // A tap picks another day.
                            Text(held, style = skin.text(13, skin.muted), modifier = Modifier.clickable { pickStepDay(context, st) { p -> act { setStepDay(db, p) } } }.padding(vertical = 4.dp))
                        } else if (st.IsFact) Text("à cocher quand c'est arrivé", style = skin.text(13, skin.muted))
                    }
                    More("le palier", skin) { editing = st }
                }
            }
        }
        Box(Modifier.padding(start = 28.dp)) {
            OrgAdd("Palier", "Nouveau palier", skin) { text ->
                act { withContext(Dispatchers.IO) { db.transitionStepDao().add(TransitionSteps.new(transitionId, text, (steps.maxOfOrNull { it.SortOrder } ?: -1) + 1)) } }
            }
        }
    }

    editing?.let { st ->
        val at = steps.indexOfFirst { it.Id == st.Id }
        LineDialog(
            "Le palier", st.Text, skin, canGoUp = at > 0, canGoDown = at in 0 until steps.lastIndex,
            onMove = { delta -> steps.moved(at, delta)?.let { order -> act { saveStepOrder(db, order) } } },
            onRename = { act { renameStep(db, st, it) } },
            onDelete = { act { com.akashicrecords.corbeille.BinUndo.put(db, "TransitionStep", st.Id) } },
            onClose = { editing = null },
            extra = (if (st.IsFact) "En faire une habitude" else "En faire un fait (coché une fois arrivé)") to { act { editStep(db, st) { it.copy(IsFact = !st.IsFact) } } },
        )
    }
}

private suspend fun saveStepOrder(db: AkashicDatabase, order: List<TransitionStep>) = withContext(Dispatchers.IO) {
    order.forEachIndexed { i, st -> if (st.SortOrder != i) db.transitionStepDao().update(st.copy(SortOrder = i)) }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun RowScope.CurrentPalier(steps: List<TransitionStep>, st: TransitionStep, today: LocalDate, skin: OrgSkin, onMore: () -> Unit, act: (suspend () -> Unit) -> Unit, db: AkashicDatabase) {
    val next = steps.dropWhile { it.Id != st.Id }.drop(1).firstOrNull { !it.IsDone }
    Column(Modifier.weight(1f).padding(bottom = 14.dp).clip(skin.shape).background(skin.tint).border(1.dp, skin.tintLine, skin.shape).padding(start = 14.dp, bottom = 10.dp)) {
        Row {
            Column(Modifier.weight(1f).padding(top = 12.dp)) {
                Text(st.Text, style = skin.text(16, bold = true))
                Text(listOfNotNull("en ce moment", Paliers.forHowLong(Paliers.startedAt(steps, st), today)).joinToString(", "), style = skin.text(14, skin.tintInk))
                Text(if (st.IsFact) "Fait" else listOfNotNull("Habitude", Paliers.effortLabel(st.Effort)).joinToString(" · "), style = skin.text(13, skin.tintInk), modifier = Modifier.padding(top = 2.dp))
            }
            More("le palier", skin, onMore)
        }
        FlowRow(Modifier.padding(end = 10.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            when (Paliers.offer(st, today)) {
                Paliers.Offer.Next -> {
                    Text(if (next == null) "Deux fois de suite que tu n'y penses plus. Il est tenu ?" else "Deux fois de suite que tu n'y penses plus. On passe à « ${next.Text} » ?", style = skin.text(15, bold = true), modifier = Modifier.fillMaxWidth().padding(top = 6.dp))
                    OrgPill("Oui", skin) { act { setStepDone(db, st, true) } }
                    OrgPill("Pas encore", skin) { act { editStep(db, st) { Paliers.declined(it, nowIso()) } } }
                }
                Paliers.Offer.Split -> {
                    Text("Il te demande un effort depuis deux mois. Le couper en plus petit ?", style = skin.text(15, bold = true), modifier = Modifier.fillMaxWidth().padding(top = 6.dp))
                    OrgPill("Ajouter un palier avant", skin) { act { splitStep(db, steps, st) } }
                    OrgPill("Le garder comme ça", skin) { act { editStep(db, st) { Paliers.declined(it, nowIso()) } } }
                }
                Paliers.Offer.None -> {
                    if (st.IsFact) OrgPill("C'est fait", skin) { act { setStepDone(db, st, true) } }
                    else {
                        Paliers.ANSWERS.forEachIndexed { i, label -> OrgPill(label, skin, chosen = st.Effort == i) { act { answerStep(db, st, i) } } }
                        OrgPill(if (next == null) "C'est naturel" else "C'est naturel, je passe au suivant", skin) { act { setStepDone(db, st, true) } }
                    }
                }
            }
        }
    }
}

// « Couper en plus petit »: an easier level put just before the current one (renamed with « ⋯ »).
private suspend fun splitStep(db: AkashicDatabase, steps: List<TransitionStep>, st: TransitionStep) {
    editStep(db, st) { Paliers.declined(it, nowIso()) }
    withContext(Dispatchers.IO) {
        val id = db.transitionStepDao().add(TransitionSteps.new(st.TransitionId, "Plus petit palier", steps.size)).toInt()
        val rows = db.transitionStepDao().forTransition(st.TransitionId)
        val added = rows.first { it.Id == id }
        val order = rows.filter { it.Id != id }.sortedWith(compareBy({ it.SortOrder }, { it.Id })).toMutableList()
        order.add(order.indexOfFirst { it.Id == st.Id }.coerceAtLeast(0), added)
        saveStepOrder(db, order)
    }
}
