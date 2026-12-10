package com.akashicrecords.journaux

import com.akashicrecords.containsFolded
import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import com.akashicrecords.sortedByFrench
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.takeOrElse
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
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
import androidx.compose.runtime.saveable.rememberSaveable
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

// Poésie in the new look (« Style de l'app » = Nouveau; Classique = PoetryJournal.kt), « Encre de nuit »: a night
// manuscript where the poem is the hero, in the section's serif, and what is « written in the margin » (the date, the
// recueil, observations, tags) is in the section's hand ([SectionStyle.hand]), below the poem, never over it. Same features as the classic screens: search, recueil chips (and
// swipe between them), new recueil, new poem; an open poem swipes through its recueil, with its title, recueil,
// text with per-letter bold / italic (shared with the PC), alignment and size of the phone's own layout (or back
// to the PC's), tags, observations, delete. The formatting row (« Forme ») and the ‹ Poèmes › bar sit at the foot,
// in the layout below the poem (above the keyboard when it is open).

private val POEM_DAY = DateTimeFormatter.ofPattern("d MMM", Locale.FRENCH)
private val POEM_DAY_LONG = DateTimeFormatter.ofPattern("d MMMM yyyy", Locale.FRENCH)

private fun poemDate(p: Poem): String = datePart(p.CreatedAt)?.format(POEM_DAY) ?: ""
private fun poemDateLong(p: Poem): String = datePart(p.CreatedAt)?.format(POEM_DAY_LONG)?.let { "le $it" } ?: ""
private fun shortDate(iso: String): String = datePart(iso)?.format(POEM_DAY) ?: ""

/** Text « written by hand » in the section's hand (the body font when the section has none). */
private fun SectionStyle.handText(size: TextUnit, color: Color) =
    TextStyle(fontFamily = hand ?: base.body, fontSize = size, color = color)

/** The gold pen stroke under a title. */
@Composable
private fun PenStroke(width: Dp, color: Color) {
    Canvas(Modifier.width(width).height(14.dp)) {
        val w = size.width
        val h = size.height
        val path = Path().apply {
            moveTo(3f, h * 0.64f)
            cubicTo(w * 0.25f, h * 0.14f, w * 0.55f, h * 0.93f, w - 3f, h * 0.36f)
        }
        drawPath(path, color.copy(alpha = 0.9f), style = Stroke(width = 2.6.dp.toPx(), cap = StrokeCap.Round))
    }
}

