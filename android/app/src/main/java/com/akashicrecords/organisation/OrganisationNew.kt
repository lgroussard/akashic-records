package com.akashicrecords.organisation

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import android.app.DatePickerDialog
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.PersonalProject
import com.akashicrecords.data.ProjectTask
import com.akashicrecords.data.Transition
import com.akashicrecords.data.TransitionStep
import com.akashicrecords.journaux.ConfirmDelete
import com.akashicrecords.journaux.dateIso
import com.akashicrecords.journaux.datePart
import com.akashicrecords.journaux.frenchDate
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate

// Organisation in the new look (« Style de l'app » = Nouveau; Classique = OrganisationScreen.kt): a sage notebook.
// Projets: « N choses à faire » — the next open task of each active project, as cards — then « Où en sont tes
// projets », every project with its progress, status and deadline. Transitions: each with « aujourd'hui → vers » and
// its progress. A card opens the project / transition page (title, status, deadline, description / states, tasks or
// steps to tick, add and remove, notes, resources, delete). « + » next to the title creates one (in the layout,
// never over the list). Same data and the same writes as Classique.

// ---- Shared pieces ----

@Composable
private fun MonoLabel(text: String, color: Color, modifier: Modifier = Modifier) {
    val s = LocalSectionStyle.current
    Text(
        text.uppercase(),
        style = TextStyle(fontFamily = ExtraFonts.mono, fontSize = s.base.smallSize, letterSpacing = 0.08.em, color = color),
        maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = modifier,
    )
}

@Composable
private fun OrgCard(onClick: () -> Unit, modifier: Modifier = Modifier, content: @Composable ColumnScope.() -> Unit) {
    val s = LocalSectionStyle.current
    Column(
        modifier.fillMaxWidth()
            .shadow(s.base.cardShadow, s.cardShape, clip = false).styleOutline(s, s.cardShape)
            .clip(s.cardShape).background(s.card).clickable(onClick = onClick)
            .padding(s.base.grid * 1.75f),
        verticalArrangement = Arrangement.spacedBy(s.base.grid / 2),
        content = content,
    )
}

@Composable
private fun ProgressLine(share: Float, color: Color, modifier: Modifier = Modifier) {
    val s = LocalSectionStyle.current
    Box(modifier.fillMaxWidth().height(4.dp).clip(s.pillShape).background(s.divider)) {
        Box(Modifier.fillMaxWidth(share.coerceIn(0f, 1f)).fillMaxHeight().clip(s.pillShape).background(color))
    }
}

@Composable
private fun CheckLine(text: String, done: Boolean, onToggle: () -> Unit, onDelete: () -> Unit, note: String? = null, onNote: (() -> Unit)? = null) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Row(Modifier.fillMaxWidth().clickable(onClick = onToggle).padding(vertical = g * 0.75f), verticalAlignment = Alignment.CenterVertically) {
        Box(
            Modifier.size(g * 2.75f).clip(CircleShape)
                .then(if (done) Modifier.background(s.accent) else Modifier.border(s.base.outlineWidth * 1.5f, s.inkFaint, CircleShape)),
            contentAlignment = Alignment.Center,
        ) {
            if (done) Text("✓", style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, fontWeight = FontWeight.Bold, color = s.onAccent))
        }
        Spacer(Modifier.width(g * 1.5f))
        Text(
            text,
            style = s.bodyText(if (done) s.inkFaint else s.ink).copy(textDecoration = if (done) TextDecoration.LineThrough else null),
            modifier = Modifier.weight(1f),
        )
        // « fait le 9 déc. 2026 » (transition steps): a tap picks another day.
        if (note != null) TextAction(note, onNote ?: {}, enabled = onNote != null, color = s.inkFaint, size = s.base.chipText)
        TextAction("✕", onDelete, color = s.inkFaint)
    }
}

