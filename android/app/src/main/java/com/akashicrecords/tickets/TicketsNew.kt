package com.akashicrecords.tickets

import android.graphics.Bitmap
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Ticket
import com.akashicrecords.style.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.time.temporal.ChronoUnit
import java.util.Locale

// The Billets list in the new look (« Style de l'app » = Nouveau; Classique = TicketsHubClassic in TicketsScreen.kt):
// the next ticket as a paper ticket (coloured head, date / time / file, a dashed tear line, a preview of the file
// itself), then « Ensuite » (the coming ones, by day) and « Passés ». Same entry points (the shortcut and the widget
// open straight on today's / the asked ticket), « + Ajouter », the same full-screen viewer (brightness up, zoom).

private val STAMP = DateTimeFormatter.ofPattern("EEE dd/MM", Locale.FRENCH)

private fun stamp(iso: String): String =
    runCatching { LocalDate.parse(iso) }.getOrNull()?.let { d ->
        d.format(STAMP).replace(".", "").uppercase() + if (d.year != LocalDate.now().year) " ${d.year}" else ""
    } ?: iso

private fun inDays(iso: String): String {
    val d = runCatching { LocalDate.parse(iso) }.getOrNull() ?: return ""
    return when (val n = ChronoUnit.DAYS.between(LocalDate.now(), d)) {
        0L -> "aujourd'hui"
        1L -> "demain"
        else -> if (n > 0) "dans $n jours" else ""
    }
}

@Composable
internal fun TicketsHubNew(db: AkashicDatabase, onClose: () -> Unit, openCurrent: Boolean, openId: Int?) {
    var version by remember { mutableStateOf(0) }
    var coming by remember { mutableStateOf<List<Ticket>>(emptyList()) }
    var past by remember { mutableStateOf<List<Ticket>>(emptyList()) }
    var loaded by remember { mutableStateOf(false) }
    var showPast by remember { mutableStateOf(false) }
    var viewing by remember { mutableStateOf<Pair<List<Ticket>, Int>?>(null) }
    var adding by remember { mutableStateOf<List<TicketStore.Incoming>?>(null) }
    val pick = rememberTicketPicker { adding = it }

    LaunchedEffect(version) {
        val today = LocalDate.now().toString()
        withContext(Dispatchers.IO) {
            coming = db.ticketDao().from(today)
            past = db.ticketDao().before(today)
        }
        loaded = true
    }
    LaunchedEffect(openCurrent, openId) {
        if (!openCurrent) return@LaunchedEffect
        val day = openId?.let { id ->
            withContext(Dispatchers.IO) {
                val t = db.ticketDao().getAll().firstOrNull { it.Id == id } ?: return@withContext null
                db.ticketDao().from(t.Date).filter { it.Date == t.Date }
            }
        }
        if (day != null) { viewing = day to day.indexOfFirst { it.Id == openId }.coerceAtLeast(0); return@LaunchedEffect }
        val now = withContext(Dispatchers.IO) { TicketStore.current(db) }
        if (now.isNotEmpty()) viewing = now to TicketStore.currentIndex(now)
    }

    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        ProvideSectionStyle(TicketsStyles) {
            val s = LocalSectionStyle.current
            val g = s.base.grid
            val label = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, fontWeight = FontWeight.Bold, letterSpacing = 0.18.em, color = s.inkFaint)
            fun openDay(t: Ticket, list: List<Ticket>) {
                val group = list.filter { it.Date == t.Date }
                viewing = group to group.indexOf(t).coerceAtLeast(0)
            }
            Column(Modifier.fillMaxSize().background(s.page).systemBarsPadding()) {
                Row(
                    Modifier.fillMaxWidth().padding(start = s.pageInsetStart - g * 1.5f, end = s.pageInsetStart - g, top = s.base.titleTop),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    TextAction("←", onClose, color = s.inkSoft, size = s.base.headingSize)
                    SectionTitle("BILLETS", Modifier.weight(1f))
                    TextAction("+ Ajouter", pick, size = s.base.chipText)
                }
                LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(top = g * 1.5f, bottom = g * 3)) {
                    if (loaded && coming.isEmpty()) item {
                        Text(
                            "Aucun billet à venir. Depuis SNCF Connect, Trainline ou un mail : Partager → « Billet Akashic ». Ou + Ajouter.",
                            style = s.bodyText(s.inkMuted),
                            modifier = Modifier.padding(horizontal = s.pageInsetStart, vertical = g * 2),
                        )
                    }
                    coming.firstOrNull()?.let { first ->
                        item(key = "next") { NextTicket(first) { openDay(first, coming) } }
                    }
                    val rest = coming.drop(1)
                    if (rest.isNotEmpty()) {
                        item(key = "then") { Text("ENSUITE", style = label, modifier = Modifier.padding(start = s.pageInsetStart, top = g * 3, bottom = g)) }
                        items(rest, key = { it.Id }) { t -> StubRow(t) { openDay(t, coming) } }
                    }
                    if (past.isNotEmpty()) {
                        item(key = "past") {
                            TextAction(
                                (if (showPast) "▾ " else "▸ ") + "Passés (${past.size})", { showPast = !showPast },
                                Modifier.padding(start = s.pageInsetStart - g, top = g * 2),
                                color = s.inkMuted,
                            )
                        }
                        if (showPast) items(past, key = { "p${it.Id}" }) { t -> StubRow(t) { openDay(t, past) } }
                    }
                }
            }
        }
        viewing?.let { (list, i) ->
            key(list.map { it.Id }, i) { TicketViewer(db, list, i, onClose = { viewing = null }, onChanged = { version++ }) }
        }
        adding?.let { items -> AttachTicketsSheet(db, items) { saved -> adding = null; if (saved) version++ } }
    }
}

