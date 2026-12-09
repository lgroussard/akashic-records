package com.akashicrecords.search

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.style.NotesStyles
import com.akashicrecords.style.isNewLook
import com.akashicrecords.style.rememberSectionStyle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private class SearchColors(val page: Color, val card: Color, val ink: Color, val muted: Color, val accent: Color)

@Composable
private fun searchColors(): SearchColors {
    if (!isNewLook()) return SearchColors(Palette.AppBg, Palette.Surface1, Palette.Text, Palette.TextMuted, Palette.Accent)
    val s = rememberSectionStyle(NotesStyles)
    return SearchColors(s.page, s.card, s.ink, s.inkMuted, s.accentInk)
}

/**
 * « Rechercher » (Plus → Rechercher): one field over everything on the phone, as the PC's search bar. A result opens
 * its item in its section ([onOpen] = MainActivity.openItem).
 */
@Composable
fun SearchScreen(db: AkashicDatabase, disabled: Set<String>, onClose: () -> Unit, onOpen: (SearchHit) -> Unit) {
    val c = searchColors()
    var query by remember { mutableStateOf("") }
    var hits by remember { mutableStateOf<List<SearchHit>?>(null) }
    val focus = remember { FocusRequester() }
    val scope = androidx.compose.runtime.rememberCoroutineScope()
    LaunchedEffect(Unit) { runCatching { focus.requestFocus() } }
    // A short pause after typing, then the search off the main thread.
    LaunchedEffect(query) {
        if (query.isBlank()) { hits = null; return@LaunchedEffect }
        delay(200)
        hits = withContext(Dispatchers.IO) { PhoneSearch.search(db, query, disabled) }
    }

    Dialog(onDismissRequest = onClose, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        Column(Modifier.fillMaxSize().background(c.page).imePadding()) {
            val keyboard = androidx.compose.ui.platform.LocalSoftwareKeyboardController.current // the dialog's own window
            Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = onClose, modifier = Modifier.heightIn(min = 48.dp)) { Text("‹ Retour", color = c.accent) }
                Text("Rechercher", fontWeight = FontWeight.Bold, fontSize = 17.sp, color = c.ink, textAlign = TextAlign.Center, modifier = Modifier.weight(1f))
                TextButton(onClick = { query = "" }, enabled = query.isNotEmpty(), modifier = Modifier.heightIn(min = 48.dp)) {
                    Text("Effacer", color = if (query.isNotEmpty()) c.accent else c.muted)
                }
            }
            OutlinedTextField(
                value = query, onValueChange = { query = it }, singleLine = true,
                placeholder = { Text("Journal, recette, film, photo, morceau…", color = c.muted) },
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
                // The keyboard's Search key: the results at once (no pause), and the keyboard steps aside to show them.
                keyboardActions = androidx.compose.foundation.text.KeyboardActions(onSearch = {
                    keyboard?.hide()
                    if (query.isNotBlank()) scope.launch { hits = withContext(Dispatchers.IO) { PhoneSearch.search(db, query, disabled) } }
                }),
                colors = OutlinedTextFieldDefaults.colors(
                    focusedTextColor = c.ink, unfocusedTextColor = c.ink, cursorColor = c.accent,
                    focusedBorderColor = c.accent, unfocusedBorderColor = c.muted,
                ),
                modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 4.dp).focusRequester(focus),
            )
            val list = hits
            when {
                list == null -> Text(
                    "Cherche dans les journaux, recettes, notes, poèmes, collections, photos, projets et leurs tâches, " +
                        "transitions, calendrier et musique (morceaux et albums).",
                    fontSize = 13.sp, color = c.muted, modifier = Modifier.padding(16.dp),
                )
                list.isEmpty() -> Text("Rien trouvé pour « ${query.trim()} ».", fontSize = 14.sp, color = c.muted, modifier = Modifier.padding(16.dp))
                else -> LazyColumn(Modifier.fillMaxSize().padding(horizontal = 12.dp)) {
                    items(list) { hit ->
                        Column(
                            Modifier.fillMaxWidth().padding(vertical = 3.dp).clip(RoundedCornerShape(10.dp)).background(c.card)
                                .clickable { onOpen(hit) }.padding(horizontal = 12.dp, vertical = 9.dp),
                        ) {
                            Text(hit.title, color = c.ink, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                            val detail = if (hit.snippet.isNotEmpty() && hit.snippet != hit.title) "${hit.section} · ${hit.snippet}" else hit.section
                            Text(detail, color = c.muted, fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
                        }
                    }
                }
            }
        }
    }
}
