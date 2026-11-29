package com.akashicrecords.slot

import android.content.Context
import android.os.Build
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.sync.AkashicCatalog
import com.akashicrecords.sync.HubException
import com.akashicrecords.sync.SyncEngine
import com.akashicrecords.sync.SyncSafetyException
import com.akashicrecords.sync.SyncService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/**
 * The sync of a profile slot, in this process only (no WorkManager job: nothing of the slot outlives it), with the
 * phone's own pairing (prefs "sync", read only: the slot is not one more device for the hub). Every 30 s while the
 * process lives, and a few seconds after a new file: [SlotObjects] sends the files waiting on disk and refreshes the
 * list of what the hub holds, then the usual engine syncs the slot database's rows through [CacheClient] (sealed).
 * The default root's sync stays off in a slot: its database is not open in this process.
 */
object SlotSync {
    private const val INTERVAL_MS = 30_000L
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val mutex = Mutex()
    private var loop: Job? = null
    private var soon: Job? = null
    @Volatile private var hub: CacheClient? = null

    /** The slot's store on the hub, or null (not paired, or not started). */
    fun client(): CacheClient? = hub

    /** The last pass's problem, or null (not shown anywhere for now; for checks). */
    @Volatile var lastError: String? = null
        private set

    /** Starts the loop (once). Without a pairing the slot's hub-only files are simply unavailable. */
    @Synchronized
    fun start(context: Context) {
        val app = context.applicationContext
        val k = ProfileSlot.key() ?: return
        if (loop != null) return
        val p = app.getSharedPreferences("sync", Context.MODE_PRIVATE)
        val url = p.getString("hubUrl", "").orEmpty()
        val token = p.getString("token", "").orEmpty()
        val client = if (url.isNotEmpty() && token.isNotEmpty()) CacheClient(url, token, k.cacheKeys, "Téléphone ${Build.MODEL}") else null
        hub = client
        SlotObjects.configure(app, client)
        if (client == null) return
        SlotObjects.pendingAdded = { requestSoon(app) }
        loop = scope.launch {
            while (true) {
                runOnce(app)
                delay(INTERVAL_MS)
            }
        }
    }

    /** One pass a few seconds from now (repeated requests collapse). */
    @Synchronized
    fun requestSoon(context: Context) {
        val app = context.applicationContext
        soon?.cancel()
        soon = scope.launch { delay(3_000); runOnce(app) }
    }

    suspend fun runOnce(context: Context) {
        val client = hub ?: return
        if (mutex.isLocked) return
        mutex.withLock {
            val app = context.applicationContext
            try {
                withContext(Dispatchers.Main) { com.akashicrecords.journaux.PendingEdits.flushAll() }
                val files = SlotObjects.runPass()
                files.error?.let { throw HubException(it) }
                val db = AkashicDatabase.get(app).openHelper.writableDatabase
                val rows = SyncEngine(db, client, AkashicCatalog.tables).run()
                if (rows.received > 0) {
                    SlotObjects.runPass() // files added elsewhere come before the rows that use them
                    SyncService.notifyDataChanged()
                }
                lastError = null
            } catch (e: HubException) {
                lastError = e.message
            } catch (e: SyncSafetyException) {
                lastError = e.message
            } catch (e: Exception) {
                lastError = e.javaClass.simpleName
            }
        }
    }
}
