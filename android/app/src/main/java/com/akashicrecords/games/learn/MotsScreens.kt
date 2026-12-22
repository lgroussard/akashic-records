package com.akashicrecords.games.learn

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.LearnWord
import com.akashicrecords.data.deleteLearnWord
import com.akashicrecords.style.CrosswordStyles
import com.akashicrecords.style.isNewLook
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Text shared to « Ajouter à mes mots » (MainActivity), waiting for « Mots » → Importer to open with it. */
object LearnShare {
    @Volatile private var pending: String? = null
    fun offer(text: String) { pending = text }
    fun take(): String? = pending.also { pending = null }
}

const val DEFAULT_WORD_SOURCE = "Samsung Notes"

/** Plus → Jeux → « Mots »: play, the word list, the import (paste, a shared text or a .txt). */
@Composable
fun MotsSection(db: AkashicDatabase, onExit: () -> Unit) {
    val look = rememberLearnLook(CrosswordStyles)
    if (isNewLook()) com.akashicrecords.TintBottomBar(CrosswordStyles)
    val shared = remember { LearnShare.take() }
    var tab by remember { mutableStateOf(if (shared != null) "import" else "play") }
    var editing by remember { mutableStateOf<WordDraft?>(null) }
    var version by remember { mutableIntStateOf(0) }
    LearnFrame(look, "Mots", onExit, tabs = listOf("play" to "Jouer", "list" to "Mes mots", "import" to "Importer"), tab = tab, onTab = { tab = it }) {
        when (tab) {
            "list" -> WordListPane(db, look, version, onEdit = { editing = it })
            // Saved: stay here, so « N mots ajoutés » shows (the list reads them again on its tab).
            "import" -> WordImport(db, look, shared) { version++ }
            else -> key(version) {
                Text("Tes mots, trois façons de les revoir. Ceux qui t'échappent reviennent plus souvent.", style = look.bodyStyle(look.muted))
                MotsPlay(db, look) { w, d -> editing = WordDraft(null, w.lowercase(), d, "", "Dictionnaire") }
            }
        }
    }
    editing?.let { d -> WordDialog(db, d, onDone = { editing = null; version++ }) }
}

/** A word being added or edited ([word] null: a new one). */
internal data class WordDraft(val word: LearnWord?, val text: String, val definition: String, val example: String, val source: String)

@Composable
private fun WordListPane(db: AkashicDatabase, look: LearnLook, version: Int, onEdit: (WordDraft) -> Unit) {
    var words by remember { mutableStateOf<List<LearnWord>?>(null) }
    var query by remember { mutableStateOf("") }
    LaunchedEffect(version) { words = withContext(Dispatchers.IO) { db.learnWordDao().getAll() } }
    val all = words ?: return
    LearnButton("+ Ajouter un mot", look, primary = true) { onEdit(WordDraft(null, "", "", "", "")) }
    OutlinedTextField(query, { query = it }, label = { Text("Rechercher") }, singleLine = true, modifier = Modifier.fillMaxWidth())
    val q = Fold.of(query)
    val shown = if (q.isEmpty()) all else all.filter { Fold.of(it.Word).contains(q) || Fold.of(it.Definition).contains(q) }
    Text(if (all.isEmpty()) "Aucun mot pour l'instant." else "${shown.size} mot${if (shown.size > 1) "s" else ""}", style = look.bodyStyle(look.muted).copy(fontSize = 13.sp))
    shown.forEach { w ->
        Column(
            Modifier.fillMaxWidth().heightIn(min = 56.dp).clip(look.cardShape).background(look.card)
                .clickable(role = Role.Button) { onEdit(WordDraft(w, w.Word, w.Definition, w.Example.orEmpty(), w.Source.orEmpty())) }
                .padding(horizontal = 16.dp, vertical = 10.dp),
        ) {
            Text(w.Word, style = look.bodyStyle().copy(fontWeight = FontWeight.SemiBold, fontSize = 16.sp))
            Text(if (WordParser.needsDefinition(w.Definition)) "${w.Definition} (à compléter)".trim() else w.Definition, style = look.bodyStyle(look.ink).copy(fontSize = 14.sp), maxLines = 2, overflow = TextOverflow.Ellipsis)
            w.Source?.takeIf { it.isNotBlank() }?.let { Text(it, style = look.bodyStyle(look.muted).copy(fontSize = 12.sp)) }
        }
    }
}

