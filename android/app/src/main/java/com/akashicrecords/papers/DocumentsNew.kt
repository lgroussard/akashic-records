package com.akashicrecords.papers

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import android.app.Activity
import android.graphics.BitmapFactory
import android.net.Uri
import android.provider.OpenableColumns
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLifecycleOwner
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import com.akashicrecords.media.ZoomableBitmap
import com.akashicrecords.media.rememberZoomState
import com.akashicrecords.style.*
import com.akashicrecords.journaux.AppScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.time.temporal.ChronoUnit

// Archives › Documents in the new look (« Style de l'app » = Nouveau; Classique = DocumentsScreen.kt): the papers as
// a wallet of stacked cards, one colour per category. Same session rules (locked when the app is put away or the tab
// left), the same lock screen choices (fingerprint / face / phone code, or the phrase; choosing it the first time),
// « Ajouter un papier » (PDF or picture), Verrouiller, Oublier ici, categories, the sync line. A card opens the
// paper: Modifier, Copie, Supprimer, the PDF's pages or the picture with zoom/pan.

private val SHORT_DATE = DateTimeFormatter.ofPattern("dd/MM/yyyy")

@Composable
internal fun DocumentsScreenNew() {
    val context = LocalContext.current
    var version by remember { mutableIntStateOf(0) }
    val openShown = remember { booleanArrayOf(false) }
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
    com.akashicrecords.TintBottomBar(DocumentsStyles)
    ProvideSectionStyle(DocumentsStyles) {
        key(version) {
            val store = PapersSession.store
            openShown[0] = store != null
            if (store == null) LockedNew(context as Activity) { version++ } else OpenedNew(store) { version++ }
        }
    }
}

@Composable
private fun SmallText(text: String, color: androidx.compose.ui.graphics.Color, modifier: Modifier = Modifier) {
    val s = LocalSectionStyle.current
    Text(text, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = color), modifier = modifier)
}

@Composable
private fun PhraseField(value: String, onChange: (String) -> Unit, label: String) {
    val s = LocalSectionStyle.current
    Column(Modifier.fillMaxWidth().padding(top = s.base.grid)) {
        Text(label, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, fontWeight = FontWeight.SemiBold, color = s.inkMuted))
        BasicTextField(
            value, onChange,
            singleLine = true,
            textStyle = s.bodyText(),
            cursorBrush = SolidColor(s.accentInk),
            visualTransformation = PasswordVisualTransformation(),
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
            modifier = Modifier.fillMaxWidth().padding(top = s.base.grid / 2),
            decorationBox = { inner ->
                Box(
                    Modifier.fillMaxWidth().height(s.base.buttonHeight).clip(s.cardShape).background(s.card).styleOutline(s, s.cardShape)
                        .padding(horizontal = s.base.grid * 1.5f),
                    contentAlignment = Alignment.CenterStart,
                ) { inner() }
            },
        )
    }
}

