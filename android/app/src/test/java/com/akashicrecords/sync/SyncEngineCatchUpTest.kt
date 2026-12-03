package com.akashicrecords.sync

import android.database.Cursor
import androidx.sqlite.db.SupportSQLiteDatabase
import androidx.sqlite.db.SupportSQLiteStatement
import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.lang.reflect.Proxy
import java.sql.Connection
import java.sql.DriverManager
import java.util.TreeMap

/**
 * A type added to the catalogue after a device's cursor went past its rows (QuickNote on the PC, 30 Nov 2026): once
 * the device knows the type, the rows already on the hub must arrive. Same scenario as the desktop smoke test's
 * "15. Un type ajoute au catalogue apres coup", on the phone's engine, with a real SQLite and an in-memory hub.
 */
class SyncEngineCatchUpTest {
    private val recipe = SyncTable("Recipe", "Recipe")
    private val journal = SyncTable("JournalEntry", "JournalEntry", matchColumn = "EntryDate", matchPrefix = 10)
    private val withoutJournal = listOf(recipe)
    private val all = listOf(recipe, journal)
    private val dbs = mutableListOf<JvmDb>()

    @After
    fun close() = dbs.forEach { it.conn.close() }

    private fun device(): JvmDb = JvmDb().also {
        dbs += it
        it.exec("CREATE TABLE Recipe (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, Notes TEXT NOT NULL DEFAULT '')")
        it.exec("CREATE TABLE JournalEntry (Id INTEGER PRIMARY KEY AUTOINCREMENT, Text TEXT NOT NULL, EntryDate TEXT NOT NULL)")
    }

    private fun JvmDb.days(): List<String> = strings("SELECT substr(EntryDate, 1, 10) || ' ' || Text FROM JournalEntry ORDER BY EntryDate")

    @Test
    fun rowsOfATypeAddedLaterArrive() {
        val hub = FakeHub()
        val pc = device()      // last synchronised by an engine older than the list of caught-up types
        val laptop = device()  // already on this engine
        val slot = device()    // through a store that cannot list the hub's state: the journal is replayed
        val transports = mapOf(pc to hub.client("pc"), laptop to hub.client("laptop"), slot to hub.journalOnly("slot"))
        fun sync(d: JvmDb, tables: List<SyncTable>) = SyncEngine(d.db, transports.getValue(d), tables).run()
        for ((i, d) in listOf(pc, laptop, slot).withIndex()) {
            d.exec("INSERT INTO Recipe (Title) VALUES ('Houmous $i')")
            sync(d, withoutJournal)
        }

        val phone = device()
        val phoneHub = hub.client("phone")
        phone.exec("INSERT INTO JournalEntry (Text, EntryDate) VALUES ('premiere note', '2026-11-28T09:00'), ('deuxieme note', '2026-11-29T09:00'), " +
            "('troisieme note', '2026-11-30T09:00'), ('note effacee', '2026-11-27T09:00')")
        SyncEngine(phone.db, phoneHub, all).run()
        phone.exec("UPDATE JournalEntry SET Text = 'troisieme note, corrigee' WHERE EntryDate LIKE '2026-11-30%'")
        phone.exec("DELETE FROM JournalEntry WHERE EntryDate LIKE '2026-11-27%'")
        phone.exec("INSERT INTO Recipe (Title) VALUES ('Taboule')")
        SyncEngine(phone.db, phoneHub, all).run()

        for (d in listOf(pc, laptop, slot)) sync(d, withoutJournal)
        assertTrue("the old version goes past the notes", listOf(pc, laptop, slot).all { it.days().isEmpty() && it.strings("SELECT Title FROM Recipe WHERE Title = 'Taboule'").size == 1 })

        pc.exec("DELETE FROM sync_state WHERE key = 'caught_up'")
        val logSize = hub.log.size
        val expected = listOf("2026-11-28 premiere note", "2026-11-29 deuxieme note", "2026-11-30 troisieme note, corrigee")
        for (d in listOf(pc, laptop, slot)) {
            val r = sync(d, all)
            assertEquals("after the update the existing notes arrive, latest version, not the deleted one [$r]", expected, d.days())
            assertEquals("nothing sent back [$r]", 0, r.pushed)
            if (d !== slot) assertEquals("[$r]", 3, r.inserted)
        }
        assertEquals("no duplicate on the hub", logSize, hub.log.size)
        assertTrue(SyncEngine(phone.db, phoneHub, all).run().nothingToDo)
        assertTrue(sync(pc, all).nothingToDo)
        assertEquals("the next sync does not catch up again", 0, sync(slot, all).pulled)

        pc.exec("UPDATE JournalEntry SET Text = 'deuxieme note, vue sur le PC' WHERE EntryDate LIKE '2026-11-29%'")
        sync(pc, all)
        SyncEngine(phone.db, phoneHub, all).run()
        assertEquals("the caught-up notes are linked: an edit on the PC reaches the phone, no duplicate",
            listOf("2026-11-28 premiere note", "2026-11-29 deuxieme note, vue sur le PC", "2026-11-30 troisieme note, corrigee"), phone.days())
    }
}

