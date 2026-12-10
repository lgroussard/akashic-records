package com.akashicrecords.sync

import org.json.JSONObject
import java.security.MessageDigest
import java.util.SortedMap
import java.util.TreeMap

/**
 * The pure part of the sync engine: how a row's content is written down, hashed and compared.
 * No Android class here, so it is covered by plain JVM tests.
 * A row is a sorted map column -> Long / Double / String / null.
 */
internal object SyncValues {
    /** The key a row carries on the wire beside its columns: when this device's version was last edited (UTC, ISO 8601,
     * « 2026-12-03T09:05:00.000Z »). Not a column: every version reads only the columns it knows. Same as the desktop's
     * SyncEngine.EditedAtKey. */
    const val EDITED_AT_KEY = "_editedAt"

    private fun isoFormat() = java.text.SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ss.SSS'Z'", java.util.Locale.ROOT).apply { timeZone = java.util.TimeZone.getTimeZone("UTC") }

    fun isoUtc(millis: Long): String = isoFormat().format(java.util.Date(millis))

    /** An edit time as written by either engine, null when absent or unreadable. */
    fun parseUtc(s: String?): Long? = s?.let { runCatching { isoFormat().parse(it)?.time }.getOrNull() }


    /** One text per content: keys sorted, strings JSON-quoted. Only ever compared with itself on this device. */
    fun canonical(values: SortedMap<String, Any?>): String = buildString {
        append('{')
        var first = true
        for ((k, v) in values) {
            if (!first) append(',')
            first = false
            append(JSONObject.quote(k)).append(':')
            when (v) {
                null -> append("null")
                is Long -> append(v)
                is Double -> append(v)
                else -> append(JSONObject.quote(v.toString()))
            }
        }
        append('}')
    }

    fun sha(text: String): String =
        MessageDigest.getInstance("SHA-256").digest(text.toByteArray(Charsets.UTF_8)).joinToString("") { "%02x".format(it) }

    /** Derived from the content: sending the same change twice is the same mutation for the hub. */
    fun mutationId(entityType: String, syncId: String, baseRev: Long, hash: String?): String =
        sha("$entityType|$syncId|$baseRev|${hash ?: "deleted"}")

    /** What goes to the hub for a row. */
    fun toPayload(values: SortedMap<String, Any?>): JSONObject {
        val o = JSONObject()
        for ((k, v) in values) o.put(k, v ?: JSONObject.NULL)
        return o
    }

    /**
     * The part of a hub payload this database has columns for, in the types SQLite gives back for them
     * (or 19 and 19.0 would look different). A field this version does not know is ignored; a column the
     * payload does not carry is absent from the result and is left alone.
     * [columns]: name -> true when the column holds reals.
     */
    fun project(payload: JSONObject, columns: Map<String, Boolean>): SortedMap<String, Any?> {
        val out = TreeMap<String, Any?>()
        for ((name, isReal) in columns) {
            if (!payload.has(name)) continue
            val v = payload.get(name)
            out[name] = when {
                v == JSONObject.NULL -> null
                v is String -> v
                v is Boolean -> if (v) 1L else 0L
                v is Number -> when {
                    isReal -> v.toDouble()
                    v is Double || v is Float -> if (v.toDouble() == Math.rint(v.toDouble())) v.toLong() else v.toDouble()
                    else -> v.toLong()
                }
                else -> v.toString()
            }
        }
        return out
    }

    /** One field both sides changed differently: [kept] is what the row holds after the merge, [lost] is set
     * aside for the user. [lostIsOurs]: the text set aside is the one this device had. */
    data class SetAside(val field: String, val kept: Any?, val lost: Any?, val lostIsOurs: Boolean = false)

    class Merge(val take: SortedMap<String, Any?>, val setAside: List<SetAside>)

