package com.akashicrecords.calendar

import android.content.ActivityNotFoundException
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.widget.Toast
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Contact
import com.akashicrecords.frenchOrder
import com.akashicrecords.journaux.nowIso
import com.akashicrecords.keepEdit
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * Calendrier › « Carnet »: friends' addresses, in alphabetical order with a search field; on each card copy the address,
 * open it on the map, call or write; a tap on the card changes it. Both looks here. Same on the PC (Views/ContactsWindow.cs).
 */
object ContactsLink {
    /** The card asked for by the global search: the calendar opens the book on it. */
    var wanted by mutableStateOf<Int?>(null)
}

private const val NEW_CARD = -1

@Composable
internal fun ContactsScreen(db: AkashicDatabase, onClose: () -> Unit) {
    var all by remember { mutableStateOf<List<Contact>?>(null) }
    var version by remember { mutableStateOf(0) }
    var query by rememberSaveable { mutableStateOf("") }
    var editing by rememberSaveable { mutableStateOf<Int?>(null) } // a card's id, NEW_CARD, or null; kept by a rotation
    com.akashicrecords.OnSynced { version++ }
    LaunchedEffect(version) {
        all = withContext(Dispatchers.IO) { db.contactDao().getAll().sortedWith(compareBy(frenchOrder) { it.Name }) }
    }
    LaunchedEffect(ContactsLink.wanted) {
        ContactsLink.wanted?.let { editing = it }
        ContactsLink.wanted = null
    }
    val shown = all?.filter { it.matches(query) }
    val empty = when {
        shown == null || shown.isNotEmpty() -> null
        all!!.isEmpty() -> "Personne pour l'instant. « + Ajouter » pour noter une première adresse."
        else -> "Personne ne correspond."
    }

    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        // The app's own strip is behind this window: « Supprimé · Annuler » shows at the foot of the book.
        val undo: @Composable () -> Unit = { com.akashicrecords.corbeille.BinUndoBar(db) { version++ } }
        if (isNewLook()) BookNew(shown.orEmpty(), empty, query, { query = it }, onClose, { editing = NEW_CARD }, { editing = it.Id }, undo)
        else BookClassic(shown.orEmpty(), empty, query, { query = it }, onClose, { editing = NEW_CARD }, { editing = it.Id }, undo)
        editing?.let { id ->
            key(id) { ContactEditor(db, id.takeIf { it != NEW_CARD }) { editing = null; version++ } }
        }
    }
}

@Composable
private fun BookNew(
    shown: List<Contact>, empty: String?, query: String, onQuery: (String) -> Unit,
    onClose: () -> Unit, onAdd: () -> Unit, onEdit: (Contact) -> Unit, undo: @Composable () -> Unit,
) = ProvideSectionStyle(CalendarStyles) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val small = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkMuted)
    Column(Modifier.fillMaxSize().background(s.page).systemBarsPadding().imePadding()) {
        Row(
            Modifier.fillMaxWidth().padding(start = s.base.gutter - g, end = s.base.gutter - g, top = s.base.titleTop),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            TextAction("‹", onClose, color = s.inkSoft, size = s.base.headingSize)
            SectionTitle("Carnet", Modifier.weight(1f))
            TextAction("+ Ajouter", onAdd, size = s.base.chipText)
        }
        TokenTextField(
            query, onQuery, Modifier.padding(horizontal = s.base.gutter, vertical = g),
            placeholder = "Chercher un nom, une ville…", singleLine = true,
        )
        LazyColumn(
            Modifier.weight(1f), contentPadding = PaddingValues(start = s.base.gutter, end = s.base.gutter, top = g, bottom = g * 3),
            verticalArrangement = Arrangement.spacedBy(g * 1.5f),
        ) {
            if (empty != null) item { Text(empty, style = small) }
            items(shown, key = { it.Id }) { c ->
                StyleCard(Modifier.clip(s.cardShape).clickable(onClickLabel = "Modifier") { onEdit(c) }) {
                    Text(c.Name, style = s.bodyText().copy(fontWeight = FontWeight.SemiBold))
                    if (c.Address.isNotEmpty()) Text(c.Address, style = s.bodyText(s.inkSoft), modifier = Modifier.padding(top = g / 2))
                    reachOf(c)?.let { Text(it, style = small, modifier = Modifier.padding(top = g / 2)) }
                    if (c.Notes.isNotEmpty()) Text(c.Notes, style = small, modifier = Modifier.padding(top = g / 2))
                    CardActions(c) { label, act -> TextAction(label, act, size = s.base.chipText) }
                }
            }
        }
        undo()
    }
}