/** The next ticket, whole: its coloured head, date / time / file, the tear line, a preview of the file. */
@Composable
private fun NextTicket(t: Ticket, onOpen: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val context = LocalContext.current
    val shape = androidx.compose.foundation.shape.RoundedCornerShape(s.base.cardRadius + 2.dp)
    val mono = TextStyle(fontFamily = ExtraFonts.mono, fontSize = s.base.smallSize, color = s.deepMuted)
    val preview by produceState<Bitmap?>(null, t.Id, t.FilePath) {
        value = withContext(Dispatchers.IO) { runCatching { TicketStore.render(context, t, 800).firstOrNull() }.getOrNull() }
    }
    Column(
        Modifier.padding(horizontal = g * 2.25f).fillMaxWidth()
            .shadow(s.base.cardShadow * 4, shape, clip = false).styleOutline(s, shape)
            .clip(shape).background(s.card).clickable(onClick = onOpen),
    ) {
        Column(Modifier.fillMaxWidth().background(s.deep).padding(horizontal = g * 2.5f, vertical = g * 2.25f)) {
            Text(
                listOf(if (t.isPdf) "BILLET · PDF" else "BILLET · IMAGE", t.EventTitle.uppercase(), inDays(t.Date)).filter { it.isNotBlank() }.joinToString(" · "),
                style = mono, maxLines = 1, overflow = TextOverflow.Ellipsis,
            )
            Text(
                t.Title.uppercase(),
                style = s.displayText(s.base.titleSize * 1.1f, color = s.deepInk),
                maxLines = 2, overflow = TextOverflow.Ellipsis,
                modifier = Modifier.padding(top = g / 2),
            )
        }
        Row(Modifier.fillMaxWidth().padding(horizontal = g * 2.5f, vertical = g * 2), horizontalArrangement = Arrangement.SpaceBetween) {
            Field("DATE", stamp(t.Date))
            Field("DÉPART", t.timeText.ifEmpty { "—" })
            Field("FICHIER", if (t.isPdf) "PDF" else "IMAGE")
        }
        val tear = s.divider
        Canvas(Modifier.fillMaxWidth().padding(horizontal = g * 1.75f).height(3.dp)) {
            drawLine(tear, Offset(0f, size.height / 2), Offset(size.width, size.height / 2), strokeWidth = size.height, pathEffect = PathEffect.dashPathEffect(floatArrayOf(14f, 10f)))
        }
        Box(Modifier.fillMaxWidth().padding(g * 2.5f), contentAlignment = Alignment.Center) {
            val p = preview
            Box(
                Modifier.size(g * 21.25f).clip(s.photoShape).background(s.deepLight),
                contentAlignment = Alignment.Center,
            ) {
                if (p != null) Image(p.asImageBitmap(), null, contentScale = ContentScale.Crop, alignment = Alignment.TopCenter, modifier = Modifier.fillMaxSize())
                else CircularProgressIndicator(color = s.deep, strokeWidth = 2.dp, modifier = Modifier.size(g * 3))
            }
        }
        Text(
            "Luminosité au max à l'ouverture",
            style = TextStyle(fontFamily = s.base.body, fontSize = s.base.chipText, color = s.inkFaint, textAlign = TextAlign.Center),
            modifier = Modifier.fillMaxWidth().padding(bottom = g * 2),
        )
    }
}

@Composable
private fun Field(label: String, value: String) {
    val s = LocalSectionStyle.current
    Column {
        Text(label, style = TextStyle(fontFamily = ExtraFonts.mono, fontSize = s.base.smallSize * 0.92f, color = s.inkFaint))
        Text(value, style = TextStyle(fontFamily = ExtraFonts.mono, fontSize = s.base.headingSize * 0.9f, fontWeight = FontWeight.Bold, color = s.ink))
    }
}

/** A ticket in « Ensuite » / « Passés »: its name, then its day and time in the ticket's mono. */
@Composable
private fun StubRow(t: Ticket, onClick: () -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val shape = androidx.compose.foundation.shape.RoundedCornerShape(s.base.cardRadius - 2.dp)
    Row(
        Modifier.padding(horizontal = g * 2.25f, vertical = g / 2).fillMaxWidth()
            .styleOutline(s, shape).clip(shape).background(s.card).clickable(onClick = onClick)
            .padding(horizontal = g * 2, vertical = g * 1.75f),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f)) {
            Text(t.Title, style = TextStyle(fontFamily = ExtraFonts.mono, fontSize = s.base.bodySize, color = s.ink), maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (t.EventTitle.isNotBlank()) {
                Text(t.EventTitle, style = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted), maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
        Text(
            stamp(t.Date) + t.timeText.takeIf { it.isNotEmpty() }?.let { " · $it" }.orEmpty(),
            style = TextStyle(fontFamily = ExtraFonts.mono, fontSize = s.base.chipText, color = s.ink),
            modifier = Modifier.padding(start = g),
        )
    }
}