    /**
     * Field-by-field merge of a row changed on both sides (same rules as the desktop engine's Merge):
     *  - [ancestor] is the version both started from (null when unknown);
     *  - a field only they changed is taken ([Merge.take] = what to write into the local row);
     *  - a field only we changed is kept;
     *  - with no ancestor, something beats nothing, and the [matchColumns] the rows were joined on just follow theirs;
     *  - a timestamp (a column named ...At) is never a conflict: the older creation time (CreatedAt, AddedAt,
     *    ImportedAt), the newer of any other (UpdatedAt...), the same pick on every device;
     *  - the fields of one of the [groups] (a poem's Text and RichContent) move together: whichever side wins takes them all;
     *  - a field both changed since [ancestor]: the latest edit wins ([oursAt] / [theirsAt], UTC millis, when each side
     *    was edited on its device); unknown on either side (an older app) or the same time: ours, as before.
     *    The other version is reported in [Merge.setAside] either way.
     */
    fun merge(
        local: Map<String, Any?>, payload: Map<String, Any?>, ancestor: Map<String, Any?>?,
        matchColumns: Collection<String> = emptyList(), groups: List<List<String>> = emptyList(),
        oursAt: Long? = null, theirsAt: Long? = null,
    ): Merge {
        val theirsNewer = oursAt != null && theirsAt != null && theirsAt > oursAt
        val take = TreeMap<String, Any?>()
        val aside = mutableListOf<SetAside>()
        val whole = groups.filter { g -> g.all { payload.containsKey(it) && local.containsKey(it) } }
        val grouped = whole.flatten().toSet()
        for ((field, theirs) in payload) {
            if (field in grouped) continue
            val ours = local[field]
            if (ours == theirs) continue
            val known = ancestor != null && ancestor.containsKey(field)
            val common = ancestor?.get(field)
            when {
                known && ours == common -> take[field] = theirs
                known && theirs == common -> Unit
                !known && field in matchColumns -> take[field] = theirs
                isTimestamp(field) -> if (pickTimestamp(field, ours, theirs) != ours) take[field] = theirs
                !known && isEmpty(ours) -> take[field] = theirs
                !known && isEmpty(theirs) -> Unit
                known && theirsNewer -> { take[field] = theirs; aside += SetAside(field, theirs, ours, lostIsOurs = true) } // both: their edit is the latest
                // Both wrote something different. With a common ancestor, ours stays (we are the one syncing
                // last). Without one (two devices linking rows they each already had), nobody knows which
                // is newer: the longer text stays - the fuller version of a journal day - whichever side holds it.
                !known && theirs is String && ours is String && theirs.length > ours.length -> {
                    take[field] = theirs
                    aside += SetAside(field, theirs, ours, lostIsOurs = true)
                }
                else -> aside += SetAside(field, ours, theirs)
            }
        }
        for (g in whole) {
            val differs = g.filter { local[it] != payload[it] }
            if (differs.isEmpty()) continue
            val known = ancestor != null && g.all { ancestor.containsKey(it) }
            val oursChanged = known && g.any { local[it] != ancestor!![it] }
            val theirsChanged = known && g.any { payload[it] != ancestor!![it] }
            val first = differs.first()
            val ours = local[first]
            val theirs = payload[first]
            val theirsWin = when {
                known && !oursChanged -> true    // only they touched the group
                known && !theirsChanged -> false // only we did
                known -> theirsNewer.also { win -> aside += if (win) groupAside(g, payload, local, true) else groupAside(g, local, payload, false) }
                isEmpty(ours) -> true
                isEmpty(theirs) -> false
                else -> (theirs is String && ours is String && theirs.length > ours.length).also { win ->
                    aside += if (win) groupAside(g, payload, local, true) else groupAside(g, local, payload, false)
                }
            }
            if (theirsWin) for (f in g) take[f] = payload[f]
        }
        keepEditOutOfBin(local, payload, ancestor, take)
        return Merge(take, aside)
    }

    /** A group set aside whole (each side packed, see [SyncNotices.pack]), under its first field: « Utiliser celle-ci »
     * can then put back the poem with its formatting, not only its plain text. */
    private fun groupAside(g: List<String>, kept: Map<String, Any?>, lost: Map<String, Any?>, lostIsOurs: Boolean) =
        SetAside(g[0], SyncNotices.pack(g) { kept[it] }, SyncNotices.pack(g) { lost[it] }, lostIsOurs)

