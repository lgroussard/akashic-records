package com.akashicrecords.journaux

import com.akashicrecords.sortedByFrench
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.ArtisticProject
import com.akashicrecords.data.Observation
import com.akashicrecords.data.Reference
import com.akashicrecords.media.LocalImage
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// Journaux → Archive artistique on the phone: the projects as cards (new ones made here too), each opening its
// canvas — notes, images, observation references and the arrows between them, editable as on the PC (CanvasEditor)
// — and its « Fil »: everything it references, as a list. [onOpenItem] (kind, id, Collections category) opens the
// item a card is about.
@Composable
internal fun ArtisticJournal(db: AkashicDatabase, onOpenItem: (String, Int, Int?) -> Unit = { _, _, _ -> }, openProjectId: Int? = null) {
    if (com.akashicrecords.style.isNewLook()) ArtisticJournalNew(db, onOpenItem, openProjectId) else ArtisticJournalClassic(db, onOpenItem, openProjectId)
}

@Composable
private fun ArtisticJournalClassic(db: AkashicDatabase, onOpenItem: (String, Int, Int?) -> Unit, openProjectId: Int? = null) {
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
    open?.let { p -> CanvasPage(db, p, onBack = { open = null; refresh++ }, onOpenItem = onOpenItem, onRenamed = { open = it }); return }

    LazyColumn(Modifier.fillMaxSize()) {
        item {
            if (naming) {
                Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                    OutlinedTextField(
                        value = newTitle, onValueChange = { newTitle = it }, singleLine = true,
                        placeholder = { Text("Titre du projet") }, modifier = Modifier.weight(1f),
                    )
                    TextButton(onClick = {
                        val t = newTitle.trim()
                        if (t.isNotEmpty()) scope.launch {
                            val id = withContext(Dispatchers.IO) { db.artisticProjectDao().add(ArtisticProject(Title = t, CreatedAt = nowIso())).toInt() }
                            naming = false; newTitle = ""
                            open = ArtisticProject(Id = id, Title = t, CreatedAt = nowIso())
                        }
                    }) { Text("Créer") }
                    TextButton(onClick = { naming = false; newTitle = "" }) { Text("✕") }
                }
            } else {
                TextButton(onClick = { naming = true }, modifier = Modifier.padding(horizontal = 4.dp)) { Text("+ Nouveau projet") }
            }
        }
        if (projects.isEmpty()) item {
            Text("Aucun projet artistique pour l'instant.", color = Palette.TextMuted, modifier = Modifier.padding(16.dp))
        }
        items(projects, key = { it.Id }) { p ->
            Column(
                Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 5.dp).clip(RoundedCornerShape(12.dp))
                    .background(Palette.Surface1).clickable { open = p }.padding(14.dp),
            ) {
                Text(p.Title, fontSize = 16.sp, fontWeight = FontWeight.SemiBold)
                Text("${counts[p.Id] ?: 0} élément(s) sur la toile · ${filCounts[p.Id] ?: 0} dans le fil", fontSize = 12.sp, color = Palette.TextMuted)
            }
        }
    }
}

private data class FilCard(val observation: Observation, val owner: ObservationOwner)

