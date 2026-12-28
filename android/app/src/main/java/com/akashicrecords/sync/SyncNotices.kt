package com.akashicrecords.sync

import androidx.sqlite.db.SupportSQLiteDatabase
import org.json.JSONObject
import java.text.SimpleDateFormat
import java.util.Calendar
import java.util.Date
import java.util.Locale
import java.util.UUID

/**
 * One thing the sync did that the user should know about, kept in the synchronised table `SyncNotice` so that every
 * device lists it (the one whose version lost learns it too), and « Lu, effacer » on one clears it everywhere:
 *  - "conflict": the same field changed on two devices; [keptValue] is what the item holds, [lostValue] the other version;
 *  - "lost": a change made on one device went with its parent, deleted on the other one;
 *  - "revived": deleted on one device ([lostDevice]) and edited on another ([keptDevice]): kept;
 *  - "conflict-group": a conflict on fields that move together (a poem's Text and RichContent): [field] is the first of
 *    the group and each value holds the whole group of its version ([SyncNotices.pack]): the plain text first, so the
 *    card (and an older app, which shows it as an ordinary conflict without « Utiliser celle-ci ») reads it as text,
 *    then the other fields after [SyncNotices.GROUP_MARK] as a small JSON object.
 * Devices are hub device ids (or, in a profile slot, the device labels the slot's store carries).
 */
data class SyncNotice(
    val id: Long, val kind: String, val entityType: String, val entitySyncId: String, val label: String, val field: String,
    val keptValue: String?, val lostValue: String?, val keptDevice: String, val lostDevice: String, val createdAt: String,
)

/** A received row this database refused (`sync_failed`), tried again at each pull. */
data class SyncFailure(val id: Long, val entityType: String, val syncId: String, val payload: String?, val device: String, val error: String, val createdAt: String)

/**
 * What the sync screens read and do around the engine without touching how it applies rows: the notices, the rows
 * refused, and the plain words for them. Same as the desktop's AkashicRecords.Sync.SyncNotices: change both together.
 */
object SyncNotices {
    /** A conflict on a group of fields (see [pack]). An older app does not know this kind: it shows the card as a
     * conflict without the button, so it never writes the packed value into the item. */
    const val GROUP_KIND = "conflict-group"

    /** Between the plain text of a packed group and the JSON of its other fields: a new line and an invisible
     * separator (U+2063), which nobody types. */
    const val GROUP_MARK = "\n⁣"

    /** One version of a group of fields as one value: the first field as text, then [GROUP_MARK] and the other fields
     * as JSON. Same format as the desktop's SyncNotices.Pack. */
    fun pack(group: List<String>, valueOf: (String) -> Any?): String {
        val rest = JSONObject()
        for (f in group.drop(1).sorted()) rest.put(f, valueOf(f)?.toString() ?: JSONObject.NULL)
        return (valueOf(group[0])?.toString() ?: "") + GROUP_MARK + rest.toString()
    }

    /** A packed group back as its fields (the first one under its name too), or null when the value is plain text. */
    fun unpack(value: String?, group: List<String>): Map<String, String?>? {
        if (value == null || group.isEmpty()) return null
        val at = value.lastIndexOf(GROUP_MARK)
        if (at < 0) return null
        val rest = runCatching { JSONObject(value.substring(at + GROUP_MARK.length)) }.getOrNull() ?: return null
        val fields = mutableMapOf<String, String?>(group[0] to value.substring(0, at))
        for (k in rest.keys()) {
            fields[k] = when (val v = rest.get(k)) {
                JSONObject.NULL -> null
                is String -> v
                else -> return null
            }
        }
        return fields
    }

    /** What a card shows of a value: the plain text of a packed group, the value itself otherwise. */
    fun shown(value: String?): String {
        if (value == null) return ""
        val at = value.lastIndexOf(GROUP_MARK)
        return if (at >= 0 && value.startsWith("{", at + GROUP_MARK.length)) value.substring(0, at) else value
    }

