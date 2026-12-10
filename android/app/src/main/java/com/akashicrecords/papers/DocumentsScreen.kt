package com.akashicrecords.papers

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import android.app.Activity
import android.app.DatePickerDialog
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color as AColor
import android.graphics.pdf.PdfRenderer
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.OpenableColumns
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLifecycleOwner
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.akashicrecords.Palette
import com.akashicrecords.media.ZoomableBitmap
import com.akashicrecords.media.rememberZoomState
import com.akashicrecords.journaux.AppScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.time.LocalDate

// « Style de l'app »: Nouveau = DocumentsNew.kt, Classique = the screens below.
@Composable
fun DocumentsScreen() {
    if (com.akashicrecords.style.isNewLook()) DocumentsScreenNew() else DocumentsScreenClassic()
}

/**
 * Archives › Documents on the phone: official papers, sealed here and on the hub, opened with a fingerprint, face or
 * the phone's code (or the documents' phrase). Locked again when the app goes to the background or the tab is left.
 */
@Composable
private fun DocumentsScreenClassic() {
    val context = LocalContext.current
    var version by remember { mutableIntStateOf(0) }
    val openShown = remember { booleanArrayOf(false) }
    // Locked whenever the app is put away, and when the screen goes.
    val owner = LocalLifecycleOwner.current
    DisposableEffect(owner) {
        // Camera and file picker (PapersSession.stepOut) keep them open while away; anything else locks. [openShown]: the
        // documents were on screen (only then does a lock on return need a redraw; the locked screen would ask again).
        val observer = LifecycleEventObserver { _, e ->
            when (e) {
                Lifecycle.Event.ON_STOP -> { PapersSession.onAppStopped(); if (PapersSession.store == null) version++ }
                Lifecycle.Event.ON_START -> { PapersSession.onAppStarted(); if (openShown[0] && PapersSession.store == null) version++ }
                else -> {}
            }
        }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer); PapersSession.lock() }
    }
    key(version) {
        val store = PapersSession.store
        openShown[0] = store != null
        if (store == null) Locked(context as Activity) { version++ } else Opened(store) { version++ }
    }
}

