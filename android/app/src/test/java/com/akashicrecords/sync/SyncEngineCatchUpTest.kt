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
internal class FakeHub {
    class Entity(val type: String, val id: String, var rev: Long, var payload: JSONObject?, var deleted: Boolean, var device: String)

    val entities = TreeMap<String, Entity>() // "type\u0000id": ordered as the hub's snapshot is
    val log = mutableListOf<JSONObject>()
    private val seenMutations = HashMap<String, Long>()

    /** The journal's id (HubStore.Journal.cs); null = a hub older than it, which sends none. */
    var journalId: String? = null

    /** Where the backup put back ended (HubStore.ReadJournalBase); null = unknown (an older hub or restore). */
    var journalBase: Long? = null

    /** What the nightly backup keeps: the hub's whole state at that moment. */
    inner class Backup {
        val entities = this@FakeHub.entities.mapValues { (_, e) -> Entity(e.type, e.id, e.rev, copy(e.payload), e.deleted, e.device) }
        val log = this@FakeHub.log.map { JSONObject(it.toString()) }
        val seen = HashMap(this@FakeHub.seenMutations)
        val journalId = this@FakeHub.journalId
    }

    fun backup() = Backup()

    /** The hub put back from [b], as restore.sh does: the journal gets a new id (unless [newJournal] is false). */
    fun restore(b: Backup, newJournal: Boolean = true, withBase: Boolean = true) {
        entities.clear(); entities.putAll(b.entities.mapValues { (_, e) -> Entity(e.type, e.id, e.rev, copy(e.payload), e.deleted, e.device) })
        log.clear(); log.addAll(b.log.map { JSONObject(it.toString()) })
        seenMutations.clear(); seenMutations.putAll(b.seen)
        journalId = if (newJournal) java.util.UUID.randomUUID().toString() else b.journalId
        journalBase = if (newJournal && withBase) log.size.toLong() else null
    }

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
            // As HubStore.CarryOver: a key the sender lacks (a column its version does not have) keeps the stored value.
            val stored = e?.payload
            if (payload != null && stored != null && !e.deleted) {
                for (k in stored.keys()) if (!k.startsWith("_") && !payload.has(k)) payload.put(k, stored.get(k))
            }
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
            .also { p -> journalId?.let { p.put("journal_id", it) }; journalBase?.let { p.put("journal_base", it) } }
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

/**
 * The phone's side of the sync notices (same scenarios as the desktop smoke test's "21. Avis de synchro"): a row this
 * database refuses no longer stops the pull, an item kept by edit-beats-delete becomes a notice both devices list, and
 * the changes waiting to be sent are counted without sending.
 */
class SyncNoticesTest {
    private val recipe = SyncTable("Recipe", "Recipe")
    private val notice = SyncTable("SyncNotice", "SyncNotice")
    private val dbs = mutableListOf<JvmDb>()

    @After
    fun close() = dbs.forEach { it.conn.close() }

    private fun device(uniqueTitles: Boolean = false): JvmDb = JvmDb().also {
        dbs += it
        it.exec("CREATE TABLE Recipe (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL${if (uniqueTitles) " UNIQUE" else ""}, Notes TEXT NOT NULL DEFAULT '')")
        it.exec(
            "CREATE TABLE IF NOT EXISTS `SyncNotice` (`Id` INTEGER PRIMARY KEY AUTOINCREMENT NOT NULL, `Kind` TEXT NOT NULL, " +
                "`EntityType` TEXT NOT NULL, `EntitySyncId` TEXT NOT NULL, `Label` TEXT NOT NULL, `Field` TEXT NOT NULL, " +
                "`KeptValue` TEXT, `LostValue` TEXT, `KeptDevice` TEXT NOT NULL, `LostDevice` TEXT NOT NULL, `CreatedAt` TEXT NOT NULL)",
        )
    }

