package com.akashicrecords.sync

import android.database.Cursor
import androidx.sqlite.db.SupportSQLiteDatabase
import androidx.sqlite.db.SupportSQLiteStatement
import org.json.JSONArray
import org.json.JSONObject
import java.util.SortedMap
import java.util.TreeMap
import java.util.UUID

/** One synchronised table. [localOnly] columns never leave the device and are kept as they are on an update. */
/** [matchColumn]: a column that says "this is the same thing" even when two devices each created their own row
 * (a journal entry's day, compared on its first [matchPrefix] characters): such rows are joined and merged. */
data class SyncTable(
    val entityType: String,
    val table: String,
    val localOnly: Set<String> = emptySet(),
    val matchColumn: String? = null,
    val matchPrefix: Int = Int.MAX_VALUE,
    /** Same idea with several columns that must all be equal. Used when [matchColumn] is not set. */
    val matchColumns: List<String> = emptyList(),
    /** Columns holding the row id of another synchronised item: column -> that item's entity type. Row ids differ
     * from one device to the next, so on the wire such a column carries the target's sync id. */
    val refs: Map<String, String> = emptyMap(),
    /** References whose target type depends on another column of the same row. */
    val kindRefs: List<KindRef> = emptyList(),
    /** Text columns holding a decimal number (budget amounts): always written with a point. An older row written
     * "-9,12" is rewritten before comparing, or the same amount would look different on two devices. */
    val decimalTextColumns: List<String> = emptyList(),
    /** References the row cannot live without (the PC's `NOT NULL REFERENCES ... ON DELETE CASCADE`: a task without its
     * project). When the target is gone the row is treated as deleted, on both ends: it is never sent with an empty
     * link, and a row received with an empty link (an older version did send 0) is deleted instead of stored. */
    val requiredRefs: List<String> = emptyList(),
    /** Columns that are one value for a merge (a poem's Text and RichContent): whichever side wins takes them all. */
    val fieldGroups: List<List<String>> = emptyList(),
    /** Whether an entity arriving for the first time joins a row already linked here under another entity when their match
     * columns agree (the same thing created on two devices at once). False where one device can hold two such rows: two
     * tasks with the same text in one project stay two. Same flag in the desktop SyncTable (JoinLinked). */
    val joinLinked: Boolean = true,
) {
    val allMatchColumns: List<String> get() = matchColumn?.let(::listOf) ?: matchColumns

    /** The entity type [column] points at for this row, or null when it is not a reference (or its kind is
     * unknown: the value then travels as it is). */
    fun targetOf(column: String, row: Map<String, Any?>): String? {
        refs[column]?.let { return it }
        for (k in kindRefs) {
            if (k.idColumn != column) continue
            val kind = row[k.kindColumn] as? String ?: return null
            return if (k.kinds != null) k.kinds[kind] else kind
        }
        return null
    }
}

/** [idColumn] holds a row id whose table is named by [kindColumn]. [kinds] maps the kind's values to entity types;
 * null = the value is the entity type. */
data class KindRef(val idColumn: String, val kindColumn: String, val kinds: Map<String, String>? = null)

class SyncReport {
    var pulled = 0
    var inserted = 0
    var updated = 0
    var deleted = 0
    var adopted = 0
    var pushed = 0
    var pushedDeletes = 0
    /** Tracks another device deleted (« Supprimer partout »): their FilePath, for the app to delete its own copy. */
    val removedMusic = mutableListOf<String>()
    /** Rows left out of this run because they are being edited (see [SyncEngine.isHeld]). */
    var held = 0
    var conflicts = 0   // entities changed on both sides since the last sync (merged field by field)
    var setAside = 0    // fields both sides wrote differently: ours kept, theirs saved in sync_conflict
    var waiting = 0     // rows waiting for an item they point at that has not arrived yet
    var failed = 0      // rows received that this database refused (kept in sync_failed, tried again at each pull)
    /** Items deleted on one side and edited on the other, kept by edit-beats-delete (for a one-line notice). */
    val revived = mutableListOf<SyncRevived>()
    /** Nothing was sent: [SyncEngine.confirmPush] said to wait (a device back after a long time). */
    var pushHeld = false

    /** The hub was put back from a backup (its journal id changed): this phone started over with it. */
    var hubRestored = false
    var cursor = 0L
    val received get() = inserted + updated + deleted
    val nothingToDo get() = inserted + updated + deleted + adopted + pushed + pushedDeletes == 0
    override fun toString() =
        "recu $pulled (ajouts $inserted, modifs $updated, suppressions $deleted, reconnus $adopted) ; " +
            "envoye $pushed (dont suppressions $pushedDeletes) ; conflits $conflicts (versions mises de cote $setAside) ; curseur $cursor" +
            (if (hubRestored) " ; serveur remis depuis une sauvegarde : tout renvoye" else "")
}

/** An item deleted on one device and edited on another: the edit won, the item stays ([deletedHere]: deleted on this
 * device and back; otherwise the delete came from [device]). Same as the desktop's SyncRevived. */
data class SyncRevived(val entityType: String, val syncId: String, val label: String, val deletedHere: Boolean, val device: String)

/** Raised instead of doing something that looks like a mistake (see [SyncEngine.maxDeleteShare]). */
class SyncSafetyException(message: String, /** The delete brake stopped the run: this many deletions wait (0 = another safety stop). */ val brakeDeletes: Int = 0) : Exception(message)

/**
 * Keeps the listed tables of the phone database in step with the hub. Same method as the desktop engine
 * (src/AkashicRecords.Sync/SyncEngine.cs), kept in step with it by hand:
 *
 * the Room tables are not altered and the DAOs are not involved. Each row is compared with what was last
 * synchronised (a hash kept in `sync_map`) and what to send is derived from that. A row is the durable truth,
 * the "outbox" is recomputed at every run, so a kill or a lost connection loses nothing and resending is harmless.
 *
 * Conflict policy, when a row changed here AND on the hub since the last sync:
 *  - merged field by field against the last synchronised version (`sync_map.synced_values`): a field only one
 *    side touched takes that side's value;
 *  - a field both sides changed keeps this device's value, and the other one is written to `sync_conflict` so
 *    the user can read it and take it back: nothing is lost silently;
 *  - an edit beats a delete, whichever side did which.
 */
class SyncEngine(private val db: SupportSQLiteDatabase, private val hub: RowTransport, private val tables: List<SyncTable>) {

    /** Safety brake: a run that would delete more than this share of a table's synchronised rows on the hub
     * (and more than [minDeletesForBrake]) stops instead. A database swapped under the engine looks exactly
     * like "the user deleted everything". */
    var maxDeleteShare = 0.90
    var minDeletesForBrake = 50 // a small store (a new profile) emptying most of its rows is ordinary use

    /** The user said the deletions the brake stopped are wanted (« C'était voulu ») : this run sends them. Set for one run. */
    var allowMassDelete = false

    /** A row being edited right now (entity type, row id): left out of this run, neither sent nor taken for deleted
     * (SyncHold). Nothing is held by default. */
    var isHeld: (String, Long) -> Boolean = { _, _ -> false }

    /** Asked once, after the first pull and before anything is sent: false = send nothing this run ([SyncReport.pushHeld]).
     * `report.conflicts` then counts this device's changes that met changes made elsewhere meanwhile. Null = always send. */
    var confirmPush: ((SyncReport) -> Boolean)? = null

    /** Receive only: nothing is sent this run (a hold waiting for « Envoyer quand même »). */
    var pullOnly = false

    /** The clock edits are dated with (UTC millis; the unit tests set it). */
    var nowMs: () -> Long = System::currentTimeMillis
    private var heldThisRun = HashSet<String>()

    fun run(): SyncReport {
        val report = SyncReport()
        ensureSchema()
        val infos = tables.mapNotNull { TableInfo.load(db, it) }
        infos.forEach { it.normalizeDecimalText(db) }
        infos.forEach(::backfillAncestors)
        infos.forEach(::repairTextRefs)
        stampEdits(infos)

        // A database that has read nothing yet gets every type's rows from the journal itself.
        if (cursor() == 0L) setCaughtUp(infos)
        pull(infos, report)
        catchUp(infos, report)
        fillNewColumns(infos, report)
        if (!pullOnly && confirmPush?.invoke(report) == false) report.pushHeld = true
        for (round in 0 until 4) {
            if (pullOnly || report.pushHeld) break
            scanLinked = 0
            scanDeleted = 0
            val pending = infos.flatMap { scan(it) }
            checkDeleteBrake()
            if (pending.isEmpty()) break
            val conflicts = push(pending, report)
            pull(infos, report)
            if (conflicts == 0) break // otherwise: rebased on the hub's revision, send again
        }
        report.cursor = cursor()
        report.held = heldThisRun.size
        report.failed = db.query("SELECT COUNT(*) FROM sync_failed").use { c -> if (c.moveToFirst()) c.getInt(0) else 0 }
        return report
    }

    /**
     * How many changes of this database the next run would send (rows added, changed or deleted since they were last
     * synchronised), counted the way the scan sees them but without writing anything. For the sync line (« 3 changements
     * à envoyer ») when the hub cannot be reached. 0 for a database that never synchronised. Same as the desktop's.
     */
    fun pendingCount(): Int {
        val hasMap = db.query("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'sync_map'").use { c -> c.moveToFirst() && c.getLong(0) > 0 }
        if (!hasMap) return 0
        ensureSchema()
        stampEdits(tables.mapNotNull { TableInfo.load(db, it) })
        var count = 0
        for (t in tables.mapNotNull { TableInfo.load(db, it) }) {
            val byLocal = allMaps(t.def.entityType).filter { it.localId != null && !it.deleted }.associateBy { it.localId!! }
            val seen = HashSet<Long>()
            for ((id, values) in t.readAll(db)) {
                seen += id
                val map = byLocal[id]
                if (map == null || map.syncedHash != SyncValues.sha(SyncValues.canonical(values))) count++
            }
            count += byLocal.keys.count { it !in seen }
        }
        return count
    }