@Composable
private fun AddLineNew(hint: String, onAdd: (String) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    var text by remember { mutableStateOf("") }
    fun add() { text.trim().takeIf { it.isNotEmpty() }?.let(onAdd); text = "" }
    Row(Modifier.padding(top = g / 2), verticalAlignment = Alignment.CenterVertically) {
        BasicTextField(
            text, { text = it },
            singleLine = true,
            textStyle = s.bodyText(),
            cursorBrush = SolidColor(s.accentInk),
            keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Done),
            keyboardActions = KeyboardActions(onDone = { add() }),
            modifier = Modifier.weight(1f),
            decorationBox = { inner ->
                Box(
                    Modifier.fillMaxWidth().height(s.base.buttonHeight).clip(s.cardShape).background(s.card).styleOutline(s, s.cardShape)
                        .padding(horizontal = g * 1.5f),
                    contentAlignment = Alignment.CenterStart,
                ) {
                    if (text.isEmpty()) Text(hint, style = s.bodyText(s.inkFaint), maxLines = 1)
                    inner()
                }
            },
        )
        TextAction("Ajouter", { add() }, Modifier.padding(start = g / 2), enabled = text.isNotBlank())
    }
}

@Composable
private fun PageTitleField(value: String, onChange: (String) -> Unit) {
    val s = LocalSectionStyle.current
    TokenTextField(value, onChange, textStyle = s.displayText(s.base.titleSize * 0.9f), singleLine = true, filled = false, placeholder = "Sans titre")
}

/** The header of a list: mono kicker, title, « + » to create. */
@Composable
private fun ListHeader(kicker: String?, title: String, add: String, onAdd: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    Column(Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.pageInsetStart - g, top = s.base.titleTop, bottom = g * 2)) {
        // No kicker: nothing announced above the title (« Aujourd'hui, pour tes projets » with nothing under it).
        kicker?.let { MonoLabel(it, s.inkFaint) }
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(top = g / 2)) {
            SectionTitle(title, Modifier.weight(1f))
            TextAction(add, onAdd, size = s.base.chipText)
        }
    }
}

@Composable
private fun SubHeading(text: String, modifier: Modifier = Modifier) {
    val s = LocalSectionStyle.current
    MonoLabel(text, s.inkFaint, modifier.padding(top = s.base.grid * 3, bottom = s.base.grid))
}

// ---- Projects ----

@Composable
internal fun ProjectsTabNew(db: AkashicDatabase) {
    val scope = rememberCoroutineScope()
    var open by rememberSaveable { mutableStateOf<Int?>(null) }
    var projects by remember { mutableStateOf<List<PersonalProject>>(emptyList()) }
    var tasks by remember { mutableStateOf<Map<Int, List<ProjectTask>>>(emptyMap()) }
    var version by remember { mutableStateOf(0) }
    // Rows arrived from another device: the list is read again in place (an open page reads its own row).
    com.akashicrecords.OnSynced { version++ }

    LaunchedEffect(version, open) {
        if (open != null) return@LaunchedEffect
        withContext(Dispatchers.IO) {
            projects = db.personalProjectDao().getAll().sortedWith(compareBy<PersonalProject>({ it.Status }, { it.Deadline ?: "9999" }).thenBy(com.akashicrecords.frenchOrder) { it.Title })
            tasks = projects.associate { it.Id to db.projectTaskDao().forProject(it.Id) }
        }
    }

    ProvideSectionStyle(OrganisationStyles) {
        open?.let { id -> ProjectPageNew(db, id, onBack = { open = null; version++ }); return@ProvideSectionStyle }
        val s = LocalSectionStyle.current
        val g = s.base.grid
        fun projectColor(index: Int) = if (index % 2 == 0) s.accentInk else s.mark
        // The next open task of each active project.
        val next = projects.filter { it.Status == 0 }.mapIndexedNotNull { i, p ->
            tasks[p.Id].orEmpty().sortedBy { it.SortOrder }.firstOrNull { !it.IsDone }?.let { Triple(p, it, i) }
        }
        LazyColumn(Modifier.fillMaxSize().background(s.page), contentPadding = PaddingValues(bottom = g * 3)) {
            item(key = "head") {
                ListHeader(
                    "Aujourd'hui, pour tes projets".takeIf { next.isNotEmpty() },
                    when (next.size) { 0 -> "Tes projets"; 1 -> "1 chose à faire"; else -> "${next.size} choses à faire" },
                    "+ Projet",
                ) {
                    scope.launch {
                        open = withContext(Dispatchers.IO) {
                            db.personalProjectDao().add(PersonalProject(Title = "Nouveau projet", Description = "", Status = 0, Deadline = null, CreatedAt = nowIso())).toInt()
                        }
                    }
                }
                if (projects.isEmpty()) {
                    Text("Aucun projet. Touche « + Projet » pour en créer un.", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(horizontal = s.pageInsetStart))
                }
            }
            items(next, key = { "n${it.second.Id}" }) { (p, t, i) ->
                OrgCard(onClick = { open = p.Id }, Modifier.padding(horizontal = g * 2.25f, vertical = g * 0.625f)) {
                    MonoLabel(p.Title.ifBlank { "Sans titre" }, projectColor(i))
                    Text(t.Text, style = s.bodyText().copy(fontSize = s.base.bodySize * 1.07f))
                }
            }
            if (projects.isNotEmpty()) item(key = "where") { SubHeading("Où en sont tes projets", Modifier.padding(start = s.pageInsetStart)) }
            items(projects, key = { it.Id }) { p ->
                val t = tasks[p.Id].orEmpty()
                val index = projects.filter { it.Status == 0 }.indexOf(p)
                val deadline = p.Deadline?.let(::datePart)
                Column(
                    Modifier.fillMaxWidth().clickable { open = p.Id }.padding(horizontal = s.pageInsetStart, vertical = g * 1.25f),
                    verticalArrangement = Arrangement.spacedBy(g * 0.75f),
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            p.Title.ifBlank { "Sans titre" },
                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.buttonText, color = if (p.Status == 0) s.ink else s.inkMuted),
                            maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f),
                        )
                        if (p.Status != 0) MonoLabel(STATUSES.getOrElse(p.Status) { "?" }, s.inkFaint)
                    }
                    if (t.isNotEmpty()) ProgressLine(t.count { it.IsDone }.toFloat() / t.size, if (p.Status == 0) projectColor(index.coerceAtLeast(0)) else s.inkFaint)
                    val meta = listOfNotNull(
                        deadline?.let { "Échéance : ${frenchDate(it)}" },
                        if (t.isNotEmpty()) "${t.count { it.IsDone }}/${t.size} tâches" else null,
                    ).joinToString(" · ")
                    if (meta.isNotEmpty()) {
                        val late = deadline != null && deadline < LocalDate.now() && p.Status == 0
                        Text(meta, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = if (late) s.accentInk else s.inkMuted))
                    }
                }
            }
        }
    }
}