// The « Fil » of a project: every observation it references (Reference rows, whether or not the observation also
// sits on the canvas), grouped by the kind of item it is about, newest first. « + Relier une observation » adds one
// to the fil only (no box on the canvas), as the PC's Fil does. A card opens its item.
@Composable
private fun FilList(db: AkashicDatabase, project: ArtisticProject, onOpenItem: (String, Int, Int?) -> Unit) {
    var cards by remember { mutableStateOf<List<FilCard>?>(null) }
    var picking by remember { mutableStateOf(false) }
    var refresh by remember { mutableIntStateOf(0) }
    val scope = rememberCoroutineScope()
    LaunchedEffect(project.Id, refresh) {
        cards = withContext(Dispatchers.IO) {
            db.referenceDao().forProject(project.Id).map { it.ObservationId }.distinct()
                .mapNotNull { db.observationDao().getById(it) }
                .sortedWith(compareByDescending<Observation> { it.CreatedAt }.thenByDescending { it.Id })
                .map { FilCard(it, ownerOf(db, it)) }
        }
    }
    val all = cards ?: return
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
    val known = OWNER_GROUPS.map { it.first }
    val groups = OWNER_GROUPS.map { (kind, header) -> header to all.filter { it.owner.kind == kind } } +
        ("Autres" to all.filter { it.owner.kind !in known })
    LazyColumn(Modifier.fillMaxSize()) {
        item(key = "link") {
            TextButton(onClick = { picking = true }, modifier = Modifier.padding(horizontal = 4.dp)) { Text("+ Relier une observation") }
        }
        if (all.isEmpty()) item(key = "empty") {
            Text("Rien dans le fil de ce projet.", color = Palette.TextMuted, modifier = Modifier.padding(16.dp))
        }
        groups.filter { it.second.isNotEmpty() }.forEach { (header, group) ->
            item(key = header) {
                Text(
                    "${header.uppercase()} · ${group.size}", fontSize = 11.sp, color = Palette.TextFaint, fontWeight = FontWeight.Bold,
                    modifier = Modifier.padding(start = 14.dp, top = 12.dp, bottom = 2.dp),
                )
            }
            items(group, key = { it.observation.Id }) { card ->
                val o = card.observation
                Row(
                    Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 4.dp).clip(RoundedCornerShape(10.dp))
                        .background(Palette.Surface1).clickable { onOpenItem(card.owner.kind, card.owner.id, card.owner.category) }.padding(10.dp),
                ) {
                    if (card.owner.imagePath != null) {
                        LocalImage(card.owner.imagePath, Modifier.size(52.dp).clip(RoundedCornerShape(6.dp)), maxSide = 200)
                        Spacer(Modifier.width(10.dp))
                    }
                    Column(Modifier.weight(1f)) {
                        Text(card.owner.title, fontSize = 12.sp, color = Palette.Accent, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        if (o.Subject.isNotBlank()) Text(o.Subject, fontWeight = FontWeight.SemiBold)
                        Text(o.Content, fontSize = 14.sp, color = Palette.TextMuted, maxLines = 8, overflow = TextOverflow.Ellipsis)
                        datePart(o.CreatedAt)?.let { Text(frenchDate(it), fontSize = 10.sp, color = Palette.TextFaint, modifier = Modifier.padding(top = 2.dp)) }
                    }
                }
            }
        }
        item { Spacer(Modifier.height(24.dp)) }
    }
}

@Composable
private fun CanvasPage(db: AkashicDatabase, project: ArtisticProject, onBack: () -> Unit, onOpenItem: (String, Int, Int?) -> Unit, onRenamed: (ArtisticProject) -> Unit) {
    BackHandler(onBack = onBack)
    var fil by rememberSaveable(project.Id) { mutableStateOf(false) }
    var renaming by remember { mutableStateOf(false) }
    if (renaming) RenameProjectDialog(db, project, onDismiss = { renaming = false }, onRenamed = onRenamed)
    Column(Modifier.fillMaxSize()) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = onBack) { Text("← Projets") }
            Text(project.Title, fontSize = 15.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
            TextButton(onClick = { renaming = true }) { Text("Renommer", color = Palette.TextMuted) }
            TextButton(onClick = { deleteProject(db, project, onBack) }) { Text("Supprimer", color = Palette.TextMuted) }
        }
        Row(Modifier.padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            FilterChip(selected = !fil, onClick = { fil = false }, label = { Text("Tableau") })
            Spacer(Modifier.width(6.dp))
            FilterChip(selected = fil, onClick = { fil = true }, label = { Text("Fil") })
        }
        if (fil) FilList(db, project, onOpenItem) else CanvasEditor(db, project, onOpenItem)
    }
}

/** « Renommer » a project (both looks): the new title is written at once and handed back to the page. */
@Composable
internal fun RenameProjectDialog(db: AkashicDatabase, project: ArtisticProject, onDismiss: () -> Unit, onRenamed: (ArtisticProject) -> Unit) {
    var title by remember(project.Id) { mutableStateOf(project.Title) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Renommer le projet") },
        text = { OutlinedTextField(title, { title = it }, singleLine = true, modifier = Modifier.fillMaxWidth()) },
        confirmButton = {
            TextButton(onClick = {
                val t = title.trim()
                if (t.isNotEmpty() && t != project.Title) {
                    val renamed = project.copy(Title = t)
                    AppScope.launch { db.artisticProjectDao().update(renamed) } // outlives the dialog closing below
                    onRenamed(renamed)
                }
                onDismiss()
            }, enabled = title.isNotBlank()) { Text("Renommer") }
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
    )
}

/**
 * « Supprimer » a project (both looks): to the Akashic bin with its canvas untouched (schema v22); the bottom bar then
 * offers « Annuler » for a few seconds, and the bin keeps it 30 days.
 */
internal fun deleteProject(db: AkashicDatabase, project: ArtisticProject, onGone: () -> Unit) {
    AppScope.launch {
        com.akashicrecords.corbeille.BinUndo.put(db, "ArtisticProject", project.Id)
        withContext(Dispatchers.Main) { onGone() } // back to the list once the project has left it
    }
}