@Composable
private fun BookClassic(
    shown: List<Contact>, empty: String?, query: String, onQuery: (String) -> Unit,
    onClose: () -> Unit, onAdd: () -> Unit, onEdit: (Contact) -> Unit, undo: @Composable () -> Unit,
) {
    Column(Modifier.fillMaxSize().background(Palette.AppBg).systemBarsPadding().imePadding()) {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(horizontal = 4.dp)) {
            TextButton(onClick = onClose) { Text("←", fontSize = 18.sp) }
            Text("Carnet d'adresses", fontSize = 20.sp, fontWeight = FontWeight.Bold, color = Palette.Text, modifier = Modifier.weight(1f))
            TextButton(onClick = onAdd) { Text("+ Ajouter") }
        }
        OutlinedTextField(
            query, onQuery, placeholder = { Text("Chercher un nom, une ville…") }, singleLine = true,
            modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp),
        )
        LazyColumn(Modifier.weight(1f), contentPadding = PaddingValues(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            if (empty != null) item { Text(empty, color = Palette.TextMuted) }
            items(shown, key = { it.Id }) { c ->
                Column(
                    Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Palette.Surface1)
                        .clickable(onClickLabel = "Modifier") { onEdit(c) }.padding(start = 14.dp, end = 14.dp, top = 12.dp, bottom = 4.dp),
                ) {
                    Text(c.Name, fontWeight = FontWeight.SemiBold, fontSize = 16.sp, color = Palette.Text)
                    if (c.Address.isNotEmpty()) Text(c.Address, fontSize = 14.sp, color = Palette.Text, modifier = Modifier.padding(top = 3.dp))
                    reachOf(c)?.let { Text(it, fontSize = 13.sp, color = Palette.TextMuted, modifier = Modifier.padding(top = 3.dp)) }
                    if (c.Notes.isNotEmpty()) Text(c.Notes, fontSize = 13.sp, color = Palette.TextMuted, modifier = Modifier.padding(top = 3.dp))
                    CardActions(c) { label, act ->
                        TextButton(onClick = act, contentPadding = PaddingValues(horizontal = 8.dp)) { Text(label, fontSize = 13.sp) }
                    }
                }
            }
        }
        undo()
    }
}

private fun reachOf(c: Contact): String? = listOf(c.Phone, c.Email).filter { it.isNotEmpty() }.joinToString("  ·  ").ifEmpty { null }