    @Test
    fun aRefusedRowIsKeptAsideAndThePullGoesOn() {
        val hub = FakeHub()
        val pc = device()
        val phone = device(uniqueTitles = true) // a constraint the PC does not have
        pc.exec("INSERT INTO Recipe (Title) VALUES ('Houmous'), ('Houmous'), ('Taboule')")
        SyncEngine(pc.db, hub.client("pc"), listOf(recipe)).run()
        val r = SyncEngine(phone.db, hub.client("phone"), listOf(recipe)).run()
        assertEquals("the second Houmous is refused, the rest arrives [$r]", listOf("Houmous", "Taboule"), phone.strings("SELECT Title FROM Recipe ORDER BY Title"))
        assertEquals(1, r.failed)
        val failure = SyncNotices.failures(phone.db).single()
        assertTrue(failure.error + " / " + SyncNotices.describe(phone.db, failure), SyncNotices.describe(phone.db, failure).startsWith("Recette « Houmous » : le changement venu d'un autre appareil n'a pas pu être appliqué ici, car un élément semblable existe déjà ici"))

        pc.exec("UPDATE Recipe SET Title = 'Houmous 2' WHERE Id = 2")
        SyncEngine(pc.db, hub.client("pc"), listOf(recipe)).run()
        val again = SyncEngine(phone.db, hub.client("phone"), listOf(recipe)).run()
        assertEquals("the newer revision goes in, the refused one is dropped [$again]", listOf("Houmous", "Houmous 2", "Taboule"), phone.strings("SELECT Title FROM Recipe ORDER BY Title"))
        assertEquals(0, again.failed)
    }

    @Test
    fun anItemKeptByEditBeatsDeleteIsToldOnBothDevices() {
        val hub = FakeHub()
        val pc = device()
        val phone = device()
        val tables = listOf(recipe, notice)
        fun sync(d: JvmDb, name: String) = SyncEngine(d.db, hub.client(name), tables).run()
        pc.exec("INSERT INTO Recipe (Title) VALUES ('Taboule')")
        sync(pc, "pc"); sync(phone, "phone")

        pc.exec("DELETE FROM Recipe")
        phone.exec("UPDATE Recipe SET Notes = 'menthe fraiche'")
        assertEquals("one change waiting on the phone", 1, SyncEngine(phone.db, hub.client("phone"), tables).pendingCount())
        sync(pc, "pc")
        val r = sync(phone, "phone")
        assertEquals("[$r]", listOf(SyncRevived("Recipe", r.revived.single().syncId, "Taboule", false, "pc")), r.revived)
        assertEquals(1, SyncNotices.publish(phone.db, "phone", r.revived))
        sync(phone, "phone"); sync(pc, "pc")
        assertEquals(listOf("Taboule"), pc.strings("SELECT Title FROM Recipe"))
        val told = SyncNotices.list(pc.db).single()
        val names = mapOf("phone" to "Téléphone")
        assertEquals("Recette « Taboule » supprimée sur ce PC mais modifiée sur Téléphone : gardée.",
            SyncNotices.revivedLine(told) { SyncNotices.deviceName(it, "pc", "ce PC", names) })
        assertEquals(0, SyncEngine(phone.db, hub.client("phone"), tables).pendingCount())

        // « Lu, effacer » on the PC clears it on the phone.
        SyncNotices.dismiss(pc.db, told.id)
        sync(pc, "pc"); sync(phone, "phone")
        assertTrue(SyncNotices.list(phone.db).isEmpty())
    }

    /** The « gardé » notice is written with the row it is about: a run that fails after the pull (the hub gone before
     * the push) does not lose it. */
    @Test
    fun theKeptNoticeSurvivesARunThatFailsAfterThePull() {
        val hub = FakeHub()
        val pc = device()
        val phone = device()
        val tables = listOf(recipe, notice)
        pc.exec("INSERT INTO Recipe (Title) VALUES ('Taboule')")
        SyncEngine(pc.db, hub.client("pc"), tables).run(); SyncEngine(phone.db, hub.client("phone"), tables).run()
        pc.exec("DELETE FROM Recipe")
        phone.exec("UPDATE Recipe SET Notes = 'menthe fraiche'")
        SyncEngine(pc.db, hub.client("pc"), tables).run()
        val inner = hub.client("phone")
        val dying = object : RowTransport {
            override fun push(mutations: org.json.JSONArray): JSONObject = throw HubException("hors ligne", offline = true)
            override fun pull(since: Long, limit: Int) = inner.pull(since, limit)
            override fun snapshot(entityType: String, afterId: String?, limit: Int) = inner.snapshot(entityType, afterId, limit)
        }
        assertTrue(runCatching { SyncEngine(phone.db, dying, tables).run() }.isFailure)
        assertEquals("the notice is there even though the run failed", 1, SyncNotices.publish(phone.db, "phone", emptyList()))
        assertEquals("revived", SyncNotices.list(phone.db).single().kind)
    }

