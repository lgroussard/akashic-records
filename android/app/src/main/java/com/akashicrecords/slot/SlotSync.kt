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
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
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
 * A slot whose store was removed from the hub ([SlotSpace.hubGone]) has no sync at all: it lives on this phone only.
 */
object SlotSync {
    private const val INTERVAL_MS = 30_000L
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val mutex = Mutex()
    /** Held while the results of a pass are filed (SlotJobs.collect, the Ladder pass): one filing at a time. */
    private val after = Mutex()
    private var loop: Job? = null
    private var soon: Job? = null
    @Volatile private var hub: CacheClient? = null
    @Volatile private var halted = false

    /** The slot's store on the hub, or null (not paired, or not started). */
    fun client(): CacheClient? = hub

    /** Why [client] is null, in plain words: this profile refused by the server (removed there), or no pairing at all. */
    fun noLinkText(context: Context): String =
        if (client != null && SlotSpace.hubGone(context))
            "Le serveur ne garde plus ce profil (il y a été détruit) : il reste sur ce téléphone seulement, sans synchro ni PC."
        else "Ce téléphone n'est pas relié au serveur (Réglages → Synchronisation)."

    /** The last pass's problem in plain words, or null (shown in the slot's settings, « Synchronisation de ce profil »). */
    @Volatile var lastError: String? = null
        private set

    /** The slot's sync as its settings and the bar's line show it: last success (in this process), error, offline. */
    data class State(
        val lastSuccessAt: Long? = null, val error: String? = null, val offline: Boolean = false, val running: Boolean = false,
        /** The delete brake stopped the last pass: this many deletions wait for « C'était voulu » (0 = none). */
        val brakeDeletes: Int = 0,
    )

    /** « C'était voulu : envoyer ces suppressions »: the next pass sends the deletions the brake stopped (once). */
    @Volatile private var allowDeletes = false

    /** « C'était voulu : envoyer ces suppressions » in the profile's sync block (see [State.brakeDeletes]): the next
     *  pass sends them, once, as in normal mode. */
    fun sendDeletesAnyway(context: Context) {
        allowDeletes = true
        requestSoon(context)
    }

    private val _state = MutableStateFlow(State())
    val state: StateFlow<State> = _state

    /** The label this phone writes in the slot's store (its device name there): how its notices name it. */
    fun ownLabel(): String = "Téléphone ${Build.MODEL}"

    /** The slot's store link with this phone's pairing, even when its store is gone (« Détruire »); null when not paired. */
    @Volatile var client: CacheClient? = null
        private set

    /** The store was removed from the hub while open here (another device's « Détruire »): the app restarts on the slot,
     *  whose entry then drops this copy (SlotSpace.checkStore). */
    private val _storeGone = MutableStateFlow(false)
    val storeGone: StateFlow<Boolean> = _storeGone

    /** Starts the loop (once). Without a pairing the slot's hub-only files are simply unavailable. */
    @Synchronized
    fun start(context: Context) {
        val app = context.applicationContext
        val k = ProfileSlot.key() ?: return
        if (loop != null) return
        val c = pairedClient(app, k)
        client = c
        // A store removed from the hub never opens again for these keys: nothing is sent any more.
        val active = if (c != null && !SlotSpace.hubGone(app)) c else null
        hub = active
        SlotObjects.configure(app, active)
        if (active == null) return
        SlotObjects.pendingAdded = { requestSoon(app) }
        loop = scope.launch {
            while (true) {
                runOnce(app)
                delay(INTERVAL_MS)
            }
        }
    }

    /** The slot's store with this phone's pairing (prefs "sync"), or null when not paired. */
    fun pairedClient(context: Context, k: ProfileSlotKey): CacheClient? {
        val p = context.applicationContext.getSharedPreferences("sync", Context.MODE_PRIVATE)
        val url = p.getString("hubUrl", "").orEmpty()
        val token = p.getString("token", "").orEmpty()
        return if (url.isNotEmpty() && token.isNotEmpty()) CacheClient(url, token, k.cacheKeys, ownLabel()) else null
    }

