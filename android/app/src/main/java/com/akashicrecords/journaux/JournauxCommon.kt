package com.akashicrecords.journaux

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.Palette
import com.akashicrecords.containsFolded
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter

// Writes that must outlive the screen that started them (last edit flushed on navigation).
internal val AppScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

// Last flush launched by an AutoSave leaving the screen; loaders join it before reading so a
// page reopened right away never shows the pre-edit row.
@Volatile
private var lastFlush: kotlinx.coroutines.Job? = null
internal suspend fun awaitPendingWrites() { lastFlush?.join() }

// What is typed on the pages on screen and not saved yet (inside AutoSave's 600 ms). A sync flushes it first, so
// the engine merges it with what the other devices wrote instead of the page later saving an outdated copy over theirs.
internal object PendingEdits {
    private val flushers = java.util.concurrent.CopyOnWriteArrayList<suspend () -> Unit>()
    fun register(flush: suspend () -> Unit) { flushers += flush }
    fun unregister(flush: suspend () -> Unit) { flushers -= flush }
    suspend fun flushAll() {
        flushers.forEach { runCatching { it() } }
        awaitPendingWrites()
    }
}

// The desktop writes DateTime.ToString("O") ("2026-09-12T00:00:00.0000000"); same shape here
// so DateTime.Parse on the PC reads phone-written rows unchanged once data flows back.
private val DESKTOP_O = DateTimeFormatter.ofPattern("yyyy-MM-dd'T'HH:mm:ss.SSSSSSS")

internal fun nowIso(): String = LocalDateTime.now().format(DESKTOP_O)
internal fun dateIso(d: LocalDate): String = d.atStartOfDay().format(DESKTOP_O)

// Reads only the date part, whatever the time/offset suffix.
internal fun datePart(iso: String): LocalDate? = runCatching { LocalDate.parse(iso.take(10)) }.getOrNull()

// A day can hold several entries (an empty one left beside the written one). Like the desktop, the day's entry is the
// one with the most text, the latest (highest Id) on a tie, so an empty row never hides the day's writing.
internal fun pickDayEntry(entries: Iterable<com.akashicrecords.data.JournalEntry>): com.akashicrecords.data.JournalEntry? =
    entries.maxWithOrNull(compareBy<com.akashicrecords.data.JournalEntry>({ it.Text.length }, { it.Id }))

// The recipe categories for the chips, as the desktop: trimmed, grouped without regard to case (the first spelling met
// is the one shown), in French alphabetical order.
internal fun recipeCategories(recipes: List<com.akashicrecords.data.Recipe>): List<String> =
    recipes.map { it.Category.trim() }.filter { it.isNotEmpty() }
        .distinctBy { it.lowercase(java.util.Locale.FRENCH) }
        .sortedWith(com.akashicrecords.frenchOrder)

// Whether a recipe's category is [chip], trimmed and without regard to case.
internal fun sameCategory(category: String, chip: String): Boolean = category.trim().equals(chip, ignoreCase = true)

// Every day that has entries, mapped to the entry chosen by [pickDayEntry].
internal fun entriesByDay(entries: List<com.akashicrecords.data.JournalEntry>): Map<LocalDate, com.akashicrecords.data.JournalEntry> =
    entries.mapNotNull { e -> datePart(e.EntryDate)?.let { it to e } }
        .groupBy({ it.first }, { it.second })
        .mapValues { (_, list) -> pickDayEntry(list)!! }

private val FR_DATE = DateTimeFormatter.ofPattern("EEEE d MMMM yyyy", java.util.Locale.FRENCH)
internal fun frenchDate(d: LocalDate): String = d.format(FR_DATE).replaceFirstChar { it.uppercase() }

// Auto-save like the desktop's save-on-blur: [save] runs 600 ms after the last change, and
// once more when the composable leaves (so the last keystrokes are never lost).
@Composable
internal fun <T> AutoSave(value: T, save: suspend (T) -> Unit) = AutoSaveFrom(value) { _, v -> save(v) }

private class SaveMark<T>(var saved: T, var generation: Any?)

/** [AutoSave] that also hands [save] what was last saved (or loaded), so it can write only the fields that changed
 * (see RowEdits). A new [generation] (the page refreshed from the database) makes the current value the saved one. */
@Composable
internal fun <T> AutoSaveFrom(value: T, generation: Any? = null, save: suspend (base: T, edited: T) -> Unit) {
    val latest by rememberUpdatedState(value)
    val mark = remember { SaveMark(value, generation) }
    if (mark.generation != generation) { mark.generation = generation; mark.saved = value }
    LaunchedEffect(value) {
        if (value == mark.saved) return@LaunchedEffect
        // Being written: a sync starting now leaves this row out rather than send it half typed.
        com.akashicrecords.sync.SyncHold.touch(value)
        delay(600)
        val base = mark.saved
        save(base, value)
        mark.saved = value
    }
    val latestSave by rememberUpdatedState(save)
    DisposableEffect(Unit) {
        val flush: suspend () -> Unit = {
            val pending = latest
            if (pending != mark.saved) {
                val base = mark.saved
                latestSave(base, pending)
                mark.saved = pending
            }
        }
        PendingEdits.register(flush)
        onDispose {
            PendingEdits.unregister(flush)
            val pending = latest
            val base = mark.saved
            if (pending != base) lastFlush = AppScope.launch { save(base, pending) }
        }
    }
}