    /** Where this database stopped reading the hub's journal (0 = never read). */
    fun localCursor(): Long {
        ensureSchema()
        return cursor()
    }

    /**
     * Starts the exchange over with the hub as it is now (a new or reset hub, or one restored from an old backup):
     * the journal is read again from the start and every row of this database is sent again, on top of whatever
     * the hub holds (merged field by field where it changed there too). Sync ids are kept, so a hub that still
     * knows a row recognises it instead of getting a copy. Nothing is deleted, here or on the hub.
     */
    fun resetForHub(forgetDeletes: Boolean = false) {
        ensureSchema()
        transaction {
            if (forgetDeletes) forgetPendingDeletes()
            // What the hub holds up to where this phone had read is not newer than this phone's rows: sent on top, as before.
            resetState(cursor())
        }
    }

    /** « Réinitialiser » by hand ([resetForHub] with forgetDeletes): rows gone from this database since the last sync are
     * not sent as deletions any more (what the delete brake stopped stays stopped); they come back from the hub instead.
     * Same as the desktop's ForgetPendingDeletes. */
    private fun forgetPendingDeletes() {
        for (t in tables) {
            val exists = db.query("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = ?", arrayOf<Any?>(t.table)).use { c -> c.moveToFirst() && c.getLong(0) > 0 }
            if (!exists) continue
            db.execSQL(
                "DELETE FROM sync_map WHERE entity_type = ? AND deleted = 0 AND local_id IS NOT NULL AND local_id NOT IN (SELECT rowid FROM `${t.table}`)",
                arrayOf<Any?>(t.entityType),
            )
        }
    }

    /**
     * Starts over with the hub (see [resetForHub]). [floor]: the journal rows at or below it are older than this phone's
     * rows (a restored backup's, or what this phone had already read): they only give their revision, and this phone's
     * version goes on top of them ([staleAfterReset]); a row this phone deleted since is deleted there again. The rows
     * above it were written after the restore by another device: every revision is forgotten (rev = 0) so they are
     * merged against the last synchronised version, the newer edit winning ([SyncValues.mergeAfterReset]), instead of
     * being skipped and overwritten by this phone's older copy. Same as the desktop's ResetState.
     */
    private fun resetState(floor: Long) {
        // "not sent as it is": the next scan sends every live row again. synced_values stays: the ancestor of the merge.
        db.execSQL("UPDATE sync_map SET synced_hash = NULL WHERE deleted = 0 AND local_id IS NOT NULL")
        db.execSQL("UPDATE sync_map SET rev = 0")
        db.execSQL("DELETE FROM sync_state WHERE key IN ('cursor', ?)", arrayOf<Any?>(CAUGHT_UP_KEY))
        db.execSQL(
            "INSERT INTO sync_state(key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            arrayOf<Any?>(RESTORE_FLOOR_KEY, floor.toString()),
        )
        db.execSQL("DELETE FROM sync_deferred")
        // Rows refused under the old journal: the journal read again brings them back (and their revisions mean nothing now).
        db.execSQL("DELETE FROM sync_failed")
    }

    private fun restoreFloor(): Long? =
        db.query("SELECT value FROM sync_state WHERE key = ?", arrayOf<Any?>(RESTORE_FLOOR_KEY)).use { c -> if (c.moveToFirst()) c.getString(0).toLongOrNull() else null }

    /**
     * A journal row read again after a reset, at or below the floor (see [resetState]): older than this phone's version.
     * Its revision is taken (this phone's version then goes on top of it), nothing else; a row deleted here and alive
     * there gets its delete sent again. False when the row is to be applied as usual. Same as the desktop's.
     */
    private fun staleAfterReset(row: JSONObject, floor: Long?): Boolean {
        val seq = row.optLong("seq", 0)
        if (floor == null || seq <= 0 || seq > floor) return false
        val type = row.getString("entity_type")
        val syncId = row.getString("entity_id")
        val rev = row.getLong("rev")
        val map = mapBySyncId(type, syncId) ?: return false // never known here: applied as usual
        if (rev <= map.rev) return true
        if (map.deleted) {
            val gone = row.optBoolean("deleted") || row.isNull("payload")
            db.execSQL(
                "UPDATE sync_map SET rev = ?, synced_hash = ? WHERE entity_type = ? AND sync_id = ?",
                arrayOf<Any?>(rev, if (gone) null else RESEND_DELETE, type, syncId),
            )
        } else {
            db.execSQL("UPDATE sync_map SET rev = ? WHERE entity_type = ? AND sync_id = ?", arrayOf<Any?>(rev, type, syncId))
        }
        return true
    }

    // ---- The hub's journal id (HubStore.Journal.cs, same as the desktop engine). A hub put back from a backup hands
    // out again sequence numbers this phone has already read past; its journal id is new. Seen changed: start over
    // with it (resetState), at once, without asking: nothing is deleted anywhere, everything here is sent again and
    // merged with what the hub holds. A hub that sends no id (older than this) keeps only the head_seq check.

    /** True when this phone started over (the hub's journal is not the one it last synchronised with). */
    private fun followJournal(page: JSONObject): Boolean {
        val journalId = if (page.isNull("journal_id")) null else page.optString("journal_id")
        if (journalId.isNullOrEmpty()) return false
        return transaction {
            val known = db.query("SELECT value FROM sync_state WHERE key = ?", arrayOf<Any?>(JOURNAL_KEY))
                .use { c -> if (c.moveToFirst()) c.getString(0) else null }
            val restart = known != null && known != journalId
            // The backup's rows that this phone had read are older than its own (see resetState). Where the backup ends is
            // told by the hub; an older hub does not say: its head now (rows another device sent meanwhile then count as old).
            val base = if (page.has("journal_base") && !page.isNull("journal_base")) page.getLong("journal_base") else page.optLong("head_seq", 0)
            if (restart) resetState(minOf(cursor(), base))
            if (known != journalId) {
                db.execSQL(
                    "INSERT INTO sync_state(key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
                    arrayOf<Any?>(JOURNAL_KEY, journalId),
                )
            }
            restart
        }
    }

    /** The edit time a received row carries, null when it has none (an older app, the hub's own rows). */
    private fun editedAtOf(payload: JSONObject?): Long? = SyncValues.parseUtc(payload?.optString(SyncValues.EDITED_AT_KEY)?.takeIf { it.isNotEmpty() })

    /**
     * Dates this phone's edits: a linked row whose content differs from what was last synchronised, and from what was
     * last seen here, was edited since: `edited_at` = now. Run at the start of each sync and by [pendingCount] (called
     * after a run that could not reach the hub), so an edit made offline is dated close to when it was made, not when
     * the hub comes back. Same as the desktop's StampEdits.
     */
    private fun stampEdits(infos: List<TableInfo>) = transaction {
        val now = SyncValues.isoUtc(nowMs())
        for (t in infos) {
            class Known(val syncId: String, val rev: Long, val synced: String?, val seen: String?, val values: String?)
            val known = db.query(
                "SELECT local_id, sync_id, rev, synced_hash, seen_hash, synced_values FROM sync_map WHERE entity_type = ? AND alias = 0 AND deleted = 0 AND local_id IS NOT NULL",
                arrayOf<Any?>(t.def.entityType),
            ).use { c ->
                buildMap {
                    while (c.moveToNext()) put(
                        c.getLong(0),
                        Known(c.getString(1), c.getLong(2), if (c.isNull(3)) null else c.getString(3), if (c.isNull(4)) null else c.getString(4), if (c.isNull(5)) null else c.getString(5)),
                    )
                }
            }
            val toFill = sortedSetOf<String>()
            for ((id, values) in t.readAll(db)) {
                val m = known[id] ?: continue
                val json = SyncValues.canonical(values)
                val hash = SyncValues.sha(json)
                if (hash == m.synced) continue
                // A column this row was never synchronised with (added by an update of the app), still empty here: not an
                // edit. When it is the only difference the row is in step again, and the column is filled from the hub
                // (fillNewColumns) instead of its emptiness being sent over the other side's value. Same as the desktop.
                if (m.synced != null && m.values != null) {
                    val ancestor = t.project(JSONObject(m.values))
                    val added = values.keys.filter { it !in ancestor }
                    val emptyAdded = added.filter { SyncValues.isEmpty(values[it]) }
                    toFill += emptyAdded
                    if (added.isNotEmpty() && emptyAdded.size == added.size && ancestor.all { (k, v) -> values[k] == v }) {
                        upsertMap(t.def.entityType, m.syncId, id, m.rev, json, false)
                        continue
                    }
                }
                if (hash == m.seen) continue
                db.execSQL("UPDATE sync_map SET edited_at = ?, seen_hash = ? WHERE entity_type = ? AND sync_id = ?", arrayOf<Any?>(now, hash, t.def.entityType, m.syncId))
            }
            if (toFill.isNotEmpty()) addToFill(t.def.entityType, toFill)
        }
    }

    // ---- Columns added by an update of the app (TransitionStep.DoneAt, 2026-12-09), same as the desktop engine: a
    // device that gets the column after another one has filled it does not take its own emptiness for an edit
    // (stampEdits), then gets the values from the hub (the journal will not bring those rows again).
    // `sync_state.fill:<type>` lists the columns waiting for that.

    private fun fillListed(type: String): String? =
        db.query("SELECT value FROM sync_state WHERE key = ?", arrayOf<Any?>(FILL_KEY + type)).use { c -> if (c.moveToFirst()) c.getString(0) else null }

