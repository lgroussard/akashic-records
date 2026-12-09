package com.akashicrecords.journaux

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.JournalEntry
import com.akashicrecords.search.SearchCore
import com.akashicrecords.style.*
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale

// The personal journal's search and tags, for both looks: a field (title, text, tags; no case, no accents), the tags
// in use as chips (a tap filters, again clears), and the pages found, newest first, one per day; a tap opens the page.
// The rules are JournalSearch's, the same as the PC's. It takes the page's place (never over it) while it is open.

/** What is searched in the journal: kept while the page is open, so the search comes back as it was left. */
@Stable
internal class JournalSearchState(open: Boolean, query: String, tag: String?) {
    var open by mutableStateOf(open)
    var query by mutableStateOf(query)
    var tag by mutableStateOf(tag)
}

// Saveable, so a rotation keeps the search as it was.
private val JournalSearchSaver = listSaver<JournalSearchState, Any?>(
    save = { listOf(it.open, it.query, it.tag) },
    restore = { JournalSearchState(it[0] as Boolean, it[1] as String, it[2] as String?) },
)

@Composable
internal fun rememberJournalSearch(): JournalSearchState =
    rememberSaveable(saver = JournalSearchSaver) { JournalSearchState(false, "", null) }

/** One line of the results: the day, its entry, the line to show under the date. */
internal data class JournalHit(val date: LocalDate, val entry: JournalEntry, val line: String)

internal fun journalHits(entries: List<JournalEntry>, query: String, tag: String?): List<JournalHit> {
    val folded = SearchCore.fold(query.trim())
    return entries.mapNotNull { e -> datePart(e.EntryDate)?.let { it to e } }
        .sortedWith(compareByDescending<Pair<LocalDate, JournalEntry>> { it.first }.thenByDescending { it.second.Text.length })
        .filter { (_, e) -> JournalSearch.matches(query, tag, e.Title, e.Text, e.Tags) }
        .distinctBy { it.first }
        .map { (d, e) ->
            val line = if (folded.isNotEmpty()) SearchCore.snippet(folded, e.Title, e.Text, e.Tags)
            else SearchCore.clip(e.Text.ifBlank { e.Tags }, "")
            JournalHit(d, e, line)
        }
}

private val HIT_DAY = DateTimeFormatter.ofPattern("EEE d MMMM", Locale.FRENCH)
private val HIT_DAY_YEAR = DateTimeFormatter.ofPattern("EEE d MMMM yyyy", Locale.FRENCH)

private fun hitHead(h: JournalHit): String {
    val day = h.date.format(if (h.date.year == LocalDate.now().year) HIT_DAY else HIT_DAY_YEAR).replaceFirstChar { it.uppercase() }
    return if (h.entry.Title.isBlank()) day else "$day · ${h.entry.Title.trim()}"
}

private fun countText(n: Int, filtering: Boolean): String = when {
    !filtering -> "Tape un mot ou choisis un tag."
    n == 0 -> "Aucune page trouvée."
    n == 1 -> "1 page"
    else -> "$n pages"
}