/** Add / edit a word; « Supprimer » sends it to the Akashic bin (it can come back from there). */
@Composable
internal fun WordDialog(db: AkashicDatabase, draft: WordDraft, onDone: () -> Unit) {
    val scope = rememberCoroutineScope()
    var word by remember { mutableStateOf(draft.text) }
    var definition by remember { mutableStateOf(draft.definition) }
    var example by remember { mutableStateOf(draft.example) }
    var source by remember { mutableStateOf(draft.source) }
    var saving by remember { mutableStateOf(false) } // one save per dialog: a double tap must not add the word twice
    AlertDialog(
        onDismissRequest = onDone,
        title = { Text(if (draft.word == null) "Ajouter à mes mots" else "Modifier le mot") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(word, { word = it }, label = { Text("Mot") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                OutlinedTextField(definition, { definition = it }, label = { Text("Définition") }, minLines = 2, modifier = Modifier.fillMaxWidth())
                OutlinedTextField(example, { example = it }, label = { Text("Exemple (facultatif)") }, modifier = Modifier.fillMaxWidth())
                OutlinedTextField(source, { source = it }, label = { Text("Source") }, singleLine = true, modifier = Modifier.fillMaxWidth())
            }
        },
        confirmButton = {
            TextButton(enabled = !saving && word.isNotBlank() && definition.isNotBlank(), modifier = Modifier.heightIn(min = 48.dp), onClick = {
                if (saving) return@TextButton
                saving = true
                scope.launch {
                    val w = draft.word
                    if (w == null) LearnData.addWord(db, word, definition, example, source)
                    else LearnData.saveWord(db, w.copy(Word = word.trim(), Definition = definition.trim(), Example = example.trim().ifBlank { null }, Source = source.trim().ifBlank { null }))
                    onDone()
                }
            }) { Text("Enregistrer") }
        },
        dismissButton = {
            Row {
                draft.word?.let { w ->
                    TextButton(modifier = Modifier.heightIn(min = 48.dp), enabled = !saving, onClick = { saving = true; scope.launch { db.deleteLearnWord(w.Id); onDone() } }) { Text("Supprimer") }
                }
                TextButton(modifier = Modifier.heightIn(min = 48.dp), onClick = onDone) { Text("Annuler") }
            }
        },
    )
}

/**
 * « Importer »: paste (or receive) text, see what will be added before anything is saved: the count, the first
 * entries, the lines not understood, the separator when it is not clear, what to do with words already there.
 */
@Composable
private fun WordImport(db: AkashicDatabase, look: LearnLook, shared: String?, onSaved: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var text by remember { mutableStateOf(shared.orEmpty()) }
    var source by remember { mutableStateOf(DEFAULT_WORD_SOURCE) }
    var separator by remember { mutableStateOf<WordSeparator?>(null) }
    var preview by remember { mutableStateOf<WordParse?>(null) }
    var existing by remember { mutableStateOf<List<LearnWord>>(emptyList()) }
    var merge by remember { mutableStateOf(false) }
    var saved by remember { mutableStateOf<String?>(null) }
    var saving by remember { mutableStateOf(false) }
    val pickFile = rememberLauncherForActivityResult(ActivityResultContracts.GetContent()) { uri: Uri? ->
        uri ?: return@rememberLauncherForActivityResult
        scope.launch {
            text = withContext(Dispatchers.IO) { runCatching { context.contentResolver.openInputStream(uri)?.bufferedReader()?.use { it.readText() } }.getOrNull() }.orEmpty()
            preview = null
        }
    }
    fun parse() {
        scope.launch {
            existing = withContext(Dispatchers.IO) { db.learnWordDao().getAll() }
            preview = withDictionary(context, WordParser.parse(text, separator))
        }
    }
    // « Captures »: screenshots of words read on the PC (ScreenshotJobs), the text it read put here and previewed.
    var reading by remember { mutableStateOf<kotlinx.coroutines.Job?>(null) }
    var readStatus by remember { mutableStateOf<String?>(null) }
    val pickShots = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(com.akashicrecords.sync.ScreenshotJobs.MAX_PICTURES)) { uris: List<Uri> ->
        if (uris.isEmpty()) return@rememberLauncherForActivityResult
        reading = scope.launch {
            try {
                val r = com.akashicrecords.sync.ScreenshotJobs.read(context, com.akashicrecords.sync.ScreenshotJobs.WORDS, uris) { readStatus = it }
                readStatus = if (r.text.isBlank()) "Aucun mot trouvé sur ces captures." else null
                if (r.text.isNotBlank()) { text = r.text; saved = null; separator = null; parse() }
            } catch (e: com.akashicrecords.sync.ScreenshotJobs.Failure) {
                readStatus = e.message
            } finally {
                reading = null
            }
        }
    }

    Text("Colle tes mots (une note Samsung Notes, une liste…) ou ouvre un fichier .txt. Formats compris : « mot : définition », « mot - définition », « mot = définition », tabulation, ou le mot seul sur une ligne et sa définition dessous. Une ligne vide sépare les mots.",
        style = look.bodyStyle(look.muted).copy(fontSize = 14.sp))
    saved?.let { Text(it, style = look.bodyStyle().copy(fontWeight = FontWeight.SemiBold)) }
    OutlinedTextField(text, { text = it; preview = null; saved = null }, label = { Text("Texte à importer") }, minLines = 6, maxLines = 14, modifier = Modifier.fillMaxWidth())
    OutlinedTextField(source, { source = it }, label = { Text("Source") }, singleLine = true, modifier = Modifier.fillMaxWidth())
    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        LearnButton("Fichier .txt", look, primary = false, modifier = Modifier.weight(1f)) { pickFile.launch("text/*") }
        LearnButton(if (reading != null) "Annuler" else "Captures", look, primary = false, modifier = Modifier.weight(1f)) {
            val running = reading
            if (running != null) { running.cancel(); readStatus = null }
            else pickShots.launch(androidx.activity.result.PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
        }
        LearnButton("Aperçu", look, primary = true, modifier = Modifier.weight(1f)) { separator = null; parse() }
    }
    readStatus?.let { Text(it, style = look.bodyStyle(look.muted).copy(fontSize = 14.sp)) }
    val p = preview ?: return
    val entries = WordParser.mergeDuplicates(p.entries)
    if (p.section) Text("Seule la partie « Mots: » du texte a été lue.", style = look.bodyStyle(look.muted).copy(fontSize = 14.sp))
    val byFold = existing.associateBy { Fold.of(it.Word) }
    val (dupes, fresh) = entries.partition { Fold.of(it.word) in byFold }
    Text("${entries.size} mot${if (entries.size > 1) "s" else ""} reconnu${if (entries.size > 1) "s" else ""}" +
        (if (p.entries.size > entries.size) " (${p.entries.size - entries.size} en double dans le texte, réunis)" else ""),
        style = look.bodyStyle().copy(fontWeight = FontWeight.SemiBold, fontSize = 17.sp))
    if (p.ambiguous.isNotEmpty()) {
        Text("Plusieurs séparateurs possibles : lequel sépare le mot de sa définition ?", style = look.bodyStyle(look.muted))
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            p.ambiguous.forEach { s ->
                LearnBarText("${s.shown}  ${s.label}", look, selected = s == p.separator) { separator = s; scope.launch { preview = withDictionary(context, WordParser.parse(text, s)) } }
            }
        }
    }
    entries.take(10).forEach { e ->
        Column(Modifier.fillMaxWidth().clip(look.cardShape).background(look.card).padding(horizontal = 14.dp, vertical = 8.dp)) {
            Text(e.word + (e.check?.let { "  · $it" } ?: ""), style = look.bodyStyle().copy(fontWeight = FontWeight.SemiBold))
            Text(e.definition, style = look.bodyStyle().copy(fontSize = 14.sp), maxLines = 3, overflow = TextOverflow.Ellipsis)
            e.example?.let { Text("Ex. : $it", style = look.bodyStyle(look.muted).copy(fontSize = 13.sp), maxLines = 2, overflow = TextOverflow.Ellipsis) }
        }
    }
    if (entries.size > 10) Text("… et ${entries.size - 10} autres.", style = look.bodyStyle(look.muted))
    val flagged = entries.filter { it.check != null }
    if (flagged.isNotEmpty()) {
        Text("À regarder (${flagged.size}) : ajoutés quand même, à corriger ensuite dans « Mes mots »", style = look.bodyStyle().copy(fontWeight = FontWeight.SemiBold))
        flagged.take(30).forEach { e -> Text("· ${e.word} — ${e.check}" + (if (e.definition.isNotBlank()) " : ${e.definition}" else ""), style = look.bodyStyle(look.muted).copy(fontSize = 13.sp), maxLines = 2, overflow = TextOverflow.Ellipsis) }
        if (flagged.size > 30) Text("… et ${flagged.size - 30} autres.", style = look.bodyStyle(look.muted).copy(fontSize = 13.sp))
    }
    if (p.unparsed.isNotEmpty()) {
        Text("Non reconnu${if (p.unparsed.size > 1) "s" else ""} (${p.unparsed.size}) : à ajouter à la main si besoin", style = look.bodyStyle().copy(fontWeight = FontWeight.SemiBold))
        p.unparsed.take(30).forEach { Text("· $it", style = look.bodyStyle(look.muted).copy(fontSize = 13.sp), maxLines = 2, overflow = TextOverflow.Ellipsis) }
        if (p.unparsed.size > 30) Text("… et ${p.unparsed.size - 30} autres lignes.", style = look.bodyStyle(look.muted).copy(fontSize = 13.sp))
    }
    if (dupes.isNotEmpty()) {
        Text("${dupes.size} déjà dans tes mots :", style = look.bodyStyle().copy(fontWeight = FontWeight.SemiBold))
        Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
            LearnBarText("Ignorer", look, selected = !merge) { merge = false }
            LearnBarText("Fusionner les définitions", look, selected = merge) { merge = true }
        }
    }
    val count = fresh.size + if (merge) dupes.size else 0
    // One import per tap: the button does nothing while it saves (a double tap would add every word twice).
    if (count > 0) LearnButton(if (saving) "Ajout en cours…" else "Ajouter $count mot${if (count > 1) "s" else ""}", look, primary = !saving) {
        if (saving) return@LearnButton
        saving = true
        scope.launch {
            try {
                val stamps = LearnData.stamps(fresh.size)
                fresh.forEachIndexed { i, e -> LearnData.addWord(db, e.word, e.definition, e.example, source, stamps[i]) }
                if (merge) dupes.forEach { e ->
                    val old = byFold.getValue(Fold.of(e.word))
                    val m = WordParser.merge(ParsedWord(old.Word, old.Definition, old.Example), e.definition, e.example)
                    LearnData.saveWord(db, old.copy(Definition = m.definition, Example = m.example))
                }
                saved = "$count mot${if (count > 1) "s" else ""} ajouté${if (count > 1) "s" else ""}."
                text = ""; preview = null
                onSaved()
            } finally {
                saving = false
            }
        }
    }
}

/** Words without a definition (« à compléter »): the crossword dictionary's, when it has the word. */
private suspend fun withDictionary(context: android.content.Context, p: WordParse): WordParse = withContext(Dispatchers.IO) {
    p.copy(entries = p.entries.map { e ->
        if (e.check != WordParser.CHECK_MISSING) e
        else LearnData.define(context, e.word)?.let { d ->
            e.copy(definition = listOf(e.definition, d).filter { it.isNotBlank() }.joinToString(" "), check = WordParser.CHECK_DICTIONARY)
        } ?: e
    })
}