    private fun addToFill(type: String, columns: Collection<String>) {
        val set = (fillListed(type) ?: "").split(',').filter { it.isNotEmpty() }.toSortedSet()
        if (!set.addAll(columns)) return
        db.execSQL(
            "INSERT INTO sync_state(key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            arrayOf<Any?>(FILL_KEY + type, set.joinToString(",")),
        )
    }

    /** Fills the columns listed in `fill:<type>` from the hub's current state where they are empty here, then forgets them. */
    private fun fillNewColumns(infos: List<TableInfo>, report: SyncReport) {
        for (t in infos) {
            val type = t.def.entityType
            val columns = (fillListed(type) ?: continue).split(',').filter { it.isNotEmpty() }.toSet()
            class Latest(val rev: Long, val device: String, val payload: JSONObject)
            val latest = HashMap<String, Latest>()
            var listed = true
            var after: String? = null
            while (true) {
                val page = hub.snapshot(type, after, PULL_PAGE)
                if (page == null) { listed = false; break }
                val entities = page.getJSONArray("entities")
                for (i in 0 until entities.length()) {
                    val e = entities.getJSONObject(i)
                    if (e.getString("entity_type") != type || e.optBoolean("deleted") || e.isNull("payload")) continue
                    latest[e.getString("entity_id")] = Latest(e.getLong("rev"), e.optString("last_device", "?"), e.getJSONObject("payload"))
                }
                if (!page.optBoolean("has_more") || page.isNull("next_after_id")) break
                after = page.getString("next_after_id")
            }
            if (!listed) {
                // A transport without a listing: the journal, keeping each entity's latest version.
                latest.clear()
                val stop = cursor()
                var since = 0L
                while (since < stop) {
                    val page = hub.pull(since, PULL_PAGE)
                    val rows = page.getJSONArray("rows")
                    for (i in 0 until rows.length()) {
                        val row = rows.getJSONObject(i)
                        if (row.getString("entity_type") != type) continue
                        if (row.optBoolean("deleted") || row.isNull("payload")) latest.remove(row.getString("entity_id"))
                        else latest[row.getString("entity_id")] = Latest(row.getLong("rev"), row.optString("device_id", "?"), row.getJSONObject("payload"))
                    }
                    val next = page.getLong("next_cursor")
                    if (!page.getBoolean("has_more") || next <= since) break
                    since = next
                }
            }
            transaction {
                for ((syncId, e) in latest) guarded(type, syncId, e.rev, e.payload.toString(), e.device) { fillRow(t, syncId, e.payload, columns, report) }
                db.execSQL("DELETE FROM sync_state WHERE key = ?", arrayOf<Any?>(FILL_KEY + type))
            }
        }
    }

    private fun fillRow(t: TableInfo, syncId: String, payload: JSONObject, columns: Set<String>, report: SyncReport) {
        val map = mapBySyncId(t.def.entityType, syncId) ?: return
        val id = map.localId ?: return
        if (map.deleted) return
        val local = t.readRow(db, id) ?: return
        val theirs = fromWire(t, t.project(payload)) ?: return // points at something not here yet
        val take = TreeMap<String, Any?>()
        for (c in columns) if (local.containsKey(c) && SyncValues.isEmpty(local[c]) && theirs.values.containsKey(c) && !SyncValues.isEmpty(theirs.values[c])) take[c] = theirs.values[c]
        if (take.isEmpty()) return
        val clean = SyncValues.sha(SyncValues.canonical(local)) == map.syncedHash
        t.update(db, id, take)
        // In step before: still in step (what the hub holds). Edited here: the edit goes with the hub's value.
        if (clean) upsertMap(t.def.entityType, syncId, id, map.rev, t.jsonOfRow(db, id), false)
        report.updated++
    }

    // ------------------------------------------------------------------ schema & state

    private fun ensureSchema() {
        db.execSQL(
            "CREATE TABLE IF NOT EXISTS sync_map(entity_type TEXT NOT NULL, sync_id TEXT NOT NULL, local_id INTEGER, " +
                "rev INTEGER NOT NULL, synced_hash TEXT, deleted INTEGER NOT NULL DEFAULT 0, PRIMARY KEY(entity_type, sync_id))",
        )
        db.execSQL("CREATE INDEX IF NOT EXISTS sync_map_local ON sync_map(entity_type, local_id)")
        db.execSQL("CREATE TABLE IF NOT EXISTS sync_state(key TEXT PRIMARY KEY, value TEXT NOT NULL)")
        db.execSQL(SyncConflicts.CREATE)
        // Rows as received that point at an item not here yet.
        db.execSQL(
            "CREATE TABLE IF NOT EXISTS sync_deferred(id INTEGER PRIMARY KEY AUTOINCREMENT, entity_type TEXT NOT NULL, " +
                "sync_id TEXT NOT NULL, rev INTEGER NOT NULL, payload TEXT NOT NULL, device TEXT NOT NULL)",
        )
        // Rows received that this database refused (see guarded): tried again at each pull.
        db.execSQL(
            "CREATE TABLE IF NOT EXISTS sync_failed(id INTEGER PRIMARY KEY AUTOINCREMENT, entity_type TEXT NOT NULL, sync_id TEXT NOT NULL, " +
                "rev INTEGER NOT NULL, payload TEXT, device TEXT NOT NULL, error TEXT NOT NULL, created_at TEXT NOT NULL)",
        )
        // The row as last synchronised (canonical JSON): the common ancestor of a field-by-field merge.
        val hasValues = db.query("SELECT COUNT(*) FROM pragma_table_info('sync_map') WHERE name = 'synced_values'").use { c -> c.moveToFirst() && c.getLong(0) > 0 }
        if (!hasValues) db.execSQL("ALTER TABLE sync_map ADD COLUMN synced_values TEXT")
        // An alias: a second hub entity for a row already linked here (see the desktop engine).
        val hasAlias = db.query("SELECT COUNT(*) FROM pragma_table_info('sync_map') WHERE name = 'alias'").use { c -> c.moveToFirst() && c.getLong(0) > 0 }
        if (!hasAlias) db.execSQL("ALTER TABLE sync_map ADD COLUMN alias INTEGER NOT NULL DEFAULT 0")
        // The row id an entity last had here, kept after a delete (see MapEntry.lastLocalId).
        val hasLast = db.query("SELECT COUNT(*) FROM pragma_table_info('sync_map') WHERE name = 'last_local_id'").use { c -> c.moveToFirst() && c.getLong(0) > 0 }
        if (!hasLast) db.execSQL("ALTER TABLE sync_map ADD COLUMN last_local_id INTEGER")
        // When this phone's version of a row was last edited (UTC, ISO 8601) and the row's hash then (see stampEdits).
        val hasEdited = db.query("SELECT COUNT(*) FROM pragma_table_info('sync_map') WHERE name = 'edited_at'").use { c -> c.moveToFirst() && c.getLong(0) > 0 }
        if (!hasEdited) { db.execSQL("ALTER TABLE sync_map ADD COLUMN edited_at TEXT"); db.execSQL("ALTER TABLE sync_map ADD COLUMN seen_hash TEXT") }
        // The device whose version was kept when this phone's own was set aside (the card names it).
        val hasKept = db.query("SELECT COUNT(*) FROM pragma_table_info('sync_conflict') WHERE name = 'kept_device'").use { c -> c.moveToFirst() && c.getLong(0) > 0 }
        if (!hasKept) db.execSQL("ALTER TABLE sync_conflict ADD COLUMN kept_device TEXT")
    }

    private fun cursor(): Long =
        db.query("SELECT value FROM sync_state WHERE key = 'cursor'").use { c -> if (c.moveToFirst()) c.getString(0).toLong() else 0L }

    private fun setCursor(value: Long) =
        db.execSQL(
            "INSERT INTO sync_state(key, value) VALUES ('cursor', ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            arrayOf<Any?>(value.toString()),
        )

    private inline fun <T> transaction(block: () -> T): T {
        db.beginTransaction()
        try {
            val r = block()
            db.setTransactionSuccessful()
            return r
        } finally {
            db.endTransaction()
        }
    }

    // ------------------------------------------------------------------ pull

    private fun pull(infos: List<TableInfo>, report: SyncReport) {
        while (true) {
            val cursor = cursor()
            val page = hub.pull(cursor, PULL_PAGE)
            if (followJournal(page)) {
                report.hubRestored = true
                setCaughtUp(infos) // read from the start of the journal: every type comes with it
                continue
            }
            if (page.getLong("head_seq") < cursor) {
                throw SyncSafetyException(
                    "Le serveur est en retard sur ce téléphone (serveur : ${page.getLong("head_seq")}, ici : $cursor). " +
                        "Ce n'est pas le même serveur, ou il a été réinitialisé. Rien n'a été modifié. " +
                        "Si c'est voulu : « Réinitialiser la synchro » dans les réglages de synchro.",
                )
            }
            val rows = page.getJSONArray("rows")
            transaction {
                val floor = restoreFloor()
                for (i in 0 until rows.length()) {
                    val row = rows.getJSONObject(i)
                    val table = infos.firstOrNull { it.def.entityType == row.getString("entity_type") } ?: continue
                    report.pulled++
                    if (staleAfterReset(row, floor)) continue
                    applyGuarded(table, row, report)
                }
                retryDeferred(infos, report)
                setCursor(page.getLong("next_cursor"))
                if (floor != null && page.getLong("next_cursor") >= floor) db.execSQL("DELETE FROM sync_state WHERE key = ?", arrayOf<Any?>(RESTORE_FLOOR_KEY))
            }
            if (!page.getBoolean("has_more")) break
        }
    }

