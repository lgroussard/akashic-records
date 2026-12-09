package com.akashicrecords.journaux

import com.akashicrecords.sortedByFrench
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ArtisticProject
import com.akashicrecords.data.Observation
import com.akashicrecords.data.Reference
import com.akashicrecords.media.LocalImage
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.format.DateTimeFormatter
import java.util.Locale

// Archive artistique in the new look (« Style de l'app » = Nouveau; Classique = CanvasViewer.kt): a studio wall at
// night (designed dark, the same in both « Thème » modes). Same features as the classic screens: projects (new
// ones made here), each opening its canvas (CanvasEditor, drawn with the section's colours: same tools in the bar
// above it, nothing over it) or its « Fil », now a timeline from the most recent to the oldest, each card saying
// what kind of item it is about and opening it; « + Relier une observation ».

private val FIL_DAY = DateTimeFormatter.ofPattern("d MMM yyyy", Locale.FRENCH)

@Composable
internal fun ArtisticJournalNew(db: AkashicDatabase, onOpenItem: (String, Int, Int?) -> Unit, openProjectId: Int? = null) {
    var projects by remember { mutableStateOf<List<ArtisticProject>>(emptyList()) }
    var counts by remember { mutableStateOf<Map<Int, Int>>(emptyMap()) }
    var filCounts by remember { mutableStateOf<Map<Int, Int>>(emptyMap()) }
    var open by remember { mutableStateOf<ArtisticProject?>(null) }
    // Opened on a given project (search, a link): read once, the list stays behind it.
    LaunchedEffect(openProjectId) { openProjectId?.let { id -> withContext(Dispatchers.IO) { db.artisticProjectDao().getById(id) }?.let { open = it } } }
    var naming by remember { mutableStateOf(false) }
    var newTitle by remember { mutableStateOf("") }
    var refresh by remember { mutableIntStateOf(0) }
    val scope = rememberCoroutineScope()
    LaunchedEffect(db, refresh) {
        withContext(Dispatchers.IO) {
            projects = db.artisticProjectDao().getAll().sortedByFrench { it.Title }
            counts = projects.associate { it.Id to db.canvasElementDao().forProject(it.Id).size }
            filCounts = projects.associate { it.Id to db.referenceDao().forProject(it.Id).map { r -> r.ObservationId }.distinct().size }
        }
    }
    ProvideSectionStyle(ArtStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        open?.let { p ->
            CanvasPageNew(db, p, onBack = { open = null; refresh++ }, onOpenItem = onOpenItem, onRenamed = { open = it })
            return@ProvideSectionStyle
        }
        LazyColumn(Modifier.fillMaxSize().background(s.page), contentPadding = PaddingValues(bottom = g * 3)) {
            item {
                Row(
                    Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.base.gutter, top = s.base.titleTop),
                    verticalAlignment = Alignment.Bottom,
                ) {
                    SectionTitle("Archive artistique", Modifier.weight(1f))
                    Text(
                        if (projects.size == 1) "1 projet" else "${projects.size} projets",
                        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                        modifier = Modifier.padding(bottom = g),
                    )
                }
                Spacer(Modifier.height(g * 2))
                if (naming) {
                    Row(Modifier.fillMaxWidth().padding(horizontal = s.base.gutter), verticalAlignment = Alignment.CenterVertically) {
                        TokenTextField(newTitle, { newTitle = it }, placeholder = "Titre du projet", singleLine = true, modifier = Modifier.weight(1f))
                        Spacer(Modifier.width(g))
                        PillButton("Créer", onClick = {
                            val t = newTitle.trim()
                            if (t.isNotEmpty()) scope.launch {
                                val id = withContext(Dispatchers.IO) { db.artisticProjectDao().add(ArtisticProject(Title = t, CreatedAt = nowIso())).toInt() }
                                naming = false; newTitle = ""
                                open = ArtisticProject(Id = id, Title = t, CreatedAt = nowIso())
                            }
                        })
                        TextAction("✕", onClick = { naming = false; newTitle = "" }, color = s.inkMuted)
                    }
                } else {
                    PillButton("+ Nouveau projet", onClick = { naming = true }, modifier = Modifier.padding(horizontal = s.base.gutter))
                }
                Spacer(Modifier.height(g * 2))
            }
            if (projects.isEmpty()) item {
                Text("Aucun projet artistique pour l'instant.", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(horizontal = s.pageInsetStart))
            }
            items(projects, key = { it.Id }) { p ->
                Column(
                    Modifier.fillMaxWidth().padding(horizontal = g * 2, vertical = g * 0.75f)
                        .styleOutline(s, s.cardShape).clip(s.cardShape).background(s.card)
                        .clickable { open = p }.padding(horizontal = g * 2, vertical = g * 1.75f),
                ) {
                    Text(
                        p.Title.uppercase(),
                        style = s.displayText(22.sp, color = s.accentInk).copy(fontWeight = FontWeight.Bold, letterSpacing = 0.02.em),
                        maxLines = 2, overflow = TextOverflow.Ellipsis,
                    )
                    Spacer(Modifier.height(g * 0.5f))
                    Text(
                        "${counts[p.Id] ?: 0} élément(s) sur la toile · ${filCounts[p.Id] ?: 0} dans le fil",
                        style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted),
                    )
                }
            }
        }
    }
}