@Composable
private fun Locked(activity: Activity, onOpen: () -> Unit) {
    val scope = rememberCoroutineScope()
    val first = !PapersSession.hasPhrase(activity)
    val bio = PapersSession.hasDeviceKey(activity) && PapersSession.biometricAvailable(activity)
    var phrase by remember { mutableStateOf("") }
    var again by remember { mutableStateOf("") }
    var showPhrase by remember { mutableStateOf(!bio) }
    var error by remember { mutableStateOf<String?>(null) }
    var busy by remember { mutableStateOf(false) }
    var confirmNew by remember { mutableStateOf(false) }

    fun withBio() {
        busy = true
        scope.launch {
            val why = PapersSession.unlockWithBiometric(activity)
            busy = false
            if (why == null) onOpen() else if (why.isNotEmpty()) { error = why; showPhrase = true }
        }
    }
    fun withPhrase(skipCheck: Boolean) {
        error = null
        if (phrase.length < 8) { error = "Au moins 8 caractères (une phrase de quelques mots, c'est mieux)."; return }
        if (first && phrase != again) { error = "Les deux phrases ne sont pas pareilles."; return }
        busy = true
        scope.launch {
            val onHub = if (first && !skipCheck) PapersSession.phraseOnHub(activity, phrase) else HubPresence.EXISTS
            PapersHubText.problem(onHub)?.let { busy = false; error = it; return@launch }
            if (onHub == HubPresence.ABSENT) { busy = false; confirmNew = true; return@launch }
            val why = PapersSession.unlockWithPhrase(activity, phrase)
            busy = false
            if (why == null) onOpen() else error = why
        }
    }
    LaunchedEffect(Unit) { if (bio) withBio() }

    Column(Modifier.fillMaxSize().padding(20.dp), verticalArrangement = Arrangement.Center) {
        Text("🔒 Documents", fontSize = 22.sp, fontWeight = FontWeight.SemiBold)
        Spacer(Modifier.height(8.dp))
        Text(
            if (first) "Papiers officiels (identité, santé, logement…), gardés chiffrés sur ce téléphone et sur le serveur, jamais dans les sauvegardes ni l'export. " +
                "Choisis une phrase : elle n'est demandée qu'une fois par appareil (la même que sur le PC), ensuite l'empreinte suffit. " +
                "Sans la phrase et sans appareil ouvert, les documents sont perdus : garde-la en lieu sûr."
            else if (bio) "Ouvre avec ton empreinte, ton visage ou le code du téléphone." else "Tape la phrase des documents.",
            color = Palette.TextMuted, fontSize = 14.sp,
        )
        Spacer(Modifier.height(16.dp))
        if (bio) Button(onClick = { withBio() }, enabled = !busy) { Text("Déverrouiller") }
        if (showPhrase) {
            OutlinedTextField(
                phrase, { phrase = it }, label = { Text("Phrase") }, singleLine = true, visualTransformation = PasswordVisualTransformation(),
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password), modifier = Modifier.fillMaxWidth(),
            )
            if (first) OutlinedTextField(
                again, { again = it }, label = { Text("La même, encore une fois") }, singleLine = true,
                visualTransformation = PasswordVisualTransformation(), keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
            )
            Spacer(Modifier.height(10.dp))
            Button(onClick = { withPhrase(false) }, enabled = !busy) { Text(if (first) "Choisir cette phrase" else "Ouvrir") }
        } else TextButton(onClick = { showPhrase = true }) { Text("Avec la phrase") }
        if (busy) LinearProgressIndicator(Modifier.fillMaxWidth().padding(top = 12.dp))
        error?.let { Text(it, color = Color(0xFFE57373), modifier = Modifier.padding(top = 10.dp)) }
    }
    if (confirmNew) AlertDialog(
        onDismissRequest = { confirmNew = false },
        text = {
            Text("Aucun document n'existe encore pour cette phrase sur le serveur.\n\nCréer un nouvel espace de documents avec elle ? " +
                "Si tu en as déjà un sur le PC, vérifie plutôt que c'est bien la même phrase.")
        },
        confirmButton = { TextButton(onClick = { confirmNew = false; withPhrase(true) }) { Text("Créer") } },
        dismissButton = { TextButton(onClick = { confirmNew = false }) { Text("Annuler") } },
    )
}

/** "expire le 2 mai 2031" with its colour (red once expired, orange within 3 months), or "" without a date. */
internal fun expiry(d: PaperDoc): Pair<String, Color?> {
    val date = d.expires?.let { runCatching { LocalDate.parse(it) }.getOrNull() } ?: return "" to null
    val days = java.time.temporal.ChronoUnit.DAYS.between(LocalDate.now(), date)
    val text = (if (days < 0) "expiré le " else "expire le ") + date.format(java.time.format.DateTimeFormatter.ofPattern("d MMMM yyyy", java.util.Locale.FRENCH))
    return text to if (days < 0) Color(0xFFE57373) else if (days <= 90) Color(0xFFFFB74D) else null
}

