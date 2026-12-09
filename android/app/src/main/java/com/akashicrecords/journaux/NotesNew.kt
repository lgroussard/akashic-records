package com.akashicrecords.journaux

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.staggeredgrid.LazyVerticalStaggeredGrid
import androidx.compose.foundation.lazy.staggeredgrid.StaggeredGridCells
import androidx.compose.foundation.lazy.staggeredgrid.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CheckboxDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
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
import androidx.compose.ui.unit.sp
import com.akashicrecords.containsFolded
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.QuickNote
import com.akashicrecords.data.checklistText
import com.akashicrecords.data.isEmptyNote
import com.akashicrecords.data.items
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.style.*
import com.akashicrecords.widgets.Widgets
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

// Notes in the new look (« Style de l'app » = Nouveau; Classique = NotesJournal.kt): a board of sticky notes, two
// columns, pinned first, each on a paper of the section's palette (picked by note: notes have no colour of their
// own) with a slight tilt. Same features as the classic list: search, new note / new list, open a note (saved as
// you type), pin, text ⇄ list, delete, checklist editing. The « Une idée, vite… » bar at the foot (in the layout,
// below the board) writes a note straight away; ☐ starts a list.

private val NOTE_TILT = listOf(-1f, 1f, 0.6f, -0.8f, -0.6f, 1.2f)
private val WEEKDAY = DateTimeFormatter.ofPattern("EEE", Locale.FRENCH)
private val DAY_MONTH = DateTimeFormatter.ofPattern("d MMM", Locale.FRENCH)
private val MONTH_YEAR = DateTimeFormatter.ofPattern("MMM yyyy", Locale.FRENCH)

/** « aujourd'hui », « hier », « lun. », « 12 nov. », « oct. 2025 ». */
private fun noteWhen(iso: String, today: LocalDate = LocalDate.now()): String {
    val d = datePart(iso) ?: return ""
    val days = java.time.temporal.ChronoUnit.DAYS.between(d, today)
    return when {
        days == 0L -> "aujourd'hui"
        days == 1L -> "hier"
        days in 2..6 -> d.format(WEEKDAY)
        d.year == today.year -> d.format(DAY_MONTH)
        else -> d.format(MONTH_YEAR)
    }
}

private fun SectionStyle.paperOf(note: QuickNote): Color =
    swatches.takeIf { it.isNotEmpty() }?.let { it[note.Id.mod(it.size)] } ?: card