    @Test
    fun usingAPoemVersionBringsBackItsFormatting() {
        val hub = FakeHub()
        val tables = AkashicCatalog.tables.filter { it.entityType == "Recueil" || it.entityType == "Poem" } + notice
        val pc = device()
        val phone = device()
        for (d in listOf(pc, phone)) {
            d.exec("CREATE TABLE Recueil (Id INTEGER PRIMARY KEY AUTOINCREMENT, Title TEXT NOT NULL, CreatedAt TEXT NOT NULL, Summary TEXT NOT NULL DEFAULT '')")
            d.exec(
                "CREATE TABLE Poem (Id INTEGER PRIMARY KEY AUTOINCREMENT, RecueilId INTEGER, Title TEXT NOT NULL, Text TEXT NOT NULL DEFAULT '', " +
                    "CreatedAt TEXT NOT NULL, RichContent TEXT NOT NULL DEFAULT '')",
            )
        }
        fun sync(d: JvmDb, name: String) = SyncEngine(d.db, hub.client(name), tables).run()
        fun poem(d: JvmDb) = d.strings("SELECT Text || '|' || RichContent FROM Poem").single()
        pc.exec("INSERT INTO Poem (Title, Text, CreatedAt, RichContent) VALUES ('Vent', 'Le vent', '2026-12-01T10:00:00', '<F>Le vent</F>')")
        sync(pc, "pc"); sync(phone, "phone")
        pc.exec("UPDATE Poem SET Text = 'Le vent du PC', RichContent = '<F><Bold>Le vent du PC</Bold></F>'")
        phone.exec("UPDATE Poem SET Text = 'Le vent du telephone', RichContent = '<F><Italic>Le vent du telephone</Italic></F>'")
        sync(pc, "pc")
        val r = sync(phone, "phone")
        assertEquals(1, SyncNotices.publish(phone.db, "phone", r.revived))
        sync(phone, "phone")
        val n = SyncNotices.list(phone.db).single()
        assertEquals(SyncNotices.GROUP_KIND, n.kind)
        assertEquals("Text", n.field)
        val lost = SyncNotices.shown(n.lostValue)
        val kept = SyncNotices.shown(n.keptValue)
        assertEquals("the card shows both texts in plain words", setOf("Le vent du PC", "Le vent du telephone"), setOf(lost, kept))
        assertTrue(SyncNotices.canUse(n) && SyncNotices.use(phone.db, n, "phone"))
        val lostRich = SyncNotices.unpack(n.lostValue, listOf("Text", "RichContent"))!!["RichContent"]
        assertEquals("the chosen version comes back whole", "$lost|$lostRich", poem(phone))
        sync(phone, "phone"); sync(pc, "pc")
        assertEquals(poem(phone), poem(pc))

        // An older notice (plain text only): as before, the text comes back and the formatting is emptied.
        val syncId = phone.strings("SELECT sync_id FROM sync_map WHERE entity_type = 'Poem'").single()
        val old = SyncNotice(99, "conflict", "Poem", syncId, "Vent", "Text", "x", "Ancien texte", "a", "b", "2026-12-01 10:00:00")
        assertTrue(SyncNotices.canUse(old) && SyncNotices.use(phone.db, old, "phone"))
        assertEquals("Ancien texte|", poem(phone))
        assertEquals("texte\n{pas un groupe}", SyncNotices.shown("texte\n{pas un groupe}"))
        assertEquals(null, SyncNotices.unpack("pas de groupe", listOf("Text", "RichContent")))
    }

