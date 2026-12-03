package com.akashicrecords.sync

import android.content.Context
import android.os.Build
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.akashicrecords.data.AkashicDatabase
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID
import java.util.concurrent.TimeUnit

/**
 * The phone's link to the sync hub (MOBILITE-SYNC.md): holds the pairing, runs the engine in the background,
 * and tells the screens when rows arrived. Not paired = does nothing at all.
 *
 * When it runs: when the app comes to the front, a few seconds after leaving it (what was just written goes
 * out), every 15 minutes while the phone has a network, and on demand from the settings. Away from home the
 * hub is simply unreachable: the run fails fast and the next one tries again.
 */
object SyncService {

    // What is synchronised. A recipe's cover is a file of this phone: its path stays here.
    // What is synchronised: every table of the catalog. File paths travel as they are (same relative form on the
    // PC and the phone); the files themselves are another matter.
    private val TABLES = AkashicCatalog.tables + FileSync.indexTable

    data class State(val paired: Boolean, val hubUrl: String, val busy: Boolean, val text: String, val isError: Boolean)

    private val mutex = Mutex()
    private val _state = MutableStateFlow(State(false, "", false, "", false))
    private val _dataVersion = MutableStateFlow(0)
    private val _conflicts = MutableStateFlow<List<SyncConflict>>(emptyList())

    /** Versions set aside by field-level conflicts, for the settings block. */
    val conflicts: StateFlow<List<SyncConflict>> get() = _conflicts

    /** Reloads [conflicts] from the database. */
    suspend fun refreshConflicts(context: Context) {
        _conflicts.value = withContext(Dispatchers.IO) {
            runCatching { SyncConflicts.list(AkashicDatabase.get(context.applicationContext).openHelper.writableDatabase) }.getOrDefault(emptyList())
        }
    }

    /** The user has read a set-aside version: forget it. */
    suspend fun dismissConflict(context: Context, id: Long) {
        withContext(Dispatchers.IO) { SyncConflicts.dismiss(AkashicDatabase.get(context.applicationContext).openHelper.writableDatabase, id) }
        refreshConflicts(context)
    }

    /** For the settings block. */
    val state: StateFlow<State> get() = _state

    /** Bumped each time a sync wrote rows here: screens keyed on it reload from the database. */
    val dataVersion: StateFlow<Int> get() = _dataVersion

    /** Rows were written here by another sync (a profile slot's, slot.SlotSync): screens reload. */
    fun notifyDataChanged() { _dataVersion.value++ }

    private fun prefs(context: Context) = context.applicationContext.getSharedPreferences("sync", Context.MODE_PRIVATE)

    /** Hub address and this phone's token, or null when not paired. */
    fun credentials(context: Context): Pair<String, String>? {
        // A profile slot is not synchronised (nor seen by the hub): this process behaves as not paired.
        if (com.akashicrecords.slot.ProfileSlot.active) return null
        val p = prefs(context)
        val url = p.getString("hubUrl", "").orEmpty()
        val token = p.getString("token", "").orEmpty()
        return if (url.isEmpty() || token.isEmpty()) null else url to token
    }

    private var lastSuccess: String? = null
    private var lastWhat: String? = null
    private var lastError: String? = null
    private var lastFiles: FileSyncReport? = null

    /** Reads the saved pairing; called once at start so the settings show the right state. */
    fun init(context: Context) = publish(context, busy = false)

    private fun publish(context: Context, busy: Boolean) {
        val p = prefs(context)
        val url = p.getString("hubUrl", "").orEmpty()
        val paired = url.isNotEmpty() && !p.getString("token", "").isNullOrEmpty() && !com.akashicrecords.slot.ProfileSlot.active
        val text = when {
            !paired -> "Non relié : ce téléphone ne synchronise rien."
            busy -> "Synchronisation…"
            lastError != null -> "Relié avec $url. Dernier essai : $lastError"
            lastSuccess == null -> "Relié avec $url. Pas encore synchronisé."
            else -> "Relié avec $url. Dernière synchro à $lastSuccess : $lastWhat."
        }
        _state.value = State(paired, url, busy, text, paired && !busy && lastError != null)
    }