/** Classique: Material fields and chips, as the recipe list. */
@Composable
internal fun JournalSearchClassic(entries: List<JournalEntry>, state: JournalSearchState, onOpen: (LocalDate) -> Unit) {
    val tags = remember(entries) { JournalSearch.tagsInUse(entries.sortedByDescending { it.EntryDate }.map { it.Tags }) }
    val filtering = state.query.isNotBlank() || state.tag != null
    val hits = remember(entries, state.query, state.tag) { if (filtering) journalHits(entries, state.query, state.tag) else emptyList() }
    Column(Modifier.fillMaxSize()) {
        OutlinedTextField(
            state.query, { state.query = it },
            placeholder = { Text("Titre, texte, tag…") },
            singleLine = true,
            modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp),
        )
        if (tags.isNotEmpty()) {
            val chipRow = rememberChipRowState()
            Row(Modifier.chipRowScroll(chipRow).padding(horizontal = 12.dp)) {
                tags.forEach { t ->
                    val on = state.tag != null && SearchCore.fold(t) == SearchCore.fold(state.tag)
                    FilterChip(
                        selected = on, onClick = { state.tag = if (on) null else t }, label = { Text(t) },
                        modifier = Modifier.padding(end = 4.dp).keepInView(chipRow, on),
                    )
                }
            }
        }
        Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(countText(hits.size, filtering), color = Palette.TextMuted, fontSize = 13.sp, modifier = Modifier.weight(1f))
            if (filtering) TextButton(onClick = { state.query = ""; state.tag = null }) { Text("Effacer") }
        }
        LazyColumn(Modifier.fillMaxSize()) {
            items(hits, key = { it.entry.Id }) { h ->
                Column(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { onOpen(h.date) }.padding(horizontal = 12.dp, vertical = 8.dp)) {
                    Text(hitHead(h), fontWeight = FontWeight.Bold, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    if (h.line.isNotEmpty()) Text(h.line, color = Palette.TextMuted, fontSize = 13.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
                }
                HorizontalDivider(color = Palette.Surface1)
            }
        }
    }
}

/** Nouveau: the section's own field, pills and rows, with the page's bar below (« Fermer » returns to the day). */
@Composable
internal fun JournalSearchNew(entries: List<JournalEntry>, state: JournalSearchState, onOpen: (LocalDate) -> Unit) {
    val s = LocalSectionStyle.current
    val g = s.base.grid
    val tags = remember(entries) { JournalSearch.tagsInUse(entries.sortedByDescending { it.EntryDate }.map { it.Tags }) }
    val filtering = state.query.isNotBlank() || state.tag != null
    val hits = remember(entries, state.query, state.tag) { if (filtering) journalHits(entries, state.query, state.tag) else emptyList() }
    val small = TextStyle(fontFamily = s.base.body, fontSize = s.base.smallSize, color = s.inkMuted)
    Column(Modifier.fillMaxSize()) {
        Column(Modifier.weight(1f)) {
            SectionTitle("Chercher", Modifier.padding(start = s.pageInsetStart, end = s.base.gutter, top = s.base.titleTop))
            TokenTextField(
                state.query, { state.query = it },
                Modifier.padding(start = s.pageInsetStart, end = s.base.gutter, top = g),
                placeholder = "Un mot, un lieu, un tag…",
                singleLine = true,
            )
            if (tags.isNotEmpty()) {
                Spacer(Modifier.height(g))
                val chipRow = rememberChipRowState()
                Row(
                    Modifier.chipRowScroll(chipRow).padding(start = s.pageInsetStart, end = s.base.gutter),
                    horizontalArrangement = Arrangement.spacedBy(g * 0.75f),
                ) {
                    tags.forEach { t ->
                        val on = state.tag != null && SearchCore.fold(t) == SearchCore.fold(state.tag)
                        PillChip(t, selected = on, modifier = Modifier.keepInView(chipRow, on), onClick = { state.tag = if (on) null else t })
                    }
                }
            }
            Row(Modifier.fillMaxWidth().padding(start = s.pageInsetStart, end = s.base.gutter - g), verticalAlignment = Alignment.CenterVertically) {
                Text(countText(hits.size, filtering), style = small, modifier = Modifier.weight(1f))
                if (filtering) TextAction("Effacer", { state.query = ""; state.tag = null }, color = s.inkMuted, size = s.base.chipText)
            }
            LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(start = s.pageInsetStart - g, end = s.base.gutter - g, bottom = g)) {
                items(hits, key = { it.entry.Id }) { h ->
                    Column(Modifier.fillMaxWidth().heightIn(min = 48.dp).clickable { onOpen(h.date) }.padding(horizontal = g, vertical = g)) {
                        Text(hitHead(h), style = s.displayText(s.base.bodySize), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        if (h.line.isNotEmpty()) Text(h.line, style = small, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        }
        ActionBar {
            BarItem("Aujourd'hui", { onOpen(LocalDate.now()) })
            BarItem("Chercher", { state.open = false }, active = true)
        }
    }
}