    // ---- Types this database did not synchronise until now (same as the desktop engine).
    //
    // The pull skips rows of a type the running version does not list (or whose table is not in this database yet)
    // and moves its cursor past them: when a later version adds that type, those rows would never arrive.
    // `sync_state.caught_up` lists the types this database was last synchronised with; a type that is not in it gets
    // its existing rows fetched once from the hub's current state and applied like any incoming row (what this
    // device already has is recognised, not duplicated).

    /** The types recorded as caught up; null = never recorded (synchronised by an engine older than this list). */
    private fun caughtUp(): Set<String>? =
        db.query("SELECT value FROM sync_state WHERE key = ?", arrayOf<Any?>(CAUGHT_UP_KEY))
            .use { c -> if (c.moveToFirst()) c.getString(0).split(',').filter { it.isNotEmpty() }.toSet() else null }

    private fun setCaughtUp(infos: List<TableInfo>) =
        db.execSQL(
            "INSERT INTO sync_state(key, value) VALUES (?, ?) ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            arrayOf<Any?>(CAUGHT_UP_KEY, infos.map { it.def.entityType }.sorted().joinToString(",")),
        )

    private fun catchUp(infos: List<TableInfo>, report: SyncReport) {
        val done = caughtUp()
        val missing = infos.filter { done == null || it.def.entityType !in done }
        val replay = mutableListOf<TableInfo>()
        for (t in missing) {
            var after: String? = null
            while (true) {
                val page = hub.snapshot(t.def.entityType, after, PULL_PAGE)
                if (page == null) { replay += t; break } // no listing on this transport: the journal, below
                val entities = page.getJSONArray("entities")
                transaction {
                    for (i in 0 until entities.length()) {
                        val e = entities.getJSONObject(i)
                        if (e.getString("entity_type") != t.def.entityType) continue
                        report.pulled++
                        applyGuarded(t, JSONObject(e.toString()).put("device_id", e.optString("last_device", "?")), report)
                    }
                    retryDeferred(infos, report)
                }
                if (!page.optBoolean("has_more") || page.isNull("next_after_id")) break
                after = page.getString("next_after_id")
            }
        }
        if (replay.isNotEmpty()) {
            // The whole journal again, keeping only those types (what this device already has is skipped by revision).
            val stop = cursor()
            var since = 0L
            while (since < stop) {
                val page = hub.pull(since, PULL_PAGE)
                val rows = page.getJSONArray("rows")
                transaction {
                    for (i in 0 until rows.length()) {
                        val row = rows.getJSONObject(i)
                        val t = replay.firstOrNull { it.def.entityType == row.getString("entity_type") } ?: continue
                        report.pulled++
                        applyGuarded(t, row, report)
                    }
                    retryDeferred(infos, report)
                }
                val next = page.getLong("next_cursor")
                if (!page.getBoolean("has_more") || next <= since) break
                since = next
            }
        }
        if (done != infos.map { it.def.entityType }.toSet()) setCaughtUp(infos)
    }

    private fun apply(t: TableInfo, row: JSONObject, report: SyncReport) {
        val syncId = row.getString("entity_id")
        val rev = row.getLong("rev")
        val device = row.optString("device_id", "?")
        if (row.optBoolean("deleted") || row.isNull("payload")) {
            applyRemote(t, syncId, rev, null, device, report)
            return
        }
        val resolved = fromWire(t, t.project(row.getJSONObject("payload")))
        if (resolved == null) {
            // It points at an item that has not arrived yet: kept as received, applied once it has.
            db.execSQL(
                "INSERT INTO sync_deferred(entity_type, sync_id, rev, payload, device) VALUES (?, ?, ?, ?, ?)",
                arrayOf<Any?>(t.def.entityType, syncId, rev, row.getJSONObject("payload").toString(), device),
            )
            return
        }
        // A link it cannot live without points at nothing (its parent was deleted): it is deleted too.
        applyRemote(t, syncId, rev, if (resolved.orphan) null else resolved.values, device, report, editedAtOf(row.optJSONObject("payload")))
    }

    private class Deferred(val id: Long, val type: String, val syncId: String, val rev: Long, val payload: String, val device: String)

    /** Rows set aside because they pointed at something unknown: tried again now that more has arrived. */
    private fun retryDeferred(infos: List<TableInfo>, report: SyncReport) {
        var progress = true
        while (progress) {
            progress = false
            val waiting = db.query("SELECT id, entity_type, sync_id, rev, payload, device FROM sync_deferred ORDER BY id").use { c ->
                buildList { while (c.moveToNext()) add(Deferred(c.getLong(0), c.getString(1), c.getString(2), c.getLong(3), c.getString(4), c.getString(5))) }
            }
            for (w in waiting) {
                val t = infos.firstOrNull { it.def.entityType == w.type }
                val known = mapBySyncId(w.type, w.syncId)
                val obsolete = t == null || (known != null && known.rev >= w.rev)
                val resolved = if (obsolete) null else fromWire(t!!, t.project(JSONObject(w.payload)))
                if (!obsolete && resolved == null) continue // still waiting
                if (!obsolete) guarded(w.type, w.syncId, w.rev, w.payload, w.device) { applyRemote(t!!, w.syncId, w.rev, if (resolved!!.orphan) null else resolved.values, w.device, report, editedAtOf(JSONObject(w.payload))) }
                db.execSQL("DELETE FROM sync_deferred WHERE id = ?", arrayOf<Any?>(w.id))
                progress = true
            }
        }
        retryFailed(infos, report)
        report.waiting = db.query("SELECT COUNT(*) FROM sync_deferred").use { c -> if (c.moveToFirst()) c.getInt(0) else 0 }
    }

    /**
     * Applies one received row so that a row this database refuses (a constraint the hub does not know about) cannot
     * stop the whole pull: its changes are undone, it is written down in `sync_failed` and the pull goes on. It is tried
     * again at each pull ([retryFailed]) until it goes in or a newer revision replaces it. Same as the desktop's Guarded.
     * `failedId`: the `sync_failed` row being retried (its error is updated instead of a new row being added).
     */
    private fun guarded(type: String, syncId: String, rev: Long, payload: String?, device: String, failedId: Long? = null, block: () -> Unit): Boolean {
        db.execSQL("SAVEPOINT sync_row")
        try {
            block()
            db.execSQL("RELEASE sync_row")
            return true
        } catch (e: Exception) {
            // The leading ";" keeps Android from reading « ROLLBACK » as the end of the whole transaction (API < 28).
            db.execSQL(";ROLLBACK TO sync_row")
            db.execSQL("RELEASE sync_row")
            val error = generateSequence<Throwable>(e) { it.cause }.firstNotNullOfOrNull { it.message } ?: e.javaClass.simpleName
            if (failedId != null) {
                db.execSQL("UPDATE sync_failed SET error = ? WHERE id = ?", arrayOf<Any?>(error, failedId))
            } else {
                db.execSQL(
                    "INSERT INTO sync_failed(entity_type, sync_id, rev, payload, device, error, created_at) VALUES (?, ?, ?, ?, ?, ?, ?)",
                    arrayOf<Any?>(type, syncId, rev, payload, device, error, java.text.SimpleDateFormat("yyyy-MM-dd HH:mm:ss", java.util.Locale.ROOT).format(java.util.Date())),
                )
            }
            runCatching { android.util.Log.w("Sync", "row refused $type $syncId rev $rev", e) }
            return false
        }
    }

    private fun applyGuarded(t: TableInfo, row: JSONObject, report: SyncReport) {
        val deleted = row.optBoolean("deleted") || row.isNull("payload")
        guarded(row.getString("entity_type"), row.getString("entity_id"), row.getLong("rev"), if (deleted) null else row.getJSONObject("payload").toString(),
            row.optString("device_id", "?")) { apply(t, row, report) }
    }

    private class Failed(val id: Long, val type: String, val syncId: String, val rev: Long, val payload: String?, val device: String)

    /** Rows this database refused earlier (see [guarded]): tried again, dropped once a newer revision is here. */
    private fun retryFailed(infos: List<TableInfo>, report: SyncReport) {
        val failed = db.query("SELECT id, entity_type, sync_id, rev, payload, device FROM sync_failed ORDER BY id").use { c ->
            buildList { while (c.moveToNext()) add(Failed(c.getLong(0), c.getString(1), c.getString(2), c.getLong(3), if (c.isNull(4)) null else c.getString(4), c.getString(5))) }
        }
        for (f in failed) {
            val t = infos.firstOrNull { it.def.entityType == f.type }
            val known = mapBySyncId(f.type, f.syncId)
            val obsolete = t == null || (known != null && known.rev >= f.rev)
            val row = JSONObject().put("entity_type", f.type).put("entity_id", f.syncId).put("rev", f.rev).put("device_id", f.device)
                .put("deleted", f.payload == null).put("payload", f.payload?.let(::JSONObject) ?: JSONObject.NULL)
            if (obsolete || guarded(f.type, f.syncId, f.rev, f.payload, f.device, f.id) { apply(t!!, row, report) })
                db.execSQL("DELETE FROM sync_failed WHERE id = ?", arrayOf<Any?>(f.id))
        }
    }

    // ---- References: row ids are local, so on the wire a reference carries the target's sync id.

    /** A row as it goes to the hub: each reference replaced by its target's sync id (null when the target does
     * not exist here). */
    private fun toWire(t: TableInfo, values: SortedMap<String, Any?>): JSONObject = SyncValues.toPayload(toWireValues(t, values))