@Composable
private fun LockedNew(activity: Activity, onOpen: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val wallet = rememberDocumentsWallet()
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

    Column(
        Modifier.fillMaxSize().background(s.page).verticalScroll(rememberScrollState())
            .padding(horizontal = s.pageInsetStart, vertical = s.base.titleTop),
    ) {
        SectionTitle("Documents")
        SmallText("Verrouillés", s.inkFaint, Modifier.padding(top = g / 2, bottom = g * 3))
        Text(
            if (first) "Papiers officiels (identité, santé, logement…), gardés chiffrés sur ce téléphone et sur le serveur, jamais dans les sauvegardes ni l'export. " +
                "Choisis une phrase : elle n'est demandée qu'une fois par appareil (la même que sur le PC), ensuite l'empreinte suffit. " +
                "Sans la phrase et sans appareil ouvert, les documents sont perdus : garde-la en lieu sûr."
            else if (bio) "Ouvre avec ton empreinte, ton visage ou le code du téléphone." else "Tape la phrase des documents.",
            style = s.bodyText(s.inkSoft),
        )
        Spacer(Modifier.height(g * 3))
        if (bio) PillButton("Déverrouiller", { withBio() }, Modifier.fillMaxWidth(), enabled = !busy)
        if (showPhrase) {
            PhraseField(phrase, { phrase = it }, "Phrase")
            if (first) PhraseField(again, { again = it }, "La même, encore une fois")
            Spacer(Modifier.height(g * 2))
            PillButton(if (first) "Choisir cette phrase" else "Ouvrir", { withPhrase(false) }, Modifier.fillMaxWidth(), primary = !bio, enabled = !busy)
        } else {
            TextAction("Avec la phrase", { showPhrase = true }, Modifier.padding(top = g))
        }
        if (busy) LinearProgressIndicator(Modifier.fillMaxWidth().padding(top = g * 1.5f), color = s.accentInk, trackColor = s.chip)
        error?.let { Text(it, style = s.bodyText(wallet.expired), modifier = Modifier.padding(top = g * 1.25f)) }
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

/** « EXP. 02/05/2031 · bientôt », or the date it was added when it doesn't expire. */
private fun walletLine(d: PaperDoc): String {
    val date = d.expires?.let { runCatching { LocalDate.parse(it) }.getOrNull() }
        ?: return if (d.isPdf) "PDF" else "IMAGE"
    val days = ChronoUnit.DAYS.between(LocalDate.now(), date)
    return "EXP. " + date.format(SHORT_DATE) + when {
        days < 0 -> " · expiré"
        days <= 90 -> " · bientôt"
        else -> ""
    }
}

@Composable
private fun OpenedNew(store: PapersStore, onLocked: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val wallet = rememberDocumentsWallet()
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
        DocumentPageNew(store, open, onBack = { openId = null }, onChanged = { scope.launch { docs = store.docs; sync() } }, onDeleted = {
            openId = null
            scope.launch { docs = store.docs; sync() }
        })
        return
    }

    Column(Modifier.fillMaxSize().background(s.page)) {
        Column(Modifier.weight(1f).verticalScroll(rememberScrollState())) {
            Row(
                Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.pageInsetStart - g, top = s.base.titleTop),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                SectionTitle("Documents", Modifier.weight(1f))
                TextAction("Verrouiller", { PapersSession.lock(); onLocked() }, size = s.base.chipText)
            }
            SmallText(status ?: "Ouverts", s.inkFaint, Modifier.padding(start = s.pageInsetStart, end = s.pageInsetStart, top = g / 2))
            // A neutral reminder of the dates coming up (no alarm): « 2 documents arrivent à échéance dans les 3 mois ».
            PaperFilters.reminder(docs)?.let { Text(it, style = s.bodyText(s.inkMuted), modifier = Modifier.padding(start = s.pageInsetStart, end = s.pageInsetStart, top = g)) }
            if (docs.isNotEmpty()) Row(Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.pageInsetStart - g, top = g * 1.5f), verticalAlignment = Alignment.CenterVertically) {
                TokenTextField(query, { query = it }, Modifier.weight(1f), placeholder = "Rechercher (titre, catégorie, note)", singleLine = true)
                if (query.isNotEmpty()) TextAction("Effacer", { query = "" }, size = s.base.chipText)
            }
            val present = PapersStore.CATEGORIES.filter { c -> docs.any { it.category == c } }
            // A chosen category can empty out (its last paper moved or deleted): the chips stay, so « Tout » is reachable.
            if (present.size > 1 || category != null) {
                val chipRow = rememberChipRowState()
                Row(
                    Modifier.fillMaxWidth().chipRowScroll(chipRow).padding(horizontal = s.pageInsetStart - g / 2, vertical = g * 1.5f),
                    horizontalArrangement = Arrangement.spacedBy(g),
                ) {
                    PillChip("Tout", selected = category == null, modifier = Modifier.keepInView(chipRow, category == null), onClick = { category = null })
                    present.forEach { c -> PillChip(c, selected = category == c, modifier = Modifier.keepInView(chipRow, category == c), onClick = { category = if (category == c) null else c }) }
                }
            } else Spacer(Modifier.height(g * 2))
            val shown = docs.filter { (category == null || it.category == category) && PaperFilters.matches(it, query) }
            if (shown.isEmpty()) {
                Text(
                    if (docs.isEmpty()) "Aucun document. « Ajouter un papier » pour en mettre un (PDF ou photo)." else if (query.isNotBlank()) "Aucun document ne correspond à « ${query.trim()} »." else "Rien dans cette catégorie.",
                    style = s.bodyText(s.inkMuted),
                    modifier = Modifier.padding(horizontal = s.pageInsetStart, vertical = g),
                )
            }
            // The wallet: each card shows its top strip, the last one shows whole.
            val step = g * 7.75f
            val cardHeight = g * 23.75f
            Box(Modifier.fillMaxWidth().padding(horizontal = g * 2.25f).height(if (shown.isEmpty()) 0.dp else step * (shown.size - 1) + cardHeight)) {
                shown.forEachIndexed { i, d ->
                    val c = wallet.cards[d.category] ?: wallet.other
                    val shape = RoundedCornerShape(s.base.cardRadius + 4.dp)
                    Column(
                        Modifier.padding(top = step * i).fillMaxWidth().height(cardHeight)
                            .shadow(g, shape, clip = false).clip(shape).background(c.paper)
                            .clickable { openId = d.id }
                            .padding(horizontal = g * 2.25f, vertical = g * 2),
                        verticalArrangement = Arrangement.spacedBy(g / 2),
                    ) {
                        val mono = TextStyle(fontFamily = ExtraFonts.mono, fontSize = s.base.smallSize, letterSpacing = 0.1.em, color = c.ink2)
                        Text(d.category.uppercase(), style = mono, maxLines = 1)
                        Text(
                            d.title,
                            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.headingSize * 0.9f, fontWeight = FontWeight.SemiBold, color = c.ink),
                            maxLines = 1, overflow = TextOverflow.Ellipsis,
                        )
                        Text(walletLine(d), style = mono.copy(letterSpacing = 0.em), maxLines = 1)
                        if (d.note.isNotEmpty()) {
                            Spacer(Modifier.weight(1f))
                            Text(d.note, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = c.ink2), maxLines = 2, overflow = TextOverflow.Ellipsis)
                        }
                    }
                }
            }
            PapersBinBlock(
                remember(docs) { store.binnedDocs }, s.ink, s.inkMuted, s.pageInsetStart,
                onRestore = { d -> scope.launch { store.restore(d.id); docs = store.docs; sync() } },
                onPurge = { d -> scope.launch { store.purge(d.id); docs = store.docs; sync() } },
            )
            TextAction(
                "Oublier ici", { confirmForget = true },
                Modifier.padding(start = s.pageInsetStart - g, top = g * 2, bottom = g),
                color = s.inkMuted, size = s.base.chipText,
            )
        }
        // « Photographier » beside « Ajouter un papier », in the bottom bar (never over the page).
        Row(Modifier.fillMaxWidth().padding(horizontal = g * 2.25f, vertical = g * 1.5f), horizontalArrangement = Arrangement.spacedBy(g)) {
            PillButton("Photographier", photograph, Modifier.weight(1f), primary = false)
            PillButton("Ajouter un papier", { PapersSession.stepOut(); pick.launch(arrayOf("application/pdf", "image/*")) }, Modifier.weight(1f))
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
private fun DocumentPageNew(store: PapersStore, doc: PaperDoc, onBack: () -> Unit, onChanged: () -> Unit, onDeleted: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val wallet = rememberDocumentsWallet()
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

    Column(Modifier.fillMaxSize().background(s.page)) {
        Row(
            Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = s.pageInsetStart - g, vertical = g / 2),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            TextAction("‹ Documents", onBack, color = s.inkSoft)
            Spacer(Modifier.width(g))
            TextAction("Modifier", { editing = true })
            TextAction("Copie", { save.launch(doc.title + doc.ext) }, enabled = content != null)
            TextAction("Supprimer", { confirmDelete = true }, color = s.inkMuted)
        }
        Column(Modifier.padding(horizontal = s.pageInsetStart)) {
            Kicker(doc.category)
            Text(doc.title, style = s.displayText(s.base.headingSize * 1.2f), modifier = Modifier.padding(top = g / 2))
            val (exp, _) = expiry(doc)
            if (exp.isNotEmpty()) {
                val days = doc.expires?.let { runCatching { ChronoUnit.DAYS.between(LocalDate.now(), LocalDate.parse(it)) }.getOrNull() }
                SmallText(exp, if (days != null && days < 0) wallet.expired else if (days != null && days <= 90) s.mark else s.inkMuted, Modifier.padding(top = g / 2))
            }
            if (doc.note.isNotEmpty()) SmallText(doc.note, s.inkMuted, Modifier.padding(top = g / 2))
        }
        Spacer(Modifier.height(g * 1.5f))
        Box(Modifier.weight(1f).fillMaxWidth().padding(horizontal = g).clip(s.cardShape).background(s.card)) {
            when {
                problem != null -> Text(problem!!, style = s.bodyText(s.inkMuted), modifier = Modifier.padding(g * 2))
                doc.isPdf -> ZoomableBitmap(pageImage, rememberZoomState(doc.id, page), Modifier.fillMaxSize().background(s.deepLight))
                else -> ZoomableBitmap(image, rememberZoomState(doc.id), Modifier.fillMaxSize())
            }
        }
        val p = pages
        if (p != null && p.count > 1) Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.Center, verticalAlignment = Alignment.CenterVertically) {
            TextAction("‹", { if (page > 0) page-- }, enabled = page > 0)
            SmallText("Page ${page + 1} / ${p.count}", s.inkSoft)
            TextAction("›", { if (page < p.count - 1) page++ }, enabled = page < p.count - 1)
        }
        Spacer(Modifier.height(g))
    }
    if (editing) EditDialog(doc.title, doc.category, doc.expires, doc.note, onDismiss = { editing = false }) { title, cat, exp, note ->
        editing = false
        scope.launch { store.update(doc.copy(title = title, category = cat, expires = exp, note = note)); onChanged() }
    }
    // To the documents' bin (still sealed, 30 days, « Corbeille des documents » at the bottom of the list).
    if (confirmDelete) ConfirmPaperToBin(doc, onConfirm = { scope.launch { store.delete(doc.id); onDeleted() } }, onDismiss = { confirmDelete = false })
}