    /** Same field changed on both devices (desktop smoke test "21c"): the latest edit wins, whichever device syncs
     * first; the other text goes to the card, which names both devices. */
    @Test
    fun theLatestEditWinsInBothOrders() {
        val t0 = SyncValues.parseUtc("2026-12-03T09:00:00.000Z")!!
        for (newerSyncsFirst in listOf(true, false)) {
            val hub = FakeHub()
            val pc = device()
            val phone = device()
            val tables = listOf(recipe, notice)
            var clock = t0
            fun engine(d: JvmDb, name: String) = SyncEngine(d.db, hub.client(name), tables).also { it.nowMs = { clock } }
            fun sync(d: JvmDb, name: String) = engine(d, name).run().also { SyncNotices.publish(d.db, name, it.revived) }
            pc.exec("INSERT INTO Recipe (Title) VALUES ('Taboule')")
            sync(pc, "pc"); sync(phone, "phone")

            clock = t0 + 60_000
            pc.exec("UPDATE Recipe SET Notes = 'persil du PC'")
            assertEquals(1, engine(pc, "pc").pendingCount()) // offline: the edit is dated now
            clock = t0 + 120_000
            phone.exec("UPDATE Recipe SET Notes = 'menthe du telephone'")
            assertEquals(1, engine(phone, "phone").pendingCount())

            clock = t0 + 600_000 // the hub comes back later: the edit times still count, not the sync times
            val order = if (newerSyncsFirst) listOf(phone to "phone", pc to "pc") else listOf(pc to "pc", phone to "phone")
            for ((d, name) in order + order.reversed()) sync(d, name)
            val case = if (newerSyncsFirst) "newer synced first" else "newer synced last"
            for (d in listOf(pc, phone)) assertEquals(case, listOf("menthe du telephone"), d.strings("SELECT Notes FROM Recipe"))
            val n = SyncNotices.list(pc.db).single()
            assertEquals(case, listOf("conflict", "menthe du telephone", "persil du PC", "phone", "pc"), listOf(n.kind, n.keptValue, n.lostValue, n.keptDevice, n.lostDevice))
            assertTrue(case, SyncNotices.canUse(n))
        }
        // Without edit times (an older app on the other side): as before, the device syncing last keeps its text.
        val hub = FakeHub()
        val pc = device()
        val phone = device()
        fun sync(d: JvmDb, name: String) = SyncEngine(d.db, hub.client(name), listOf(recipe)).run()
        pc.exec("INSERT INTO Recipe (Title) VALUES ('Houmous')")
        sync(pc, "pc"); sync(phone, "phone")
        pc.exec("UPDATE Recipe SET Notes = 'ancien'")
        sync(pc, "pc")
        hub.log.forEach { it.optJSONObject("payload")?.remove(SyncValues.EDITED_AT_KEY) } // as an older app sends it
        phone.exec("UPDATE Recipe SET Notes = 'nouveau'")
        sync(phone, "phone")
        assertEquals(listOf("nouveau"), phone.strings("SELECT Notes FROM Recipe"))
    }

    @Test
    fun theSendingWaitsWhenAskedTo() {
        val hub = FakeHub()
        val pc = device()
        val phone = device()
        pc.exec("INSERT INTO Recipe (Title) VALUES ('Falafels')")
        SyncEngine(pc.db, hub.client("pc"), listOf(recipe)).run(); SyncEngine(phone.db, hub.client("phone"), listOf(recipe)).run()
        pc.exec("UPDATE Recipe SET Notes = 'pois chiches'")
        phone.exec("UPDATE Recipe SET Notes = 'feves'")
        SyncEngine(pc.db, hub.client("pc"), listOf(recipe)).run()
        val held = SyncEngine(phone.db, hub.client("phone"), listOf(recipe)).also { it.confirmPush = { r -> r.conflicts == 0 } }.run()
        assertTrue("[$held]", held.pushHeld && held.pushed == 0 && held.conflicts == 1)
        SyncEngine(phone.db, hub.client("phone"), listOf(recipe)).run()
        SyncEngine(pc.db, hub.client("pc"), listOf(recipe)).run()
        assertEquals(listOf("feves"), pc.strings("SELECT Notes FROM Recipe"))
    }
}
