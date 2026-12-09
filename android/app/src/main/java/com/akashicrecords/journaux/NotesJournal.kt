package com.akashicrecords.journaux

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.containsFolded
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.QuickNote
import com.akashicrecords.data.checklistText
import com.akashicrecords.data.isEmptyNote
import com.akashicrecords.data.items
import com.akashicrecords.data.preview
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.widgets.Widgets
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** [initialOpen] for « new note » from the widget (NEW_NOTE / NEW_LIST), or a note's id. */
internal const val NEW_NOTE = Int.MAX_VALUE - 1 // Launch keeps item ids > 0 only
internal const val NEW_LIST = Int.MAX_VALUE - 2

/**
 * Quotidien › Notes: quick notes, free text or a checklist, pinned first (same table as the PC, synced). The list
 * with a search; a tap opens the note, saved as you type. The home-screen widget « Notes » shows the latest ones.
 */
@Composable
internal fun NotesJournal(db: AkashicDatabase, initialOpen: Int? = null) {
    if (com.akashicrecords.style.isNewLook()) NotesJournalNew(db, initialOpen) else NotesJournalClassic(db, initialOpen)
}

@Composable
private fun NotesJournalClassic(db: AkashicDatabase, initialOpen: Int?) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var notes by remember { mutableStateOf<List<QuickNote>>(emptyList()) }
    var search by remember { mutableStateOf("") }
    var openId by remember { mutableStateOf<Int?>(null) }
    // The note « ＋ » just created, until something is written in it: dropped if left empty (see dropNoteIfEmpty).
    var fresh by remember { mutableStateOf<Int?>(null) }
    com.akashicrecords.collections.DropUntouchedOnLeave({ fresh }) { dropNoteIfEmpty(db, it) }

    suspend fun reload() {
        notes = withContext(Dispatchers.IO) { db.quickNoteDao().getAll() }
        if (!ProfileSlot.active) Widgets.refreshNotes(context)
    }
    suspend fun create(checklist: Boolean) {
        val now = nowIso()
        val id = withContext(Dispatchers.IO) {
            db.quickNoteDao().add(QuickNote(Text = if (checklist) "[ ] " else "", IsChecklist = checklist, IsPinned = false, CreatedAt = now, UpdatedAt = now)).toInt()
        }
        reload()
        fresh = id
        openId = id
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

    val open = notes.firstOrNull { it.Id == openId }
    if (openId != null && open != null) {
        BackHandler { openId = null; scope.launch { reload() } }
        NoteEditor(db, open, onWritten = { if (fresh == open.Id) fresh = null }, onClose = { openId = null; scope.launch { reload() } })
        return
    }

    val shown = if (search.isBlank()) notes else notes.filter { it.Text.containsFolded(search) }
    Column(Modifier.fillMaxSize().padding(horizontal = 12.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            OutlinedTextField(search, { search = it }, placeholder = { Text("Chercher") }, singleLine = true, modifier = Modifier.weight(1f))
            TextButton(onClick = { scope.launch { create(false) } }) { Text("＋ Note") }
            TextButton(onClick = { scope.launch { create(true) } }) { Text("＋ Liste") }
        }
        Spacer(Modifier.height(6.dp))
        if (shown.isEmpty()) Text(
            if (notes.isEmpty()) "Aucune note. « ＋ Note » ou « ＋ Liste » pour commencer." else "Rien ne correspond.",
            color = Palette.TextMuted, modifier = Modifier.padding(8.dp),
        )
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 88.dp)) {
            items(shown, key = { it.Id }) { note ->
                val (title, rest) = note.preview()
                Column(
                    Modifier.fillMaxWidth().padding(vertical = 3.dp).clip(RoundedCornerShape(10.dp)).background(Palette.Surface2)
                        .clickable { openId = note.Id }.padding(horizontal = 12.dp, vertical = 10.dp),
                ) {
                    Text((if (note.IsPinned) "📌 " else "") + title, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (rest.isNotEmpty()) Text(rest, fontSize = 12.sp, color = Palette.TextMuted, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
            }
        }
    }
}

@Composable
private fun NoteEditor(db: AkashicDatabase, start: QuickNote, onWritten: () -> Unit, onClose: () -> Unit) {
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
    // Saved shortly after typing stops, and on the way out.
    LaunchedEffect(note) { if (dirty) { delay(700); save() } }
    DisposableEffect(Unit) { onDispose { if (dirty) { val n = note; scope.launch(Dispatchers.IO) { db.quickNoteDao().update(n) } } } }

    Column(Modifier.fillMaxSize().padding(horizontal = 12.dp)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = { scope.launch { save(); onClose() } }) { Text("‹ Notes") }
            Spacer(Modifier.weight(1f))
            TextButton(onClick = { change(note.copy(IsPinned = !note.IsPinned)) }) { Text(if (note.IsPinned) "📌 Épinglée" else "Épingler") }
            TextButton(onClick = {
                val text = if (note.IsChecklist) note.items().joinToString("\n") { it.second }
                    else checklistText(note.Text.split('\n').map { it.trim() }.filter { it.isNotEmpty() }.map { false to it }.ifEmpty { listOf(false to "") })
                change(note.copy(IsChecklist = !note.IsChecklist, Text = text))
            }) { Text(if (note.IsChecklist) "En texte" else "En liste") }
            TextButton(onClick = { confirmDelete = true }) { Text("Suppr.") }
        }
        if (note.IsChecklist) ChecklistBody(note) { change(it) }
        else OutlinedTextField(
            note.Text, { change(note.copy(Text = it)) },
            modifier = Modifier.fillMaxSize().padding(bottom = 8.dp), placeholder = { Text("Écris ta note…") },
        )
    }
    if (confirmDelete) com.akashicrecords.corbeille.ConfirmToBin("cette note", onConfirm = {
        dirty = false
        val n = note
        scope.launch { com.akashicrecords.corbeille.BinUndo.put(db, "QuickNote", n.Id); onClose() }
    }, onDismiss = { confirmDelete = false })
}