    /** One sync now. Returns null when not paired or when a run is already going. */
    suspend fun run(context: Context): SyncReport? {
        val app = context.applicationContext
        val p = prefs(app)
        val url = p.getString("hubUrl", "").orEmpty()
        val token = p.getString("token", "").orEmpty()
        if (url.isEmpty() || token.isEmpty() || com.akashicrecords.slot.ProfileSlot.active) return null
        // The plain store syncs the default database, captured once: get() would hand over the profile slot's if the
        // slot opened while this run is going, and its rows would go to the plain store.
        val database = AkashicDatabase.default(app)
        if (!mutex.tryLock()) {
            again = true // a run is going: one more right after it, for what this request wanted
            return null
        }
        var report: SyncReport? = null
        try {
            publish(app, busy = true)
            // What is typed on the open page and not saved yet goes to the database first.
            withContext(Dispatchers.Main) { com.akashicrecords.journaux.PendingEdits.flushAll() }
            // The rows only: a second or two. The files (pictures, music: possibly large, possibly over a slow
            // link) move afterwards on their own (syncFiles), so a change made here never waits behind them.
            report = withContext(Dispatchers.IO) {
                val db = database.openHelper.writableDatabase
                FileSync.ensureSchema(db)
                SyncEngine(db, HubClient(url, token), TABLES).also { it.isHeld = SyncHold::held }.run()
            }
            lastSuccess = SimpleDateFormat("HH:mm:ss", Locale.FRANCE).format(Date())
            lastWhat = (if (report.nothingToDo) "rien à échanger" else "${report.pushed} envoyé(s), ${report.received} reçu(s)") +
                (lastFiles?.takeIf { it.toSend + it.toFetch > 0 }?.let { " ; fichiers en cours : ${it.toSend} à envoyer, ${it.toFetch} à recevoir" } ?: "") +
                (lastFiles?.takeIf { it.uploaded + it.downloaded > 0 }?.let { " ; fichiers : ${it.uploaded} envoyé(s), ${it.downloaded} reçu(s)" } ?: "") +
                (lastFiles?.takeIf { it.failed > 0 }?.let { " ; ${it.failed} fichier(s) non écrit(s) ici, dont ${it.lastFailure}" } ?: "")
            lastError = null
        } catch (e: HubException) {
            lastError = if (e.message == UNREACHABLE && !com.akashicrecords.music.MusicLibrary.online(app)) OFFLINE else e.message
        } catch (e: SyncSafetyException) {
            lastError = e.message
        } catch (e: Exception) {
            // Never an exception's name or English text on screen: the details go to logcat.
            android.util.Log.e("Sync", "sync run failed", e)
            lastError = "La synchro s'est arrêtée sur une erreur inattendue ; elle réessaiera plus tard."
        } finally {
            mutex.unlock()
            publish(app, busy = false)
        }
        if (report != null && report.received > 0) {
            _dataVersion.value++
            runCatching { com.akashicrecords.widgets.Widgets.refreshTicket(app) } // a ticket may have come in
        }
        if (report != null && report.setAside > 0) refreshConflicts(app)
        // Download requests made while the hub could not be reached: it can now.
        if (report != null) runCatching { com.akashicrecords.music.HubDownloads.send(app, database) }
        // Once a day: the hub's nightly backup too old (disk unplugged…) -> a notification (BackupAlert).
        if (report != null) runCatching { withContext(Dispatchers.IO) { BackupAlert.checkDaily(app, url, token) } }
        // Asked for while this run was going: once more now (never in its place, never cancelling it).
        if (again) { again = false; requestSoon(app, 1) }
        // Rows left out because they were being edited: once more when their editor has been quiet long enough.
        else if (report != null && report.held > 0) requestSoon(app, SyncHold.QUIET_MS / 1000 + 2)
        // Then the files, apart (never holding up the next run of rows).
        if (report != null) scope.launch { syncFiles(app, url, token) }
        return report
    }