@Composable
private fun CanvasPageNew(db: AkashicDatabase, project: ArtisticProject, onBack: () -> Unit, onOpenItem: (String, Int, Int?) -> Unit, onRenamed: (ArtisticProject) -> Unit) {
    BackHandler(onBack = onBack)
    val s = LocalSectionStyle.current
    val g = s.base.grid
    var fil by rememberSaveable(project.Id) { mutableStateOf(false) }
    var renaming by remember { mutableStateOf(false) }
    if (renaming) RenameProjectDialog(db, project, onDismiss = { renaming = false }, onRenamed = onRenamed)
    Column(Modifier.fillMaxSize().background(s.page)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            TextAction("‹ Projets", onClick = onBack, color = s.inkMuted, modifier = Modifier.padding(start = g, top = g * 0.5f))
            Spacer(Modifier.weight(1f))
            TextAction("Renommer", onClick = { renaming = true }, color = s.inkMuted, modifier = Modifier.padding(end = g, top = g * 0.5f))
            TextAction("Supprimer", onClick = { deleteProject(db, project, onBack) }, color = s.inkMuted, modifier = Modifier.padding(end = g, top = g * 0.5f))
        }
        Row(Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = g * 2), verticalAlignment = Alignment.CenterVertically) {
            Text(
                project.Title.uppercase(),
                style = s.displayText(28.sp, color = s.accentInk).copy(fontWeight = FontWeight.Bold),
                maxLines = 1, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f),
            )
            @Composable
            fun Segment(label: String, on: Boolean, onClick: () -> Unit) = Text(
                label,
                style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = if (on) FontWeight.SemiBold else FontWeight.Normal, color = if (on) s.ink else s.inkFaint),
                modifier = Modifier.clip(s.pillShape).background(if (on) s.pageAlt else s.page).clickable(onClick = onClick)
                    .padding(horizontal = g * 1.5f, vertical = g * 0.75f),
            )
            Segment("Fil", fil) { fil = true }
            Segment("Tableau", !fil) { fil = false }
        }
        Text(
            if (fil) "Le fil du projet, du plus récent au plus ancien" else "Un doigt déplace la toile, deux doigts zooment",
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkFaint),
            modifier = Modifier.padding(start = s.pageInsetStart, end = g * 2, top = g * 0.5f, bottom = g),
        )
        if (fil) FilTimeline(db, project, onOpenItem)
        else CanvasEditor(
            db, project, onOpenItem,
            look = CanvasLook(
                canvas = s.page,
                element = s.pageAlt,
                note = s.swatches.firstOrNull() ?: s.card,
                noteInk = s.deep,
                noteSize = 14.sp,
                elementInk = s.ink,
                border = s.outline,
                accent = s.accent,
                accent2 = s.ink,
                muted = s.inkMuted,
                handleInk = s.onAccent,
                tool = s.inkMuted,
                toolDisabled = s.inkFaint.copy(alpha = 0.5f),
            ),
        )
    }
}

