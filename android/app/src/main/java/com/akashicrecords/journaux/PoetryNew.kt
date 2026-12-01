package com.akashicrecords.journaux

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.OffsetMapping
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.input.TransformedText
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import com.akashicrecords.SwipePages
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Poem
import com.akashicrecords.data.Recueil
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.format.DateTimeFormatter
import java.util.Locale

// Poésie in the new look (« Style de l'app » = Nouveau; Classique = PoetryJournal.kt): an ivory page where the
// poem is the hero, set in the section's serif. Same features as the classic screens: search, recueil chips (and
// swipe between them), new recueil, new poem; an open poem swipes through its recueil, with its title, recueil,
// text with per-letter bold / italic (shared with the PC), alignment and size of the phone's own layout (or back
// to the PC's), tags, observations, delete. The formatting row (« Forme ») and the ‹ Poèmes › bar sit at the foot,
// in the layout below the poem (above the keyboard when it is open).

private val POEM_DAY = DateTimeFormatter.ofPattern("d MMM yyyy", Locale.FRENCH)

private fun poemDate(p: Poem): String = datePart(p.CreatedAt)?.format(POEM_DAY) ?: ""

@Composable
internal fun PoetryJournalNew(db: AkashicDatabase, initialOpen: Int?) {
    val scope = rememberCoroutineScope()
    var poems by remember { mutableStateOf<List<Poem>>(emptyList()) }
    var recueils by remember { mutableStateOf<List<Recueil>>(emptyList()) }
    var search by remember { mutableStateOf("") }
    var recueilFilter by remember { mutableStateOf<Int?>(null) }
    var openId by remember { mutableStateOf(initialOpen) }
    var newRecueil by remember { mutableStateOf(false) }
    var showFormat by remember { mutableStateOf(false) }

    suspend fun reload() {
        withContext(Dispatchers.IO) {
            poems = db.poemDao().getAll()
            recueils = db.recueilDao().getAll()
        }
    }
    LaunchedEffect(Unit) { reload() }

    fun inBook(p: Poem, book: Int?) =
        (book == null || p.RecueilId == book) &&
            (search.isBlank() || listOf(p.Title, p.Text, p.Tags).any { it.contains(search, true) })

    ProvideSectionStyle(PoetryStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val open = openId
        if (open != null) {
            val close = { openId = null; scope.launch { reload() }; Unit }
            BackHandler(onBack = close)
            // An open poem swipes through the poems of ITS recueil (whatever the list filter was), in list order.
            val book = poems.firstOrNull { it.Id == open }?.RecueilId
            val siblings = poems.filter { it.RecueilId == book }.ifEmpty { listOfNotNull(poems.firstOrNull { it.Id == open }) }
            val index = siblings.indexOfFirst { it.Id == open }
            Column(Modifier.fillMaxSize().background(s.page)) {
                Box(Modifier.fillMaxWidth().weight(1f)) {
                    if (index < 0) {
                        key(open) { PoemLoaderNew(db, open, recueils, showFormat, onDeleted = close) }
                    } else {
                        SwipePages(
                            count = siblings.size,
                            page = index,
                            onPageChange = { openId = siblings[it].Id },
                            key = { siblings[it].Id },
                            modifier = Modifier.fillMaxSize(),
                        ) { p -> PoemLoaderNew(db, siblings[p].Id, recueils, showFormat, onDeleted = close) }
                    }
                }
                HorizontalDivider(color = s.divider)
                val prev = siblings.getOrNull(index - 1)
                val next = siblings.getOrNull(index + 1)?.takeIf { index >= 0 }
                Row(Modifier.fillMaxWidth().padding(horizontal = g, vertical = g * 0.5f), verticalAlignment = Alignment.CenterVertically) {
                    TextAction("‹", onClick = { prev?.let { openId = it.Id } }, enabled = prev != null, color = s.inkMuted, size = 18.sp)
                    Spacer(Modifier.weight(1f))
                    TextAction("Poèmes", onClick = close, color = s.inkMuted)
                    Spacer(Modifier.weight(1f))
                    TextAction("Forme", onClick = { showFormat = !showFormat }, color = if (showFormat) s.accentInk else s.inkMuted)
                    Spacer(Modifier.weight(1f))
                    TextAction("›", onClick = { next?.let { openId = it.Id } }, enabled = next != null, color = s.inkMuted, size = 18.sp)
                }
            }
            return@ProvideSectionStyle
        }

        // List pages: "Tous" then one per recueil — the chips and a swipe move between them.
        val books: List<Int?> = listOf<Int?>(null) + recueils.map { it.Id }
        val names = recueils.associate { it.Id to it.Title }
        Column(Modifier.fillMaxSize().background(s.page)) {
            Row(
                Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.base.gutter, top = s.base.titleTop),
                verticalAlignment = Alignment.Bottom,
            ) {
                SectionTitle("Poésie", Modifier.weight(1f))
                Text(
                    if (poems.size == 1) "1 poème" else "${poems.size} poèmes",
                    style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                    modifier = Modifier.padding(bottom = g),
                )
            }
            Spacer(Modifier.height(g * 2))
            TokenTextField(search, { search = it }, placeholder = "Rechercher dans les poèmes", singleLine = true, modifier = Modifier.padding(horizontal = s.base.gutter))
            Spacer(Modifier.height(g * 1.5f))
            Row(Modifier.padding(horizontal = s.base.gutter), horizontalArrangement = Arrangement.spacedBy(g)) {
                PillButton("+ Nouveau poème", onClick = {
                    scope.launch {
                        val id = withContext(Dispatchers.IO) {
                            db.poemDao().add(
                                Poem(
                                    RecueilId = recueilFilter, Title = "Sans titre", Text = "", Tags = "", ImagePath = null,
                                    CreatedAt = nowIso(), TextAlignment = "Left", Margin = 0.0, FontSize = 19.0,
                                    FontFamily = "Georgia", Bold = false, Italic = true, RichContent = "", EditorWidth = 900.0,
                                ),
                            ).toInt()
                        }
                        reload()
                        search = ""
                        openId = id
                    }
                })
                PillButton("+ Recueil", onClick = { newRecueil = true }, primary = false)
            }
            if (recueils.isNotEmpty()) {
                Spacer(Modifier.height(g * 1.5f))
                Row(
                    Modifier.horizontalScroll(rememberScrollState()).padding(horizontal = s.base.gutter),
                    horizontalArrangement = Arrangement.spacedBy(g * 0.75f),
                ) {
                    PillChip("Tous", selected = recueilFilter == null, onClick = { recueilFilter = null })
                    recueils.forEach { r ->
                        PillChip(r.Title, selected = recueilFilter == r.Id, onClick = { recueilFilter = if (recueilFilter == r.Id) null else r.Id })
                    }
                }
            }
            Spacer(Modifier.height(g))
            SwipePages(
                count = books.size,
                page = books.indexOf(recueilFilter).coerceAtLeast(0),
                onPageChange = { recueilFilter = books[it] },
                modifier = Modifier.fillMaxWidth().weight(1f),
            ) { page ->
                val shown = poems.filter { inBook(it, books[page]) }
                LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(vertical = g)) {
                    if (shown.isEmpty()) item {
                        Text(
                            if (poems.isEmpty()) "Aucun poème. « + Nouveau poème » pour en écrire un."
                            else if (search.isBlank()) "Aucun poème dans ce recueil." else "Aucun résultat.",
                            style = s.bodyText(s.inkMuted),
                            modifier = Modifier.padding(horizontal = s.pageInsetStart, vertical = g),
                        )
                    }
                    items(shown, key = { it.Id }) { p ->
                        Column(
                            Modifier.fillMaxWidth().clickable { openId = p.Id }
                                .padding(horizontal = s.pageInsetStart, vertical = g * 1.25f),
                        ) {
                            Text(
                                p.Title.ifBlank { "Sans titre" },
                                style = s.displayText(20.sp, italic = true),
                                maxLines = 2, overflow = TextOverflow.Ellipsis,
                            )
                            val first = p.Text.lineSequence().firstOrNull { it.isNotBlank() }
                            val sub = listOfNotNull(p.RecueilId?.let { names[it] }, poemDate(p).ifEmpty { null }, first).joinToString(" · ")
                            if (sub.isNotEmpty()) Text(
                                sub,
                                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                                maxLines = 1, overflow = TextOverflow.Ellipsis,
                            )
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
}

@Composable
private fun PoemLoaderNew(db: AkashicDatabase, id: Int, recueils: List<Recueil>, showFormat: Boolean, onDeleted: () -> Unit) {
    var poem by remember { mutableStateOf<Poem?>(null) }
    LaunchedEffect(id) {
        awaitPendingWrites()
        poem = withContext(Dispatchers.IO) { db.poemDao().getById(id) }
    }
    poem?.let { PoemPageNew(db, it, recueils, showFormat, onDeleted) }
}

@Composable
private fun PoemPageNew(db: AkashicDatabase, original: Poem, recueils: List<Recueil>, showFormat: Boolean, onDeleted: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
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

    AutoSave(p) { v -> withContext(Dispatchers.IO) { db.poemDao().update(v) } }

    val look = p.look()
    val align = when (look.align) {
        "Center" -> TextAlign.Center
        "Right" -> TextAlign.Right
        "Justify" -> TextAlign.Justify
        else -> TextAlign.Left
    }
    // The poem's own choice of a serif or a sans is kept: the section's serif, or the body sans.
    val serif = !p.FontFamily.contains("sans", ignoreCase = true) && !p.FontFamily.contains("segoe", ignoreCase = true)
    val poemStyle = TextStyle(
        color = s.inkSoft,
        fontFamily = if (serif) s.display else s.base.body,
        fontStyle = if (look.italic) FontStyle.Italic else FontStyle.Normal,
        fontWeight = if (look.bold) FontWeight.Bold else FontWeight.Normal,
        fontSize = (look.fontSize * 0.9).coerceIn(12.0, 32.0).sp,
        lineHeight = (look.fontSize * 1.5).coerceIn(18.0, 48.0).sp,
        textAlign = align,
    )

    Column(Modifier.fillMaxSize()) {
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = s.pageInsetStart)) {
            Spacer(Modifier.height(s.base.titleTop + g))
            Kicker(listOf("Poésie", poemDate(p)).filter { it.isNotEmpty() }.joinToString(" · "), color = s.inkFaint)
            Spacer(Modifier.height(g * 0.75f))
            BasicTextField(
                value = p.Title,
                onValueChange = { p = p.copy(Title = it) },
                textStyle = s.displayText(s.base.titleSize).copy(fontWeight = FontWeight.SemiBold, lineHeight = 1.15.em),
                cursorBrush = SolidColor(s.accentInk),
                modifier = Modifier.fillMaxWidth(),
            )
            Box {
                TextAction(
                    "Recueil : " + (recueils.firstOrNull { it.Id == p.RecueilId }?.Title ?: "aucun") + " ▾",
                    onClick = { recueilMenu = true },
                    color = s.inkMuted, size = s.base.smallSize,
                    modifier = Modifier.offset(x = -g),
                )
                DropdownMenu(expanded = recueilMenu, onDismissRequest = { recueilMenu = false }) {
                    DropdownMenuItem(text = { Text("Aucun") }, onClick = { p = p.copy(RecueilId = null); recueilMenu = false })
                    recueils.forEach { r ->
                        DropdownMenuItem(text = { Text(r.Title) }, onClick = { p = p.copy(RecueilId = r.Id); recueilMenu = false })
                    }
                }
            }
            Spacer(Modifier.height(g * 1.5f))
            BasicTextField(
                value = field,
                onValueChange = { v ->
                    field = v
                    if (v.text != rich.text) setRich(rich.edited(v.text))
                },
                textStyle = poemStyle,
                cursorBrush = SolidColor(s.accentInk),
                // Draws the per-letter bold / italic over the plain text (same letters, so offsets map 1:1).
                visualTransformation = remember(rich) { val r = rich; VisualTransformation { t -> TransformedText(r.annotate(t.text), OffsetMapping.Identity) } },
                modifier = Modifier.fillMaxWidth().heightIn(min = g * 40),
                decorationBox = { inner ->
                    if (field.text.isEmpty()) Text("Écrire…", style = poemStyle.copy(color = s.inkFaint))
                    inner()
                },
            )
            Spacer(Modifier.height(g * 3))
            TokenTextField(p.Tags, { p = p.copy(Tags = it) }, label = "Tags", singleLine = true)
            StyledObservations(rememberObservations(db, "Poem", p.Id))
            Spacer(Modifier.height(g * 2))
            TextAction("Supprimer le poème", onClick = { confirm = true }, color = s.inkMuted, modifier = Modifier.offset(x = -g))
            Spacer(Modifier.height(g * 3))
        }
        if (showFormat) {
            // Formatting row, below the poem and above the keyboard, so B / I stay reachable while letters are selected.
            HorizontalDivider(color = s.divider)
            Row(
                Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = g * 2, vertical = g),
                horizontalArrangement = Arrangement.spacedBy(g * 0.75f),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                listOf("Left" to "⇤", "Center" to "≡", "Right" to "⇥", "Justify" to "☰").forEach { (key, glyph) ->
                    PillChip(glyph, selected = look.align == key, onClick = { p = p.withMobileAlign(key) })
                }
                // B / I: on the selected letters when there is a selection (shared with the PC), else on the whole poem.
                val sel = field.selection
                val italicOn = if (sel.collapsed) look.italic else rich.isOn(sel.start, sel.end, bold = false, baseline = look.italic)
                val boldOn = if (sel.collapsed) look.bold else rich.isOn(sel.start, sel.end, bold = true, baseline = look.bold)
                PillChip("I", selected = italicOn, onClick = {
                    if (sel.collapsed) p = p.withMobileItalic(!look.italic)
                    else setRich(rich.toggled(sel.start, sel.end, bold = false, baseline = look.italic))
                })
                PillChip("B", selected = boldOn, onClick = {
                    if (sel.collapsed) p = p.withMobileBold(!look.bold)
                    else setRich(rich.toggled(sel.start, sel.end, bold = true, baseline = look.bold))
                })
                TextAction("A−", onClick = { p = p.withMobileSize((look.fontSize - 1).coerceAtLeast(12.0)) }, color = s.inkSoft)
                TextAction("A+", onClick = { p = p.withMobileSize((look.fontSize + 1).coerceAtMost(36.0)) }, color = s.inkSoft)
                // Only once the phone has its own layout: back to the PC one, to start over.
                if (look.ownLayout) TextAction("Reprendre celle du PC", onClick = { p = p.withPcLayout() }, size = s.base.smallSize)
            }
        }
    }

    if (confirm) {
        ConfirmDelete("« ${p.Title} »", onConfirm = {
            AppScope.launch {
                db.poemDao().deleteById(p.Id)
                withContext(Dispatchers.Main) { onDeleted() }
            }
        }, onDismiss = { confirm = false })
    }
}