    private fun toWireValues(t: TableInfo, values: SortedMap<String, Any?>): SortedMap<String, Any?> {
        val wire = TreeMap(values)
        for ((column, value) in values) {
            if (value !is Long || value == 0L) {
                // A NULL in a column that cannot be empty elsewhere: 0 (same as the desktop engine).
                if (value == null && t.def.targetOf(column, values) != null && t.isRequired(column)) wire[column] = 0L
                continue
            }
            val target = t.def.targetOf(column, values) ?: continue
            wire[column] = db.query("SELECT sync_id FROM sync_map WHERE entity_type = ? AND local_id = ? AND deleted = 0 AND alias = 0", arrayOf<Any?>(target, value))
                .use { c -> if (c.moveToFirst()) c.getString(0) else null }
                // A link to something that does not exist here says the same as no link: null, or 0 where the
                // column cannot be empty (what the receiving side would store for null anyway). A required link
                // (SyncTable.requiredRefs) never travels that way: the scan deletes such a row instead.
                ?: if (t.isRequired(column)) 0L else null
        }
        return wire
    }

    private enum class Links { FINE, ORPHAN, HOLD }

    /** ORPHAN: a required link is empty or its target row is gone from this database (the phone has no foreign keys,
     * so a parent deleted by a sync leaves its children behind): the row goes too. HOLD: the target is here but has no
     * sync id yet: not sent this time, rather than with an empty link. Same as the desktop engine. */
    private fun checkRequired(t: TableInfo, values: SortedMap<String, Any?>, wire: SortedMap<String, Any?>): Links {
        var result = Links.FINE
        for (column in t.def.requiredRefs) {
            if (!values.containsKey(column)) continue
            val v = values[column]
            if (v == null || v == 0L) return Links.ORPHAN
            if (wire[column] is String) continue
            val target = t.def.targetOf(column, values) ?: continue
            if (v !is Long || !rowExists(target, v)) return Links.ORPHAN
            result = Links.HOLD
        }
        return result
    }

    /** True when [table] holds the row [id] (or when this database has no such table: nothing to say). */
    private fun rowExists(table: String, id: Long): Boolean {
        val hasTable = db.query("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = ?", arrayOf<Any?>(table))
            .use { c -> c.moveToFirst() && c.getLong(0) > 0 }
        if (!hasTable) return true
        return db.query("SELECT COUNT(*) FROM `$table` WHERE rowid = ?", arrayOf<Any?>(id)).use { c -> c.moveToFirst() && c.getLong(0) > 0 }
    }

    /** [orphan]: a required link (SyncTable.requiredRefs) is empty or points at something deleted here. */
    private class Resolved(val values: SortedMap<String, Any?>, val orphan: Boolean)

    /** A row as received, with each reference turned back into this database's row id. Null when one of them
     * points at an item that is not here (yet). */
    private fun fromWire(t: TableInfo, wire: SortedMap<String, Any?>): Resolved? {
        val values = TreeMap(wire)
        val requiredEmpty = t.def.requiredRefs.any { wire.containsKey(it) && (wire[it] == null || wire[it] == 0L) }
        for ((column, value) in wire) {
            val target = t.def.targetOf(column, wire) ?: continue
            if (value !is String) continue
            val known = db.query("SELECT local_id FROM sync_map WHERE entity_type = ? AND sync_id = ?", arrayOf<Any?>(target, value)).use { c ->
                if (!c.moveToFirst()) null else Pair(true, if (c.isNull(0)) null else c.getLong(0))
            }
            if (known == null) {
                // Never heard of it: wait for it. (Not when a required link came empty: that row is a delete anyway.)
                if (column in t.def.requiredRefs || !requiredEmpty) return null
                continue
            }
            values[column] = known.second // known but deleted: the link is empty
        }
        val orphan = t.def.requiredRefs.any { column ->
            values.containsKey(column) && values[column].let { v ->
                v == null || v == 0L || (v is Long && t.def.targetOf(column, values)?.let { target -> !rowExists(target, v) } == true)
            }
        }
        return Resolved(values, orphan)
    }

    /** An item kept by edit-beats-delete. Written down in `sync_conflict` (field '': SyncNotices.publish makes it a
     * « revived » notice) in the same transaction as the row itself, so the notice is not lost when the run fails after
     * this pull; also in the report, for the run's summary. Same as the desktop's. */
    private fun revived(report: SyncReport, r: SyncRevived, localId: Long?) {
        report.revived += r
        db.execSQL(
            "INSERT INTO sync_conflict(entity_type, sync_id, local_id, label, field, kept_value, lost_value, lost_device, created_at, kept_device) " +
                "VALUES (?, ?, ?, ?, '', NULL, NULL, ?, ?, ?)",
            arrayOf<Any?>(
                r.entityType, r.syncId, localId, r.label, if (r.deletedHere) "cet appareil" else r.device,
                java.text.SimpleDateFormat("yyyy-MM-dd HH:mm:ss", java.util.Locale.US).format(java.util.Date()),
                if (r.deletedHere) r.device else null,
            ),
        )
    }

    /** Brings one entity's state on the hub ([payload] null = deleted there) into this database. */
    private fun applyRemote(t: TableInfo, syncId: String, rev: Long, payload: SortedMap<String, Any?>?, device: String, report: SyncReport, theirsAt: Long? = null) {
        val type = t.def.entityType
        var map = mapBySyncId(type, syncId)

        if (map == null) {
            if (payload == null) {
                upsertMap(type, syncId, null, rev, null, true)
                return
            }
            // First contact with this entity. If an identical row is already here and not yet linked (both
            // devices started from the same data), recognise it instead of creating a twin.
            val twin = t.findUnmappedTwin(db, payload)
            if (twin != null) {
                upsertMap(type, syncId, twin, rev, t.jsonOfRow(db, twin), false)
                report.adopted++
                return
            }
            val sameThing = t.findUnmappedByKey(db, payload)
            val linked = if (sameThing == null && t.def.joinLinked) t.findByKey(db, payload, mapped = true) else null
            if (linked != null) {
                // Already linked here under another entity: this one becomes an alias of that row, merged below
                // with no common ancestor (instead of a twin row the table may not even accept).
                upsertMap(type, syncId, linked, 0, null, false)
                db.execSQL("UPDATE sync_map SET alias = 1 WHERE entity_type = ? AND sync_id = ?", arrayOf<Any?>(type, syncId))
                map = MapEntry(syncId, linked, 0, null, null, false)
                report.adopted++
            } else if (sameThing == null) {
                val id = t.insert(db, payload)
                upsertMap(type, syncId, id, rev, t.jsonOfRow(db, id), false)
                report.inserted++
                return
            } else {
                // The same thing written on both devices (two entries for one day): joined into one row and
                // merged below, with no common ancestor.
                map = MapEntry(syncId, sameThing, 0, null, null, false)
                report.adopted++
            }
        } else if (rev <= map.rev) {
            return // already known (our own push coming back, or a replay)
        }

        val localId = map.localId
        val local = localId?.let { t.readRow(db, it) }
        val localJson = local?.let(SyncValues::canonical)
        val locallyChanged = !map.deleted && (local == null || SyncValues.sha(localJson!!) != map.syncedHash)

        if (!locallyChanged) {
            // Only the hub moved: take its version.
            if (payload == null) {
                if (local != null) {
                    if (t.def.table == "MusicTrack") (local["FilePath"] as? String)?.let { report.removedMusic.add(it) }
                    t.delete(db, localId!!)
                    report.deleted++
                }
                upsertMap(type, syncId, null, rev, null, true)
            } else if (local == null) {
                val id = t.insert(db, payload, map.localId ?: map.lastLocalId) // deleted here earlier, alive again on the hub
                upsertMap(type, syncId, id, rev, t.jsonOfRow(db, id), false)
                report.inserted++
            } else {
                t.update(db, localId!!, payload)
                upsertMap(type, syncId, localId, rev, t.jsonOfRow(db, localId), false)
                report.updated++
            }
            return
        }

        // ---- Both sides changed since the last sync.

        if (payload == null) {
            if (local == null) {
                upsertMap(type, syncId, null, rev, null, true) // deleted on both sides
                return
            }
            // Deleted there, edited here: the edit wins. "Never sent" at the hub's revision, so the scan
            // pushes our row back on top of the delete.
            upsertMap(type, syncId, localId, rev, null, false)
            report.conflicts++
            revived(report, SyncRevived(type, syncId, t.labelOf(local), false, device), localId)
            return
        }
        if (local == null) {
            // Deleted here, edited there: the edit wins, the row comes back.
            val id = t.insert(db, payload, map.localId ?: map.lastLocalId)
            upsertMap(type, syncId, id, rev, t.jsonOfRow(db, id), false)
            report.inserted++
            report.conflicts++
            revived(report, SyncRevived(type, syncId, t.labelOf(payload), true, device), id)
            return
        }
        if (SyncValues.matches(local, payload)) {
            // Both sides hold the same thing (typically our own push whose answer got lost).
            upsertMap(type, syncId, localId, rev, localJson, false)
            return
        }

        // Field by field, against the version both sides started from.
        val ancestor = map.syncedValues?.let { t.project(JSONObject(it)) }
        // Each side's edit time: the latest edit wins a field both changed (see SyncValues.merge).
        val oursAt = SyncValues.parseUtc(map.editedAt)
        val merge = SyncValues.merge(local, payload, ancestor, t.def.allMatchColumns, t.def.fieldGroups, oursAt, theirsAt).let { m ->
            // Not synchronised since a reset (resetState forgot the hash, kept the ancestor): see SyncValues.mergeAfterReset.
            if (map.syncedHash == null && ancestor != null) SyncValues.mergeAfterReset(m, local, payload, ancestor, t.def.fieldGroups, oursAt, theirsAt) else m
        }
        for (c in merge.setAside) {
            // Both wrote something different: the latest edit stays (ours on a tie), the other is set aside for the user.
            db.execSQL(
                "INSERT INTO sync_conflict(entity_type, sync_id, local_id, label, field, kept_value, lost_value, lost_device, created_at, kept_device) " +
                    "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                arrayOf<Any?>(
                    type, syncId, localId, t.labelOf(local), c.field, c.kept?.toString(), c.lost?.toString(), if (c.lostIsOurs) "cet appareil" else device,
                    java.text.SimpleDateFormat("yyyy-MM-dd HH:mm:ss", java.util.Locale.US).format(java.util.Date()),
                    if (c.lostIsOurs) device else null,
                ),
            )
            report.setAside++
        }
        if (merge.take.isNotEmpty()) {
            t.update(db, localId!!, merge.take)
            report.updated++
        }

