package com.akashicrecords.collections

import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.text.font.FontWeight
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.Artwork
import com.akashicrecords.search.SearchCore
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// Quick actions on a work from the list, without opening its fiche: its tier from a long press (as the PC's right-click
// « Tier »), and the title filter of a category (each category keeps its own while Collections is open).

private val TIER_LABELS = listOf("S", "A", "B", "C", "D (Nostalgie)")

/** The long-press menu of a work: « Tier » S … D, the current one marked. [onPick] gets the new tier. */
@Composable
internal fun TierMenu(expanded: Boolean, current: Int, onDismiss: () -> Unit, onPick: (Int) -> Unit) {
    DropdownMenu(expanded = expanded, onDismissRequest = onDismiss) {
        DropdownMenuItem(text = { Text("Tier", fontWeight = FontWeight.Bold) }, onClick = {}, enabled = false)
        TIER_LABELS.forEachIndexed { i, label ->
            DropdownMenuItem(
                text = { Text(if (i == current) "✓ $label" else "    $label", fontWeight = if (i == current) FontWeight.Bold else FontWeight.Normal) },
                onClick = { onDismiss(); if (i != current) onPick(i) },
            )
        }
    }
}

/** Writes [tier] on the work (the same row edit as the fiche's tier buttons). */
internal suspend fun setWorkTier(db: AkashicDatabase, work: Artwork, tier: Int) = withContext(Dispatchers.IO) {
    val row = db.artworkDao().getById(work.Id) ?: return@withContext
    if (row.Tier != tier) db.artworkDao().update(row.copy(Tier = tier))
}

/** The works whose title holds [filter] (accents, case ignored; the same folding as « Rechercher »). */
internal fun filterByTitle(works: List<Artwork>, filter: String): List<Artwork> {
    val key = SearchCore.fold(filter.trim())
    return if (key.isEmpty()) works else works.filter { SearchCore.fold(it.Title).contains(key) }
}

/**
 * Opening a work's fiche from outside Collections (« Rechercher », a link), optionally landed on one of its observations.
 * The caller saves the work's category (ConfigStore.saveCollectionsCategory) and opens the Collections section; the
 * list (Classique CollectionGrid or Nouveau CollectionsNew) takes the request when it appears and opens
 * ArtworkPage(focusObservation = …), which scrolls to that observation and outlines it.
 *
 *     CollectionsLink.request(artworkId, observationId)   // observationId null: just the fiche
 */
object CollectionsLink {
    data class Target(val artworkId: Int, val observationId: Int?)

    @Volatile private var pending: Target? = null

    fun request(artworkId: Int, observationId: Int? = null) { pending = Target(artworkId, observationId) }

    /** The pending request, once (null when there is none). */
    internal fun take(): Target? = pending.also { pending = null }
}

/**
 * A fiche's save (LiveRow): the fields changed on the fiche since [b] are written on the row as it is now ([c]); a tier,
 * a cover or a move to the bin made meanwhile on another device stays (never written back stale).
 */
internal fun mergeArtwork(b: Artwork, e: Artwork, c: Artwork) = c.copy(
    Title = com.akashicrecords.keepEdit(b.Title, e.Title, c.Title),
    Category = com.akashicrecords.keepEdit(b.Category, e.Category, c.Category),
    Tier = com.akashicrecords.keepEdit(b.Tier, e.Tier, c.Tier),
    CoverImagePath = com.akashicrecords.keepEdit(b.CoverImagePath, e.CoverImagePath, c.CoverImagePath),
    WatchPriority = com.akashicrecords.keepEdit(b.WatchPriority, e.WatchPriority, c.WatchPriority),
)