@Composable
internal fun NotesJournalNew(db: AkashicDatabase, initialOpen: Int?) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var notes by remember { mutableStateOf<List<QuickNote>>(emptyList()) }
    var search by rememberSaveable { mutableStateOf("") }
    var openId by rememberSaveable { mutableStateOf<Int?>(null) }
    // The note « ＋ » just created, until something is written in it: dropped if left empty (see dropNoteIfEmpty).
    var fresh by rememberSaveable { mutableStateOf<Int?>(null) }
    com.akashicrecords.collections.DropUntouchedOnLeave({ fresh }) { dropNoteIfEmpty(db, it) }

    suspend fun reload() {
        notes = withContext(Dispatchers.IO) { db.quickNoteDao().getAll() }
        if (!ProfileSlot.active) Widgets.refreshNotes(context)
    }
    suspend fun create(checklist: Boolean, text: String = "", open: Boolean = true) {
        val now = nowIso()
        val body = if (checklist) "[ ] $text" else text
        val id = withContext(Dispatchers.IO) {
            db.quickNoteDao().add(QuickNote(Text = body, IsChecklist = checklist, IsPinned = false, CreatedAt = now, UpdatedAt = now)).toInt()
        }
        reload()
        if (open && text.isBlank()) fresh = id
        if (open) openId = id
    }
    LaunchedEffect(openId) {
        val f = fresh ?: return@LaunchedEffect
        if (openId == f) return@LaunchedEffect
        fresh = null
        dropNoteIfEmpty(db, f)
        reload()
    }
    LaunchedEffect(initialOpen) {
        reload()
        when (initialOpen) {
            NEW_NOTE -> create(false)
            NEW_LIST -> create(true)
            null -> {}
            else -> if (notes.any { it.Id == initialOpen }) openId = initialOpen
        }
    }
    val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    LaunchedEffect(synced) { if (synced > 0 && openId == null) reload() }

    ProvideSectionStyle(NotesStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val open = notes.firstOrNull { it.Id == openId }
        if (openId != null && open != null) {
            BackHandler { openId = null; scope.launch { reload() } }
            NoteEditorNew(db, open, onWritten = { if (fresh == open.Id) fresh = null }, onClose = { openId = null; scope.launch { reload() } })
            return@ProvideSectionStyle
        }

        val shown = if (search.isBlank()) notes else notes.filter { it.Text.containsFolded(search) }
        Column(Modifier.fillMaxSize().background(s.page)) {
            Row(
                Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.base.gutter, top = s.base.titleTop),
                verticalAlignment = Alignment.Bottom,
            ) {
                SectionTitle("Notes", Modifier.weight(1f))
                Text(
                    if (notes.size == 1) "1 note" else "${notes.size} notes",
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                    modifier = Modifier.padding(bottom = g),
                )
            }
            Spacer(Modifier.height(g * 1.5f))
            if (notes.isNotEmpty()) {
                TokenTextField(search, { search = it }, placeholder = "Chercher", singleLine = true, modifier = Modifier.padding(horizontal = g * 2))
                Spacer(Modifier.height(g * 1.5f))
            }
            Box(Modifier.fillMaxWidth().weight(1f)) {
                if (shown.isEmpty()) Text(
                    if (notes.isEmpty()) "Aucune note. Écris une idée en bas, ou ☐ pour une liste." else "Rien ne correspond.",
                    style = s.bodyText(s.inkMuted),
                    modifier = Modifier.padding(horizontal = s.pageInsetStart, vertical = g),
                )
                LazyVerticalStaggeredGrid(
                    columns = StaggeredGridCells.Fixed(2),
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(horizontal = g * 2, vertical = g),
                    horizontalArrangement = Arrangement.spacedBy(g * 1.5f),
                    verticalItemSpacing = g * 1.5f,
                ) {
                    items(shown, key = { it.Id }) { note -> StickyNote(note) { openId = note.Id } }
                }
            }
            CaptureBar(
                onText = { t -> scope.launch { create(false, t, open = t.isBlank()) } },
                onList = { t -> scope.launch { create(true, t) } },
            )
        }
    }
}