/** The hub's sync contract (push, pull, snapshot) in memory, as AkashicRecords.Hub answers it. */
private class FakeHub {
    class Entity(val type: String, val id: String, var rev: Long, var payload: JSONObject?, var deleted: Boolean, var device: String)

    val entities = TreeMap<String, Entity>() // "type\u0000id": ordered as the hub's snapshot is
    val log = mutableListOf<JSONObject>()
    private val seenMutations = HashMap<String, Long>()

    fun client(device: String): RowTransport = object : RowTransport {
        override fun push(mutations: JSONArray) = this@FakeHub.push(device, mutations)
        override fun pull(since: Long, limit: Int) = this@FakeHub.pull(since, limit)
        override fun snapshot(entityType: String, afterId: String?, limit: Int) = this@FakeHub.snapshot(entityType, afterId, limit)
    }

    fun journalOnly(device: String): RowTransport = object : RowTransport {
        override fun push(mutations: JSONArray) = this@FakeHub.push(device, mutations)
        override fun pull(since: Long, limit: Int) = this@FakeHub.pull(since, limit)
    }

    private fun copy(o: JSONObject?) = o?.let { JSONObject(it.toString()) }

    private fun push(device: String, mutations: JSONArray): JSONObject {
        val results = JSONArray()
        for (i in 0 until mutations.length()) {
            val m = mutations.getJSONObject(i)
            val mid = m.getString("mutation_id")
            val seenRev = seenMutations[mid]
            if (seenRev != null) {
                results.put(JSONObject().put("mutation_id", mid).put("status", "duplicate").put("rev", seenRev))
                continue
            }
            val type = m.getString("entity_type")
            val id = m.getString("entity_id")
            val e = entities["$type\u0000$id"]
            val current = e?.rev ?: 0L
            if (m.getLong("base_rev") != current) {
                results.put(
                    JSONObject().put("mutation_id", mid).put("status", "conflict").put("rev", current).put(
                        "current",
                        JSONObject().put("rev", current).put("payload", copy(e?.payload) ?: JSONObject.NULL)
                            .put("deleted", e?.deleted ?: false).put("last_device", e?.device ?: "?"),
                    ),
                )
                continue
            }
            val deleted = m.optBoolean("deleted")
            val payload = if (deleted || m.isNull("payload")) null else copy(m.getJSONObject("payload"))
            val entity = e ?: Entity(type, id, 0, null, false, device).also { entities["$type\u0000$id"] = it }
            entity.rev = current + 1
            entity.payload = payload
            entity.deleted = deleted
            entity.device = device
            log += JSONObject().put("seq", log.size + 1L).put("entity_type", type).put("entity_id", id).put("rev", entity.rev)
                .put("device_id", device).put("payload", copy(payload) ?: JSONObject.NULL).put("deleted", deleted)
            seenMutations[mid] = entity.rev
            results.put(JSONObject().put("mutation_id", mid).put("status", "accepted").put("rev", entity.rev).put("seq", log.size.toLong()))
        }
        return JSONObject().put("results", results).put("head_seq", log.size.toLong())
    }

    private fun pull(since: Long, limit: Int): JSONObject {
        val rows = log.filter { it.getLong("seq") > since }
        val page = rows.take(limit)
        return JSONObject().put("rows", JSONArray(page.map(::copy))).put("next_cursor", page.lastOrNull()?.getLong("seq") ?: since)
            .put("has_more", rows.size > limit).put("head_seq", log.size.toLong())
    }

    private fun snapshot(type: String, afterId: String?, limit: Int): JSONObject {
        val list = entities.values.filter { it.type == type && (afterId == null || it.id > afterId) }
        val page = list.take(limit)
        val more = list.size > limit
        return JSONObject().put("head_seq", log.size.toLong()).put("has_more", more)
            .put("next_after_type", if (more) type else JSONObject.NULL).put("next_after_id", if (more) page.last().id else JSONObject.NULL)
            .put(
                "entities",
                JSONArray(
                    page.map {
                        JSONObject().put("entity_type", it.type).put("entity_id", it.id).put("rev", it.rev)
                            .put("payload", copy(it.payload) ?: JSONObject.NULL).put("deleted", it.deleted)
                            .put("updated_at", "2026-12-02T00:00:00Z").put("last_device", it.device)
                    },
                ),
            )
    }
}

/** A SQLite database on the JVM (sqlite-jdbc) behind the SupportSQLiteDatabase calls the sync engine makes. */
internal class JvmDb {
    val conn: Connection = DriverManager.getConnection("jdbc:sqlite::memory:")
    private val successful = ArrayDeque<Boolean>()
    private var failed = false

