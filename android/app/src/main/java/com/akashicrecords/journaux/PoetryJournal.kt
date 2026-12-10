package com.akashicrecords.journaux

import com.akashicrecords.containsFolded
import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import com.akashicrecords.sortedByFrench
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.input.OffsetMapping
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.TransformedText
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.SwipePages
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Poem
import com.akashicrecords.data.Recueil
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Rich text: the desktop keeps both Text (plain) and RichContent (a XAML FlowDocument with
// per-word formatting). The phone reads that formatting and writes it back (see PoemRich.kt), so
// bold or italic on a few letters is shared both ways.
@Composable
internal fun PoetryJournal(db: AkashicDatabase, initialOpen: Int? = null) {
    if (com.akashicrecords.style.isNewLook()) PoetryJournalNew(db, initialOpen) else PoetryJournalClassic(db, initialOpen)
}

@Composable
private fun PoetryJournalClassic(db: AkashicDatabase, initialOpen: Int?) {
    val scope = rememberCoroutineScope()
    var poems by remember { mutableStateOf<List<Poem>>(emptyList()) }
    var recueils by remember { mutableStateOf<List<Recueil>>(emptyList()) }
    var search by remember { mutableStateOf("") }
    var recueilFilter by remember { mutableStateOf<Int?>(null) }
    var byDate by rememberSaveable { mutableStateOf(false) } // « Par date »: the poems in the order they were written
    var openId by remember { mutableStateOf(initialOpen) }
    var newRecueil by remember { mutableStateOf(false) }

    suspend fun reload() {
        withContext(Dispatchers.IO) {
            poems = db.poemDao().getAll().sortedByFrench { it.Title }
            recueils = db.recueilDao().getAll().sortedByFrench { it.Title }
        }
    }
    LaunchedEffect(Unit) { reload() }
    // Something came in from another device: the list again, once nothing is being typed (the open page refreshes itself).
    val synced = rememberSyncedWhenIdle()
    LaunchedEffect(synced) { if (synced > 0) reload() }

    fun inBook(p: Poem, book: Int?) =
        (book == null || p.RecueilId == book) &&
            (search.isBlank() || listOf(p.Title, p.Text, p.Tags).any { it.containsFolded(search) })

    val open = openId
    if (open != null) {
        BackHandler { openId = null; scope.launch { reload() } }
        // An open poem swipes through the poems of ITS recueil (whatever the list filter was), in list order.
        val book = poems.firstOrNull { it.Id == open }?.RecueilId
        val siblings = orderPoems(poems.filter { it.RecueilId == book }, byDate).ifEmpty { listOfNotNull(poems.firstOrNull { it.Id == open }) }
        val index = siblings.indexOfFirst { it.Id == open }
        PageNav(
            onBack = { openId = null; scope.launch { reload() } },
            onPrev = siblings.getOrNull(index - 1)?.let { p -> { openId = p.Id } },
            onNext = siblings.getOrNull(index + 1)?.takeIf { index >= 0 }?.let { n -> { openId = n.Id } },
            onDelete = null,
        )
        if (index < 0) {
            // Not in the loaded list yet (e.g. a deep link before the first load): plain page, no swipe.
            key(open) { PoemLoader(db, open, recueils, onDeleted = { if (openId == open) { openId = null; scope.launch { reload() } } }) }
            return
        }
        SwipePages(
            count = siblings.size,
            page = index,
            onPageChange = { openId = siblings[it].Id },
            key = { siblings[it].Id },
            modifier = Modifier.fillMaxSize(),
        ) { p ->
            val pid = siblings[p].Id
            PoemLoader(db, pid, recueils, onDeleted = { if (openId == pid) { openId = null; scope.launch { reload() } } })
        }
        return
    }

    // List pages: "Tous" then one per recueil — the chips and a swipe move between them.
    val books: List<Int?> = listOf<Int?>(null) + recueils.map { it.Id }

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            OutlinedTextField(
                search, { search = it },
                placeholder = { Text("Rechercher dans les poèmes") },
                singleLine = true,
                modifier = Modifier.weight(1f),
            )
            Spacer(Modifier.width(8.dp))
            Button(onClick = {
                scope.launch {
                    val id = withContext(Dispatchers.IO) {
                        db.poemDao().add(
                            Poem(
                                RecueilId = recueilForNewPoem(recueils, recueilFilter), Title = "Sans titre", Text = "", Tags = "", ImagePath = null,
                                CreatedAt = nowIso(), TextAlignment = "Left", Margin = 0.0, FontSize = 19.0,
                                FontFamily = "Georgia", Bold = false, Italic = true, RichContent = "", EditorWidth = 900.0,
                            ),
                        ).toInt()
                    }
                    reload()
                    search = ""
                    openId = id
                }
            }) { Text("+") }
        }
        val chipRow = rememberChipRowState()
        Row(
            Modifier.chipRowScroll(chipRow).padding(horizontal = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            FilterChip(selected = recueilFilter == null, onClick = { recueilFilter = null }, label = { Text("Tous") }, modifier = Modifier.keepInView(chipRow, recueilFilter == null))
            recueils.forEach { r ->
                Spacer(Modifier.width(4.dp))
                FilterChip(
                    selected = recueilFilter == r.Id,
                    onClick = { recueilFilter = if (recueilFilter == r.Id) null else r.Id },
                    label = { Text(r.Title) },
                    modifier = Modifier.keepInView(chipRow, recueilFilter == r.Id),
                )
            }
            TextButton(onClick = { newRecueil = true }) { Text("+ recueil") }
            FilterChip(selected = byDate, onClick = { byDate = !byDate }, label = { Text("Par date") })
        }
        val names = recueils.associate { it.Id to it.Title }
        SwipePages(
            count = books.size,
            page = books.indexOf(recueilFilter).coerceAtLeast(0),
            onPageChange = { recueilFilter = books[it] },
            modifier = Modifier.fillMaxWidth().weight(1f),
        ) { page ->
            val shown = orderPoems(poems.filter { inBook(it, books[page]) }, byDate)
            LazyColumn(Modifier.fillMaxSize()) {
                if (shown.isEmpty()) item {
                    Text(
                        if (poems.isEmpty()) "Aucun poème. « + » pour en écrire un."
                        else if (search.isBlank()) "Aucun poème dans ce recueil." else "Aucun résultat.",
                        color = Palette.TextMuted, modifier = Modifier.padding(12.dp),
                    )
                }
                items(shown, key = { it.Id }) { p ->
                    Column(Modifier.fillMaxWidth().clickable { openId = p.Id }.padding(horizontal = 12.dp, vertical = 7.dp)) {
                        Text(p.Title.ifBlank { "Sans titre" }, fontFamily = FontFamily.Serif, fontStyle = FontStyle.Italic, fontSize = 16.sp)
                        val first = p.Text.lineSequence().firstOrNull { it.isNotBlank() }
                        val sub = listOfNotNull(p.RecueilId?.let { names[it] }, first).joinToString(" · ")
                        if (sub.isNotEmpty()) Text(sub, fontSize = 11.sp, color = Palette.TextMuted, maxLines = 1)
                    }
                }
            }
        }
    }

    if (newRecueil) {
        var title by remember { mutableStateOf("") }
        AlertDialog(
            onDismissRequest = { newRecueil = false },
            title = { Text("Nouveau recueil") },
            text = { OutlinedTextField(title, { title = it }, singleLine = true) },
            confirmButton = {
                TextButton(onClick = {
                    val t = title.trim()
                    newRecueil = false
                    if (t.isNotEmpty()) scope.launch {
                        withContext(Dispatchers.IO) { db.recueilDao().add(Recueil(Title = t, CreatedAt = nowIso(), Summary = "")) }
                        reload()
                    }
                }) { Text("Créer") }
            },
            dismissButton = { TextButton(onClick = { newRecueil = false }) { Text("Annuler") } },
        )
    }
}