@Composable
internal fun PoetryJournalNew(db: AkashicDatabase, initialOpen: Int?) {
    val scope = rememberCoroutineScope()
    var poems by remember { mutableStateOf<List<Poem>>(emptyList()) }
    var recueils by remember { mutableStateOf<List<Recueil>>(emptyList()) }
    var search by rememberSaveable { mutableStateOf("") }
    var recueilFilter by rememberSaveable { mutableStateOf<Int?>(null) }
    var byDate by rememberSaveable { mutableStateOf(false) } // « Par date »: the poems in the order they were written
    var openId by rememberSaveable { mutableStateOf(initialOpen) }
    var newRecueil by remember { mutableStateOf(false) }
    // The poem « + Nouveau poème » just created: removed if left as it came (see dropPoemIfUntouched).
    var fresh by rememberSaveable { mutableStateOf<Int?>(null) }
    com.akashicrecords.collections.DropUntouchedOnLeave({ fresh }) { dropPoemIfUntouched(db, it) }
    var showFormat by remember { mutableStateOf(false) }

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
    LaunchedEffect(openId) {
        val f = fresh ?: return@LaunchedEffect
        if (openId == f) return@LaunchedEffect
        fresh = null
        dropPoemIfUntouched(db, f)
        reload()
    }

    fun inBook(p: Poem, book: Int?) =
        (book == null || p.RecueilId == book) &&
            (search.isBlank() || listOf(p.Title, p.Text, p.Tags).any { it.containsFolded(search) })

    ProvideSectionStyle(PoetryStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        val open = openId
        if (open != null) {
            val close = { openId = null; scope.launch { reload() }; Unit }
            BackHandler(onBack = close)
            // An open poem swipes through the poems of ITS recueil (whatever the list filter was), in list order.
            val book = poems.firstOrNull { it.Id == open }?.RecueilId
            val siblings = orderPoems(poems.filter { it.RecueilId == book }, byDate).ifEmpty { listOfNotNull(poems.firstOrNull { it.Id == open }) }
            val index = siblings.indexOfFirst { it.Id == open }
            Column(Modifier.fillMaxSize().background(s.page)) {
                Box(Modifier.fillMaxWidth().weight(1f)) {
                    if (index < 0) {
                        key(open) { PoemLoaderNew(db, open, recueils, showFormat, onDeleted = { if (openId == open) close() }) }
                    } else {
                        SwipePages(
                            count = siblings.size,
                            page = index,
                            onPageChange = { openId = siblings[it].Id },
                            key = { siblings[it].Id },
                            modifier = Modifier.fillMaxSize(),
                        ) { p -> val pid = siblings[p].Id; PoemLoaderNew(db, pid, recueils, showFormat, onDeleted = { if (openId == pid) close() }) }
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
                    style = s.handText(18.sp, s.inkMuted),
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
                                    RecueilId = recueilForNewPoem(recueils, recueilFilter), Title = NEW_POEM_TITLE, Text = "", Tags = "", ImagePath = null,
                                    CreatedAt = nowIso(), TextAlignment = "Left", Margin = 0.0, FontSize = 19.0,
                                    FontFamily = "Georgia", Bold = false, Italic = true, RichContent = "", EditorWidth = 900.0,
                                ),
                            ).toInt()
                        }
                        com.akashicrecords.sync.SyncHold.touch("Poem", id) // just created: not sent before a word is in it
                        reload()
                        search = ""
                        fresh = id
                        openId = id
                    }
                })
                PillButton("+ Recueil", onClick = { newRecueil = true }, primary = false)
            }
            if (recueils.isNotEmpty()) {
                Spacer(Modifier.height(g * 1.5f))
                val chipRow = rememberChipRowState()
                Row(
                    Modifier.chipRowScroll(chipRow).padding(horizontal = s.base.gutter),
                    horizontalArrangement = Arrangement.spacedBy(g * 0.75f),
                ) {
                    PillChip("Tous", selected = recueilFilter == null, modifier = Modifier.keepInView(chipRow, recueilFilter == null), onClick = { recueilFilter = null })
                    recueils.forEach { r ->
                        PillChip(r.Title, selected = recueilFilter == r.Id, modifier = Modifier.keepInView(chipRow, recueilFilter == r.Id), onClick = { recueilFilter = if (recueilFilter == r.Id) null else r.Id })
                    }
                    PillChip("Par date", selected = byDate, onClick = { byDate = !byDate })
                }
            }
            Spacer(Modifier.height(g))
            SwipePages(
                count = books.size,
                page = books.indexOf(recueilFilter).coerceAtLeast(0),
                onPageChange = { recueilFilter = books[it] },
                modifier = Modifier.fillMaxWidth().weight(1f),
            ) { page ->
                val shown = orderPoems(poems.filter { inBook(it, books[page]) }, byDate)
                LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(vertical = g)) {
                    if (shown.isEmpty()) item {
                        Text(
                            if (poems.isEmpty()) "Aucun poème. « + Nouveau poème » pour en écrire un."
                            else if (search.isBlank()) "Aucun poème dans ce recueil." else "Aucun résultat.",
                            style = s.bodyText(s.inkMuted),
                            modifier = Modifier.padding(horizontal = s.pageInsetStart, vertical = g),
                        )
                    }
                    // One poem: its title in italic serif with its date by hand in gold, then « Recueil — first line ».
                    items(shown, key = { it.Id }) { p ->
                        Column(
                            Modifier.fillMaxWidth().clickable { openId = p.Id }
                                .padding(horizontal = s.base.gutter),
                        ) {
                            Column(Modifier.fillMaxWidth().padding(vertical = g * 1.25f)) {
                                Row(verticalAlignment = Alignment.Bottom) {
                                    Text(
                                        p.Title.ifBlank { "Sans titre" },
                                        style = s.displayText(22.sp, italic = true).copy(fontWeight = FontWeight.Medium),
                                        maxLines = 1, overflow = TextOverflow.Ellipsis,
                                        modifier = Modifier.weight(1f),
                                    )
                                    val day = poemDate(p)
                                    if (day.isNotEmpty()) Text(day, style = s.handText(18.sp, s.accentInk), modifier = Modifier.padding(start = g))
                                }
                                val first = p.Text.lineSequence().firstOrNull { it.isNotBlank() }
                                val sub = listOfNotNull(p.RecueilId?.let { names[it] }, first).joinToString(" — ")
                                if (sub.isNotEmpty()) Text(
                                    sub,
                                    style = s.displayText(17.sp, italic = true, color = s.inkMuted),
                                    maxLines = 1, overflow = TextOverflow.Ellipsis,
                                )
                            }
                            HorizontalDivider(color = s.divider)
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

internal const val NEW_POEM_TITLE = "Sans titre"

/** A poem just created with « + Nouveau poème » and left as it came (title, no text, tags, picture or observation) is
 * removed once its page has closed, so backing out adds nothing (same as Collections). */
internal suspend fun dropPoemIfUntouched(db: AkashicDatabase, id: Int) {
    awaitPendingWrites()
    withContext(Dispatchers.IO) {
        val p = db.poemDao().getById(id) ?: return@withContext
        val untouched = p.Title == NEW_POEM_TITLE && p.Text.isBlank() && p.Tags.isBlank() && p.ImagePath == null &&
            db.observationDao().forOwner("Poem", id).isEmpty()
        if (untouched) db.poemDao().deleteById(id)
    }
}

@Composable
private fun PoemLoaderNew(db: AkashicDatabase, id: Int, recueils: List<Recueil>, showFormat: Boolean, onDeleted: () -> Unit) {
    var poem by remember { mutableStateOf<Poem?>(null) }
    LaunchedEffect(id) {
        awaitPendingWrites()
        // Gone (left untouched and dropped, or in the bin): the page closes instead of showing nothing to type into.
        poem = withContext(Dispatchers.IO) { db.poemDao().getById(id) } ?: run { onDeleted(); null }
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
    // The poem's own choice of a serif or a sans is kept: the section's serif, or the body sans.
    val serif = !p.FontFamily.contains("sans", ignoreCase = true) && !p.FontFamily.contains("segoe", ignoreCase = true)
    val poemStyle = TextStyle(
        color = s.inkSoft,
        fontFamily = if (serif) s.display else s.base.body,
        fontStyle = if (look.italic) FontStyle.Italic else FontStyle.Normal,
        fontWeight = if (look.bold) FontWeight.Bold else FontWeight.Normal,
        // Cormorant Garamond sets small: a size up from the stored one, so 19 reads like the board's 21.
        fontSize = (look.fontSize * 1.1).coerceIn(14.0, 36.0).sp,
        lineHeight = (look.fontSize * 1.6).coerceIn(20.0, 56.0).sp,
        textAlign = align,
    )

    Column(Modifier.fillMaxSize()) {
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = s.pageInsetStart)) {
            Spacer(Modifier.height(s.base.titleTop))
            // « le 28 novembre 2026 » in gold, and the recueil at the right (« Loire ▾ », its picker), by hand.
            Row(verticalAlignment = Alignment.CenterVertically) {
                // A tap on the date changes it (« écrit le »: CreatedAt, the date picker).
                val context = androidx.compose.ui.platform.LocalContext.current
                Text(
                    poemDateLong(p).ifEmpty { "écrit le …" }, style = s.handText(22.sp, s.accentInk),
                    modifier = Modifier.weight(1f).heightIn(min = MIN_TOUCH).clip(s.pillShape)
                        .clickable { pickWrittenDay(context, p.CreatedAt) { val old = p.CreatedAt; p = p.copy(CreatedAt = it); val v = p; scope.launch { saveWrittenDay(db, v, old) } } }.wrapContentHeight(),
                )
                Box {
                    Text(
                        recueilName(recueils, p.RecueilId) + " ▾",
                        style = s.handText(19.sp, s.inkMuted),
                        maxLines = 1, overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.heightIn(min = MIN_TOUCH).clip(s.pillShape).clickable { recueilMenu = true }.wrapContentHeight().padding(horizontal = g),
                    )
                    DropdownMenu(expanded = recueilMenu, onDismissRequest = { recueilMenu = false }) {
                        recueilChoices(recueils).forEach { (id, title) ->
                            DropdownMenuItem(text = { Text(title) }, onClick = { p = p.copy(RecueilId = id); recueilMenu = false })
                        }
                    }
                }
            }
            Spacer(Modifier.height(g * 0.5f))
            BasicTextField(
                value = p.Title,
                onValueChange = { p = p.copy(Title = it) },
                textStyle = s.displayText(34.sp, italic = true).copy(fontWeight = FontWeight.SemiBold, lineHeight = 1.05.em),
                cursorBrush = SolidColor(s.accentInk),
                modifier = Modifier.fillMaxWidth(),
            )
            Spacer(Modifier.height(g * 0.75f))
            PenStroke(200.dp, s.accent)
            Spacer(Modifier.height(g * 2))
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
            Spacer(Modifier.height(g * 3.5f))
            // « En marge », under the poem in the scroll (the phone's margin): observations in the blue hand with
            // their date, the tags written by hand (editable, comma-separated), then delete. A gold rule at its left.
            val gold = s.accent
            Column(
                Modifier.fillMaxWidth()
                    .drawBehind { drawRect(gold, size = androidx.compose.ui.geometry.Size(2.dp.toPx(), size.height)) }
                    .padding(start = g * 1.75f),
            ) {
                Text("En marge", style = s.handText(22.sp, s.accentInk))
                rememberObservations(db, "Poem", p.Id).forEach { o ->
                    val words = listOf(o.Subject, o.Content).filter { it.isNotBlank() }.joinToString(" : ")
                    Text(words, style = s.handText(19.sp, s.handInk.takeOrElse { s.inkSoft }).copy(lineHeight = 23.sp))
                    val day = shortDate(o.CreatedAt)
                    if (day.isNotEmpty()) Text(day, style = s.handText(18.sp, s.inkMuted), modifier = Modifier.padding(bottom = g))
                }
                Spacer(Modifier.height(g))
                val handStyle = s.handText(19.sp, s.inkMuted)
                BasicTextField(
                    value = p.Tags,
                    onValueChange = { p = p.copy(Tags = it) },
                    textStyle = handStyle,
                    singleLine = true,
                    cursorBrush = SolidColor(s.accentInk),
                    // Shown as « #fleuve  #hiver » while stored as « fleuve, hiver » (the PC's format).
                    visualTransformation = HashTags,
                    modifier = Modifier.fillMaxWidth(),
                    decorationBox = { inner ->
                        if (p.Tags.isEmpty()) Text("+ Tags", style = handStyle.copy(color = s.inkFaint))
                        inner()
                    },
                )
                Spacer(Modifier.height(g))
                TextAction("Supprimer le poème", onClick = { confirm = true }, color = s.inkMuted, size = s.base.smallSize, modifier = Modifier.offset(x = -g))
            }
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
        com.akashicrecords.corbeille.ConfirmToBin("« ${p.Title} »", onConfirm = {
            AppScope.launch {
                com.akashicrecords.corbeille.BinUndo.put(db, "Poem", p.Id)
                withContext(Dispatchers.Main) { onDeleted() }
            }
        }, onDismiss = { confirm = false })
    }
}

/** Tags « fleuve, hiver » shown as written in the margin, « #fleuve  #hiver » (the stored text is unchanged). */
private val HashTags = VisualTransformation { t ->
    val src = t.text
    val out = StringBuilder()
    val o2t = IntArray(src.length + 1)
    var startTag = true
    for (i in src.indices) {
        o2t[i] = out.length
        val c = src[i]
        when {
            c == ',' -> { out.append(' '); startTag = true }
            c == ' ' && startTag -> out.append(' ')
            else -> { if (startTag) out.append('#'); out.append(c); startTag = false }
        }
    }
    o2t[src.length] = out.length
    val t2o = IntArray(out.length + 1)
    var j = 0
    for (k in 0..out.length) {
        while (j < src.length && o2t[j + 1] <= k) j++
        t2o[k] = j
    }
    TransformedText(AnnotatedString(out.toString()), object : OffsetMapping {
        override fun originalToTransformed(offset: Int) = o2t[offset.coerceIn(0, src.length)]
        override fun transformedToOriginal(offset: Int) = t2o[offset.coerceIn(0, out.length)]
    })
}