    /**
     * The merge of a row not synchronised since a reset (a hub put back from a backup): a field the hub's version
     * changed and this phone did not is not necessarily newer there. After a restore each device sends all its rows
     * again, and the other device's copy may be the older one (it never received this phone's last edit). So the edit
     * times decide (each side's last edit of the row): theirs newer, or only theirs known: taken, as usual; ours newer,
     * or only ours known: ours stays and theirs is set aside; neither known: theirs is taken and ours is set aside.
     * Nothing is replaced silently unless it is known to be older. Same as the desktop's SyncEngine.MergeAfterReset.
     */
    fun mergeAfterReset(
        merged: Merge, local: Map<String, Any?>, payload: Map<String, Any?>, ancestor: Map<String, Any?>,
        groups: List<List<String>> = emptyList(), oursAt: Long? = null, theirsAt: Long? = null,
    ): Merge {
        val theirsWin: Boolean? = when {
            oursAt != null && theirsAt != null -> theirsAt > oursAt
            theirsAt != null -> true
            oursAt != null -> false
            else -> null
        }
        if (theirsWin == true) return merged
        val take = TreeMap(merged.take)
        val aside = merged.setAside.toMutableList()
        // Taken only because the hub's version changed it: what merge took from the payload where ours is the ancestor.
        fun onlyTheirs(f: String) = payload.containsKey(f) && merged.take.containsKey(f) && merged.take[f] == payload[f] &&
            ancestor.containsKey(f) && local[f] == ancestor[f]
        val whole = groups.filter { g -> g.all { payload.containsKey(it) && local.containsKey(it) } }
        val grouped = whole.flatten().toSet()
        for (f in merged.take.keys) {
            if (f in grouped || isTimestamp(f) || !onlyTheirs(f)) continue
            // (an empty version set aside would only be noise)
            if (theirsWin == false) { take.remove(f); if (!isEmpty(payload[f])) aside += SetAside(f, local[f], payload[f]) }
            else if (!isEmpty(local[f])) aside += SetAside(f, payload[f], local[f], lostIsOurs = true)
        }
        for (g in whole) {
            if (!g.all(::onlyTheirs)) continue
            if (theirsWin == false) { g.forEach { take.remove(it) }; aside += groupAside(g, local, payload, false) }
            else aside += groupAside(g, payload, local, true)
        }
        return Merge(take, aside)
    }

    /** The column that puts a row in the Akashic bin (« Corbeille Akashic »): the time it was deleted, null while it
     * is in use. Same name in the desktop engine (SyncEngine.BinColumn). */
    const val BIN_COLUMN = "DeletedAt"

    /**
     * An edit beats the bin, as an edit beats a delete: when one side put the row in the bin and the other changed
     * something else in it since the version both started from, the row stays out of the bin (with both sides'
     * changes). Without the common version nothing is decided here (the timestamp rule applies). Same as the desktop.
     */
    private fun keepEditOutOfBin(local: Map<String, Any?>, payload: Map<String, Any?>, ancestor: Map<String, Any?>?, take: SortedMap<String, Any?>) {
        if (ancestor == null || !ancestor.containsKey(BIN_COLUMN) || !isEmpty(ancestor[BIN_COLUMN])) return
        if (!local.containsKey(BIN_COLUMN) || !payload.containsKey(BIN_COLUMN)) return
        val oursBinned = !isEmpty(local[BIN_COLUMN])
        val theirsBinned = !isEmpty(payload[BIN_COLUMN])
        if (oursBinned == theirsBinned) return
        fun edited(side: Map<String, Any?>) = side.any { (k, v) -> k != BIN_COLUMN && ancestor.containsKey(k) && ancestor[k] != v }
        if (oursBinned && edited(payload)) take[BIN_COLUMN] = null // they edited it: out of our bin
        else if (theirsBinned && edited(local)) take.remove(BIN_COLUMN) // we edited it: their bin is not taken
    }

    /** A column holding a time stamp (CreatedAt, AddedAt, UpdatedAt, LastReadAt...). */
    fun isTimestamp(field: String) = field.length > 2 && field.endsWith("At")

    /** Which of two time stamps a merge keeps: the older for a creation time, the newer for any other. Compared on their
     * date and time as written ("yyyy-MM-ddTHH:mm:ss", whatever the offset or the fraction), then on the whole text,
     * so every device picks the same one (same as the desktop engine). An empty one loses. */
    fun pickTimestamp(field: String, ours: Any?, theirs: Any?): Any? {
        if (isEmpty(ours)) return theirs
        if (isEmpty(theirs)) return ours
        fun key(s: String): String = (if (s.length > 10 && s[10] == ' ') s.substring(0, 10) + "T" + s.substring(11) else s).let { if (it.length > 19) it.substring(0, 19) else it }
        val a = ours.toString()
        val b = theirs.toString()
        var order = key(a).compareTo(key(b))
        if (order == 0) order = a.compareTo(b)
        val creation = field == "CreatedAt" || field == "AddedAt" || field == "ImportedAt"
        return if ((order <= 0) == creation) ours else theirs
    }

    fun isEmpty(v: Any?) = v == null || v == "" || v == 0L || v == 0.0

    /** True when the local row holds exactly what the payload says, for every field the payload carries. */
    fun matches(local: Map<String, Any?>, payload: Map<String, Any?>): Boolean =
        payload.isNotEmpty() && payload.all { (k, v) -> local.containsKey(k) && local[k] == v }
}