private data class FilEntry(val observation: Observation, val owner: ObservationOwner)

/** The fil as a timeline: a line down the left, a dot per entry (the newest lit), its date and kind, then the card. */
@Composable
private fun FilTimeline(db: AkashicDatabase, project: ArtisticProject, onOpenItem: (String, Int, Int?) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    var entries by remember { mutableStateOf<List<FilEntry>?>(null) }
    var picking by remember { mutableStateOf(false) }
    var refresh by remember { mutableIntStateOf(0) }
    val scope = rememberCoroutineScope()
    LaunchedEffect(project.Id, refresh) {
        entries = withContext(Dispatchers.IO) {
            db.referenceDao().forProject(project.Id).map { it.ObservationId }.distinct()
                .mapNotNull { db.observationDao().getById(it) }
                .sortedWith(compareByDescending<Observation> { it.CreatedAt }.thenByDescending { it.Id })
                .map { FilEntry(it, ownerOf(db, it)) }
        }
    }
    val all = entries ?: return
    if (picking) ObservationPicker(db, exclude = all.map { it.observation.Id }.toSet(), onDismiss = { picking = false }) { o ->
        picking = false
        scope.launch {
            withContext(Dispatchers.IO) {
                if (db.referenceDao().forProject(project.Id).none { it.ObservationId == o.Id })
                    db.referenceDao().add(Reference(ObservationId = o.Id, ProjectId = project.Id))
            }
            refresh++
        }
    }
    val kinds = OWNER_GROUPS.toMap()
    val paper = s.swatches.firstOrNull() ?: s.card
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = g * 3)) {
        item(key = "link") {
            TextAction("+ Relier une observation", onClick = { picking = true }, modifier = Modifier.padding(start = g * 1.5f))
        }
        if (all.isEmpty()) item(key = "empty") {
            Text("Rien dans le fil de ce projet.", style = s.bodyText(s.inkMuted), modifier = Modifier.padding(horizontal = s.pageInsetStart, vertical = g))
        }
        itemsIndexed(all, key = { _, e -> e.observation.Id }) { i, entry ->
            val o = entry.observation
            val owner = entry.owner
            val first = i == 0
            val last = i == all.lastIndex
            Row(Modifier.fillMaxWidth().height(IntrinsicSize.Min)) {
                Box(
                    Modifier.width(g * 5).fillMaxHeight().drawBehind {
                        val x = 26.dp.toPx()
                        val dotY = 10.dp.toPx()
                        drawLine(s.rule, Offset(x, if (first) dotY else 0f), Offset(x, if (last) dotY else size.height), strokeWidth = 1.dp.toPx())
                        drawCircle(if (first) s.accent else s.deepMuted, radius = 4.5.dp.toPx(), center = Offset(x, dotY))
                    },
                )
                Column(Modifier.weight(1f).padding(end = g * 2.25f, bottom = g * 1.75f)) {
                    val date = datePart(o.CreatedAt)?.format(FIL_DAY)
                    Text(
                        listOfNotNull(date, kinds[owner.kind] ?: "Autres").joinToString(" · "),
                        style = TextStyle(fontFamily = s.base.body, fontSize = 12.sp, color = s.inkFaint),
                        modifier = Modifier.padding(top = g * 0.5f),
                    )
                    Spacer(Modifier.height(g * 0.75f))
                    Column(Modifier.fillMaxWidth().clickable { onOpenItem(owner.kind, owner.id, owner.category) }) {
                        if (owner.imagePath != null) {
                            LocalImage(owner.imagePath, Modifier.fillMaxWidth().height(g * 21), maxSide = 900)
                        }
                        Column(Modifier.fillMaxWidth().background(paper).padding(g * 1.75f)) {
                            Text(
                                owner.title, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.deepMuted),
                                maxLines = 1, overflow = TextOverflow.Ellipsis,
                            )
                            if (o.Subject.isNotBlank()) Text(o.Subject, style = s.bodyText(s.deep).copy(fontWeight = FontWeight.SemiBold))
                            Text(o.Content, style = s.bodyText(s.deep), maxLines = 8, overflow = TextOverflow.Ellipsis)
                        }
                    }
                }
            }
        }
    }
}
