package com.akashicrecords

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import com.akashicrecords.journaux.AutoSave
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// Something arrived from another device: Organisation, Calendrier and Collections are no longer drawn again from
// scratch (an open page, editor or cover picker would close with what was being done). They read their rows again in
// place instead, as the Archives do. [LocalShownSync] is the sync counter as these sections see it: it moves when
// rows arrive, but not while the keyboard is open (what is being typed is never replaced; it moves once it closes).
val LocalShownSync = compositionLocalOf { 0 }

/** Runs [reload] each time rows arrived from another device (not when first shown, not while typing). */
@Composable
fun OnSynced(reload: () -> Unit) {
    val synced = LocalShownSync.current
    var seen by remember { mutableStateOf(synced) }
    val latest by rememberUpdatedState(reload)
    LaunchedEffect(synced) {
        if (synced != seen) { seen = synced; latest() }
    }
}

/** One field of a three-way merge: the user's value when they changed it since [base], otherwise the row's [current]. */
fun <V> keepEdit(base: V, edited: V, current: V): V = if (edited != base) edited else current

/**
 * A row open in a page and edited in place (saved by AutoSave), that follows the other devices: [value] is what the
 * page shows and edits, [base] the row as last read or written. A save re-reads the row and writes only the fields
 * changed here ([merge]: base, edited, current → row to write), so a tier, a cover or a bin set elsewhere meanwhile is
 * never written back stale; rows that arrive are merged in the same way (fields being edited here stay).
 */
class LiveRow<T : Any>(private val merge: (base: T, edited: T, current: T) -> T) {
    private val state = mutableStateOf<T?>(null)
    var value: T?
        get() = state.value
        set(v) { state.value = v }
    var base: T? = null
        private set

    // `var project by row`: the page reads and edits [value] as a plain variable.
    operator fun getValue(thisRef: Any?, property: kotlin.reflect.KProperty<*>): T? = value
    operator fun setValue(thisRef: Any?, property: kotlin.reflect.KProperty<*>, v: T?) { value = v }

    /** The row as read from the database now. */
    fun take(fresh: T) {
        val b = base
        val v = value
        value = if (b == null || v == null) fresh else merge(b, v, fresh)
        base = fresh
    }

    /** A change already written to the row by someone else here (a cover stored directly): shown, not counted as an edit. */
    fun external(change: (T) -> T) {
        value = value?.let(change)
        base = base?.let(change)
    }

    /** The row to write for [edited] (its base was [before]), given the row as it is now in the database. */
    fun toWrite(before: T, edited: T, current: T): T = merge(before, edited, current)

    /** After [written] went to the database (its base was [before]): what is typed meanwhile stays, the rest follows it. */
    fun written(before: T, written: T) {
        value = value?.let { merge(before, it, written) }
        base = written
    }
}

/**
 * Loads [row] (and again each time rows arrive), saves it as it is edited. [load] returns null when the row is gone
 * (moved to the bin on another device): [onGone] then closes the page, and nothing is written back.
 */
@Composable
fun <T : Any> LiveRowEffects(row: LiveRow<T>, key: Any, load: suspend () -> T?, update: suspend (T) -> Unit, onGone: () -> Unit) {
    val synced = LocalShownSync.current
    val gone by rememberUpdatedState(onGone)
    LaunchedEffect(key, synced) {
        val fresh = withContext(Dispatchers.IO) { load() }
        if (fresh == null) { if (row.value != null) gone(); return@LaunchedEffect }
        row.take(fresh)
    }
    val v = row.value ?: return
    AutoSave(v) { edited -> saveLiveRow(row, edited, load, update) }
}

/** One save of [row]: the row re-read, only the edited fields written. */
suspend fun <T : Any> saveLiveRow(row: LiveRow<T>, edited: T, load: suspend () -> T?, update: suspend (T) -> Unit) {
    val before = row.base ?: return
    val written = withContext(Dispatchers.IO) {
        val current = load() ?: return@withContext null // gone meanwhile: never brought back by a late save
        val merged = row.toWrite(before, edited, current)
        if (merged != current) update(merged)
        merged
    } ?: return
    withContext(Dispatchers.Main) { row.written(before, written) }
}