/** One note on the board: its paper, a slight tilt, the first lines (or the first items of a list), when, pinned. */
@Composable
private fun StickyNote(note: QuickNote, onOpen: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val shape = RoundedCornerShape(4.dp)
    Column(
        Modifier
            .fillMaxWidth()
            .rotate(NOTE_TILT[note.Id.mod(NOTE_TILT.size)])
            .shadow(s.base.cardShadow * 2, shape, clip = false)
            .styleOutline(s, shape)
            .clip(shape)
            .background(s.paperOf(note))
            .clickable(onClick = onOpen)
            .heightIn(min = g * 14)
            .padding(g * 1.75f),
        verticalArrangement = Arrangement.spacedBy(g * 0.75f),
    ) {
        val small = TextStyle(fontFamily = s.base.body, fontSize = 13.sp, lineHeight = 18.sp, color = s.inkSoft)
        if (note.IsChecklist) {
            val items = note.items()
            if (items.isEmpty()) Text("Liste vide", style = small.copy(color = s.inkFaint))
            items.take(6).forEach { (done, text) ->
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Box(
                        Modifier.size(13.dp).clip(RoundedCornerShape(3.dp))
                            .border(1.5.dp, s.inkMuted, RoundedCornerShape(3.dp))
                            .background(if (done) s.inkMuted else Color.Transparent),
                    )
                    Spacer(Modifier.width(g))
                    Text(
                        text,
                        style = small.copy(
                            color = if (done) s.inkFaint else s.inkSoft,
                            textDecoration = if (done) TextDecoration.LineThrough else TextDecoration.None,
                        ),
                        maxLines = 2, overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            if (items.size > 6) Text("+ ${items.size - 6}", style = small.copy(color = s.inkMuted))
        } else {
            val lines = note.Text.split('\n').map { it.trim() }.filter { it.isNotEmpty() }
            Text(
                lines.firstOrNull() ?: "Note vide",
                style = s.displayText(18.sp, color = if (lines.isEmpty()) s.inkFaint else s.ink).copy(fontWeight = FontWeight.SemiBold, lineHeight = 23.sp),
                maxLines = 3, overflow = TextOverflow.Ellipsis,
            )
            if (lines.size > 1) Text(lines.drop(1).joinToString("\n"), style = small, maxLines = 6, overflow = TextOverflow.Ellipsis)
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(noteWhen(note.UpdatedAt), style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = s.inkMuted), modifier = Modifier.weight(1f))
            if (note.IsPinned) Text("📌", style = TextStyle(fontSize = 11.sp))
        }
    }
}

/** « Une idée, vite… »: Enter (or ＋) writes the text as a note and stays on the board; ＋ empty opens a new note; ☐ starts a list. */
@Composable
private fun CaptureBar(onText: (String) -> Unit, onList: (String) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    var text by remember { mutableStateOf("") }
    val shape = RoundedCornerShape(s.base.barRadius)
    fun send() { val t = text.trim(); text = ""; onText(t) }
    Row(
        Modifier
            .fillMaxWidth()
            .padding(horizontal = g * 2, vertical = g * 1.5f)
            .heightIn(min = g * 6.75f)
            .shadow(s.base.cardShadow, shape, clip = false)
            .border(s.base.outlineWidth, s.divider, shape)
            .clip(shape)
            .background(s.card)
            .padding(start = g * 2, end = g * 0.5f),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        val style = s.displayText(18.sp, color = s.ink)
        BasicTextField(
            text, { text = it },
            textStyle = style,
            singleLine = true,
            cursorBrush = SolidColor(s.accentInk),
            keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences, imeAction = ImeAction.Done),
            keyboardActions = KeyboardActions(onDone = { if (text.isNotBlank()) send() }),
            modifier = Modifier.weight(1f).padding(vertical = g),
            decorationBox = { inner ->
                Box(contentAlignment = Alignment.CenterStart) {
                    if (text.isEmpty()) Text("Une idée, vite…", style = style.copy(color = s.inkFaint), maxLines = 1)
                    inner()
                }
            },
        )
        TextAction("☐", onClick = { val t = text.trim(); text = ""; onList(t) }, color = s.inkMuted, size = 18.sp)
        TextAction("＋", onClick = ::send, color = s.accentInk, size = 18.sp)
    }
}

@Composable
private fun NoteEditorNew(db: AkashicDatabase, start: QuickNote, onWritten: () -> Unit, onClose: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val scope = rememberCoroutineScope()
    var note by remember(start.Id) { mutableStateOf(start) }
    var dirty by remember { mutableStateOf(false) }
    var confirmDelete by remember { mutableStateOf(false) }

    fun change(n: QuickNote) { note = n.copy(UpdatedAt = nowIso()); dirty = true; if (!n.isEmptyNote()) onWritten() }
    suspend fun save() {
        if (!dirty) return
        dirty = false
        val n = note
        withContext(Dispatchers.IO) { db.quickNoteDao().update(n) }
    }
    // Saved shortly after typing stops, and on the way out (as the classic editor).
    LaunchedEffect(note) { if (dirty) { delay(700); save() } }
    DisposableEffect(Unit) { onDispose { if (dirty) { val n = note; scope.launch(Dispatchers.IO) { db.quickNoteDao().update(n) } } } }

    Column(Modifier.fillMaxSize().background(s.page)) {
        Row(Modifier.fillMaxWidth().padding(horizontal = g, vertical = g * 0.5f), verticalAlignment = Alignment.CenterVertically) {
            TextAction("‹ Notes", onClick = { scope.launch { save(); onClose() } })
            Spacer(Modifier.weight(1f))
            TextAction(if (note.IsPinned) "📌 Épinglée" else "Épingler", onClick = { change(note.copy(IsPinned = !note.IsPinned)) }, color = s.inkSoft)
            TextAction(if (note.IsChecklist) "En texte" else "En liste", onClick = {
                val text = if (note.IsChecklist) note.items().joinToString("\n") { it.second }
                    else checklistText(note.Text.split('\n').map { it.trim() }.filter { it.isNotEmpty() }.map { false to it }.ifEmpty { listOf(false to "") })
                change(note.copy(IsChecklist = !note.IsChecklist, Text = text))
            }, color = s.inkSoft)
            TextAction("Supprimer", onClick = { confirmDelete = true }, color = s.inkMuted)
        }
        val shape = RoundedCornerShape(4.dp)
        Box(
            Modifier
                .fillMaxSize()
                .padding(start = g * 2, end = g * 2, bottom = g * 2)
                .shadow(s.base.cardShadow * 2, shape, clip = false)
                .styleOutline(s, shape)
                .clip(shape)
                .background(s.paperOf(note))
                .padding(horizontal = g * 2.25f, vertical = g * 2),
        ) {
            if (note.IsChecklist) ChecklistBodyNew(note) { change(it) }
            else {
                val style = TextStyle(fontFamily = s.base.body, fontSize = s.writingSize, lineHeight = s.writingLineHeight, color = s.ink)
                BasicTextField(
                    note.Text, { change(note.copy(Text = it)) },
                    textStyle = style,
                    cursorBrush = SolidColor(s.accentInk),
                    keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Sentences),
                    modifier = Modifier.fillMaxSize(),
                    decorationBox = { inner ->
                        Box {
                            if (note.Text.isEmpty()) Text("Écris ta note…", style = style.copy(color = s.inkFaint))
                            inner()
                        }
                    },
                )
            }
        }
    }
    if (confirmDelete) com.akashicrecords.corbeille.ConfirmToBin("cette note", onConfirm = {
        dirty = false
        val n = note
        scope.launch { com.akashicrecords.corbeille.BinUndo.put(db, "QuickNote", n.Id); onClose() }
    }, onDismiss = { confirmDelete = false })
}