@Composable
private fun ChecklistBody(note: QuickNote, onChange: (QuickNote) -> Unit) {
    val items = note.items().ifEmpty { listOf(false to "") }
    var focusIndex by remember { mutableStateOf<Int?>(null) }
    fun write(list: List<Pair<Boolean, String>>) = onChange(note.copy(Text = checklistText(list)))
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 88.dp)) {
        itemsIndexed(items) { i, (done, text) ->
            val focus = remember { FocusRequester() }
            LaunchedEffect(focusIndex) { if (focusIndex == i) { runCatching { focus.requestFocus() }; focusIndex = null } }
            Row(Modifier.fillMaxWidth().padding(vertical = 2.dp), verticalAlignment = Alignment.CenterVertically) {
                Checkbox(done, { c -> write(items.toMutableList().also { it[i] = c to text }) })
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
                        color = if (done) Palette.TextFaint else Palette.Text, fontSize = 16.sp,
                        textDecoration = if (done) TextDecoration.LineThrough else TextDecoration.None,
                    ),
                    cursorBrush = SolidColor(Palette.Text),
                    keyboardOptions = KeyboardOptions(imeAction = ImeAction.Next),
                    keyboardActions = KeyboardActions(onNext = {
                        write(items.toMutableList().also { it.add(i + 1, false to "") })
                        focusIndex = i + 1
                    }),
                    modifier = Modifier.weight(1f).focusRequester(focus).padding(vertical = 8.dp),
                )
                TextButton(onClick = { write(items.toMutableList().also { it.removeAt(i) }.ifEmpty { listOf(false to "") }) }) { Text("✕", color = Palette.TextFaint) }
            }
        }
        item {
            Row {
                TextButton(onClick = { write(items + (false to "")); focusIndex = items.size }) { Text("＋ Élément") }
                if (items.any { it.first }) TextButton(onClick = { write(items.filter { !it.first }.ifEmpty { listOf(false to "") }) }) { Text("Retirer les faits") }
            }
        }
    }
}

/** A note just created with « ＋ » and left with nothing written in it is removed once its page has closed, so backing
 * out leaves no « Note vide » behind (as « + Nouvelle recette »). Only such a note: the screens stop asking as soon as
 * something is written, even if it is erased afterwards. */
internal suspend fun dropNoteIfEmpty(db: AkashicDatabase, id: Int) {
    awaitPendingWrites()
    withContext(Dispatchers.IO) {
        val n = db.quickNoteDao().getById(id) ?: return@withContext
        if (n.isEmptyNote()) db.quickNoteDao().delete(n)
    }
}