    private val fileMutex = Mutex()

    /**
     * The files the rows point at (see FileSync): this phone's new ones sent and listed, the listed ones it lacks
     * fetched. One transfer at a time, apart from the rows: a large track over a slow link no longer delays a
     * change. Files listed here are announced at once by a run of rows.
     */
    private suspend fun syncFiles(app: Context, url: String, token: String) {
        if (!fileMutex.tryLock()) return // a transfer is going: it picks up the rest itself
        val files = FileSyncReport()
        try {
            withContext(Dispatchers.IO) {
                // The default database, always (see run): the files of the plain store go with its rows.
                val db = AkashicDatabase.default(app).openHelper.writableDatabase
                val hub = HubClient(url, token)
                val music = MusicFiles(app, com.akashicrecords.data.ConfigStore(app).musicFolder())
                val fileSync = FileSync(db, app.filesDir, app.cacheDir, hub, AkashicCatalog.fileColumns, music)
                fileSync.publish(files)
                // Newly listed files go to the hub with the rows, without waiting for the fetch.
                if (files.uploaded > 0 || files.listed > 0) runCatching { if (mutex.tryLock()) try { SyncEngine(db, hub, TABLES).also { it.isHeld = SyncHold::held }.run() } finally { mutex.unlock() } }
                fileSync.fetch(files)
            }
        } catch (e: Exception) {
            files.lastFailure = e.message ?: e.javaClass.simpleName
        } finally {
            fileMutex.unlock()
        }
        lastFiles = files
        publish(app, busy = false)
        if (files.downloaded > 0) {
            _dataVersion.value++
            runCatching { com.akashicrecords.widgets.Widgets.refreshTicket(app) } // a ticket's file may have come in
        }
        // A kept track has arrived: the music library rescans. A transfer that stopped at its time budget after
        // moving something goes on right away, so a batch does not wait for the next period.
        if (files.downloadedMusic > 0) com.akashicrecords.music.Downloader.notifyLibraryChanged()
        if (files.uploaded + files.downloaded > 0 && files.toSend + files.toFetch > 0) scope.launch { kotlinx.coroutines.delay(1_000); syncFiles(app, url, token) }
    }

    /** Pairs this phone with a hub (one-time code shown on the hub), then syncs once.
     * Throws HubException with a message fit for the user when the hub or the code is wrong. */
    suspend fun pair(context: Context, hubUrl: String, code: String) {
        val app = context.applicationContext
        var url = hubUrl.trim().trimEnd('/')
        if (!url.startsWith("http://", true) && !url.startsWith("https://", true)) url = "http://$url"
        val p = prefs(app)
        val deviceId = p.getString("deviceId", null) ?: UUID.randomUUID().toString()
        val (id, token) = withContext(Dispatchers.IO) {
            val hub = HubClient(url)
            val head = hub.health().optLong("head_seq", -1) // and a clear "unreachable" before spending the code
            val paired = hub.pair(code, deviceId, "Téléphone ${Build.MODEL}")
            // A hub behind where this phone stopped reading is a new or reset one (or restored from an old backup).
            // Pairing with it is the user's choice: the exchange starts over and everything here is sent to it.
            // Left as it was, every run would refuse ("le serveur est en retard") and nothing would ever go up.
            if (head >= 0) mutex.withLock {
                val engine = SyncEngine(AkashicDatabase.default(app).openHelper.writableDatabase, hub, TABLES)
                if (head < engine.localCursor()) engine.resetForHub()
            }
            paired
        }
        p.edit().putString("hubUrl", url).putString("deviceId", id).putString("token", token).apply()
        lastError = null
        lastSuccess = null
        publish(app, busy = false)
        schedule(app)
        run(app)
    }