@Composable
private fun ChecklistBodyNew(note: QuickNote, onChange: (QuickNote) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val items = note.items().ifEmpty { listOf(false to "") }
    var focusIndex by remember { mutableStateOf<Int?>(null) }
    fun write(list: List<Pair<Boolean, String>>) = onChange(note.copy(Text = checklistText(list)))
    LazyColumn(Modifier.fillMaxSize()) {
        itemsIndexed(items) { i, (done, text) ->
            val focus = remember { FocusRequester() }
            LaunchedEffect(focusIndex) { if (focusIndex == i) { runCatching { focus.requestFocus() }; focusIndex = null } }
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Checkbox(
                    done, { c -> write(items.toMutableList().also { it[i] = c to text }) },
                    colors = CheckboxDefaults.colors(checkedColor = s.inkMuted, uncheckedColor = s.inkMuted, checkmarkColor = s.paperOf(note)),
                    modifier = Modifier.size(g * 4),
                )
                Spacer(Modifier.width(g))
                BasicTextField(
                    text,
                    { t ->
                        if (t.contains('\n')) {
                            // Enter: the rest goes to a new line below.
                            val parts = t.split('\n', limit = 2)
                            write(items.toMutableList().also { it[i] = done to parts[0]; it.add(i + 1, false to parts[1]) })
                            focusIndex = i + 1
                        } else write(items.toMutableList().also { it[i] = done to t })
                    },
                    textStyle = TextStyle(
                        fontFamily = s.base.body, fontSize = 16.sp,
                        color = if (done) s.inkFaint else s.ink,
                        textDecoration = if (done) TextDecoration.LineThrough else TextDecoration.None,
                    ),
                    cursorBrush = SolidColor(s.accentInk),
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next),
                    keyboardActions = KeyboardActions(onNext = {
                        write(items.toMutableList().also { it.add(i + 1, false to "") })
                        focusIndex = i + 1
                    }),
                    modifier = Modifier.weight(1f).focusRequester(focus).padding(vertical = g),
                )
                TextAction("✕", onClick = { write(items.toMutableList().also { it.removeAt(i) }.ifEmpty { listOf(false to "") }) }, color = s.inkFaint)
            }
        }
        item {
            Row(Modifier.padding(top = g)) {
                TextAction("＋ Élément", onClick = { write(items + (false to "")); focusIndex = items.size })
                if (items.any { it.first }) TextAction("Retirer les faits", onClick = { write(items.filter { !it.first }.ifEmpty { listOf(false to "") }) }, color = s.inkMuted)
            }
        }
    }
}
