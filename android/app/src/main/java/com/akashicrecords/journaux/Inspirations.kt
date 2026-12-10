package com.akashicrecords.journaux

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Inspiration
import com.akashicrecords.data.Inspirations
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * Art › Inspirations on the phone, as the PC's tab (InspirationsView): quotes, memories, ideas, poem sources, « Mon
 * expression », artists to discover, activities, reminders. The kinds as chips with their counts (« Tout » first), a
 * search box and « + Ajouter » in the layout, then the cards. A tap on a card edits it (kind, title, text, author,
 * tags) or puts it in the Akashic bin. A quote shows its text in a serif face with « — Author ». Nouveau: the Art
 * archive's tokens (ArtStyles); Classique: the app's plain colours. Same table as the PC (Inspiration), synced.
 * [openId]: a card to open at once (« Rechercher »).
 */
@Composable
fun InspirationsJournal(db: AkashicDatabase, openId: Int? = null) {
    val scope = rememberCoroutineScope()
    var all by remember { mutableStateOf<List<Inspiration>>(emptyList()) }
    var loaded by remember { mutableStateOf(false) }
    var version by remember { mutableStateOf(0) }
    var kind by remember { mutableStateOf<String?>(null) } // null = « Tout »
    var query by remember { mutableStateOf("") }
    var editing by remember { mutableStateOf<Inspiration?>(null) } // Id 0 = a new one
    var pendingOpen by remember { mutableStateOf(openId) }
    // A sync brought something in: the cards again, once nothing is being typed (an open editor keeps its fields).
    val synced = rememberSyncedWhenIdle()
    LaunchedEffect(version, synced) {
        all = withContext(Dispatchers.IO) { db.inspirationDao().getAll() }
        loaded = true
        pendingOpen?.let { id -> all.firstOrNull { it.Id == id }?.let { editing = it }; pendingOpen = null }
    }
    val shown = all.filter { (kind == null || it.Kind == kind) && Inspirations.matches(query, it.Title, it.Body, it.Author, it.Tags) }
    val chips = listOf<String?>(null) + Inspirations.KINDS
    fun chipLabel(k: String?) = (if (k == null) "Tout" else Inspirations.pluralLabel(k)) + " · " + (if (k == null) all.size else all.count { it.Kind == k })
    val emptyText = when {
        !loaded -> ""
        all.isEmpty() -> "Rien ici pour l'instant. « + Ajouter » garde une citation, un souvenir, une idée, une source de poème…"
        query.isNotBlank() -> "Rien ne contient « ${query.trim()} »."
        else -> "Rien de cette sorte pour l'instant."
    }
    fun newCard() = Inspiration(Kind = kind ?: Inspirations.IDEA, CreatedAt = "", UpdatedAt = "")

    editing?.let { card ->
        InspirationEditor(card, onDismiss = { editing = null }, onSave = { base, saved ->
            editing = null
            scope.launch {
                withContext(Dispatchers.IO) {
                    val now = nowIso()
                    if (saved.Id == 0) db.inspirationDao().add(saved.copy(CreatedAt = now, UpdatedAt = now)) else saveInspirationEdits(db, base, saved, now) // only what was changed, never DeletedAt
                }
                version++
            }
        }, onDelete = {
            editing = null
            scope.launch { com.akashicrecords.corbeille.BinUndo.put(db, "Inspiration", card.Id); version++ }
        })
    }

    if (isNewLook()) ProvideSectionStyle(ArtStyles) {
        val s = LocalSectionStyle.current
        val g = s.base.grid
        LazyColumn(Modifier.fillMaxSize().background(s.page), contentPadding = PaddingValues(start = s.pageInsetStart, end = s.base.gutter, bottom = g * 3)) {
            item(key = "top") {
                Column {
                    Row(Modifier.fillMaxWidth().padding(top = s.base.titleTop, bottom = g), verticalAlignment = Alignment.CenterVertically) {
                        SectionTitle(if (kind == null) "Inspirations" else Inspirations.pluralLabel(kind!!), Modifier.weight(1f))
                        PillButton("+ Ajouter", { editing = newCard() })
                    }
                    Row(Modifier.horizontalScroll(rememberScrollState()).padding(vertical = g / 2), horizontalArrangement = Arrangement.spacedBy(g / 2)) {
                        chips.forEach { k -> PillChip(chipLabel(k), selected = kind == k, onClick = { kind = k }) }
                    }
                    TokenTextField(query, { query = it }, Modifier.padding(top = g, bottom = g * 2), placeholder = "Chercher…", singleLine = true)
                    if (shown.isEmpty() && emptyText.isNotEmpty()) Text(emptyText, style = s.bodyText(s.inkMuted))
                }
            }
            items(shown, key = { it.Id }) { card ->
                val quote = card.Kind == Inspirations.QUOTE
                Column(
                    Modifier.fillMaxWidth().padding(bottom = g * 2).clip(s.cardShape).background(s.card).clickable { editing = card }
                        .padding(horizontal = g * 2, vertical = g * 1.75f),
                ) {
                    Kicker(Inspirations.label(card.Kind))
                    CardText(card, quote, s.ink, s.inkSoft, s.inkMuted, s.base.bodySize)
                    if (Inspirations.tagList(card.Tags).isNotEmpty()) Row(Modifier.padding(top = g), horizontalArrangement = Arrangement.spacedBy(g / 2)) {
                        Inspirations.tagList(card.Tags).take(4).forEach { t ->
                            Text(t, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted), modifier = Modifier.clip(RoundedCornerShape(50)).background(s.chip).padding(horizontal = g, vertical = 2.dp))
                        }
                    }
                }
            }
        }
    } else {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 24.dp)) {
            item(key = "top") {
                Column {
                    Row(Modifier.horizontalScroll(rememberScrollState()), verticalAlignment = Alignment.CenterVertically) {
                        chips.forEach { k -> FilterChip(selected = kind == k, onClick = { kind = k }, label = { Text(chipLabel(k)) }, modifier = Modifier.padding(end = 4.dp)) }
                    }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        OutlinedTextField(query, { query = it }, placeholder = { Text("Chercher…") }, singleLine = true, modifier = Modifier.weight(1f))
                        Spacer(Modifier.width(8.dp))
                        Button(onClick = { editing = newCard() }) { Text("+ Ajouter") }
                    }
                    Spacer(Modifier.height(8.dp))
                    if (shown.isEmpty() && emptyText.isNotEmpty()) Text(emptyText, color = Palette.TextMuted)
                }
            }
            items(shown, key = { it.Id }) { card ->
                val quote = card.Kind == Inspirations.QUOTE
                Column(
                    Modifier.fillMaxWidth().padding(bottom = 10.dp).clip(RoundedCornerShape(8.dp)).background(Palette.Surface2).clickable { editing = card }
                        .padding(horizontal = 14.dp, vertical = 12.dp),
                ) {
                    Text(Inspirations.label(card.Kind).uppercase(), fontSize = 11.sp, fontWeight = FontWeight.Bold, color = Palette.TextFaint)
                    CardText(card, quote, Palette.Text, Palette.Text, Palette.TextMuted, 15.sp)
                    if (card.Tags.isNotBlank()) Text(Inspirations.tagList(card.Tags).joinToString(" · "), fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(top = 6.dp))
                }
            }
        }
    }
}