    private fun hasTable(db: SupportSQLiteDatabase, name: String) =
        db.query("SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = ?", arrayOf<Any?>(name)).use { c -> c.moveToFirst() && c.getLong(0) > 0 }

    private fun now() = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.ROOT).format(Date())

    /**
     * Turns what the engine just wrote down into notices: the versions it set aside (`sync_conflict`, local to this
     * device) move to `SyncNotice`, and each item kept by edit-beats-delete gets one. Returns how many were added (they
     * go to the hub with the next run). Does nothing on a database without the table.
     */
    fun publish(db: SupportSQLiteDatabase, ownDevice: String, revived: List<SyncRevived>): Int {
        if (!hasTable(db, "SyncNotice")) return 0
        var added = 0
        // Items kept by edit-beats-delete that the engine wrote down itself (field '', SyncEngine.revived): they come from
        // the table, the same ones in [revived] are not added twice.
        val durable = HashSet<Pair<String, String>>()
        db.beginTransaction()
        try {
            if (hasTable(db, "sync_conflict")) {
                added += db.query("SELECT COUNT(*) FROM sync_conflict").use { c -> if (c.moveToFirst()) c.getInt(0) else 0 }
                // kept_device (newer engines): whose version was kept then (the latest edit), named on the card.
                val kept = if (db.query("SELECT COUNT(*) FROM pragma_table_info('sync_conflict') WHERE name = 'kept_device'").use { c -> c.moveToFirst() && c.getLong(0) > 0 }) "COALESCE(kept_device, '')" else "''"
                db.query("SELECT entity_type, sync_id FROM sync_conflict WHERE field = ''").use { c -> while (c.moveToNext()) durable += c.getString(0) to c.getString(1) }
                db.execSQL(
                    "INSERT INTO SyncNotice(Kind, EntityType, EntitySyncId, Label, Field, KeptDevice, LostDevice, CreatedAt) " +
                        "SELECT 'revived', entity_type, sync_id, label, '', " +
                        "CASE WHEN lost_device = 'cet appareil' THEN $kept ELSE ? END, " +
                        "CASE WHEN lost_device = 'cet appareil' THEN ? ELSE lost_device END, created_at FROM sync_conflict WHERE field = '' ORDER BY id",
                    arrayOf<Any?>(ownDevice, ownDevice),
                )
                // lost_device = "cet appareil": this device's text was not kept (or went with a parent deleted elsewhere).
                db.execSQL(
                    "INSERT INTO SyncNotice(Kind, EntityType, EntitySyncId, Label, Field, KeptValue, LostValue, KeptDevice, LostDevice, CreatedAt) " +
                        "SELECT CASE WHEN kept_value IS NULL AND lost_device = 'cet appareil' THEN 'lost' " +
                        "WHEN instr(lost_value, ?) > 0 AND instr(kept_value, ?) > 0 THEN '$GROUP_KIND' ELSE 'conflict' END, " +
                        "entity_type, sync_id, label, field, kept_value, lost_value, " +
                        "CASE WHEN lost_device = 'cet appareil' THEN $kept ELSE ? END, " +
                        "CASE WHEN lost_device = 'cet appareil' THEN ? ELSE lost_device END, created_at FROM sync_conflict WHERE field <> '' ORDER BY id",
                    arrayOf<Any?>(GROUP_MARK, GROUP_MARK, ownDevice, ownDevice),
                )
                db.execSQL("DELETE FROM sync_conflict")
            }
            for (r in revived) {
                if ((r.entityType to r.syncId) in durable) continue
                db.execSQL(
                    "INSERT INTO SyncNotice(Kind, EntityType, EntitySyncId, Label, Field, KeptDevice, LostDevice, CreatedAt) VALUES ('revived', ?, ?, ?, '', ?, ?, ?)",
                    arrayOf<Any?>(r.entityType, r.syncId, r.label, if (r.deletedHere) r.device else ownDevice, if (r.deletedHere) ownDevice else r.device, now()),
                )
                added++
            }
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
        return added
    }

    /** Newest first. */
    fun list(db: SupportSQLiteDatabase): List<SyncNotice> {
        if (!hasTable(db, "SyncNotice")) return emptyList()
        return db.query(
            "SELECT Id, Kind, EntityType, EntitySyncId, Label, Field, KeptValue, LostValue, KeptDevice, LostDevice, CreatedAt FROM SyncNotice ORDER BY CreatedAt DESC, Id DESC",
        ).use { c ->
            buildList {
                while (c.moveToNext()) add(
                    SyncNotice(
                        c.getLong(0), c.getString(1), c.getString(2), c.getString(3), c.getString(4), c.getString(5),
                        if (c.isNull(6)) null else c.getString(6), if (c.isNull(7)) null else c.getString(7), c.getString(8), c.getString(9), c.getString(10),
                    ),
                )
            }
        }
    }

    /** « Lu, effacer »: the notice goes, here and (with the next run) on the other devices. */
    fun dismiss(db: SupportSQLiteDatabase, id: Long) {
        if (hasTable(db, "SyncNotice")) db.execSQL("DELETE FROM SyncNotice WHERE Id = ?", arrayOf<Any?>(id))
    }

    private fun def(entityType: String) = AkashicCatalog.tables.firstOrNull { it.entityType == entityType }

    /** « Utiliser celle-ci » is offered for a conflict on a plain field (not a link). For fields that move together (a
     * poem's Text and RichContent) a "conflict-group" notice carries the whole group and puts it all back; an older
     * "conflict" notice only has the first field's plain text, which goes back alone (the others emptied), as before. */
    fun canUse(n: SyncNotice): Boolean {
        if ((n.kind != "conflict" && n.kind != GROUP_KIND) || n.entitySyncId.isEmpty() || n.field.isEmpty()) return false
        val d = def(n.entityType) ?: return false
        if (n.field in d.refs || d.kindRefs.any { it.idColumn == n.field || it.kindColumn == n.field }) return false
        val group = d.fieldGroups.firstOrNull { n.field in it }
        if (n.kind == GROUP_KIND) return group != null && group[0] == n.field && unpack(n.lostValue, group) != null
        return group == null || group[0] == n.field
    }

    /** « Utiliser celle-ci »: the version set aside goes into the item as an ordinary edit made here (sent by the next
     * run), and the notice shows the two versions the other way round (each under the device that wrote it). A group
     * comes back whole (a poem keeps its bold and italics). False when the item is no longer here. */
    fun use(db: SupportSQLiteDatabase, n: SyncNotice, ownDevice: String): Boolean {
        if (!canUse(n)) return false
        val d = def(n.entityType) ?: return false
        val localId = db.query("SELECT local_id FROM sync_map WHERE entity_type = ? AND sync_id = ? AND deleted = 0", arrayOf<Any?>(n.entityType, n.entitySyncId))
            .use { c -> if (c.moveToFirst() && !c.isNull(0)) c.getLong(0) else null } ?: return false
        val columns = db.query("SELECT name FROM pragma_table_info('${d.table}')").use { c -> buildSet { while (c.moveToNext()) add(c.getString(0).lowercase()) } }
        if (n.field.lowercase() !in columns) return false
        val group = d.fieldGroups.firstOrNull { n.field in it }.orEmpty()
        val whole = if (n.kind == GROUP_KIND) unpack(n.lostValue, group) else null
        val sets = mutableListOf<String>()
        val args = mutableListOf<Any?>()
        if (whole != null) {
            // The whole version set aside: each field of the group as it was.
            for (f in group) if (f.lowercase() in columns) { sets += "\"$f\" = ?"; args += whole[f] ?: "" }
        } else {
            // An older notice only kept the plain text: the other fields of its group (formatted text) belonged to the
            // version kept and are emptied, the plain text is the truth.
            sets += "\"${n.field}\" = ?"; args += n.lostValue
            group.forEach { other -> if (other != n.field && other.lowercase() in columns) sets += "\"$other\" = ''" }
        }
        args += localId
        db.beginTransaction()
        try {
            db.execSQL("UPDATE \"${d.table}\" SET ${sets.joinToString(", ")} WHERE rowid = ?", args.toTypedArray())
            db.execSQL(
                "UPDATE SyncNotice SET KeptValue = ?, LostValue = ?, KeptDevice = ?, LostDevice = ? WHERE Id = ?",
                arrayOf<Any?>(n.lostValue, n.keptValue, n.lostDevice, n.keptDevice, n.id),
            )
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
        return true
    }

    // ------------------------------------------------------------------ rows refused

    fun failures(db: SupportSQLiteDatabase): List<SyncFailure> {
        if (!hasTable(db, "sync_failed")) return emptyList()
        return db.query("SELECT id, entity_type, sync_id, payload, device, error, created_at FROM sync_failed ORDER BY id DESC").use { c ->
            buildList {
                while (c.moveToNext()) add(SyncFailure(c.getLong(0), c.getString(1), c.getString(2), if (c.isNull(3)) null else c.getString(3), c.getString(4), c.getString(5), c.getString(6)))
            }
        }
    }

    /** « Ne pas appliquer »: this change is given up on this device. */
    fun dropFailure(db: SupportSQLiteDatabase, id: Long) {
        if (hasTable(db, "sync_failed")) db.execSQL("DELETE FROM sync_failed WHERE id = ?", arrayOf<Any?>(id))
    }

    /** A refused row in plain words, never the database's own text: what it is and, as far as can be told, why. */
    fun describe(db: SupportSQLiteDatabase, f: SyncFailure): String {
        val payload = f.payload?.let { runCatching { JSONObject(it) }.getOrNull() }
        val label = payload?.let(::labelOf)
        var parent: String? = null
        val d = def(f.entityType)
        if (payload != null && d != null && f.error.contains("FOREIGN KEY", true)) {
            for ((column, target) in d.refs) {
                val v = payload.opt(column) as? String ?: continue
                val deleted = db.query("SELECT deleted FROM sync_map WHERE entity_type = ? AND sync_id = ?", arrayOf<Any?>(target, v))
                    .use { c -> if (c.moveToFirst()) c.getLong(0) != 0L else true }
                if (deleted) { parent = AkashicCatalog.frenchName(target); break }
            }
        }
        val what = what(f.entityType, label.orEmpty())
        if (f.payload == null) return "$what : la suppression venue d'un autre appareil n'a pas pu être faite ici."
        val why = when {
            parent != null -> "l'élément auquel il se rattache (${parent.lowercase()}) a été supprimé ici"
            f.error.contains("FOREIGN KEY", true) -> "l'élément auquel il se rattache n'existe pas ici"
            f.error.contains("UNIQUE", true) -> "un élément semblable existe déjà ici"
            f.error.contains("NOT NULL", true) -> "il lui manque une information obligatoire"
            f.error.contains("CHECK", true) -> "une de ses valeurs n'est pas acceptée ici"
            else -> "la base de cet appareil l'a refusé"
        }
        return "$what : le changement venu d'un autre appareil n'a pas pu être appliqué ici, car $why."
    }

    private fun labelOf(row: JSONObject): String? {
        for (c in listOf("Title", "Name", "Text", "EntryDate", "Date")) {
            val s = (row.opt(c) as? String)?.trim().orEmpty()
            if (s.isNotEmpty()) return if (s.length > 50) s.take(50) + "…" else s
        }
        return null
    }

    // ------------------------------------------------------------------ words

    fun isFeminine(entityType: String) = entityType in setOf(
        "Recipe", "Photo", "Artwork", "Observation", "QuickNote", "ProjectTask", "TransitionStep", "Mood", "Playlist",
        "ArtworkEvaluation", "RefImage", "RefBoard", "Reference", "BudgetTransaction", "BudgetCategory", "BudgetPlanLine",
        "BudgetRule", "Transition", "JournalPhoto", "TrackMood", "WishItem", "Inspiration", "LearnCard",
        "SketchSession", "SketchShot", "BlindTestGame", "Contact",
    )

    fun fieldName(field: String) = when (field) {
        "Text" -> "texte"; "Title" -> "titre"; "Notes" -> "notes"; "Address" -> "adresse"; "Phone" -> "téléphone"; "Ingredients" -> "ingrédients"
        "Instructions" -> "étapes"; "Tags" -> "étiquettes"; "Category" -> "catégorie"; "Servings" -> "portions"; "VersionName" -> "nom de la version"
        "Name" -> "nom"; "Description" -> "description"; "Content" -> "contenu"; "Summary" -> "résumé"
        "Comment" -> "commentaire"; "Rating" -> "note"; "Status" -> "état"; "Date" -> "date"; "Amount" -> "montant"
        else -> field
    }

    /** « Recette « Houmous » », or the kind alone for an item without a title (a journal day keeps its date). */
    fun what(entityType: String, label: String): String {
        val kind = AkashicCatalog.frenchName(entityType)
        val l = if (label.length > 10 && label[4] == '-' && label[7] == '-') label.take(10) else label
        return if (l.isBlank() || l == entityType) kind else "$kind « $l »"
    }

    /** « Recette « Houmous » supprimée sur le PC mais modifiée sur ce téléphone : gardée. » */
    fun revivedLine(n: SyncNotice, nameOf: (String) -> String): String {
        val e = if (isFeminine(n.entityType)) "e" else ""
        return "${what(n.entityType, n.label)} supprimé$e sur ${nameOf(n.lostDevice)} mais modifié$e sur ${nameOf(n.keptDevice)} : gardé$e."
    }

    /** A device id (or a slot's device label) as a name: the hub's name, [ownName] for this device, the label itself in a
     * slot, « un autre appareil » when nothing is known. */
    fun deviceName(device: String, ownDevice: String, ownName: String, known: Map<String, String>): String {
        if (device.isEmpty()) return "un autre appareil"
        if (device == ownDevice) return ownName
        known[device]?.takeIf { it.isNotEmpty() }?.let { return it }
        return if (device == "?" || runCatching { UUID.fromString(device) }.isSuccess) "un autre appareil" else device
    }

    /** A stored local time (« yyyy-MM-dd HH:mm:ss ») read as « il y a 3 h »; the text itself when it does not parse. */
    fun whenText(stored: String): String =
        runCatching { SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.ROOT).parse(stored)!!.time }.map { relative(it) }.getOrDefault(stored)

    /** « à l'instant », « il y a 2 min », « il y a 3 h », « hier à 14:03 », « lundi à 09:12 », « le 28/11 à 09:12 ». */
    fun relative(atMillis: Long, nowMillis: Long = System.currentTimeMillis()): String {
        val span = nowMillis - atMillis
        val at = Calendar.getInstance().apply { timeInMillis = atMillis }
        val now = Calendar.getInstance().apply { timeInMillis = nowMillis }
        fun sameDay(a: Calendar, b: Calendar) = a.get(Calendar.YEAR) == b.get(Calendar.YEAR) && a.get(Calendar.DAY_OF_YEAR) == b.get(Calendar.DAY_OF_YEAR)
        val yesterday = (now.clone() as Calendar).apply { add(Calendar.DAY_OF_YEAR, -1) }
        val hm = SimpleDateFormat("HH:mm", Locale.FRANCE).format(Date(atMillis))
        return when {
            span < 60_000 -> "à l'instant"
            span < 3_600_000 -> "il y a ${span / 60_000} min"
            sameDay(at, now) -> "il y a ${span / 3_600_000} h"
            sameDay(at, yesterday) -> "hier à $hm"
            span < 7 * 86_400_000L -> "${SimpleDateFormat("EEEE", Locale.FRANCE).format(Date(atMillis))} à $hm"
            else -> "le ${SimpleDateFormat("dd/MM", Locale.FRANCE).format(Date(atMillis))} à $hm"
        }
    }
}