@Composable
private fun Opened(store: PapersStore, onLocked: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var docs by remember { mutableStateOf(store.docs) }
    var status by remember { mutableStateOf<String?>("Synchronisation…") }
    var query by remember { mutableStateOf("") } // the search box: title, category, note
    var category by remember { mutableStateOf<String?>(null) }
    var openId by remember { mutableStateOf<String?>(null) }
    var adding by remember { mutableStateOf<Pair<ByteArray, String>?>(null) }
    var addingTitle by remember { mutableStateOf("") }
    var confirmForget by remember { mutableStateOf(false) }

    suspend fun sync() { status = store.sync(); docs = store.docs }
    LaunchedEffect(Unit) { sync() }

    val pick = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri: Uri? ->
        if (uri == null) return@rememberLauncherForActivityResult
        scope.launch {
            val (bytes, name) = withContext(Dispatchers.IO) {
                val bytes = context.contentResolver.openInputStream(uri)?.use { it.readBytes() }
                val name = context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                    if (c.moveToFirst()) c.getString(0) else null
                } ?: "document"
                bytes to name
            }
            if (bytes == null) { status = "Ce fichier ne se lit pas."; return@launch }
            val ext = name.substringAfterLast('.', "").lowercase().let { if (it.isEmpty()) if (context.contentResolver.getType(uri) == "application/pdf") "pdf" else "jpg" else it }
            addingTitle = name.substringBeforeLast('.')
            adding = bytes to ".$ext"
        }
    }

    // « Photographier »: a shot of the paper, then the same form as an added file.
    val photograph = rememberDocumentCamera { bytes ->
        addingTitle = "Photo du " + java.time.LocalDate.now().format(java.time.format.DateTimeFormatter.ofPattern("d MMMM yyyy", java.util.Locale.FRENCH))
        adding = bytes to ".jpg"
    }

    val open = docs.firstOrNull { it.id == openId }
    if (open != null) {
        BackHandler { openId = null }
        DocumentPage(store, open, onBack = { openId = null }, onChanged = { scope.launch { docs = store.docs; sync() } }, onDeleted = {
            openId = null
            scope.launch { docs = store.docs; sync() }
        })
        return
    }

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = photograph) { Text("Photographier") }
            TextButton(onClick = { PapersSession.stepOut(); pick.launch(arrayOf("application/pdf", "image/*")) }) { Text("＋ Ajouter") }
            Spacer(Modifier.weight(1f))
            TextButton(onClick = { PapersSession.lock(); onLocked() }) { Text("Verrouiller") }
            TextButton(onClick = { confirmForget = true }) { Text("Oublier ici") }
        }
        val chipRow = rememberChipRowState()
        Row(Modifier.fillMaxWidth().chipRowScroll(chipRow).padding(horizontal = 8.dp)) {
            FilterChip(category == null, { category = null }, label = { Text("Tout") }, modifier = Modifier.keepInView(chipRow, category == null))
            for (c in PapersStore.CATEGORIES.filter { c -> docs.any { it.category == c } }) {
                Spacer(Modifier.width(6.dp))
                FilterChip(category == c, { category = if (category == c) null else c }, label = { Text(c) }, modifier = Modifier.keepInView(chipRow, category == c))
            }
        }
        OutlinedTextField(
            query, { query = it }, placeholder = { Text("Rechercher (titre, catégorie, note)") }, singleLine = true,
            trailingIcon = { if (query.isNotEmpty()) TextButton(onClick = { query = "" }) { Text("✕") } },
            modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 4.dp),
        )
        status?.let { Text(it, fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp)) }
        // A neutral reminder of the dates coming up (no alarm): « 2 documents arrivent à échéance dans les 3 mois ».
        PaperFilters.reminder(docs)?.let { Text(it, fontSize = 13.sp, color = Palette.TextMuted, modifier = Modifier.padding(horizontal = 16.dp, vertical = 2.dp)) }
        val shown = docs.filter { (category == null || it.category == category) && PaperFilters.matches(it, query) }
        if (shown.isEmpty()) Text(
            if (docs.isEmpty()) "Aucun document. « ＋ Ajouter » pour en mettre un (PDF ou photo)." else if (query.isNotBlank()) "Aucun document ne correspond à « ${query.trim()} »." else "Rien dans cette catégorie.",
            color = Palette.TextMuted, modifier = Modifier.padding(16.dp),
        )
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 88.dp)) {
            items(shown, key = { it.id }) { d ->
                val (exp, color) = expiry(d)
                Column(
                    Modifier.fillMaxWidth().padding(vertical = 3.dp).clip(RoundedCornerShape(10.dp)).background(Palette.Surface2)
                        .clickable { openId = d.id }.padding(horizontal = 12.dp, vertical = 10.dp),
                ) {
                    Text(d.title, fontWeight = FontWeight.SemiBold)
                    Text(d.category + (if (d.isPdf) " · PDF" else " · Image") + (if (exp.isNotEmpty()) " · $exp" else ""), fontSize = 12.sp, color = color ?: Palette.TextMuted)
                }
            }
            item(key = "bin") {
                PapersBinBlock(
                    remember(docs) { store.binnedDocs }, Palette.Text, Palette.TextMuted, 4.dp,
                    onRestore = { d -> scope.launch { store.restore(d.id); docs = store.docs; sync() } },
                    onPurge = { d -> scope.launch { store.purge(d.id); docs = store.docs; sync() } },
                )
            }
        }
    }

    adding?.let { (bytes, ext) ->
        EditDialog(addingTitle, "", null, "", onDismiss = { adding = null }) { title, cat, exp, note ->
            adding = null
            scope.launch {
                // On the app's scope: putting the app away (it locks, this screen goes) while the opening sync holds the
                // store must not cancel the add and lose the paper.
                val d = AppScope.async { store.add(bytes, title, cat, ext, exp, note) }.await()
                docs = store.docs
                openId = d.id
                status = "Envoi…"
                sync()
            }
        }
    }
    if (confirmForget) AlertDialog(
        onDismissRequest = { confirmForget = false },
        text = { Text("Retirer les documents de ce téléphone ?\n\nLa phrase gardée ici et les copies chiffrées du téléphone sont effacées. Le serveur et le PC gardent les leurs : la phrase les rouvrira.") },
        confirmButton = { TextButton(onClick = { confirmForget = false; PapersSession.forget(context); onLocked() }) { Text("Oublier") } },
        dismissButton = { TextButton(onClick = { confirmForget = false }) { Text("Annuler") } },
    )
}