        // What the hub holds, seen through this table's columns: the new common ancestor. Our row differs
        // from it wherever we kept our own value, so the scan pushes the merged result.
        val theirRow = TreeMap(local).apply { putAll(payload) }
        upsertMap(type, syncId, localId, rev, SyncValues.canonical(theirRow), false)
        // The merged row is not a new edit of the user: it keeps the latest edit time of the two versions (so the stamp
        // does not date it « now »), and travels with it.
        t.jsonOfRow(db, localId!!)?.let { merged ->
            val at = listOfNotNull(oursAt, theirsAt).maxOrNull()
            db.execSQL("UPDATE sync_map SET seen_hash = ?, edited_at = ? WHERE entity_type = ? AND sync_id = ?", arrayOf<Any?>(SyncValues.sha(merged), at?.let(SyncValues::isoUtc), type, syncId))
        }
        report.conflicts++
    }

    /** A reference column holding a sync id as text instead of a row id: what an older version stored when another
     * device sent a link of a kind it did not translate yet (calendar links to a project, a track... before
     * 2026-12-03). Turned back into this database's row id when the target is known here (same as the desktop engine). */
    private fun repairTextRefs(t: TableInfo) = transaction {
        for (column in t.integerRefColumns()) {
            for ((id, values) in t.readWhere(db, "typeof(`$column`) = 'text'")) {
                val syncId = values[column] as? String ?: continue
                val target = t.def.targetOf(column, values) ?: continue
                val localId = db.query(
                    "SELECT local_id FROM sync_map WHERE entity_type = ? AND sync_id = ? AND deleted = 0 AND local_id IS NOT NULL",
                    arrayOf<Any?>(target, syncId),
                ).use { c -> if (c.moveToFirst()) c.getLong(0) else null } ?: continue
                val map = db.query("SELECT $MAP_COLUMNS FROM sync_map WHERE entity_type = ? AND local_id = ? AND deleted = 0 AND alias = 0", arrayOf<Any?>(t.def.entityType, id))
                    .use { c -> if (c.moveToFirst()) readMap(c) else null }
                val clean = map != null && map.syncedHash == SyncValues.sha(SyncValues.canonical(values))
                t.update(db, id, TreeMap<String, Any?>().apply { put(column, localId) })
                if (clean) upsertMap(t.def.entityType, map!!.syncId, id, map.rev, t.jsonOfRow(db, id), false)
            }
        }
    }

    /** Rows linked before `synced_values` existed only have a hash. While such a row is untouched, its content
     * IS the last synchronised version: write it down as the ancestor. */
    private fun backfillAncestors(t: TableInfo) = transaction {
        for (map in allMaps(t.def.entityType)) {
            if (map.syncedValues != null || map.syncedHash == null || map.localId == null || map.deleted) continue
            val json = t.jsonOfRow(db, map.localId) ?: continue
            if (SyncValues.sha(json) == map.syncedHash) upsertMap(t.def.entityType, map.syncId, map.localId, map.rev, json, false)
        }
    }

    // ------------------------------------------------------------------ scan & push

    private class Pending(val table: TableInfo, val syncId: String, val localId: Long?, val baseRev: Long, val hash: String?, val values: SortedMap<String, Any?>?, val checkOnly: Boolean = false, val editedAt: String? = null) {
        var wire: JSONObject? = null // the row as it travels (references as sync ids)
        val isDelete get() = values == null
        val mutationId get() = SyncValues.mutationId(table.def.entityType, syncId, baseRev, hash)
    }

    private var scanLinked = 0
    private var scanDeleted = 0

    /**
     * The brake, on the whole database: a database swapped under the engine (an empty or old file) loses nearly
     * every row of every table at once. Emptying one table (the shopping list, a cleared collection) is an
     * ordinary use and goes through; it used to stop every sync of the phone, its other changes included.
     */
    private fun checkDeleteBrake() {
        if (!allowMassDelete && scanDeleted > minDeletesForBrake && scanDeleted > scanLinked * maxDeleteShare) {
            throw SyncSafetyException(
                "$scanDeleted lignes sur $scanLinked ont disparu de ce téléphone depuis la dernière synchro. " +
                    "Cela ressemble à une base remplacée plutôt qu'à des suppressions voulues : rien n'a été envoyé au serveur.",
                scanDeleted,
            )
        }
    }

    private fun scan(t: TableInfo): List<Pending> = transaction {
        val type = t.def.entityType
        val pending = mutableListOf<Pending>()
        promoteAliases(type)
        val maps = allMaps(type)
        val byLocal = maps.filter { it.localId != null && !it.deleted }.associateBy { it.localId!! }
        val seen = HashSet<Long>()

        for ((id, values) in t.readAll(db)) {
            seen += id
            if (isHeld(type, id)) { heldThisRun += "$type:$id"; continue } // sent once its editor has been quiet a while
            val hash = SyncValues.sha(SyncValues.canonical(values))
            val map = byLocal[id]
            if (map == null) {
                // New here. The id is stored before anything is sent, so a retry reuses it.
                val syncId = UUID.randomUUID().toString()
                upsertMap(type, syncId, id, 0, null, false)
                pending += Pending(t, syncId, id, 0, hash, values, editedAt = SyncValues.isoUtc(nowMs()))
            } else if (map.syncedHash != hash) {
                pending += Pending(t, map.syncId, id, map.rev, hash, values, editedAt = map.editedAt)
            } else if (t.def.requiredRefs.isNotEmpty()) {
                // Unchanged, but its required link may point at a row deleted since (an orphan is deleted, see below).
                pending += Pending(t, map.syncId, id, map.rev, hash, values, checkOnly = true)
            }
        }

        val deletes = byLocal.values.filter { it.localId!! !in seen }
        // Counted for the brake, which looks at the whole database (see checkDeleteBrake).
        scanLinked += byLocal.size
        scanDeleted += deletes.size
        // Now that every new row of this table has its sync id, write the rows as they travel. A row whose required
        // link points at nothing (SyncTable.requiredRefs) is not sent with an empty link: it is deleted.
        val ready = mutableListOf<Pending>()
        for (p in pending) {
            val wire = toWireValues(t, p.values!!)
            when (checkRequired(t, p.values, wire)) {
                Links.FINE -> if (!p.checkOnly) ready += p.also {
                    // A column this row was never synchronised with and that is empty here says nothing: left out, so the
                    // hub keeps the value another device gave it (HubStore.Push carries missing keys over).
                    if (p.baseRev > 0) mapBySyncId(type, p.syncId)?.syncedValues?.let { synced ->
                        val ancestor = t.project(JSONObject(synced))
                        p.values.keys.filter { k -> k !in ancestor && SyncValues.isEmpty(p.values[k]) }.forEach { k -> wire.remove(k) }
                    }
                    // With the time of this phone's edit, for a field another device changed too (see SyncValues.merge).
                    it.wire = SyncValues.toPayload(wire).apply { p.editedAt?.let { at -> put(SyncValues.EDITED_AT_KEY, at) } }
                }
                Links.ORPHAN -> {
                    // Changed here and not sent yet: what the user wrote is set aside rather than lost silently.
                    if (!p.checkOnly) recordLost(t, p.syncId, p.localId!!, p.values, mapBySyncId(type, p.syncId)?.syncedValues)
                    t.delete(db, p.localId!!)
                    if (p.baseRev > 0) ready += Pending(t, p.syncId, null, p.baseRev, null, null) // the hub has it: delete it there
                    else upsertMap(type, p.syncId, null, 0, null, true) // never sent: nothing to tell
                }
                Links.HOLD -> Unit // sent once its target has a sync id
            }
        }
        deletes.forEach { ready += Pending(t, it.syncId, null, it.rev, null, null) }
        // The row's other entities on the hub go with it: a device can know the row under one of those only. Not counted
        // by the brake, which counts rows.
        if (deletes.isNotEmpty()) {
            val gone = deletes.mapTo(HashSet()) { it.localId!! }
            liveAliases(type).filter { it.localId!! in gone }.forEach { ready += Pending(t, it.syncId, null, it.rev, null, null) }
        }
        // Deleted here after the backup a restored hub was put back from: deleted there again (staleAfterReset). Not
        // counted by the brake: these deletions already went through it once.
        maps.filter { it.deleted && it.syncedHash == RESEND_DELETE }.forEach { ready += Pending(t, it.syncId, null, it.rev, null, null) }
        ready
    }

    /** A row of this phone that goes with its parent before its changes were sent: each field it changed (every text
     * it holds, when there is no synchronised version to compare with) is set aside for the user. */
    private fun recordLost(t: TableInfo, syncId: String, localId: Long, row: SortedMap<String, Any?>, syncedValues: String?) {
        val ancestor = syncedValues?.let { t.project(JSONObject(it)) }
        for ((field, value) in row) {
            if (t.def.targetOf(field, row) != null) continue // a link: means nothing to the reader
            val changed = if (ancestor == null) value is String && value.isNotEmpty() else !ancestor.containsKey(field) || ancestor[field] != value
            if (!changed) continue
            db.execSQL(
                "INSERT INTO sync_conflict(entity_type, sync_id, local_id, label, field, kept_value, lost_value, lost_device, created_at) " +
                    "VALUES (?, ?, ?, ?, ?, NULL, ?, 'cet appareil', ?)",
                arrayOf<Any?>(
                    t.def.entityType, syncId, localId, t.labelOf(row), field, value?.toString(),
                    java.text.SimpleDateFormat("yyyy-MM-dd HH:mm:ss", java.util.Locale.US).format(java.util.Date()),
                ),
            )
        }
    }

    private fun push(pending: List<Pending>, report: SyncReport): Int {
        var conflicts = 0
        for (batch in pending.chunked(PUSH_BATCH)) {
            val mutations = JSONArray()
            for (p in batch) {
                mutations.put(
                    JSONObject()
                        .put("mutation_id", p.mutationId)
                        .put("entity_type", p.table.def.entityType)
                        .put("entity_id", p.syncId)
                        .put("base_rev", p.baseRev)
                        .put("deleted", p.isDelete)
                        .put("payload", p.wire ?: JSONObject.NULL),
                )
            }
            val results = hub.push(mutations).getJSONArray("results")
            transaction {
                batch.forEachIndexed { i, p ->
                    val res = results.getJSONObject(i)
                    val type = p.table.def.entityType
                    val rev = res.getLong("rev")
                    when (res.getString("status")) {
                        "accepted", "duplicate" -> {
                            upsertMap(type, p.syncId, if (p.isDelete) null else p.localId, rev, p.values?.let(SyncValues::canonical), p.isDelete)
                            report.pushed++
                            if (p.isDelete) report.pushedDeletes++
                        }
                        else -> {
                            // The hub moved since we last looked: merge with what it holds now (same rules as a
                            // pull); the next round sends the result on top of its revision.
                            val map = mapBySyncId(type, p.syncId)!!
                            val current = res.optJSONObject("current")
                            if (map.deleted && current == null) {
                                upsertMap(type, p.syncId, null, 0, null, true) // a delete sent again, of something the hub never had
                            } else if (current == null || current.getLong("rev") <= map.rev) {
                                upsertMap(type, p.syncId, map.localId, rev, null, false) // unknown to this hub: send as it is
                            } else {
                                val gone = current.optBoolean("deleted") || current.isNull("payload")
                                val resolved = if (gone) null else fromWire(p.table, p.table.project(current.getJSONObject("payload")))
                                // Their version lost a link it cannot live without: a delete.
                                val theirs = if (resolved?.orphan == true) null else resolved?.values
                                val waiting = !gone && resolved == null
                                if (waiting) {
                                    // points at something unknown here: ours goes on top
                                    upsertMap(type, p.syncId, map.localId, current.getLong("rev"), null, false)
                                } else {
                                    // Guarded like a pull (same as the desktop): a row this database refuses is set aside
                                    // and tried again later, instead of failing every run from now on.
                                    val device = current.optString("last_device", "?")
                                    guarded(type, p.syncId, current.getLong("rev"), if (gone) null else current.getJSONObject("payload").toString(), device) {
                                        applyRemote(p.table, p.syncId, current.getLong("rev"), theirs, device, report, if (gone) null else editedAtOf(current.optJSONObject("payload")))
                                    }
                                }
                            }
                            conflicts++
                        }
                    }
                }
            }
        }
        return conflicts
    }

    // ------------------------------------------------------------------ sync_map rows

    /** [lastLocalId]: the row id this entity last had here, kept after a delete. When an edit made elsewhere brings the
     * row back it gets that id again, so what pointed at it here points at it again (same as the desktop engine). */
    private class MapEntry(val syncId: String, val localId: Long?, val rev: Long, val syncedHash: String?, val syncedValues: String?, val deleted: Boolean, val lastLocalId: Long? = null, val editedAt: String? = null)

    private fun readMap(c: Cursor) = MapEntry(
        c.getString(0), if (c.isNull(1)) null else c.getLong(1), c.getLong(2), if (c.isNull(3)) null else c.getString(3),
        if (c.isNull(4)) null else c.getString(4), c.getLong(5) != 0L, if (c.isNull(6)) null else c.getLong(6), if (c.isNull(7)) null else c.getString(7),
    )

    private fun mapBySyncId(type: String, syncId: String): MapEntry? =
        db.query("SELECT $MAP_COLUMNS FROM sync_map WHERE entity_type = ? AND sync_id = ?", arrayOf<Any?>(type, syncId))
            .use { c -> if (c.moveToFirst()) readMap(c) else null }

    private fun allMaps(type: String): List<MapEntry> =
        db.query("SELECT $MAP_COLUMNS FROM sync_map WHERE entity_type = ? AND alias = 0", arrayOf<Any?>(type))
            .use { c -> buildList { while (c.moveToNext()) add(readMap(c)) } }

    /** The live aliases: second hub entities of rows linked here under another one. */
    private fun liveAliases(type: String): List<MapEntry> =
        db.query("SELECT $MAP_COLUMNS FROM sync_map WHERE entity_type = ? AND alias = 1 AND deleted = 0 AND local_id IS NOT NULL", arrayOf<Any?>(type))
            .use { c -> buildList { while (c.moveToNext()) add(readMap(c)) } }

    /** An alias whose row has no live entity of its own any more becomes that entity (one per row). The row came back
     * through it (deleted here, edited elsewhere): it is sent under it, not as a third one. Or the row is gone (deleted
     * by a version that left its aliases alive on the hub): the scan then sends the delete. Same as the desktop engine. */
    private fun promoteAliases(type: String) =
        db.execSQL(
            "UPDATE sync_map SET alias = 0 WHERE entity_type = ? AND sync_id IN (" +
                "SELECT MIN(sync_id) FROM sync_map WHERE entity_type = ? AND alias = 1 AND deleted = 0 AND local_id IS NOT NULL " +
                "AND local_id NOT IN (SELECT local_id FROM sync_map WHERE entity_type = ? AND alias = 0 AND deleted = 0 AND local_id IS NOT NULL) " +
                "GROUP BY local_id)",
            arrayOf<Any?>(type, type, type),
        )

    /** [values]: the row as synchronised (canonical JSON), or null for "never sent" / deleted. The hash the
     * scan compares with is derived from it. */
    private fun upsertMap(type: String, syncId: String, localId: Long?, rev: Long, values: String?, deleted: Boolean) =
        db.execSQL(
            "INSERT INTO sync_map(entity_type, sync_id, local_id, rev, synced_hash, synced_values, deleted, last_local_id) VALUES (?, ?, ?, ?, ?, ?, ?, ?) " +
                "ON CONFLICT(entity_type, sync_id) DO UPDATE SET local_id = excluded.local_id, rev = excluded.rev, " +
                "synced_hash = excluded.synced_hash, synced_values = excluded.synced_values, deleted = excluded.deleted, " +
                "last_local_id = COALESCE(excluded.local_id, sync_map.last_local_id, sync_map.local_id)",
            arrayOf<Any?>(type, syncId, localId, rev, values?.let(SyncValues::sha), values, if (deleted) 1 else 0, localId),
        )

    // ------------------------------------------------------------------ one local table

    private class TableInfo(val def: SyncTable, private val pk: String, private val columns: List<Column>) {
        class Column(val name: String, val type: String, val notNull: Boolean, val hasDefault: Boolean) {
            val isReal get() = "REAL" in type || "FLOA" in type || "DOUB" in type
            val isNumber get() = isReal || "INT" in type
        }

        private val columnList = columns.joinToString(", ") { "`${it.name}`" }
        private val realByName = columns.associate { it.name to it.isReal }

        fun project(payload: JSONObject) = SyncValues.project(payload, realByName)

        private fun values(c: Cursor): SortedMap<String, Any?> {
            val out = TreeMap<String, Any?>()
            columns.forEachIndexed { i, col ->
                out[col.name] = when (c.getType(i + 1)) {
                    Cursor.FIELD_TYPE_NULL -> null
                    Cursor.FIELD_TYPE_INTEGER -> c.getLong(i + 1)
                    Cursor.FIELD_TYPE_FLOAT -> c.getDouble(i + 1)
                    Cursor.FIELD_TYPE_BLOB -> throw UnsupportedOperationException("${def.table}.${col.name} : colonne binaire non synchronisable.")
                    else -> c.getString(i + 1)
                }
            }
            return out
        }

        fun readAll(db: SupportSQLiteDatabase): List<Pair<Long, SortedMap<String, Any?>>> =
            db.query("SELECT `$pk`, $columnList FROM `${def.table}`").use { c -> buildList { while (c.moveToNext()) add(c.getLong(0) to values(c)) } }

        /** The integer columns that hold a reference (fixed or by kind). */
        fun integerRefColumns(): List<String> =
            columns.filter { c -> "INT" in c.type && (def.refs.containsKey(c.name) || def.kindRefs.any { it.idColumn == c.name }) }.map { it.name }

        fun readWhere(db: SupportSQLiteDatabase, condition: String): List<Pair<Long, SortedMap<String, Any?>>> =
            db.query("SELECT `$pk`, $columnList FROM `${def.table}` WHERE $condition").use { c -> buildList { while (c.moveToNext()) add(c.getLong(0) to values(c)) } }

        fun readRow(db: SupportSQLiteDatabase, id: Long): SortedMap<String, Any?>? =
            db.query("SELECT `$pk`, $columnList FROM `${def.table}` WHERE `$pk` = ?", arrayOf<Any?>(id))
                .use { c -> if (c.moveToFirst()) values(c) else null }

        fun isRequired(column: String) = columns.any { it.name == column && it.notNull }

        /** See [SyncTable.decimalTextColumns]. */
        fun normalizeDecimalText(db: SupportSQLiteDatabase) {
            for (column in def.decimalTextColumns) {
                if (columns.none { it.name == column }) continue
                db.execSQL("UPDATE `${def.table}` SET `$column` = REPLACE(`$column`, ',', '.') WHERE `$column` LIKE '%,%'")
            }
        }

        /** The row's content as canonical JSON, or null when the row is gone. */
        fun jsonOfRow(db: SupportSQLiteDatabase, id: Long): String? = readRow(db, id)?.let(SyncValues::canonical)

        /** What to call the row when showing a conflict to the user. */
        fun labelOf(row: Map<String, Any?>): String =
            listOf("Title", "Name", "EntryDate", "Date").firstNotNullOfOrNull { c -> row[c]?.toString()?.takeIf { it.isNotBlank() } } ?: def.entityType

        /** A local row not yet linked that is "the same thing" by the table's match column (see
         * [SyncTable.matchColumn]). Null when the table has none or nothing matches. */
        fun findUnmappedByKey(db: SupportSQLiteDatabase, payload: Map<String, Any?>): Long? = findByKey(db, payload, mapped = false)

        private fun binned(v: Any?) = !(v == null || v == "" || v == 0L || v == 0.0)

        // Joined on a creation time alone, two different things made in the same second on two devices would become
        // one: their title / name / text must agree too (both empty counts as agreeing). Same rule in the desktop engine.
        private fun sameContent(local: Map<String, Any?>, payload: Map<String, Any?>): Boolean {
            if (def.allMatchColumns.none { it == "CreatedAt" || it == "AddedAt" }) return true
            fun norm(v: Any?): String = (v?.toString() ?: "").replace("\r\n", "\n").trim()
            return listOf("Title", "Name", "Text").all { c -> !local.containsKey(c) || !payload.containsKey(c) || norm(local[c]) == norm(payload[c]) }
        }

        /** Same lookup among the rows already linked ([mapped]: to a live, non-alias entity) or not linked. */
        fun findByKey(db: SupportSQLiteDatabase, payload: Map<String, Any?>, mapped: Boolean): Long? {
            val keys = def.allMatchColumns
            if (keys.isEmpty() || keys.any { k -> columns.none { it.name == k } }) return null
            // Every key column must be carried and say something: an empty key identifies nothing.
            if (keys.any { k -> !payload.containsKey(k) || payload[k] == null || payload[k] == "" }) return null

            fun key(v: Any?): Any? = if (v is String && v.length > def.matchPrefix) v.take(def.matchPrefix) else v
            var best: Long? = null
            var bestScore = -1
            val (filter, args) = keyFilter(payload)!!
            db.query(
                "SELECT `$pk`, $columnList FROM `${def.table}` WHERE `$pk` " +
                    (if (mapped) "IN (SELECT local_id FROM sync_map WHERE entity_type = ? AND local_id IS NOT NULL AND deleted = 0 AND alias = 0)"
                    else "NOT IN (SELECT local_id FROM sync_map WHERE entity_type = ? AND local_id IS NOT NULL)") +
                    "$filter ORDER BY `$pk`",
                arrayOf<Any?>(def.entityType, *args.toTypedArray()),
            ).use { c ->
                while (c.moveToNext()) {
                    val local = values(c)
                    if (!keys.all { k -> key(local[k]) == key(payload[k]) }) continue
                    if (!sameContent(local, payload)) continue
                    // A linked row in the bin is not joined by a live newcomer (nor a live row by a binned one): a new
                    // entry for a day whose entry is in the bin would vanish into it. Same rule in the desktop engine.
                    if (mapped && local.containsKey(SyncValues.BIN_COLUMN) && binned(local[SyncValues.BIN_COLUMN]) != binned(payload[SyncValues.BIN_COLUMN])) continue
                    // Several candidates (rows created in one batch share a timestamp): the closest one.
                    val score = payload.count { (k, v) -> local[k] == v }
                    if (score > bestScore) {
                        best = c.getLong(0)
                        bestScore = score
                    }
                }
            }
            return best
        }

        /**
         * The match columns as an SQL condition (" AND col = ? ..."), when the payload carries a value for each.
         * Looking a row up this way instead of reading every unlinked row is what keeps the first link of a few
         * thousand tracks from taking minutes; an identical row always has the same key, so nothing is missed.
         * Null when the table has no key or the payload's key is empty.
         */
        private fun keyFilter(payload: Map<String, Any?>): Pair<String, List<Any?>>? {
            val keys = def.allMatchColumns
            if (keys.isEmpty() || keys.any { k -> columns.none { it.name == k } }) return null
            if (keys.any { k -> !payload.containsKey(k) || payload[k] == null || payload[k] == "" }) return null
            val sql = StringBuilder()
            val args = ArrayList<Any?>()
            for (k in keys) {
                val value = payload[k]
                if (def.matchPrefix != Int.MAX_VALUE && value is String) {
                    sql.append(" AND substr(`$k`, 1, ${def.matchPrefix}) = ?")
                    args += value.take(def.matchPrefix)
                } else {
                    sql.append(" AND `$k` = ?")
                    args += value
                }
            }
            return sql.toString() to args
        }

        fun findUnmappedTwin(db: SupportSQLiteDatabase, payload: SortedMap<String, Any?>): Long? {
            if (payload.isEmpty()) return null
            val filter = keyFilter(payload)
            db.query(
                "SELECT `$pk`, $columnList FROM `${def.table}` WHERE `$pk` NOT IN " +
                    "(SELECT local_id FROM sync_map WHERE entity_type = ? AND local_id IS NOT NULL)${filter?.first.orEmpty()}",
                arrayOf<Any?>(def.entityType, *(filter?.second ?: emptyList()).toTypedArray()),
            ).use { c ->
                while (c.moveToNext()) if (SyncValues.matches(values(c), payload)) return c.getLong(0)
            }
            return null
        }

        /** [preferredId]: the id the row had here before it was deleted (see MapEntry.lastLocalId), taken again when free. */
        fun insert(db: SupportSQLiteDatabase, payload: SortedMap<String, Any?>, preferredId: Long? = null): Long {
            val values = TreeMap(payload)
            // A required column the sender does not have (or sent empty): a neutral value rather than a failed insert.
            for (col in columns) {
                if (!col.notNull) continue
                val missing = !values.containsKey(col.name) && !col.hasDefault
                val nullSent = values.containsKey(col.name) && values[col.name] == null
                if (missing || nullSent) values[col.name] = if (col.isNumber) 0L else ""
            }
            if (preferredId != null && preferredId > 0 && readRow(db, preferredId) == null) values[pk] = preferredId
            val names = values.keys.toList()
            val sql = if (names.isEmpty()) "INSERT INTO `${def.table}` DEFAULT VALUES"
            else "INSERT INTO `${def.table}` (${names.joinToString(", ") { "`$it`" }}) VALUES (${names.joinToString(", ") { "?" }})"
            return db.compileStatement(sql).use { st ->
                bind(st, names.map { values[it] })
                st.executeInsert()
            }
        }

        fun update(db: SupportSQLiteDatabase, id: Long, payload: SortedMap<String, Any?>) {
            if (payload.isEmpty()) return
            // Same as insert: a null sent for a column that cannot be empty becomes a neutral value, not a failed update.
            val values = TreeMap(payload)
            for (col in columns) if (col.notNull && values.containsKey(col.name) && values[col.name] == null) values[col.name] = if (col.isNumber) 0L else ""
            val names = values.keys.toList()
            db.compileStatement("UPDATE `${def.table}` SET ${names.joinToString(", ") { "`$it` = ?" }} WHERE `$pk` = ?").use { st ->
                bind(st, names.map { values[it] } + id)
                st.executeUpdateDelete()
            }
        }

        fun delete(db: SupportSQLiteDatabase, id: Long) {
            db.delete(def.table, "`$pk` = ?", arrayOf<Any?>(id))
        }

        /** Statements rather than ContentValues: the same SQL, and the engine also runs in plain JVM tests. */
        private fun bind(st: SupportSQLiteStatement, args: List<Any?>) {
            args.forEachIndexed { i, v ->
                when (v) {
                    null -> st.bindNull(i + 1)
                    is Long -> st.bindLong(i + 1, v)
                    is Double -> st.bindDouble(i + 1, v)
                    else -> st.bindString(i + 1, v.toString())
                }
            }
        }

        companion object {
            /** Reads the table's real columns: the engine follows the schema it finds. Null = table absent. */
            fun load(db: SupportSQLiteDatabase, def: SyncTable): TableInfo? {
                var pk = "Id"
                val columns = mutableListOf<Column>()
                var found = false
                db.query("PRAGMA table_info(`${def.table}`)").use { c ->
                    while (c.moveToNext()) {
                        found = true
                        val name = c.getString(1)
                        if (c.getInt(5) != 0) { pk = name; continue }
                        if (def.localOnly.any { it.equals(name, ignoreCase = true) }) continue
                        columns += Column(name, c.getString(2).uppercase(), c.getInt(3) != 0, !c.isNull(4))
                    }
                }
                return if (found) TableInfo(def, pk, columns.sortedBy { it.name }) else null
            }
        }
    }

    private companion object {
        const val PULL_PAGE = 500
        const val MAP_COLUMNS = "sync_id, local_id, rev, synced_hash, synced_values, deleted, last_local_id, edited_at"
        const val PUSH_BATCH = 200
        const val CAUGHT_UP_KEY = "caught_up"
        const val FILL_KEY = "fill:" // columns added by an update, waiting for their values from the hub (see fillNewColumns)
        const val JOURNAL_KEY = "journal_id" // the hub journal this phone last synchronised with (HubStore.Journal.cs)
        const val RESTORE_FLOOR_KEY = "restore_floor" // see resetState
        const val RESEND_DELETE = "resend-delete" // synced_hash of a row deleted here that a restored hub still holds (staleAfterReset)
    }
}