@Composable
private fun ProjectPageNew(db: AkashicDatabase, id: Int, onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    // The project as it is now (read again when rows arrive from another device; a save writes only the fields changed
    // here). Moved to the bin elsewhere: the page closes.
    val row = remember { com.akashicrecords.LiveRow(::mergeProject) }
    var project by row
    var tasks by remember { mutableStateOf<List<ProjectTask>>(emptyList()) }
    var confirm by remember { mutableStateOf(false) }
    com.akashicrecords.LiveRowEffects(row, id, load = { db.personalProjectDao().getById(id) }, update = { db.personalProjectDao().update(it) }, onGone = onBack)
    val synced = com.akashicrecords.LocalShownSync.current
    LaunchedEffect(id, synced) {
        tasks = withContext(Dispatchers.IO) { db.projectTaskDao().forProject(id).sortedBy { it.SortOrder } }
    }
    val p = project ?: return
    suspend fun reloadTasks() { tasks = withContext(Dispatchers.IO) { db.projectTaskDao().forProject(id).sortedBy { it.SortOrder } } }

    Column(Modifier.fillMaxSize().background(s.page).verticalScroll(rememberScrollState()).padding(horizontal = s.pageInsetStart)) {
        TextAction("‹ Projets", onBack, Modifier.padding(top = g).offset(x = -g), color = s.inkSoft, size = s.base.chipText)
        MonoLabel("Projet", s.inkFaint, Modifier.padding(top = g))
        PageTitleField(p.Title) { project = p.copy(Title = it) }
        val chipRow = rememberChipRowState()
        Row(Modifier.chipRowScroll(chipRow).padding(vertical = g), horizontalArrangement = Arrangement.spacedBy(g)) {
            STATUSES.forEachIndexed { i, label -> PillChip(label, selected = p.Status == i, modifier = Modifier.keepInView(chipRow, p.Status == i), onClick = { project = p.copy(Status = i) }) }
        }
        val deadline = p.Deadline?.let(::datePart)
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.offset(x = -g)) {
            TextAction(deadline?.let { "Échéance : ${frenchDate(it)}" } ?: "+ Échéance", {
                val d = deadline ?: LocalDate.now()
                DatePickerDialog(context, { _, y, m, day -> project = project?.copy(Deadline = dateIso(LocalDate.of(y, m + 1, day))) }, d.year, d.monthValue - 1, d.dayOfMonth).show()
            }, size = s.base.chipText)
            if (deadline != null) TextAction("✕", { project = p.copy(Deadline = null) }, color = s.inkFaint)
        }
        TokenTextField(p.Description, { project = p.copy(Description = it) }, Modifier.padding(top = g), label = "Description", minLines = 2)

        SubHeading("Tâches")
        if (tasks.isNotEmpty()) ProgressLine(tasks.count { it.IsDone }.toFloat() / tasks.size, s.accent, Modifier.padding(bottom = g))
        tasks.forEach { t ->
            CheckLine(t.Text, t.IsDone,
                onToggle = { scope.launch { setTaskDone(db, t, !t.IsDone); reloadTasks() } },
                onDelete = { scope.launch { com.akashicrecords.corbeille.BinUndo.put(db, "ProjectTask", t.Id); reloadTasks() } },
            )
        }
        AddLineNew("Nouvelle tâche") { text ->
            scope.launch {
                withContext(Dispatchers.IO) {
                    db.projectTaskDao().add(ProjectTask(ProjectId = id, Text = text, IsDone = false, SortOrder = (tasks.maxOfOrNull { it.SortOrder } ?: -1) + 1))
                }
                reloadTasks()
            }
        }
        TextAction("Supprimer le projet", { confirm = true }, Modifier.padding(top = g * 3).offset(x = -g), color = s.inkMuted, size = s.base.chipText)
        Spacer(Modifier.height(g * 4))
    }
    if (confirm) com.akashicrecords.corbeille.ConfirmToBin("le projet « ${p.Title} » et ses tâches", onConfirm = {
        confirm = false
        scope.launch {
            // Its tasks stay with it in the bin (AkashicBin.purge removes them with it).
            com.akashicrecords.corbeille.BinUndo.put(db, "PersonalProject", id)
            onBack()
        }
    }, onDismiss = { confirm = false })
}