@Composable
private fun PoemLoader(db: AkashicDatabase, id: Int, recueils: List<Recueil>, onDeleted: () -> Unit) {
    var poem by remember { mutableStateOf<Poem?>(null) }
    LaunchedEffect(id) {
        awaitPendingWrites()
        // Gone (left untouched and dropped, or in the bin): the page closes instead of showing nothing to type into.
        poem = withContext(Dispatchers.IO) { db.poemDao().getById(id) } ?: run { onDeleted(); null }
    }
    poem?.let { PoemPage(db, it, recueils, onDeleted) }
}

@Composable
private fun PoemPage(db: AkashicDatabase, original: Poem, recueils: List<Recueil>, onDeleted: () -> Unit) {
    var p by remember { mutableStateOf(original) }
    // The text with its per-letter bold / italic (shared with the PC through RichContent).
    var rich by remember { mutableStateOf(RichPoem.of(original.Text, original.RichContent)) }
    var field by remember { mutableStateOf(TextFieldValue(rich.text)) }
    fun setRich(r: RichPoem) {
        rich = r
        p = p.copy(Text = r.text, RichContent = r.toXaml())
    }
    var recueilMenu by remember { mutableStateOf(false) }
    var confirm by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()

    // Only the fields changed here, onto the row as it is now; the row gone or in the bin: the page closes.
    var generation by remember { mutableStateOf(0) }
    val gone by rememberUpdatedState(onDeleted)
    AutoSaveFrom(p, generation) { base, v -> if (!savePoemEdits(db, base, v)) withContext(Dispatchers.Main) { gone() } }
    RefreshAfterSync(p, read = { db.poemDao().getById(p.Id) }, onFresh = { f ->
        p = f
        rich = RichPoem.of(f.Text, f.RichContent)
        if (field.text != rich.text) field = TextFieldValue(rich.text)
        generation++
    }, onGone = onDeleted)

    val look = p.look()
    val align = when (look.align) {
        "Center" -> TextAlign.Center
        "Right" -> TextAlign.Right
        "Justify" -> TextAlign.Justify
        else -> TextAlign.Left
    }
    val serif = !p.FontFamily.contains("sans", ignoreCase = true) && !p.FontFamily.contains("segoe", ignoreCase = true)
    val poemStyle = TextStyle(
        color = Palette.Text,
        fontFamily = if (serif) FontFamily.Serif else FontFamily.SansSerif,
        fontStyle = if (look.italic) FontStyle.Italic else FontStyle.Normal,
        fontWeight = if (look.bold) FontWeight.Bold else FontWeight.Normal,
        fontSize = (look.fontSize * 0.9).coerceIn(12.0, 32.0).sp,
        lineHeight = (look.fontSize * 1.35).coerceIn(18.0, 44.0).sp,
        textAlign = align,
    )

    Column(Modifier.fillMaxSize().padding(horizontal = 12.dp)) {
        // Formatting bar, pinned above the poem so B / I stay reachable while letters are selected (keyboard open).
        Row(Modifier.horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
            listOf("Left" to "⇤", "Center" to "≡", "Right" to "⇥", "Justify" to "☰").forEach { (key, glyph) ->
                FilterChip(selected = look.align == key, onClick = { p = p.withMobileAlign(key) }, label = { Text(glyph) })
                Spacer(Modifier.width(4.dp))
            }
            // B / I: on the selected letters when there is a selection (shared with the PC), else on the whole poem.
            val sel = field.selection
            val italicOn = if (sel.collapsed) look.italic else rich.isOn(sel.start, sel.end, bold = false, baseline = look.italic)
            val boldOn = if (sel.collapsed) look.bold else rich.isOn(sel.start, sel.end, bold = true, baseline = look.bold)
            FilterChip(selected = italicOn, onClick = {
                if (sel.collapsed) p = p.withMobileItalic(!look.italic)
                else setRich(rich.toggled(sel.start, sel.end, bold = false, baseline = look.italic))
            }, label = { Text("I", fontStyle = FontStyle.Italic) })
            Spacer(Modifier.width(4.dp))
            FilterChip(selected = boldOn, onClick = {
                if (sel.collapsed) p = p.withMobileBold(!look.bold)
                else setRich(rich.toggled(sel.start, sel.end, bold = true, baseline = look.bold))
            }, label = { Text("B", fontWeight = FontWeight.Bold) })
            Spacer(Modifier.width(4.dp))
            TextButton(onClick = { p = p.withMobileSize((look.fontSize - 1).coerceAtLeast(12.0)) }) { Text("A−") }
            TextButton(onClick = { p = p.withMobileSize((look.fontSize + 1).coerceAtMost(36.0)) }) { Text("A+") }
            // Only once the phone has its own layout: back to the PC one, to start over.
            if (look.ownLayout) TextButton(onClick = { p = p.withPcLayout() }) { Text("Reprendre celle du PC", fontSize = 12.sp) }
        }
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState())) {
            BasicTextField(
                value = p.Title,
                onValueChange = { p = p.copy(Title = it) },
                textStyle = TextStyle(color = Palette.Text, fontFamily = FontFamily.Serif, fontSize = 22.sp, fontWeight = FontWeight.Bold, textAlign = TextAlign.Center),
                cursorBrush = SolidColor(Palette.Accent),
                modifier = Modifier.fillMaxWidth().padding(vertical = 8.dp),
            )
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box {
                    TextButton(onClick = { recueilMenu = true }) {
                        Text("Recueil : " + recueilName(recueils, p.RecueilId) + " ▾", fontSize = 12.sp)
                    }
                    DropdownMenu(expanded = recueilMenu, onDismissRequest = { recueilMenu = false }) {
                        recueilChoices(recueils).forEach { (id, title) ->
                            DropdownMenuItem(text = { Text(title) }, onClick = { p = p.copy(RecueilId = id); recueilMenu = false })
                        }
                    }
                }
                // « écrit le »: the day the poem was written (CreatedAt), changed with the date picker.
                val context = androidx.compose.ui.platform.LocalContext.current
                TextButton(onClick = { pickWrittenDay(context, p.CreatedAt) { val old = p.CreatedAt; p = p.copy(CreatedAt = it); val v = p; scope.launch { saveWrittenDay(db, v, old) } } }) {
                    Text("écrit le " + (datePart(p.CreatedAt)?.let { d -> frenchDate(d).replaceFirstChar { it.lowercase() } } ?: "—"), fontSize = 12.sp, color = Palette.TextMuted)
                }
        }
        BasicTextField(
            value = field,
            onValueChange = { v ->
                field = v
                if (v.text != rich.text) setRich(rich.edited(v.text))
            },
            textStyle = poemStyle,
            cursorBrush = SolidColor(Palette.Accent),
            // Draws the per-letter bold / italic over the plain text (same letters, so offsets map 1:1).
            visualTransformation = remember(rich) { val r = rich; VisualTransformation { t -> TransformedText(r.annotate(t.text), OffsetMapping.Identity) } },
            modifier = Modifier.fillMaxWidth().heightIn(min = 320.dp).padding(vertical = 12.dp),
            decorationBox = { inner ->
                if (field.text.isEmpty()) Text("Écrire…", style = poemStyle.copy(color = Palette.TextFaint))
                inner()
            },
        )
        Field("Tags", p.Tags, { p = p.copy(Tags = it) })
        ObservationsBlock(db, "Poem", p.Id)
        TextButton(onClick = { confirm = true }) { Text("Supprimer le poème", color = Palette.TextMuted) }
        Spacer(Modifier.height(24.dp))
        }
    }

    if (confirm) {
        com.akashicrecords.corbeille.ConfirmToBin("« ${p.Title} »", onConfirm = {
            AppScope.launch {
                com.akashicrecords.corbeille.BinUndo.put(db, "Poem", p.Id)
                withContext(Dispatchers.Main) { onDeleted() }
            }
        }, onDismiss = { confirm = false })
    }
}