    /** One pass a few seconds from now (repeated requests collapse). */
    @Synchronized
    fun requestSoon(context: Context) {
        val app = context.applicationContext
        soon?.cancel()
        soon = scope.launch { delay(3_000); runOnce(app) }
    }

    /** Stops every pass, waiting for the one running and for the filing after it (before « Détruire » deletes the
     *  slot's files: a result filed meanwhile would leave a copy behind). */
    suspend fun halt() {
        halted = true
        mutex.lock()
        after.lock()
        com.akashicrecords.ladder.LadderJobs.awaitIdle() // a pass the game screen started
    }

    /** True from [halt] (or the store found gone) on: nothing of the slot is filed any more. */
    val isHalted: Boolean get() = halted

    /** After [halt], when nothing was deleted after all (hub unreachable): passes go on. */
    fun resume() {
        if (!halted) return
        halted = false
        after.unlock()
        mutex.unlock()
    }

    suspend fun runOnce(context: Context) {
        val client = hub ?: return
        if (halted || mutex.isLocked) return
        var gone = false
        mutex.withLock {
            val app = context.applicationContext
            // « C'était voulu »: this pass sends the deletions the brake stopped, once.
            val deletesWanted = allowDeletes
            try {
                withContext(Dispatchers.Main) { com.akashicrecords.journaux.PendingEdits.flushAll() }
                val files = SlotObjects.runPass()
                files.error?.let { throw HubException(it, if (files.gone) 410 else null) }
                val db = AkashicDatabase.get(app).openHelper.writableDatabase
                val rows = SyncEngine(db, client, AkashicCatalog.tables).also { it.allowMassDelete = deletesWanted }.run()
                // Notices of the slot stay in the slot's own database and store (this phone is named by its label there).
                if (runCatching { com.akashicrecords.sync.SyncNotices.publish(db, ownLabel(), rows.revived) }.getOrDefault(0) > 0)
                    SyncEngine(db, client, AkashicCatalog.tables).also { it.allowMassDelete = deletesWanted }.run()
                if (rows.received > 0) {
                    SlotObjects.runPass() // files added elsewhere come before the rows that use them
                    SyncService.notifyDataChanged()
                }
                lastError = null
                if (deletesWanted) allowDeletes = false
                _state.value = State(System.currentTimeMillis())
            } catch (e: HubException) {
                lastError = e.message
                _state.value = _state.value.copy(error = e.message, offline = e.message == com.akashicrecords.sync.UNREACHABLE)
                gone = CacheClient.isGone(e)
            } catch (e: SyncSafetyException) {
                lastError = e.message
                allowDeletes = false
                _state.value = _state.value.copy(error = e.message, offline = false, brakeDeletes = e.brakeDeletes)
            } catch (e: Exception) {
                // Plain words on screen; the details go to logcat.
                android.util.Log.e("SlotSync", "slot pass failed", e)
                lastError = "la synchro de ce profil s'est arrêtée sur une erreur inattendue ; elle réessaiera au prochain passage."
                _state.value = _state.value.copy(error = lastError, offline = false)
            }
        }
        if (gone && !halted) {
            halted = true // once is enough: the restart follows
            _storeGone.value = true
            return
        }
        // One filing at a time (two passes close together would file the same result twice), and never during
        // « Détruire » ([halt] waits for it).
        if (halted || !after.tryLock()) return
        try {
            // Results the PC left in the box (AI edits, ×4): filed in the slot.
            if (!halted) SlotJobs.collect(context.applicationContext)
            // And what the PC made for the Ladder (its game screen sends the next pieces).
            if (!halted) com.akashicrecords.ladder.LadderJobs.pass(context.applicationContext, queue = false)
        } finally {
            after.unlock()
        }
    }
}