// ---- Transitions ----

@Composable
internal fun TransitionsTabNew(db: AkashicDatabase) {
    val scope = rememberCoroutineScope()
    var open by rememberSaveable { mutableStateOf<Int?>(null) }
    var transitions by remember { mutableStateOf<List<Transition>>(emptyList()) }
    var steps by remember { mutableStateOf<Map<Int, List<TransitionStep>>>(emptyMap()) }
    var version by remember { mutableStateOf(0) }
    // Rows arrived from another device: the list is read again in place (an open page reads its own row).
    com.akashicrecords.OnSynced { version++ }

    LaunchedEffect(version, open) {
        if (open != null) return@LaunchedEffect
        withContext(Dispatchers.IO) {
            transitions = db.transitionDao().getAll().sortedWith(compareByDescending<Transition> { it.ShowOnDesktop }.thenBy(com.akashicrecords.frenchOrder) { it.Title })
            steps = transitions.associate { it.Id to db.transitionStepDao().forTransition(it.Id) }
        }
    }

    ProvideSectionStyle(OrganisationStyles) {
        open?.let { id -> TransitionPageNew(db, id, onBack = { open = null; version++ }); return@ProvideSectionStyle }
        val s = LocalSectionStyle.current
        val g = s.base.grid
        LazyColumn(Modifier.fillMaxSize().background(s.page), contentPadding = PaddingValues(bottom = g * 3)) {
            item(key = "head") {
                ListHeader("D'un état à l'autre", "Transitions", "+ Transition") {
                    scope.launch {
                        open = withContext(Dispatchers.IO) {
                            db.transitionDao().add(
                                Transition(Title = "Nouvelle transition", Description = "", CurrentState = "", DesiredState = "", Notes = "", Resources = "", ReminderText = "", ShowOnDesktop = false, CreatedAt = nowIso()),
                            ).toInt()
                        }
                    }
                }
                if (transitions.isEmpty()) {
                    Text("Aucune transition. Touche « + Transition » pour en créer une.", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(horizontal = s.pageInsetStart))
                }
            }
            items(transitions, key = { it.Id }) { tr ->
                val st = steps[tr.Id].orEmpty()
                OrgCard(onClick = { open = tr.Id }, Modifier.padding(horizontal = g * 2.25f, vertical = g * 0.625f)) {
                    Text(tr.Title.ifBlank { "Sans titre" }, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold), maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (tr.CurrentState.isNotBlank() || tr.DesiredState.isNotBlank()) {
                        Text(
                            "${tr.CurrentState.ifBlank { "…" }}  →  ${tr.DesiredState.ifBlank { "…" }}",
                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkMuted),
                            maxLines = 2, overflow = TextOverflow.Ellipsis,
                        )
                    }
                    if (st.isNotEmpty()) {
                        ProgressLine(st.count { it.IsDone }.toFloat() / st.size, s.accent, Modifier.padding(top = g / 2))
                        MonoLabel("${st.count { it.IsDone }}/${st.size} étapes", s.inkFaint)
                    }
                }
            }
        }
    }
}