    /**
     * « Réinitialiser la synchro »: the way out when the hub is behind this phone (a new or reset hub, or one
     * restored from an old backup) and every run refuses. The hub's journal is read again from the start and every
     * row of this phone is sent again, merged with what the hub holds. Nothing is deleted. Then syncs once.
     */
    suspend fun resetSync(context: Context) {
        val app = context.applicationContext
        val (url, token) = credentials(app) ?: return
        withContext(Dispatchers.IO) {
            mutex.withLock { SyncEngine(AkashicDatabase.default(app).openHelper.writableDatabase, HubClient(url, token), TABLES).resetForHub() }
        }
        lastError = null
        publish(app, busy = false)
        run(app)
    }

    /** Forgets the hub on this phone. Nothing is deleted, here or on the hub; the device id is kept so that
     * pairing again resumes where it stopped. */
    fun unpair(context: Context) {
        prefs(context).edit().remove("hubUrl").remove("token").apply()
        lastError = null
        lastSuccess = null
        publish(context, busy = false)
    }

    private val online = Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build()

    /** The steady background pace (survives the app being closed and the phone restarting). */
    fun schedule(context: Context) {
        if (com.akashicrecords.slot.ProfileSlot.active) return
        WorkManager.getInstance(context).enqueueUniquePeriodicWork(
            "akashic-sync",
            ExistingPeriodicWorkPolicy.KEEP,
            PeriodicWorkRequestBuilder<SyncWorker>(15, TimeUnit.MINUTES).setConstraints(online).build(),
        )
    }

    @Volatile
    private var again = false
    private val scope = kotlinx.coroutines.CoroutineScope(kotlinx.coroutines.SupervisorJob() + Dispatchers.Default)

    /** A sync right now, in the app's own scope (not tied to a screen, so leaving the app does not cancel it). */
    fun runNow(context: Context) {
        if (!_state.value.paired) return
        val app = context.applicationContext
        scope.launch { run(app) }
    }

    private var foregroundLoop: kotlinx.coroutines.Job? = null

    /**
     * While the app is on screen: a light sync every [FOREGROUND_PERIOD_MS] (like the PC's 30 s timer), so what the
     * PC writes arrives without leaving and coming back. Only when paired, online and no run is going; nothing in a
     * profile slot. Stopped by [stopForegroundLoop] when the app leaves the screen (the background keeps WorkManager's
     * 15-minute pace), so it costs no battery once the app is closed.
     */
    fun startForegroundLoop(context: Context) {
        val app = context.applicationContext
        foregroundLoop?.cancel()
        foregroundLoop = scope.launch {
            while (true) {
                kotlinx.coroutines.delay(FOREGROUND_PERIOD_MS)
                if (!_state.value.paired || _state.value.busy || com.akashicrecords.slot.ProfileSlot.active) continue
                if (!com.akashicrecords.music.MusicLibrary.online(app)) continue
                run(app)
            }
        }
    }

    fun stopForegroundLoop() {
        foregroundLoop?.cancel()
        foregroundLoop = null
    }

    private const val FOREGROUND_PERIOD_MS = 30_000L

    /** A sync soon, outside the periodic pace: app brought to the front (no delay) or left (what was just
     * written, a few seconds later so the last auto-save has landed). Collapses repeated requests. */
    fun requestSoon(context: Context, delaySeconds: Long = 0) {
        if (!_state.value.paired) return
        // A run is going: it is never replaced (that cancelled it half-way: rows in, screens never told) nor
        // queued behind (a queue that could stay stuck): it runs once more by itself when it ends.
        if (_state.value.busy) { again = true; return }
        WorkManager.getInstance(context).enqueueUniqueWork(
            "akashic-sync-now",
            ExistingWorkPolicy.REPLACE,
            OneTimeWorkRequestBuilder<SyncWorker>().setConstraints(online).setInitialDelay(delaySeconds, TimeUnit.SECONDS).build(),
        )
    }
}

class SyncWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result {
        SyncService.run(applicationContext)
        return Result.success() // an unreachable hub is not a failure to retry hard: the next period tries again
    }
}
