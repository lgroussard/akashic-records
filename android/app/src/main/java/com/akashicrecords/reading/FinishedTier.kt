package com.akashicrecords.reading

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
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
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Book
import com.akashicrecords.data.ConfigStore
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import com.akashicrecords.journaux.AppScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private val TIER_NAMES = listOf("S", "A", "B", "C", "D")

/**
 * « Livre terminé : quel tier ? »: once the last page of a book is reached, a strip in the reader's layout under the
 * page (never over the text) offers S…D. A tier files the book in Collections → Livres (its fiche, made if needed,
 * like a highlight does); « Plus tard » leaves it. Asked once per book ([ConfigStore.markTierAsked]).
 */
@Composable
internal fun FinishedTierStrip(db: AkashicDatabase, config: ConfigStore, book: Book, atEnd: Boolean) {
    val context = LocalContext.current
    var asked by remember(book.Id) { mutableStateOf(book.Id.toString() in config.tierAskedBooks()) }
    var current by remember(book.Id) { mutableStateOf<Int?>(null) }
    var filed by remember(book.Id) { mutableStateOf<String?>(null) }
    // Latched: the strip shortens the page, which can reflow the book off its last page; it stays until answered.
    var reached by remember(book.Id) { mutableStateOf(false) }
    if (atEnd && !reached) reached = true

    // The fiche's tier, if the book already has one, is shown chosen.
    LaunchedEffect(book.Id, reached, asked) {
        if (!reached || asked) return@LaunchedEffect
        current = withContext(Dispatchers.IO) { book.ArtworkId?.let { id -> db.artworkDao().getAll().firstOrNull { it.Id == id }?.Tier } }
    }
    filed?.let { text ->
        LaunchedEffect(text) { delay(2500); filed = null }
        Box(Modifier.fillMaxWidth().background(Palette.Surface2).padding(horizontal = 16.dp, vertical = 12.dp)) {
            Text(text, fontSize = 13.sp, color = Palette.Text)
        }
        return
    }
    if (!reached || asked) return

    Column(Modifier.fillMaxWidth().background(Palette.Surface2).padding(start = 16.dp, end = 8.dp, top = 8.dp, bottom = 4.dp)) {
        Text("Livre terminé. Quel tier pour « ${book.Title} » ?", fontSize = 13.sp, color = Palette.Text, fontWeight = FontWeight.SemiBold)
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(2.dp)) {
            TIER_NAMES.forEachIndexed { i, name ->
                val color = Palette.tierColors.getOrElse(i) { Palette.Accent }
                val chosen = current == i
                Box(
                    Modifier.size(48.dp).clip(RoundedCornerShape(8.dp)).clickable {
                        asked = true
                        // On the app's scope, so closing the book right away doesn't cancel it; marked asked only once
                        // the tier is written (a failed write asks again next time).
                        val appContext = context.applicationContext
                        AppScope.launch {
                            val fiche = ReadingLinks.ensureArtwork(appContext, db, book)
                            if (fiche.Tier != i) db.artworkDao().update(fiche.copy(Tier = i))
                            config.markTierAsked(book.Id)
                            withContext(Dispatchers.Main) { filed = "Rangé en $name dans Collections → Livres." }
                        }
                    },
                    contentAlignment = Alignment.Center,
                ) {
                    Box(
                        Modifier.size(36.dp).clip(RoundedCornerShape(8.dp))
                            .background(if (chosen) color else Palette.Surface3)
                            .border(2.dp, color, RoundedCornerShape(8.dp)),
                        contentAlignment = Alignment.Center,
                    ) { Text(name, fontWeight = FontWeight.Bold, color = if (chosen) Palette.TierInk else Palette.Text) }
                }
            }
            Box(Modifier.weight(1f))
            TextButton(onClick = { asked = true; config.markTierAsked(book.Id) }) { Text("Plus tard", color = Palette.TextMuted) }
        }
    }
}