@Composable
private fun TransitionPageNew(db: AkashicDatabase, id: Int, onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val scope = rememberCoroutineScope()
    // The transition as it is now (read again when rows arrive; a save writes only the fields changed here).
    val row = remember { com.akashicrecords.LiveRow(::mergeTransition) }
    var tr by row
    var steps by remember { mutableStateOf<List<TransitionStep>>(emptyList()) }
    var confirm by remember { mutableStateOf(false) }
    com.akashicrecords.LiveRowEffects(row, id, load = { db.transitionDao().getById(id) }, update = { db.transitionDao().update(it) }, onGone = onBack)
    val synced = com.akashicrecords.LocalShownSync.current
    LaunchedEffect(id, synced) {
        steps = withContext(Dispatchers.IO) { db.transitionStepDao().forTransition(id).sortedBy { it.SortOrder } }
    }
    val t = tr ?: return
    suspend fun reloadSteps() { steps = withContext(Dispatchers.IO) { db.transitionStepDao().forTransition(id).sortedBy { it.SortOrder } } }

    Column(Modifier.fillMaxSize().background(s.page).verticalScroll(rememberScrollState()).padding(horizontal = s.pageInsetStart)) {
        TextAction("‹ Transitions", onBack, Modifier.padding(top = g).offset(x = -g), color = s.inkSoft, size = s.base.chipText)
        MonoLabel("Transition", s.inkFaint, Modifier.padding(top = g))
        PageTitleField(t.Title) { tr = t.copy(Title = it) }
        TokenTextField(t.CurrentState, { tr = t.copy(CurrentState = it) }, Modifier.padding(top = g), label = "Aujourd'hui", minLines = 2)
        TokenTextField(t.DesiredState, { tr = t.copy(DesiredState = it) }, Modifier.padding(top = g), label = "Vers", minLines = 2)

        SubHeading("Étapes")
        if (steps.isNotEmpty()) ProgressLine(steps.count { it.IsDone }.toFloat() / steps.size, s.accent, Modifier.padding(bottom = g))
        val context = LocalContext.current
        steps.forEach { st ->
            CheckLine(st.Text, st.IsDone,
                onToggle = { scope.launch { setStepDone(db, st, !st.IsDone); reloadSteps() } },
                onDelete = { scope.launch { com.akashicrecords.corbeille.BinUndo.put(db, "TransitionStep", st.Id); reloadSteps() } },
                note = TransitionSteps.doneLabel(st),
                onNote = { pickStepDay(context, st) { picked -> scope.launch { setStepDay(db, picked); reloadSteps() } } },
            )
        }
        AddLineNew("Nouvelle étape") { text ->
            scope.launch {
                withContext(Dispatchers.IO) {
                    db.transitionStepDao().add(TransitionSteps.new(id, text, (steps.maxOfOrNull { it.SortOrder } ?: -1) + 1))
                }
                reloadSteps()
            }
        }
        TokenTextField(t.Notes, { tr = t.copy(Notes = it) }, Modifier.padding(top = g * 3), label = "Notes", minLines = 2)
        TokenTextField(t.Resources, { tr = t.copy(Resources = it) }, Modifier.padding(top = g), label = "Ressources", minLines = 2)
        TextAction("Supprimer la transition", { confirm = true }, Modifier.padding(top = g * 3).offset(x = -g), color = s.inkMuted, size = s.base.chipText)
        Spacer(Modifier.height(g * 4))
    }
    if (confirm) com.akashicrecords.corbeille.ConfirmToBin("la transition « ${t.Title} » et ses étapes", onConfirm = {
        confirm = false
        scope.launch {
            // Its steps stay with it in the bin (AkashicBin.purge removes them with it).
            com.akashicrecords.corbeille.BinUndo.put(db, "Transition", id)
            onBack()
        }
    }, onDismiss = { confirm = false })
}
