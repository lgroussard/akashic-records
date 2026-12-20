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
import kotlinx.coroutines.async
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

    /** [line]: the small sync line of the bar (null = hidden: not paired); [lineAttention]: something waits for the user. */
    data class State(
        val paired: Boolean, val hubUrl: String, val busy: Boolean, val text: String, val isError: Boolean,
        val line: String? = null, val lineAttention: Boolean = false,
        /** Sending waits for « Envoyer quand même »: days away, changes that met changes made elsewhere. */
        val pushHold: Pair<Int, Int>? = null,
        /** The delete brake stopped the last run: this many deletions wait for « C'était voulu » (0 = none). */
        val brakeDeletes: Int = 0,
    )

    private val mutex = Mutex()
    private val _state = MutableStateFlow(State(false, "", false, "", false))
    private val _dataVersion = MutableStateFlow(0)
    private val _conflicts = MutableStateFlow<List<SyncConflict>>(emptyList())
    private val _notices = MutableStateFlow<List<SyncNotice>>(emptyList())
    private val _failures = MutableStateFlow<List<Pair<SyncFailure, String>>>(emptyList())

    /** Versions set aside by field-level conflicts and not moved to the notices yet (an older run), for the settings block. */
    val conflicts: StateFlow<List<SyncConflict>> get() = _conflicts

    /** What the sync did that the user should know (conflicts side by side, items kept), newest first. */
    val notices: StateFlow<List<SyncNotice>> get() = _notices

    /** Rows received that this phone refused, with their plain-words description. */
    val failures: StateFlow<List<Pair<SyncFailure, String>>> get() = _failures

    private fun plainDb(context: Context) = AkashicDatabase.default(context.applicationContext).openHelper.writableDatabase

    /** Reloads [conflicts], [notices] and [failures] from the database. */
    suspend fun refreshConflicts(context: Context) {
        val app = context.applicationContext
        withContext(Dispatchers.IO) {
            val db = plainDb(app)
            _conflicts.value = runCatching { SyncConflicts.list(db) }.getOrDefault(emptyList())
            _notices.value = runCatching { SyncNotices.list(db) }.getOrDefault(emptyList())
            _failures.value = runCatching { SyncNotices.failures(db).map { it to SyncNotices.describe(db, it) } }.getOrDefault(emptyList())
        }
        toRead = _notices.value.size + _failures.value.size + _conflicts.value.size
        publish(app, busy = _state.value.busy)
    }

    /** The user has read a set-aside version: forget it. */
    suspend fun dismissConflict(context: Context, id: Long) {
        withContext(Dispatchers.IO) { SyncConflicts.dismiss(plainDb(context), id) }
        refreshConflicts(context)
    }

    /** « Lu, effacer »: gone here, and on the other devices with the next run. */
    suspend fun dismissNotice(context: Context, id: Long) {
        withContext(Dispatchers.IO) { SyncNotices.dismiss(plainDb(context), id) }
        refreshConflicts(context)
        requestSoon(context, 2)
    }

    /** « Utiliser celle-ci »: the version set aside goes into the item as an edit made here, sent at the next run. */
    suspend fun useNotice(context: Context, notice: SyncNotice): Boolean {
        val own = prefs(context).getString("deviceId", "").orEmpty()
        val done = withContext(Dispatchers.IO) { runCatching { SyncNotices.use(plainDb(context), notice, own) }.getOrDefault(false) }
        if (done) { _dataVersion.value++; requestSoon(context, 1) }
        refreshConflicts(context)
        return done
    }

    /** « Ne pas appliquer »: a refused change is given up on this phone. */
    suspend fun dropFailure(context: Context, id: Long) {
        withContext(Dispatchers.IO) { SyncNotices.dropFailure(plainDb(context), id) }
        refreshConflicts(context)
    }

    /** « Envoyer quand même » (see [State.pushHold]): the next run sends what waited. */
    fun sendAnyway(context: Context) {
        sendAnyway = true
        runNow(context)
    }

    /** « C'était voulu : envoyer ces suppressions » (see [State.brakeDeletes]): the next run sends them, once. */
    fun sendDeletesAnyway(context: Context) {
        allowDeletes = true
        runNow(context)
    }

    /** A device id as a name for the reader (« ce téléphone », the hub's name of the PC, « un autre appareil »). */
    fun nameOf(context: Context, device: String): String {
        val p = prefs(context)
        return SyncNotices.deviceName(device, p.getString("deviceId", "").orEmpty(), "ce téléphone", knownDevices(context))
    }

    private fun knownDevices(context: Context): Map<String, String> {
        val json = prefs(context).getString("deviceNames", null) ?: return emptyMap()
        return runCatching { org.json.JSONObject(json).let { o -> o.keys().asSequence().associateWith { o.getString(it) } } }.getOrDefault(emptyMap())
    }

    /** This phone's name for the other devices (the one given at pairing until renamed). */
    fun deviceName(context: Context): String = prefs(context).getString("deviceName", null) ?: "Téléphone ${Build.MODEL}"

    /** This phone's id on the hub ("" before the first pairing): the server screen never offers to remove it. */
    fun ownDeviceId(context: Context): String = prefs(context).getString("deviceId", "").orEmpty()

    /** « Nom de cet appareil »: kept here and given to the hub. Returns a message when the hub could not be told. */
    suspend fun rename(context: Context, name: String): String? {
        val clean = name.trim()
        if (clean.isEmpty()) return null
        val app = context.applicationContext
        prefs(app).edit().putString("deviceName", clean).apply()
        val (url, token) = credentials(app) ?: return null
        return try {
            val told = withContext(Dispatchers.IO) { HubClient(url, token).renameDevice(clean) }
            val own = prefs(app).getString("deviceId", "").orEmpty()
            saveKnownDevices(app, knownDevices(app) + (own to clean))
            if (told) null else "Nom gardé ici ; ce serveur est trop ancien pour le connaître."
        } catch (e: HubException) {
            "Nom gardé ici ; le serveur n'a pas pu être prévenu : ${e.message}"
        }
    }

    // ---- This phone's settings on the hub (SettingsBackup; GUIDE-REPRISE risk 10). Never in a profile slot.

    private fun sendSettings(app: Context, hub: HubClient) {
        if (com.akashicrecords.slot.ProfileSlot.active) return
        val mine = SettingsBackup.collect(app)
        val print = SettingsBackup.fingerprint(mine)
        if (prefs(app).getString("settingsSent", null) == print) return
        if (hub.saveSettings(SettingsBackup.KIND, mine)) prefs(app).edit().putString("settingsSent", print).apply()
    }

    /** « Reprendre les réglages de… »: the other phones whose settings the hub keeps, newest first. Empty when not
     *  paired, in a slot, or when the hub cannot say. */
    suspend fun otherSettings(context: Context): List<SavedSettings> {
        val (url, token) = credentials(context) ?: return emptyList()
        val own = prefs(context).getString("deviceId", "").orEmpty()
        return withContext(Dispatchers.IO) {
            runCatching { HubClient(url, token).savedSettings(SettingsBackup.KIND).filter { it.deviceId != own } }.getOrDefault(emptyList())
        }
    }

    /** Puts another phone's saved settings over this one's. Returns a message when it could not; otherwise the caller
     *  restarts the app (most settings are read at start). */
    suspend fun takeSettings(context: Context, deviceId: String): String? {
        val (url, token) = credentials(context) ?: return "Indisponible ici."
        return try {
            val saved = withContext(Dispatchers.IO) { HubClient(url, token).settingsOf(deviceId) } ?: return "Le serveur ne garde plus ces réglages."
            SettingsBackup.apply(context, saved)
            prefs(context).edit().remove("settingsSent").commit() // they are this phone's now: sent at the next pass
            null
        } catch (e: HubException) {
            "Réglages pas repris : " + e.message
        }
    }

    private fun saveKnownDevices(context: Context, names: Map<String, String>) =
        prefs(context).edit().putString("deviceNames", org.json.JSONObject(names).toString()).apply()

    @Volatile private var sendAnyway = false
    @Volatile private var allowDeletes = false
    @Volatile private var brakeDeletes = 0
    @Volatile private var namesFetched = false
    @Volatile private var offline = false
    @Volatile private var pendingChanges = 0
    @Volatile private var toRead = 0
    @Volatile private var filesMoving = false

    /** A phone back after this long asks before sending changes that meet changes made elsewhere. */
    private const val LONG_AWAY_MS = 7 * 86_400_000L

    /** When the last sync without an error ended (ms), null if never: the bin purge waits for one (MainActivity). */
    fun lastSuccessAt(context: Context): Long? = prefs(context).getLong("lastSuccessAt", 0L).takeIf { it > 0 }

    private fun pushHold(context: Context): Pair<Int, Int>? {
        val p = prefs(context)
        val days = p.getInt("pushHoldDays", -1)
        return if (days < 0) null else days to p.getInt("pushHoldChanges", 0)
    }

    private fun setPushHold(context: Context, hold: Pair<Int, Int>?) {
        val e = prefs(context).edit()
        if (hold == null) e.remove("pushHoldDays").remove("pushHoldChanges") else e.putInt("pushHoldDays", hold.first).putInt("pushHoldChanges", hold.second)
        e.apply()
    }

    private fun changes(n: Int) = if (n == 1) "1 changement" else "$n changements"

    /** « Musique : 12 fichiers à envoyer » while a batch of files is moving (it goes on transfer after transfer). */
    fun filesLine(f: FileSyncReport): String? {
        fun files(n: Int) = if (n == 1) "1 fichier" else "$n fichiers"
        return when {
            f.toSend > 0 -> if (f.toSendMusic == f.toSend) "Musique : ${files(f.toSend)} à envoyer" else "Fichiers : ${f.toSend} à envoyer"
            f.toFetch > 0 -> if (f.toFetchMusic == f.toFetch) "Musique : ${files(f.toFetch)} à recevoir" else "Fichiers : ${f.toFetch} à recevoir"
            else -> null
        }
    }

    /** A line with the notices still to read added (« … · 2 à relire »), which then asks for attention. */
    private fun reading(text: String): Pair<String, Boolean> = if (toRead > 0) "$text · $toRead à relire" to true else text to false

    /** The bar's line and whether it asks for attention; null when not paired. */
    private fun line(context: Context, paired: Boolean): Pair<String, Boolean>? {
        if (!paired) return null
        val last = lastSuccessAt(context)
        return when {
            lastError != null && offline -> ("Hors ligne" + if (pendingChanges > 0) " · ${changes(pendingChanges)} à envoyer" else "") to false
            lastError != null -> "Synchro arrêtée — voir" to true
            pushHold(context) != null -> "Envoi en attente — voir" to true
            lastFiles?.let(::filesLine) != null -> reading(lastFiles!!.let(::filesLine)!!)
            pendingChanges > 0 -> reading("${changes(pendingChanges)} à envoyer")
            last == null -> "Pas encore synchronisé" to false
            toRead > 0 -> "Synchro ${SyncNotices.relative(last)} · $toRead à relire" to true
            else -> "Synchro ${SyncNotices.relative(last)}" to false
        }
    }

    /** The line again (its relative time moves on): called by the bar every minute. */
    fun refreshLine(context: Context) = publish(context.applicationContext, busy = _state.value.busy)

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

    private var lastWhat: String? = null
    private var lastError: String? = null
    private var lastFiles: FileSyncReport? = null

    /** Reads the saved pairing; called once at start so the settings show the right state. */
    fun init(context: Context) {
        // This app's build, as the hub keeps it per device (the time the APK was installed: built and installed together).
        if (appBuild == null) appBuild = runCatching {
            val at = context.packageManager.getPackageInfo(context.packageName, 0).lastUpdateTime
            java.text.SimpleDateFormat("yyyy-MM-dd'T'HH:mm'Z'", java.util.Locale.ROOT).apply { timeZone = java.util.TimeZone.getTimeZone("UTC") }.format(java.util.Date(at))
        }.getOrNull()
        publish(context, busy = false)
    }

    private fun publish(context: Context, busy: Boolean) {
        val p = prefs(context)
        val url = p.getString("hubUrl", "").orEmpty()
        val paired = url.isNotEmpty() && !p.getString("token", "").isNullOrEmpty() && !com.akashicrecords.slot.ProfileSlot.active
        val last = lastSuccessAt(context)
        val since = last?.let { " Dernière synchro réussie : ${SyncNotices.relative(it)}." }.orEmpty()
        val hold = pushHold(context)
        val text = when {
            !paired -> "Non relié : ce téléphone ne synchronise rien."
            busy -> "Synchronisation…"
            lastError != null && offline -> "Relié avec $url. Hors ligne : la synchro reprendra seule.$since" +
                (if (pendingChanges > 0) " ${changes(pendingChanges)} attend(ent) d'être envoyé(s)." else "")
            lastError != null -> "Relié avec $url. Dernier essai : $lastError$since"
            // The card below says why and offers « Envoyer quand même ».
            hold != null -> "Relié avec $url. Envoi en attente : rien n'est parti, voir ci-dessous."
            last == null -> "Relié avec $url. Pas encore synchronisé."
            else -> "Relié avec $url. Dernière synchro ${SyncNotices.relative(last)} : ${lastWhat ?: "rien à échanger"}." +
                (if (toRead > 0) " $toRead point(s) à relire ci-dessous." else "") +
                // Files listed but missing on the hub: said plainly, never as a count « à recevoir » that cannot move.
                (lastFiles?.missingLine?.let { " $it" } ?: "")
        }
        val line = if (busy && paired && _state.value.line != null) _state.value.line?.let { it to _state.value.lineAttention } else line(context, paired)
        _state.value = State(paired, url, busy, text, paired && !busy && lastError != null && !offline, line?.first, line?.second ?: false, if (paired) hold else null, if (paired) brakeDeletes else 0)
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
        var deletesWanted = false // « C'était voulu » as this run took it (see the catch of SyncSafetyException)
        var cancelled = false
        // Before anything is read: what is written during the run marks the next one as needed.
        lastRunAt = System.currentTimeMillis()
        LocalChanges.dirty = false
        try {
            publish(app, busy = true)
            // What is typed on the open page and not saved yet goes to the database first.
            withContext(Dispatchers.Main) { com.akashicrecords.journaux.PendingEdits.flushAll() }
            // The rows only: a second or two. The files (pictures, music: possibly large, possibly over a slow
            // link) move afterwards on their own (syncFiles), so a change made here never waits behind them.
            val since = lastSuccessAt(app)
            val held = pushHold(app)
            val anyway = sendAnyway
            deletesWanted = allowDeletes
            var newHold: Pair<Int, Int>? = null
            val own = p.getString("deviceId", "").orEmpty()
            report = withContext(Dispatchers.IO) {
                val db = database.openHelper.writableDatabase
                FileSync.ensureSchema(db)
                val hub = HubClient(url, token)
                // Sending waits while the user has not answered « Envoyer quand même » (pushHold): rows still arrive.
                val engine = SyncEngine(db, hub, TABLES).also { it.isHeld = SyncHold::held; it.pullOnly = held != null && !anyway; it.allowMassDelete = deletesWanted }
                // Back after a long time: changes of this phone that met changes made elsewhere are not sent before the
                // user has looked (the merge is done here; only the sending waits).
                if (!anyway && since != null && System.currentTimeMillis() - since > LONG_AWAY_MS) {
                    engine.confirmPush = { r ->
                        if (r.conflicts == 0) true
                        else { newHold = ((System.currentTimeMillis() - since) / 86_400_000L).toInt() to r.conflicts; false }
                    }
                }
                val rows = engine.run()
                // Tracks deleted everywhere from another device: this phone's copy goes too.
                if (rows.removedMusic.isNotEmpty()) runCatching { com.akashicrecords.music.MusicRemoval.removeFiles(app, rows.removedMusic) }
                // What the engine set aside or kept becomes a notice every device lists; sent at once (not while held).
                val added = runCatching { SyncNotices.publish(db, own, rows.revived) }.getOrDefault(0)
                if (added > 0 && !rows.pushHeld && !engine.pullOnly) SyncEngine(db, hub, TABLES).also { it.isHeld = SyncHold::held }.run()
                if (!namesFetched) runCatching { saveKnownDevices(app, hub.deviceNames()); namesFetched = true }
                // This phone's own settings, kept by the hub for a reinstall (SettingsBackup): sent when they changed.
                runCatching { sendSettings(app, hub) }
                rows.also { if (it.pushHeld || engine.pullOnly) pendingChanges = runCatching { engine.pendingCount() }.getOrDefault(0) else pendingChanges = 0 }
            }
            when {
                newHold != null -> setPushHold(app, newHold)
                !report.pushHeld && (held == null || anyway) -> {
                    setPushHold(app, null)
                    sendAnyway = false
                    p.edit().putLong("lastSuccessAt", System.currentTimeMillis()).apply()
                }
            }
            lastWhat = (if (report.nothingToDo) "rien à échanger" else "${report.pushed} envoyé(s), ${report.received} reçu(s)") +
                (lastFiles?.takeIf { it.toSend + it.toFetch > 0 }?.let { " ; fichiers en cours : ${it.toSend} à envoyer, ${it.toFetch} à recevoir" } ?: "") +
                (lastFiles?.takeIf { it.uploaded + it.downloaded > 0 }?.let { " ; fichiers : ${it.uploaded} envoyé(s), ${it.downloaded} reçu(s)" } ?: "") +
                (lastFiles?.takeIf { it.failed > 0 }?.let { " ; ${it.failed} fichier(s) non écrit(s) ici, dont ${it.lastFailure}" } ?: "") +
                // Rows that point at an item not here yet (sync_deferred): applied as soon as it arrives.
                (report.waiting.takeIf { it > 0 }?.let { if (it == 1) " ; 1 élément attend un autre élément (il suivra avec lui)" else " ; $it éléments attendent un autre élément (ils suivront avec lui)" } ?: "")
            lastError = null
            offline = false
            brakeDeletes = 0
            if (deletesWanted) allowDeletes = false
        } catch (e: kotlinx.coroutines.CancellationException) {
            // The caller went away (the worker stopped, the app left): not an error. The finally below still tidies up
            // and asks for another run soon, so the last edits do not wait for the next 15-minute period.
            cancelled = true
            throw e
        } catch (e: HubException) {
            offline = e.offline
            lastError = if (e.offline && !com.akashicrecords.music.MusicLibrary.online(app)) OFFLINE else e.message
        } catch (e: SyncSafetyException) {
            lastError = e.message
            brakeDeletes = e.brakeDeletes
            // Only the permission this run used: « C'était voulu » pressed while it was going holds for the next one.
            if (deletesWanted) allowDeletes = false
            offline = false
        } catch (e: Exception) {
            // Never an exception's name or English text on screen: the details go to logcat.
            android.util.Log.e("Sync", "sync run failed", e)
            lastError = "La synchro s'est arrêtée sur une erreur inattendue ; elle réessaiera plus tard."
            offline = false
        } finally {
            mutex.unlock()
            // Not cancellable: a cancelled run must still say it is no longer busy (otherwise every request after it
            // only set « again » and nothing ran until the next period).
            withContext(kotlinx.coroutines.NonCancellable) {
                if (lastError != null) pendingChanges = withContext(Dispatchers.IO) {
                    runCatching { SyncEngine(database.openHelper.writableDatabase, HubClient(url, token), TABLES).pendingCount() }.getOrDefault(0)
                }
                publish(app, busy = false)
                if (cancelled) { again = false; requestSoon(app, 1) }
            }
        }
        if (report != null && report.received > 0) {
            _dataVersion.value++
            runCatching { com.akashicrecords.widgets.Widgets.refreshTicket(app) } // a ticket may have come in
            runCatching { com.akashicrecords.widgets.Widgets.refreshWatchlist(app) } // « À voir » may have changed elsewhere
        }
        refreshConflicts(app)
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
                // Newly listed files go to the hub with the rows, without waiting for the fetch. Not while sending waits
                // for « Envoyer quand même »: the listings leave with the rest once the user answers.
                if ((files.uploaded > 0 || files.listed > 0) && pushHold(app) == null) runCatching { if (mutex.tryLock()) try { SyncEngine(db, hub, TABLES).also { it.isHeld = SyncHold::held }.run() } finally { mutex.unlock() } }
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
            runCatching { com.akashicrecords.widgets.Widgets.refreshWatchlist(app) } // or a poster of « À voir »
        }
        // A kept track has arrived: the music library rescans. A transfer that stopped at its time budget after
        // moving something goes on right away, so a batch does not wait for the next period.
        if (files.downloadedMusic > 0) com.akashicrecords.music.Downloader.notifyLibraryChanged()
        if (files.uploaded + files.downloaded > 0 && files.toSend + files.toFetch > 0) scope.launch { kotlinx.coroutines.delay(1_000); syncFiles(app, url, token) }
    }

    /** Pairs this phone with a hub (one-time code shown on the hub), then syncs once.
     * Throws HubException with a message fit for the user when the hub or the code is wrong. Runs in this service's
     * own scope: leaving the settings screen mid-way does not cancel it (the code would be spent for nothing). */
    suspend fun pair(context: Context, hubUrl: String, code: String) = scope.async { pairHere(context.applicationContext, hubUrl, code) }.await()

    private suspend fun pairHere(app: Context, hubUrl: String, code: String) {
        var url = hubUrl.trim().trimEnd('/')
        if (!url.startsWith("http://", true) && !url.startsWith("https://", true)) url = "http://$url"
        val p = prefs(app)
        val deviceId = p.getString("deviceId", null) ?: UUID.randomUUID().toString()
        withContext(Dispatchers.IO) {
            val hub = HubClient(url)
            val head = hub.health().optLong("head_seq", -1) // and a clear "unreachable" before spending the code
            val (id, token) = hub.pair(code, deviceId, deviceName(app))
            // The code is spent: the token is kept at once, whatever happens next.
            p.edit().putString("hubUrl", url).putString("deviceId", id).putString("token", token).apply()
            // A hub behind where this phone stopped reading is a new or reset one (or restored from an old backup).
            // Pairing with it is the user's choice: the exchange starts over and everything here is sent to it.
            // Left as it was, every run would refuse ("le serveur est en retard") and nothing would ever go up.
            if (head >= 0) mutex.withLock {
                val engine = SyncEngine(AkashicDatabase.default(app).openHelper.writableDatabase, hub, TABLES)
                if (head < engine.localCursor()) engine.resetForHub()
            }
        }
        lastError = null
        p.edit().remove("lastSuccessAt").remove("pushHoldDays").remove("pushHoldChanges").apply()
        namesFetched = false
        publish(app, busy = false)
        schedule(app)
        run(app)
    }

    /** The address as stored: « 192.168.1.200:5199 » → « http://192.168.1.200:5199 », no trailing slash. */
    fun normalizeUrl(hubUrl: String): String {
        val url = hubUrl.trim().trimEnd('/')
        return if (url.startsWith("http://", true) || url.startsWith("https://", true)) url else "http://$url"
    }

    /**
     * « Changer d'adresse »: the same hub reached another way (home Wi-Fi ↔ Tailscale), no new code. The token is
     * kept and checked there; a hub that does not know it, or is behind this phone, is another server and is refused
     * (pairing again with a code is the way then). Nothing changes if it refuses. Then syncs once. Same as the PC.
     */
    suspend fun changeAddress(context: Context, hubUrl: String) = scope.async { changeAddressHere(context.applicationContext, hubUrl) }.await()

    private suspend fun changeAddressHere(context: Context, hubUrl: String) {
        val app = context.applicationContext
        val (_, token) = credentials(app) ?: throw HubException("Ce téléphone n'est relié à aucun serveur.")
        val url = normalizeUrl(hubUrl)
        withContext(Dispatchers.IO) {
            val hub = HubClient(url, token)
            val head = hub.health().optLong("head_seq", -1) // unreachable → a clear error
            try { hub.deviceNames() } catch (e: HubException) {
                if (e.status == 401) throw HubException("ce serveur ne reconnaît pas ce téléphone. Si c'est un autre serveur, relie-toi avec un code.", 401)
                throw e
            }
            val cursor = mutex.withLock { SyncEngine(AkashicDatabase.default(app).openHelper.writableDatabase, hub, TABLES).localCursor() }
            if (head in 0 until cursor)
                throw HubException("ce serveur est en retard sur ce téléphone : ce n'est sans doute pas le même. Relie-toi avec un code.")
        }
        prefs(app).edit().putString("hubUrl", url).apply()
        lastError = null
        publish(app, busy = false)
        run(app)
    }

    /**
     * « Réinitialiser la synchro »: the way out when the hub is behind this phone (a new or reset hub, or one
     * restored from an old backup) and every run refuses. The hub's journal is read again from the start and every
     * row of this phone is sent again, merged with what the hub holds. Nothing is deleted. Then syncs once.
     */
    suspend fun resetSync(context: Context) = scope.async { resetSyncHere(context.applicationContext) }.await()

    private suspend fun resetSyncHere(context: Context) {
        val app = context.applicationContext
        val (url, token) = credentials(app) ?: return
        withContext(Dispatchers.IO) {
            mutex.withLock { SyncEngine(AkashicDatabase.default(app).openHelper.writableDatabase, HubClient(url, token), TABLES).resetForHub(forgetDeletes = true) }
        }
        brakeDeletes = 0
        lastError = null
        publish(app, busy = false)
        run(app)
    }

    /** Forgets the hub on this phone. Nothing is deleted, here or on the hub; the device id is kept so that
     * pairing again resumes where it stopped. */
    fun unpair(context: Context) {
        prefs(context).edit().remove("hubUrl").remove("token").apply()
        lastError = null
        prefs(context).edit().remove("lastSuccessAt").remove("pushHoldDays").remove("pushHoldChanges").apply()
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
            withContext(Dispatchers.IO) { LocalChanges.watch(app) }
            while (true) {
                kotlinx.coroutines.delay(FOREGROUND_PERIOD_MS)
                if (!_state.value.paired || _state.value.busy || com.akashicrecords.slot.ProfileSlot.active) continue
                if (!com.akashicrecords.music.MusicLibrary.online(app)) continue
                if (!worthRunning(app)) continue
                run(app)
            }
        }
    }

    fun stopForegroundLoop() {
        foregroundLoop?.cancel()
        foregroundLoop = null
    }

    private const val FOREGROUND_PERIOD_MS = 30_000L

    /** However quiet things look, a whole run at least this often while the app is on screen (a change Room's
     * tracker cannot see, a table it does not know). */
    private const val FOREGROUND_FULL_EVERY_MS = 5 * 60_000L

    /** When the last run started (any caller): the foreground loop's safety net counts from it. */
    @Volatile
    private var lastRunAt = 0L

    /**
     * Battery: a whole run reads and hashes every row of every synced table (twice), so the 30 s loop first asks
     * whether there is anything to do. Something changed here (Room's tracker), the hub's journal has moved past this
     * phone, files are still waiting, the last run failed, or 5 minutes have gone by: a run. Otherwise one small
     * request (the hub's next row, if any) and nothing else.
     */
    private suspend fun worthRunning(app: Context): Boolean {
        val (url, token) = credentials(app) ?: return false
        // Hub out of reach (away from home with the VPN up): only the small request until it answers again; a
        // whole run would hash everything just to fail at the network.
        if (offline) return runCatching { withContext(Dispatchers.IO) { HubClient(url, token).health() } }.isSuccess
        if (LocalChanges.dirty) return true
        if (System.currentTimeMillis() - lastRunAt >= FOREGROUND_FULL_EVERY_MS) return true
        lastFiles?.let { if (it.toSend + it.toFetch > 0) return true }
        val hubAhead = try {
            withContext(Dispatchers.IO) {
                val cursor = SyncEngine(AkashicDatabase.default(app).openHelper.writableDatabase, HubClient(url, token), TABLES).localCursor()
                val page = HubClient(url, token).pull(cursor, 1)
                page.getJSONArray("rows").length() > 0 || page.optBoolean("has_more") || page.getLong("head_seq") < cursor
            }
        } catch (e: HubException) {
            return lastError == null // newly unreachable: one run records it (« Hors ligne »); already said: nothing more
        } catch (e: Exception) {
            return true // anything unexpected: the run itself sorts it out (and says so)
        }
        return hubAhead || lastError != null // reachable again after an error: a run clears it
    }

    /** Rows of the synced tables written on this phone since the last run began (Room's invalidation tracker; the
     * writes of the run itself count too, which costs one extra run after something was received). */
    private object LocalChanges {
        @Volatile
        var dirty = true

        @Volatile
        private var watching = false

        fun watch(app: Context) {
            if (watching) return
            watching = true
            val tracker = AkashicDatabase.default(app).invalidationTracker
            // One observer per table: a table Room does not know (one the sync creates itself) is skipped and left to
            // the 5-minute run.
            for (name in TABLES.map { it.table }.distinct()) {
                runCatching {
                    tracker.addObserver(object : androidx.room.InvalidationTracker.Observer(arrayOf(name)) {
                        override fun onInvalidated(tables: Set<String>) { dirty = true }
                    })
                }
            }
        }
    }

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