@Composable
private fun DocumentPage(store: PapersStore, doc: PaperDoc, onBack: () -> Unit, onChanged: () -> Unit, onDeleted: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var editing by remember { mutableStateOf(false) }
    var confirmDelete by remember { mutableStateOf(false) }
    var pages by remember(doc.id) { mutableStateOf<PdfPages?>(null) }
    var image by remember(doc.id) { mutableStateOf<ImageBitmap?>(null) }
    var page by remember(doc.id) { mutableIntStateOf(0) }
    var problem by remember(doc.id) { mutableStateOf<String?>(null) }
    var content by remember(doc.id) { mutableStateOf<ByteArray?>(null) }

    LaunchedEffect(doc.id) {
        val bytes = store.read(doc)
        if (bytes == null) { problem = "Ce document n'est ni sur ce téléphone ni joignable sur le serveur pour l'instant."; return@LaunchedEffect }
        content = bytes
        if (doc.isPdf) pages = withContext(Dispatchers.IO) { runCatching { PdfPages(context.noBackupFilesDir, bytes) }.getOrNull() }
            .also { if (it == null) problem = "Ce PDF ne s'ouvre pas ici. « Copie » le donne à une autre app." }
        else image = withContext(Dispatchers.Default) { BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.asImageBitmap() }
            .also { if (it == null) problem = "Cette image ne s'ouvre pas ici." }
    }
    DisposableEffect(doc.id) { onDispose { pages?.close() } }
    var pageImage by remember(doc.id) { mutableStateOf<ImageBitmap?>(null) }
    LaunchedEffect(pages, page) { pageImage = pages?.render(page, 1600)?.asImageBitmap() }

    val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument(if (doc.isPdf) "application/pdf" else "image/*")) { uri: Uri? ->
        val bytes = content ?: return@rememberLauncherForActivityResult
        if (uri != null) scope.launch(Dispatchers.IO) { context.contentResolver.openOutputStream(uri)?.use { it.write(bytes) } }
    }

    Column(Modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = onBack) { Text("‹ Documents") }
            TextButton(onClick = { editing = true }) { Text("Modifier") }
            TextButton(onClick = { save.launch(doc.title + doc.ext) }, enabled = content != null) { Text("Copie") }
            TextButton(onClick = { confirmDelete = true }) { Text("Supprimer") }
        }
        Column(Modifier.padding(horizontal = 16.dp)) {
            Text(doc.title, fontSize = 18.sp, fontWeight = FontWeight.SemiBold)
            val (exp, color) = expiry(doc)
            Text(doc.category + if (exp.isNotEmpty()) " · $exp" else "", color = color ?: Palette.TextMuted, fontSize = 13.sp)
            if (doc.note.isNotEmpty()) Text(doc.note, color = Palette.TextMuted, fontSize = 13.sp)
        }
        Spacer(Modifier.height(8.dp))
        Box(Modifier.weight(1f).fillMaxWidth()) {
            when {
                problem != null -> Text(problem!!, color = Palette.TextMuted, modifier = Modifier.padding(16.dp))
                doc.isPdf -> ZoomableBitmap(pageImage, rememberZoomState(doc.id, page), Modifier.fillMaxSize().background(Color.White))
                else -> ZoomableBitmap(image, rememberZoomState(doc.id), Modifier.fillMaxSize())
            }
        }
        val p = pages
        if (p != null && p.count > 1) Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.Center, verticalAlignment = Alignment.CenterVertically) {
            TextButton(onClick = { if (page > 0) page-- }, enabled = page > 0) { Text("‹") }
            Text("Page ${page + 1} / ${p.count}")
            TextButton(onClick = { if (page < p.count - 1) page++ }, enabled = page < p.count - 1) { Text("›") }
        }
    }
    if (editing) EditDialog(doc.title, doc.category, doc.expires, doc.note, onDismiss = { editing = false }) { title, cat, exp, note ->
        editing = false
        scope.launch { store.update(doc.copy(title = title, category = cat, expires = exp, note = note)); onChanged() }
    }
    // To the documents' bin (still sealed, 30 days, « Corbeille des documents » at the bottom of the list).
    if (confirmDelete) ConfirmPaperToBin(doc, onConfirm = { scope.launch { store.delete(doc.id); onDeleted() } }, onDismiss = { confirmDelete = false })
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun EditDialog(
    title0: String, category0: String, expires0: String?, note0: String, onDismiss: () -> Unit,
    onSave: (String, String, String?, String) -> Unit,
) {
    val context = LocalContext.current
    var title by remember { mutableStateOf(title0) }
    var category by remember { mutableStateOf(category0.ifEmpty { PapersStore.CATEGORIES.last() }) }
    var expires by remember { mutableStateOf(expires0) }
    var note by remember { mutableStateOf(note0) }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Document") },
        text = {
            Column {
                OutlinedTextField(title, { title = it }, label = { Text("Titre") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                Text("Catégorie", fontSize = 12.sp, color = Palette.TextMuted, modifier = Modifier.padding(top = 10.dp, bottom = 4.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    for (c in PapersStore.CATEGORIES) FilterChip(category == c, { category = c }, label = { Text(c) })
                }
                Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(top = 6.dp)) {
                    Text("Expire : " + (expires ?: "—"), modifier = Modifier.weight(1f))
                    TextButton(onClick = {
                        val d = expires?.let { runCatching { LocalDate.parse(it) }.getOrNull() } ?: LocalDate.now()
                        DatePickerDialog(context, { _, y, m, day -> expires = LocalDate.of(y, m + 1, day).toString() }, d.year, d.monthValue - 1, d.dayOfMonth).show()
                    }) { Text("Choisir") }
                    if (expires != null) TextButton(onClick = { expires = null }) { Text("Aucune") }
                }
                OutlinedTextField(note, { note = it }, label = { Text("Note (facultatif)") }, modifier = Modifier.fillMaxWidth())
            }
        },
        confirmButton = { TextButton(onClick = { onSave(title.trim().ifEmpty { "Document" }, category, expires, note.trim()) }) { Text("Enregistrer") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
    )
}

/**
 * The pages of a PDF through Android's renderer, which needs a file: the plain copy lives in the app's private
 * no-backup folder only while the page is open, and is deleted on close.
 */
internal class PdfPages(dir: File, bytes: ByteArray) {
    private val file = File(dir, "papers-view-${System.nanoTime()}.pdf").apply { writeBytes(bytes) }
    private val fd = ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY)
    private val renderer = PdfRenderer(fd)
    private val lock = kotlinx.coroutines.sync.Mutex()
    val count = renderer.pageCount

    suspend fun render(index: Int, width: Int): Bitmap? = withContext(Dispatchers.IO) {
        lock.lock()
        try {
            runCatching {
                renderer.openPage(index).use { p ->
                    val h = (width.toLong() * p.height / p.width.coerceAtLeast(1)).toInt().coerceIn(1, width * 4)
                    Bitmap.createBitmap(width, h, Bitmap.Config.ARGB_8888).also { b ->
                        b.eraseColor(AColor.WHITE)
                        p.render(b, null, null, PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                    }
                }
            }.getOrNull()
        } finally { lock.unlock() }
    }

    fun close() {
        runCatching { renderer.close() }
        runCatching { fd.close() }
        file.delete()
    }
}