/** A card's title, text (a quote in a serif face, between « »), « — Author ». Cut after a few lines; whole in the editor. */
@Composable
private fun CardText(card: Inspiration, quote: Boolean, ink: Color, soft: Color, muted: Color, size: androidx.compose.ui.unit.TextUnit) {
    if (card.Title.isNotBlank() && !(quote && card.Title == card.Body)) {
        Text(card.Title, color = ink, fontWeight = FontWeight.SemiBold, fontSize = size, modifier = Modifier.padding(top = 6.dp))
    }
    if (card.Body.isNotBlank()) {
        Text(
            if (quote) "« ${card.Body.trim()} »" else card.Body,
            color = if (quote) ink else soft,
            fontFamily = if (quote) FontFamily.Serif else null,
            fontSize = if (quote) size * 1.08f else size * 0.95f,
            maxLines = if (quote) 8 else 6, overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(top = 6.dp),
        )
    }
    card.Author?.takeIf { it.isNotBlank() }?.let {
        Text("— $it", color = muted, fontStyle = FontStyle.Italic, fontSize = size * 0.9f, modifier = Modifier.padding(top = 6.dp))
    }
}

/** The card's editor, full screen (bars at top and bottom, the fields between): kind, title, text, author, tags. */
@Composable
private fun InspirationEditor(card: Inspiration, onDismiss: () -> Unit, onSave: (base: Inspiration, edited: Inspiration) -> Unit, onDelete: () -> Unit) {
    var kind by remember { mutableStateOf(card.Kind) }
    var title by remember { mutableStateOf(card.Title) }
    var body by remember { mutableStateOf(card.Body) }
    var author by remember { mutableStateOf(card.Author.orEmpty()) }
    var tags by remember { mutableStateOf(card.Tags) }
    var confirmDelete by remember { mutableStateOf(false) }
    val canSave = title.isNotBlank() || body.isNotBlank()
    fun shaped(k: String, t: String, b: String, a: String, tg: String) = card.copy(Kind = k, Title = t.trim(), Body = b, Author = a.trim().ifEmpty { null }, Tags = Inspirations.tagList(tg).joinToString(", "))
    // The card as opened, shaped the same way: only what was really changed here is written (RowEdits).
    fun save() = onSave(shaped(card.Kind, card.Title, card.Body, card.Author.orEmpty(), card.Tags), shaped(kind, title, body, author, tags))
    if (confirmDelete) com.akashicrecords.corbeille.ConfirmToBin(
        "« ${card.Title.ifBlank { Inspirations.label(card.Kind) }} »", onConfirm = { confirmDelete = false; onDelete() }, onDismiss = { confirmDelete = false },
    )
    Dialog(onDismissRequest = onDismiss, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        com.akashicrecords.ClassicMaterial {
            Surface(Modifier.fillMaxSize()) {
                Column(Modifier.fillMaxSize().statusBarsPadding().navigationBarsPadding().imePadding()) {
                    Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
                        TextButton(onClick = onDismiss, modifier = Modifier.heightIn(min = 48.dp)) { Text("Annuler") }
                        Text(if (card.Id == 0) "Nouvelle inspiration" else "Modifier", fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                        TextButton(onClick = { save() }, enabled = canSave, modifier = Modifier.heightIn(min = 48.dp)) { Text("Enregistrer") }
                    }
                    Column(Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 16.dp)) {
                        Text("SORTE", fontSize = 11.sp, fontWeight = FontWeight.Bold, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        Row(Modifier.horizontalScroll(rememberScrollState())) {
                            Inspirations.KINDS.forEach { k -> FilterChip(selected = kind == k, onClick = { kind = k }, label = { Text(Inspirations.label(k)) }, modifier = Modifier.padding(end = 4.dp)) }
                        }
                        OutlinedTextField(title, { title = it }, label = { Text("Titre") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                        OutlinedTextField(body, { body = it }, label = { Text("Texte (gardé tel quel)") }, minLines = 6, modifier = Modifier.fillMaxWidth().padding(top = 8.dp))
                        OutlinedTextField(author, { author = it }, label = { Text("Auteur (pour une citation)") }, singleLine = true, modifier = Modifier.fillMaxWidth().padding(top = 8.dp))
                        OutlinedTextField(tags, { tags = it }, label = { Text("Étiquettes, séparées par des virgules") }, singleLine = true, modifier = Modifier.fillMaxWidth().padding(top = 8.dp))
                        Spacer(Modifier.height(16.dp))
                    }
                    if (card.Id != 0) Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp)) {
                        TextButton(onClick = { confirmDelete = true }, modifier = Modifier.heightIn(min = 48.dp)) { Text("Mettre à la corbeille") }
                    }
                }
            }
        }
    }
}