/** SyncService.dataVersion, held back while the keyboard is open: a page reads its row again once nothing is being
 * typed (as MainActivity does for the sections it redraws). */
@Composable
internal fun rememberSyncedWhenIdle(): Int {
    val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    val typing = com.akashicrecords.rememberKeyboardOpen()
    var shown by remember { mutableStateOf(synced) }
    LaunchedEffect(synced, typing) { if (!typing) shown = synced }
    return shown
}

/** An open page after a sync brought something in (once the keyboard is closed): what is pending is saved first, then
 * the row is read again ([read], off the main thread); [onFresh] gets it when it differs from what the page [shown],
 * [onGone] is called when it was removed or put in the bin elsewhere. */
@Composable
internal fun <T> RefreshAfterSync(shown: T, read: suspend () -> T?, onFresh: (T) -> Unit, onGone: () -> Unit) {
    val idle = rememberSyncedWhenIdle()
    val openedAt = remember { idle }
    val latestShown by rememberUpdatedState(shown)
    val latestRead by rememberUpdatedState(read)
    val latestFresh by rememberUpdatedState(onFresh)
    val latestGone by rememberUpdatedState(onGone)
    LaunchedEffect(idle) {
        if (idle == openedAt) return@LaunchedEffect
        PendingEdits.flushAll()
        val fresh = kotlinx.coroutines.withContext(Dispatchers.IO) { latestRead() }
        when {
            fresh == null -> latestGone()
            fresh != latestShown -> latestFresh(fresh)
        }
    }
}

@Composable
internal fun Field(label: String, value: String, onChange: (String) -> Unit, minLines: Int = 1, modifier: Modifier = Modifier) {
    OutlinedTextField(
        value = value,
        onValueChange = onChange,
        label = { Text(label) },
        singleLine = minLines == 1,
        minLines = minLines,
        modifier = modifier.fillMaxWidth().padding(vertical = 3.dp),
    )
}

@Composable
internal fun ConfirmDelete(what: String, onConfirm: () -> Unit, onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Supprimer $what ?") },
        text = { Text("Cette suppression est définitive.") },
        confirmButton = { TextButton(onClick = { onDismiss(); onConfirm() }) { Text("Supprimer") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Annuler") } },
    )
}

@Composable
internal fun PageNav(onBack: () -> Unit, onPrev: (() -> Unit)?, onNext: (() -> Unit)?, onDelete: (() -> Unit)?) {
    Row(Modifier.fillMaxWidth().padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        TextButton(onClick = onBack) { Text("← Liste") }
        Spacer(Modifier.weight(1f))
        TextButton(onClick = { onPrev?.invoke() }, enabled = onPrev != null) { Text("‹ Préc.") }
        TextButton(onClick = { onNext?.invoke() }, enabled = onNext != null) { Text("Suiv. ›") }
        if (onDelete != null) TextButton(onClick = onDelete) { Text("🗑", color = Palette.TextMuted, fontSize = 15.sp) }
    }
}

// The recipe search, as on the PC: title, tags, ingredients, the steps and the personal notes (accents and case aside).
internal fun recipeMatches(r: com.akashicrecords.data.Recipe, search: String): Boolean =
    search.isBlank() || listOf(r.Title, r.VersionName, r.Tags, r.Ingredients, r.Instructions, r.Notes).any { it.containsFolded(search) }

// « Je l'ai faite »: one CookLog row now (no time counted), the same row « C'est prêt ! » writes; returns the recipe's log.
internal suspend fun logCookedNow(db: com.akashicrecords.data.AkashicDatabase, recipeId: Int): List<com.akashicrecords.data.CookLog> =
    kotlinx.coroutines.withContext(Dispatchers.IO) {
        db.cookLogDao().add(com.akashicrecords.data.CookLog(RecipeId = recipeId, CookedAt = nowIso(), Minutes = 0, CreatedAt = nowIso()))
        db.cookLogDao().forRecipe(recipeId)
    }

// « Ce jour-là »: the entries written on this day in every past year (most recent first), with how many years ago.
// A 29 February looks at the 28th in the other years (LocalDate.minusYears).
internal fun sameDayPastYears(
    byDate: Map<LocalDate, com.akashicrecords.data.JournalEntry>, date: LocalDate,
): List<Pair<Int, com.akashicrecords.data.JournalEntry>> {
    val first = byDate.keys.minOfOrNull { it.year } ?: return emptyList()
    return (1..(date.year - first).coerceAtLeast(0)).mapNotNull { n ->
        byDate[date.minusYears(n.toLong())]?.takeIf { it.Text.isNotBlank() || it.Title.isNotBlank() }?.let { n to it }
    }
}

internal fun yearsAgoLabel(n: Int): String = if (n == 1) "Il y a un an" else "Il y a $n ans"