    fun exec(sql: String, args: Array<*> = emptyArray<Any?>()) {
        conn.prepareStatement(sql).use { st ->
            args.forEachIndexed { i, v -> st.setObject(i + 1, v) }
            st.execute()
        }
    }

    fun strings(sql: String): List<String> = rows(sql, emptyArray<Any?>()).map { it[0].toString() }

    private fun rows(sql: String, args: Array<*>): List<Array<Any?>> = conn.prepareStatement(sql).use { st ->
        args.forEachIndexed { i, v -> st.setObject(i + 1, v) }
        if (!st.execute()) return emptyList()
        st.resultSet.use { rs ->
            val n = rs.metaData.columnCount
            buildList {
                while (rs.next()) add(Array(n) { i -> rs.getObject(i + 1).let { v -> if (v is Int) v.toLong() else v } })
            }
        }
    }

    private fun cursor(rows: List<Array<Any?>>): Cursor {
        var pos = -1
        return proxy(Cursor::class.java) { name, a ->
            fun v() = rows[pos][a!![0] as Int]
            when (name) {
                "moveToFirst" -> { pos = 0; rows.isNotEmpty() }
                "moveToNext" -> { pos++; pos < rows.size }
                "getCount" -> rows.size
                "isNull" -> v() == null
                "getLong" -> (v() as Number).toLong()
                "getInt" -> (v() as Number).toInt()
                "getDouble" -> (v() as Number).toDouble()
                "getString" -> v()?.toString()
                "getType" -> when (v()) {
                    null -> Cursor.FIELD_TYPE_NULL
                    is Long -> Cursor.FIELD_TYPE_INTEGER
                    is Double, is Float -> Cursor.FIELD_TYPE_FLOAT
                    is ByteArray -> Cursor.FIELD_TYPE_BLOB
                    else -> Cursor.FIELD_TYPE_STRING
                }
                "close" -> Unit
                else -> throw UnsupportedOperationException("Cursor.$name")
            }
        }
    }

    private fun statement(sql: String): SupportSQLiteStatement {
        val args = TreeMap<Int, Any?>()
        return proxy(SupportSQLiteStatement::class.java) { name, a ->
            when (name) {
                "bindNull" -> { args[a!![0] as Int] = null; Unit }
                "bindLong", "bindDouble", "bindString", "bindBlob" -> { args[a!![0] as Int] = a[1]; Unit }
                "clearBindings" -> { args.clear(); Unit }
                "executeInsert" -> { exec(sql, args.values.toTypedArray()); rows("SELECT last_insert_rowid()", emptyArray<Any?>())[0][0] as Long }
                "executeUpdateDelete" -> conn.prepareStatement(sql).use { st ->
                    args.forEach { (i, v) -> st.setObject(i, v) }
                    st.executeUpdate()
                }
                "execute" -> { exec(sql, args.values.toTypedArray()); Unit }
                "close" -> Unit
                else -> throw UnsupportedOperationException("SupportSQLiteStatement.$name")
            }
        }
    }

    val db: SupportSQLiteDatabase = proxy(SupportSQLiteDatabase::class.java) { name, a ->
        when (name) {
            "execSQL" -> { exec(a!![0] as String, if (a.size > 1) a[1] as Array<*> else emptyArray<Any?>()); Unit }
            "query" -> cursor(rows(a!![0] as String, if (a.size > 1) a[1] as Array<*> else emptyArray<Any?>()))
            "compileStatement" -> statement(a!![0] as String)
            "delete" -> conn.prepareStatement("DELETE FROM `${a!![0]}` WHERE ${a[1]}").use { st ->
                (a[2] as Array<*>?)?.forEachIndexed { i, v -> st.setObject(i + 1, v) }
                st.executeUpdate()
            }
            "beginTransaction" -> {
                if (successful.isEmpty()) { conn.autoCommit = false; failed = false }
                successful.addLast(false)
                Unit
            }
            "setTransactionSuccessful" -> { successful.removeLast(); successful.addLast(true); Unit }
            "endTransaction" -> {
                if (!successful.removeLast()) failed = true
                if (successful.isEmpty()) {
                    if (failed) conn.rollback() else conn.commit()
                    conn.autoCommit = true
                }
                Unit
            }
            else -> throw UnsupportedOperationException("SupportSQLiteDatabase.$name")
        }
    }

    @Suppress("UNCHECKED_CAST")
    private fun <T : Any> proxy(type: Class<T>, handle: (String, Array<Any?>?) -> Any?): T =
        Proxy.newProxyInstance(type.classLoader, arrayOf(type)) { self, m, a ->
            when (m.name) {
                "toString" -> type.simpleName
                "hashCode" -> System.identityHashCode(self)
                "equals" -> self === a?.get(0)
                else -> handle(m.name, a)
            }
        } as T
}