/** « Copier », « Carte », « Appeler », « Écrire »: those the card has something for. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun CardActions(c: Contact, button: @Composable (String, () -> Unit) -> Unit) {
    val context = LocalContext.current
    FlowRow(Modifier.offset(x = (-8).dp)) { // the buttons' own padding: their words line up with the card's
        if (c.Address.isNotEmpty()) {
            button("Copier") {
                context.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Adresse", c.Address))
                // Since Android 13 the system itself says that something was copied.
                if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) Toast.makeText(context, "Adresse copiée", Toast.LENGTH_SHORT).show()
            }
            button("Carte") { context.launchFor(Intent.ACTION_VIEW, "geo:0,0?q=" + Uri.encode(c.Address.replace("\n", ", "))) }
        }
        // The dialler, number filled in: nothing is called without a tap there.
        if (c.Phone.isNotEmpty()) button("Appeler") { context.launchFor(Intent.ACTION_DIAL, "tel:" + Uri.encode(c.Phone)) }
        if (c.Email.isNotEmpty()) button("Écrire") { context.launchFor(Intent.ACTION_SENDTO, "mailto:" + Uri.encode(c.Email, "@")) }
    }
}

private fun Context.launchFor(action: String, uri: String) {
    try { startActivity(Intent(action, Uri.parse(uri))) }
    catch (_: ActivityNotFoundException) { Toast.makeText(this, "Aucune appli pour ça sur ce téléphone", Toast.LENGTH_SHORT).show() }
}

/** [id] null: a new card. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ContactEditor(db: AkashicDatabase, id: Int?, onDone: () -> Unit) = com.akashicrecords.ClassicMaterial {
    val scope = rememberCoroutineScope()
    // The card as it was when the form opened, field by field (kept by a rotation, like what is typed).
    var before by rememberSaveable { mutableStateOf(if (id == null) List(5) { "" } else null) }
    var typed by rememberSaveable { mutableStateOf(List(5) { "" }) }
    var confirmDelete by remember { mutableStateOf(false) }
    var saving by remember { mutableStateOf(false) }
    LaunchedEffect(id) {
        if (id == null || before != null) return@LaunchedEffect
        val c = withContext(Dispatchers.IO) { db.contactDao().getById(id) }
        if (c == null) { onDone(); return@LaunchedEffect }
        before = listOf(c.Name, c.Address, c.Phone, c.Email, c.Notes)
        typed = before!!
    }
    fun save() {
        val b = before ?: return
        val t = typed.map { it.trim() }
        if (saving || t[0].isEmpty()) return
        saving = true
        scope.launch {
            withContext(Dispatchers.IO) {
                val now = id?.let { db.contactDao().getById(it) }
                // New, or deleted elsewhere while it was open here: what is on screen is kept, as a new card.
                if (now == null) db.contactDao().add(Contact(Name = t[0], Address = t[1], Phone = t[2], Email = t[3], Notes = t[4], CreatedAt = nowIso()))
                else db.contactDao().update(
                    now.copy(
                        Name = keepEdit(b[0], t[0], now.Name), Address = keepEdit(b[1], t[1], now.Address), Phone = keepEdit(b[2], t[2], now.Phone),
                        Email = keepEdit(b[3], t[3], now.Email), Notes = keepEdit(b[4], t[4], now.Notes),
                    ),
                )
            }
            onDone()
        }
    }

    ModalBottomSheet(onDismissRequest = onDone, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = Palette.Surface1) {
        Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp).padding(bottom = 24.dp)) {
            Text(if (id == null) "Nouvelle adresse" else "Modifier", fontWeight = FontWeight.Bold, fontSize = 17.sp)
            @Composable
            fun field(i: Int, label: String, type: KeyboardType = KeyboardType.Text, lines: Int = 1, caps: KeyboardCapitalization = KeyboardCapitalization.None) =
                OutlinedTextField(
                    typed[i], { v -> typed = typed.toMutableList().also { it[i] = v } }, label = { Text(label) },
                    singleLine = lines == 1, minLines = lines, keyboardOptions = KeyboardOptions(capitalization = caps, keyboardType = type),
                    modifier = Modifier.fillMaxWidth(),
                )
            field(0, "Nom", caps = KeyboardCapitalization.Words)
            field(1, "Adresse", lines = 3, caps = KeyboardCapitalization.Sentences)
            field(2, "Téléphone", KeyboardType.Phone)
            field(3, "Mail", KeyboardType.Email)
            field(4, "Notes (code, étage…)", lines = 2, caps = KeyboardCapitalization.Sentences)
            Spacer(Modifier.height(10.dp))
            Row {
                if (id != null) TextButton(onClick = { confirmDelete = true }) { Text("Supprimer", color = Palette.TextMuted) }
                Spacer(Modifier.weight(1f))
                TextButton(onClick = onDone) { Text("Annuler") }
                Button(onClick = ::save, enabled = typed[0].isNotBlank() && !saving) { Text("Enregistrer") }
            }
        }
    }
    if (confirmDelete && id != null) {
        com.akashicrecords.corbeille.ConfirmToBin("« ${typed[0]} » du carnet", onConfirm = {
            scope.launch {
                com.akashicrecords.corbeille.BinUndo.put(db, "Contact", id)
                onDone()
            }
        }, onDismiss = { confirmDelete = false })
    }
}
