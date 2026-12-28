package com.akashicrecords

import com.akashicrecords.style.chipRowScroll
import com.akashicrecords.style.keepInView
import com.akashicrecords.style.rememberChipRowState
import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Create
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Favorite
import androidx.compose.material.icons.filled.AccountBox
import androidx.compose.material.icons.filled.Face
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.filled.DateRange
import androidx.compose.material.icons.filled.Menu
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.core.content.ContextCompat
import com.akashicrecords.calendar.CalendarSection
import com.akashicrecords.calendar.Reminders
import com.akashicrecords.widgets.Widgets
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.flow.first
import java.time.LocalDate
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.akashicrecords.data.AkashicDatabase
import com.akashicrecords.data.CalendarEventLink
import com.akashicrecords.data.ConfigStore
import com.akashicrecords.data.Modules
import com.akashicrecords.references.SharedRef
import com.akashicrecords.references.ShareToReferencesSheet
import com.akashicrecords.journaux.JournauxSection
import com.akashicrecords.music.MiniPlayer
import com.akashicrecords.music.MusicSection
import com.akashicrecords.music.rememberPlayerConnection
import com.akashicrecords.slot.ProfileSlot
import com.akashicrecords.slot.ProfileSlotSession
import android.view.WindowManager
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// Mobile entry point, rendered over the same Room database as the desktop schema (100% local
// until the hub exists). The desktop header + section switcher becomes a bottom navigation bar:
// the four everyday sections, plus "Plus" for Organisation, Archives and the settings.
class MainActivity : ComponentActivity() {
    // Latest launch request (notification tap, launcher shortcut): section + optional extras.
    private var launch by mutableStateOf<Launch?>(null)
    // An image or link shared from another app (Share → Akashic), shown in a sheet over the app.
    private var share by mutableStateOf<SharedRef?>(null)
    // Tickets shared to « Billet Akashic », shown in the attach sheet.
    private var ticketShare by mutableStateOf<List<com.akashicrecords.tickets.TicketStore.Incoming>?>(null)
    // Opened just for a share: close afterwards, back to the app that shared.
    private var openedForShare = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // An error that closes the app is kept and shown at the next opening (no cable needed to read it).
        CrashReport.install(applicationContext)
        if (savedInstanceState == null) window.decorView.post { CrashReport.showIfAny(this) }
        // Started again by a switch of data root (slot.ProfileSlotSession): the key, if any, is fetched before any
        // data is touched; nothing is shown meanwhile.
        if (!ProfileSlot.active && savedInstanceState == null && intent.getBooleanExtra(ProfileSlotSession.EXTRA_RESTART, false)) {
            intent.removeExtra(ProfileSlotSession.EXTRA_RESTART)
            lifecycleScope.launch {
                ProfileSlotSession.receive(applicationContext)?.let { ProfileSlot.enter(applicationContext, it) }
                // Before the slot's data is open: a store removed from the hub takes this copy along. No copy here
                // before (a new entry): the passphrase is one whose profile was destroyed earlier.
                var hadCopy = false
                val afresh = ProfileSlot.active && kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
                    hadCopy = ProfileSlot.key()?.let { ProfileSlot.exists(applicationContext, it) } == true
                    runCatching { com.akashicrecords.slot.SlotSpace.checkStore(applicationContext) }.getOrDefault(false)
                }
                start(null)
                if (afresh) android.widget.Toast.makeText(
                    this@MainActivity,
                    if (hadCopy) "Ce profil a été détruit sur le serveur : il repart vide ici, sur ce téléphone seulement, sans synchro."
                    else "Cette phrase a déjà servi à un profil détruit : le serveur ne la reprend plus. Ce profil reste sur ce téléphone seulement, sans synchro ; pour un profil synchronisé, choisis une autre phrase.",
                    android.widget.Toast.LENGTH_LONG,
                ).show()
            }
            return
        }
        start(savedInstanceState)
    }

    private fun start(savedInstanceState: Bundle?) {
        // A profile slot: no screenshots, no picture in the recent apps.
        if (ProfileSlot.active) window.setFlags(WindowManager.LayoutParams.FLAG_SECURE, WindowManager.LayoutParams.FLAG_SECURE)
        val db = AkashicDatabase.get(applicationContext)
        val config = ConfigStore(applicationContext)
        // What has been in the Akashic bin for 30 days goes for good (the slot's bin, in a slot); the deletes travel.
        // Paired: only after the first successful sync of this run, so a restore made elsewhere is here first.
        val binSession = System.currentTimeMillis()
        lifecycleScope.launch {
            runCatching {
                val sync = com.akashicrecords.sync.SyncService
                if (sync.credentials(applicationContext) != null)
                    sync.state.first { com.akashicrecords.data.AkashicBin.purgeAllowed(true, sync.lastSuccessAt(applicationContext), binSession) }
                com.akashicrecords.data.AkashicBin.purgeExpired(applicationContext, db)
            }
        }
        Reminders.schedule(applicationContext)
        // Screenshots left with the PC last time: followed again (this data root's own requests).
        com.akashicrecords.sync.ScreenshotJobs.resume(applicationContext)
        // Sync with the hub, when this phone is paired (settings): steady background pace from here on.
        // (Never from a profile slot: SyncService treats this process as not paired.)
        if (!ProfileSlot.active) {
            com.akashicrecords.sync.SyncService.init(applicationContext)
            if (com.akashicrecords.sync.SyncService.state.value.paired) com.akashicrecords.sync.SyncService.schedule(applicationContext)
        } else {
            // Removal requests the hub did not get at the last intake (slot.SlotIntake).
            lifecycleScope.launch(kotlinx.coroutines.Dispatchers.IO) { com.akashicrecords.slot.SlotIntake.retryPending(applicationContext) }
            // The slot's own rows and files, with its keyed store on the hub (files are kept there only).
            com.akashicrecords.slot.SlotSync.start(applicationContext)
            // Removed from the hub by the other device while open here: restarted on the slot, whose entry drops this copy.
            lifecycleScope.launch {
                com.akashicrecords.slot.SlotSync.storeGone.collect { gone ->
                    if (gone) ProfileSlot.key()?.let { ProfileSlotSession.restart(this@MainActivity, it) }
                }
            }
        }
        // A deep link or a share while in a profile slot belongs to the default data: opened there.
        if (ProfileSlot.active && forwardsOut(intent)) {
            ProfileSlotSession.restart(this, null, intent)
            return
        }
        // « Partager → Télécharger la musique »: queued, a message, and straight back to the app that shared.
        if (isMusicShare(intent)) {
            if (savedInstanceState == null) com.akashicrecords.music.MusicShare.receive(applicationContext, intent)
            finish()
            return
        }
        launch = Launch.from(intent) ?: wordsShare(intent)
        ticketShare = sharedTickets(intent)
        share = if (!isTicketShare(intent) && !isWordsShare(intent) && !com.akashicrecords.archives.ShareToArchives.isFor(intent)) SharedRef.from(intent) else null
        openedForShare = (share != null || ticketShare != null) && savedInstanceState == null
        // Share → « Archives Akashic »: imported, then Archives → Photos opens (archives/ShareToArchives).
        if (savedInstanceState == null) com.akashicrecords.archives.ShareToArchives.handle(this, intent) { openArchivesPhotos() }
        setContent {
            MaterialTheme(colorScheme = AkashicColorScheme, typography = AkashicTypography) {
                // Default text colour for every Text that sets none (M3 falls back to black otherwise).
                CompositionLocalProvider(LocalContentColor provides Palette.Text) {
                    AkashicApp(db, config, launch) { launch = null }
                    share?.let { s ->
                        ShareToReferencesSheet(db, s) {
                            share = null
                            if (openedForShare) finish()
                        }
                    }
                    ticketShare?.let { items ->
                        com.akashicrecords.tickets.AttachTicketsSheet(db, items) {
                            ticketShare = null
                            if (openedForShare) finish()
                        }
                    }
                }
            }
        }
    }

    // Coming to the front: fetch what the other devices wrote meanwhile, at once (not through Android's job
    // queue, which may wait).
    override fun onStart() {
        super.onStart()
        ProfileSlotSession.onStart(this)
        com.akashicrecords.sync.SyncService.runNow(applicationContext)
        // And every 30 s while it stays on screen (stopped in onStop).
        com.akashicrecords.sync.SyncService.startForegroundLoop(applicationContext)
        if (ProfileSlot.active) com.akashicrecords.slot.SlotSync.requestSoon(applicationContext)
    }

    // While a book is open, the volume keys may turn its pages (reading/ReaderExtras.kt).
    override fun dispatchKeyEvent(event: android.view.KeyEvent): Boolean =
        com.akashicrecords.reading.ReaderKeys.handle(event) || super.dispatchKeyEvent(event)

    // In a profile slot nothing of the screens is kept by the system for a later restore.
    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        if (ProfileSlot.active) outState.clear()
    }

    // An intent that opens something of the default data (shortcut, notification, widget) or brings a share in.
    private fun forwardsOut(intent: Intent?): Boolean =
        intent != null && (Launch.from(intent) != null || intent.action == Intent.ACTION_SEND || intent.action == Intent.ACTION_SEND_MULTIPLE)

    // Leaving the app: the widgets reflect what was just written (journal, agenda), and it goes to the hub
    // (a few seconds later, once the last auto-save has landed).
    override fun onStop() {
        super.onStop()
        ProfileSlotSession.onStop(this)
        com.akashicrecords.sync.SyncService.stopForegroundLoop()
        if (!ProfileSlot.active) lifecycleScope.launch { Widgets.refreshAll(applicationContext) }
        // What is typed and not auto-saved yet is written now, before Android may kill the process; then the
        // sync is queued (WorkManager: it runs even once the app is closed).
        val app = applicationContext
        com.akashicrecords.journaux.AppScope.launch {
            runCatching { kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.Main) { com.akashicrecords.journaux.PendingEdits.flushAll() } }
            // Sent right now, while the app is still awake: handed to Android's job queue, it could wait for
            // minutes once the screen is off (sleep, Samsung's battery saver). The queue stays as a backup.
            com.akashicrecords.sync.SyncService.runNow(app)
            com.akashicrecords.sync.SyncService.requestSoon(app, delaySeconds = 30)
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (ProfileSlot.active && forwardsOut(intent)) {
            ProfileSlotSession.restart(this, null, intent)
            return
        }
        if (isMusicShare(intent)) { com.akashicrecords.music.MusicShare.receive(applicationContext, intent); return }
        launch = Launch.from(intent) ?: wordsShare(intent)
        if (isTicketShare(intent)) sharedTickets(intent)?.let { ticketShare = it }
        else if (com.akashicrecords.archives.ShareToArchives.isFor(intent)) com.akashicrecords.archives.ShareToArchives.handle(this, intent) { openArchivesPhotos() }
        else if (!isWordsShare(intent)) SharedRef.from(intent)?.let { share = it }
    }

    private fun isTicketShare(intent: Intent?) = intent?.component?.className?.endsWith(".ShareTicket") == true
    private fun isMusicShare(intent: Intent?) = intent?.component?.className?.endsWith(".ShareMusic") == true

    private fun openArchivesPhotos() {
        ConfigStore(applicationContext).saveArchivesTab("Photos")
        launch = Launch("Archives", "Photos", null)
    }

    private fun isWordsShare(intent: Intent?) = intent?.component?.className?.endsWith(".ShareWords") == true

    // A text or a .txt shared to « Ajouter à mes mots » (the .ShareWords alias): handed to Jeux → Mots → Importer, which
    // shows its preview before anything is saved.
    private fun wordsShare(intent: Intent?): Launch? {
        if (intent == null || !isWordsShare(intent) || intent.action != Intent.ACTION_SEND) return null
        // Jeux → Mots switched off on this phone (or a profile slot): says so instead of opening a game that is off.
        if (com.akashicrecords.games.learn.LearnData.enabledGames(applicationContext).none { it == com.akashicrecords.games.learn.LearnGameInfo.MOTS }) {
            android.widget.Toast.makeText(this, "Le jeu Mots est désactivé dans les réglages.", android.widget.Toast.LENGTH_LONG).show()
            return null
        }
        @Suppress("DEPRECATION")
        val text = intent.getStringExtra(Intent.EXTRA_TEXT)?.takeIf { it.isNotBlank() }
            ?: intent.getParcelableExtra<android.net.Uri>(Intent.EXTRA_STREAM)?.let { uri ->
                runCatching { contentResolver.openInputStream(uri)?.bufferedReader()?.use { it.readText() } }.getOrNull()
            }
        if (text.isNullOrBlank()) {
            android.widget.Toast.makeText(this, "Ce partage ne contient pas de texte.", android.widget.Toast.LENGTH_LONG).show()
            return null
        }
        com.akashicrecords.games.learn.LearnShare.offer(text)
        return Launch("Jeux", "Mots", null)
    }

    // Files shared to « Billet Akashic » (the .ShareTicket alias): one or several PDFs / pictures. Nothing usable: says
    // so (never falls back to the Références sheet).
    private fun sharedTickets(intent: Intent?): List<com.akashicrecords.tickets.TicketStore.Incoming>? {
        if (intent == null || !isTicketShare(intent)) return null
        @Suppress("DEPRECATION")
        val uris = when (intent.action) {
            Intent.ACTION_SEND -> listOfNotNull(intent.getParcelableExtra<android.net.Uri>(Intent.EXTRA_STREAM))
            Intent.ACTION_SEND_MULTIPLE -> intent.getParcelableArrayListExtra<android.net.Uri>(Intent.EXTRA_STREAM).orEmpty()
            else -> emptyList()
        }
        val items = uris.mapNotNull { com.akashicrecords.tickets.TicketStore.describe(applicationContext, it, intent.type) }
        if (items.isEmpty()) android.widget.Toast.makeText(this, "Ce partage ne contient ni PDF ni image.", android.widget.Toast.LENGTH_LONG).show()
        return items.takeIf { it.isNotEmpty() }
    }
}

// A deep link into a section: from a reminder notification (Calendrier + day) or a launcher
// shortcut (section + sub-tab).
data class Launch(val section: String, val tab: String?, val date: LocalDate?, val item: Int? = null) {
    companion object {
        const val EXTRA_TAB = "akashic.tab"
        const val EXTRA_ITEM = "akashic.item" // a poem or recipe id, opened directly
        const val PLAYER = "Player" // section value opening the full player (music notification)
        const val TICKETS = "Billets" // section value opening the tickets on today's (shortcut)
        const val SERVER = "Serveur" // section value opening the Serveur screen (backup warning notification)
        const val UPSCALE = "Agrandir" // section value opening « Agrandir » (home icon): pick phone photos, follow the jobs
        const val SEARCH = "Rechercher" // section value opening « Rechercher » (home icon, launcher shortcut)

        fun from(intent: Intent?): Launch? {
            val section = intent?.getStringExtra(Reminders.EXTRA_SECTION) ?: return null
            val date = intent.getStringExtra(Reminders.EXTRA_DATE)?.let { runCatching { LocalDate.parse(it) }.getOrNull() }
            val item = intent.getIntExtra(EXTRA_ITEM, -1).takeIf { it > 0 }
            return Launch(section, intent.getStringExtra(EXTRA_TAB), date, item)
        }
    }
}

// icon = a Material vector, or iconRes = one of the app drawables (Lecture's open book is not in the core icon set).
private data class NavItem(val section: String, val label: String, val icon: ImageVector? = null, val iconRes: Int = 0)

// "Musique" is a floating window on the desktop; on the phone it is a section of its own, with
// the mini-player above the navigation bar everywhere.
// Every section, in the order "Plus" lists them. "Journaux" is shown as "Quotidien" since Art was split out of it.
private val ALL = listOf(
    NavItem("Journaux", "Quotidien", Icons.Filled.Create),
    NavItem("Musique", "Musique", Icons.Filled.PlayArrow),
    NavItem("Calendrier", "Calendrier", Icons.Filled.DateRange),
    NavItem("Lecture", "Lecture", iconRes = R.drawable.g_book),
    NavItem("Art", "Art", Icons.Filled.Star),
    NavItem("Organisation", "Organisation", Icons.Filled.CheckCircle),
    NavItem("Collections", "Collections", Icons.Filled.Favorite),
    NavItem("Archives", "Archives", Icons.Filled.AccountBox),
    NavItem("Jeux", "Jeux", Icons.Filled.Face),
)
private val SECTIONS = ALL.map { it.section }
// The bottom bar holds 4 sections (plus "Plus"); which ones is chosen in the settings (ConfigStore.barSections).
const val BAR_SIZE = 4
val DEFAULT_BAR = listOf("Journaux", "Musique", "Calendrier", "Lecture")
val SECTION_LABELS = mapOf("Journaux" to "Quotidien", "Musique" to "Musique", "Calendrier" to "Calendrier", "Lecture" to "Lecture",
    "Art" to "Art", "Organisation" to "Organisation", "Collections" to "Collections", "Archives" to "Archives", "Jeux" to "Jeux")
private val MORE_SUBTITLES = mapOf(
    "Journaux" to "Journal intime et recettes", "Musique" to "Bibliothèque, recherche, hors ligne", "Calendrier" to "Agenda et billets",
    "Lecture" to "Livres", "Art" to "Poésie, archive artistique, références", "Organisation" to "Projets et transitions",
    "Collections" to "Films, séries, livres, jeux — par tier", "Archives" to "Photos et documents", "Jeux" to "Mots croisés, mots, cuisine, observations",
)

@OptIn(ExperimentalMaterial3Api::class, androidx.compose.foundation.layout.ExperimentalLayoutApi::class)
@Composable
fun AkashicApp(db: AkashicDatabase, config: ConfigStore, launch: Launch?, onLaunchHandled: () -> Unit) {
    val context = LocalContext.current
    // Modules switched off in the settings (this phone only): the bar, the "Plus" sheet and the sub-tabs follow.
    var disabled by remember { mutableStateOf(config.disabledModules()) }
    var bar by remember { mutableStateOf(config.barSections() ?: DEFAULT_BAR) }
    // « Jeux » stays in a profile slot whatever its switches say: the slot has a game of its own there (games.GamesSection).
    fun shown(s: String) = Modules.isEnabled(disabled, s) || (s == "Jeux" && ProfileSlot.active)
    val navItems = bar.mapNotNull { s -> ALL.firstOrNull { it.section == s } }.filter { shown(it.section) }.take(BAR_SIZE)
    val moreItems = ALL.map { it.section }.filter { s -> navItems.none { it.section == s } && shown(s) }
    val enabledSections = navItems.map { it.section } + moreItems
    val restored = remember { config.load().lastActiveSection }
    var section by remember {
        mutableStateOf(restored?.takeIf { it in enabledSections } ?: enabledSections.firstOrNull() ?: "Journaux")
    }
    var calendarDate by remember { mutableStateOf<LocalDate?>(null) }
    var musicTab by remember { mutableStateOf<String?>(null) }
    var gameTab by remember { mutableStateOf<String?>(null) } // a game opened from its home-screen icon or widget
    var gameItem by remember { mutableStateOf<Int?>(null) } // …and the grid to open in it (widget)
    var journalItem by remember { mutableStateOf<Int?>(null) }
    var journalDate by remember { mutableStateOf<LocalDate?>(null) } // a journal day to open (search hit)
    val player = rememberPlayerConnection()
    val openScope = androidx.compose.runtime.rememberCoroutineScope() // openItem: reads an item before opening it
    var showSettings by remember { mutableStateOf(false) }
    var showMore by remember { mutableStateOf(false) }
    var showUpscale by remember { mutableStateOf(false) }
    var showServer by remember { mutableStateOf(false) }
    var showTrash by remember { mutableStateOf(false) }
    var showBin by remember { mutableStateOf(false) }
    var showSearch by remember { mutableStateOf(false) } // « Rechercher » (Plus): search/SearchScreen.kt
    var showSync by remember { mutableStateOf(false) } // the sync screen, from the bar's sync line
    // The full player (from the mini-player, or a link to the old Queue / Similar tabs); null = closed.
    var fullPlayer by remember { mutableStateOf<Boolean?>(null) }
    var miniCollapsed by remember { mutableStateOf(config.miniPlayerCollapsed()) }
    // The Billets list over the app: null = closed, true = opened by the shortcut (straight to today's tickets).
    var ticketsHub by remember { mutableStateOf<Boolean?>(null) }
    var ticketFocus by remember { mutableStateOf<Int?>(null) } // a ticket to open in it (the next-ticket widget)
    // Bumped after a PC import (and on deep links) so the section re-reads its state.
    var dataVersion by remember { mutableStateOf(0) }

    fun go(s: String) {
        section = s
        config.saveSection(s)
        // A deep-linked poem/recipe/day/tab applies once, not to the next visits of the section.
        journalItem = null
        journalDate = null
        calendarDate = null
        musicTab = null
        gameTab = null
        gameItem = null
    }

    // Shortcuts, pinned icons and widgets follow the module switches (ModuleLinks); a profile slot keeps them as they are.
    LaunchedEffect(disabled) {
        if (!ProfileSlot.active) withContext(Dispatchers.IO) { ModuleLinks.apply(context.applicationContext, disabled) }
    }
    // The open section was just switched off in the settings: move to the first one still on.
    LaunchedEffect(disabled) {
        if (section !in enabledSections) enabledSections.firstOrNull()?.let { go(it) }
    }

    fun handle(l: Launch) {
        // The « Billets » shortcut: today's tickets (or the next ones) at once, over whatever screen was open.
        if (l.section == Launch.TICKETS) {
            ticketFocus = l.item
            ticketsHub = true
            return
        }
        // The « Agrandir » home icon: pick photos of the phone to upscale, over whatever screen was open.
        if (l.section == Launch.UPSCALE) {
            showUpscale = true
            return
        }
        // « Rechercher » (home icon, launcher shortcut): the search, over whatever screen was open.
        if (l.section == Launch.SEARCH) {
            showSearch = true
            return
        }
        // The backup warning: the Serveur screen, over whatever screen was open.
        if (l.section == Launch.SERVER) {
            showServer = true
            return
        }
        // The music notification: the full player on « À suivre », over whatever screen was open.
        if (l.section == Launch.PLAYER) {
            if (Modules.isEnabled(disabled, "Musique")) fullPlayer = false
            return
        }
        // Links and widgets made before the split still say "Journaux" for poetry, the artistic archive and references.
        val l = if (l.section == "Journaux" && com.akashicrecords.journaux.isArtTab(l.tab)) l.copy(section = "Art") else l
        if (l.section in SECTIONS && shown(l.section)) {
            go(l.section)
            when (l.section) {
                "Calendrier" -> calendarDate = l.date
                "Journaux" -> {
                    l.tab?.let { config.saveJournauxTab(it) }
                    journalItem = l.item
                    journalDate = l.date // a day of the journal (search hit, link)
                }
                "Art" -> {
                    l.tab?.let { config.saveArtTab(it) }
                    journalItem = l.item
                }
                "Musique" -> musicTab = l.tab
                "Jeux" -> { gameTab = l.tab; gameItem = l.item }
                // The film widget: « À voir » (the watchlist tab).
                "Collections" -> if (l.tab == "Watchlist") config.saveCollectionsCategory(com.akashicrecords.collections.WATCHLIST_TAB.toString())
            }
            dataVersion++
        }
    }
    LaunchedEffect(launch) {
        val l = launch ?: return@LaunchedEffect
        handle(l)
        onLaunchHandled()
    }
    // A link of a calendar event or birthday (made on the PC) → the item in its module. Poems and recipes open
    // on the item itself; the other kinds open their module on the right tab.
    // The same coordinates serve the Fil of an artistic project (kind + id of the item an observation is about),
    // and « Rechercher » (search/PhoneSearch.kt): [observation] = the observation the hit was found in.
    // Returns false for a kind the phone cannot open (the caller then opens the item's section).
    fun openItem(kind: String, id: Int, category: Int?, date: String? = null, observation: Int? = null): Boolean {
        val day = date?.let { runCatching { LocalDate.parse(it.take(10)) }.getOrNull() }
        val target = when (kind) {
            "Poem" -> Launch("Art", "Poetry", null, id)
            "Recipe" -> Launch("Journaux", "Recipes", null, id)
            // The entry's day (a link without one: read from the entry first).
            "JournalEntry" -> {
                if (day == null) {
                    openScope.launch {
                        val d = withContext(Dispatchers.IO) { runCatching { db.journalEntryDao().getById(id)?.EntryDate }.getOrNull() }
                        handle(Launch("Journaux", "Personal", d?.let { runCatching { LocalDate.parse(it.take(10)) }.getOrNull() }, null))
                    }
                    return true
                }
                Launch("Journaux", "Personal", day, null)
            }
            "ArtisticProject" -> Launch("Art", "Artistic", null, id)
            "RefImage" -> Launch("Art", "References", null, null)
            "Inspiration" -> Launch("Art", "Inspirations", null, id)
            "WishItem" -> {
                config.saveCollectionsCategory(com.akashicrecords.collections.wishTabOf(com.akashicrecords.data.WishLists.ALL.getOrElse(category ?: 0) { "Lire" }).toString())
                Launch("Collections", null, null, null)
            }
            "Artwork", "Observation" -> {
                category?.let { config.saveCollectionsCategory(it.toString()) }
                // The work's fiche, landed on the observation the hit was found in (taken by the list when it appears).
                com.akashicrecords.collections.CollectionsLink.request(id, observation)
                Launch("Collections", null, null, null)
            }
            "Photo" -> { config.saveArchivesTab("Photos"); Launch("Archives", null, null, null) }
            "PersonalProject" -> { config.saveOrganisationTab("Projets"); Launch("Organisation", null, null, null) }
            "Transition" -> { config.saveOrganisationTab("Transitions"); Launch("Organisation", null, null, null) }
            // A song plays at once, inserted after the current one (the queue is kept); an album opens Musique.
            "MusicTrack" -> {
                openScope.launch {
                    val lib = com.akashicrecords.music.MusicLibrary.get(context)
                    val t = withContext(Dispatchers.IO) { runCatching { db.musicTrackDao().getById(id) }.getOrNull() }
                    val uri = t?.let { lib.uriFor(it) }
                    if (t != null && uri != null) player.playNow(t, uri) else com.akashicrecords.music.notOnPhone(context)
                }
                Launch("Musique", null, null, null)
            }
            "MusicAlbum" -> Launch("Musique", null, null, null)
            "QuickNote" -> Launch("Journaux", "Notes", null, id)
            "CalendarEvent" -> Launch("Calendrier", null, day, null)
            "Birthday" -> Launch("Calendrier", null, null, null)
            "Contact" -> { com.akashicrecords.calendar.ContactsLink.wanted = id; Launch("Calendrier", null, null, null) }
            "WatchlistItem" -> {
                config.saveCollectionsCategory(com.akashicrecords.collections.WATCHLIST_TAB.toString())
                Launch("Collections", null, null, null)
            }
            else -> null
        } ?: return false
        handle(target)
        return true
    }
    fun openCalendarLink(link: CalendarEventLink) { openItem(link.Kind, link.PrimaryId, link.Category) }

    // « Personnalisation » (style/LookTweaks.kt): the stored values follow the table, and are read again after a sync
    // (its writes bypass Room's change tracking). Réglages → a section → that section opens under the editor panel.
    val lookSynced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
    LaunchedEffect(db) { com.akashicrecords.style.LookTweaks.observe(db) }
    LaunchedEffect(lookSynced) { runCatching { com.akashicrecords.style.LookTweaks.reload(db) } }
    fun openForLook(name: String) {
        val target = com.akashicrecords.style.LookScopes.byName(name) ?: return
        val s = target.section ?: return
        if (s == "Archives") target.tab?.let { config.saveArchivesTab(it) }
        handle(Launch(s, target.tab, null, null))
        com.akashicrecords.style.LookTweaks.start(name)
    }
    val editingLook = com.akashicrecords.style.LookTweaks.editing

    // Reminders need the notification permission (Android 13+); asked once, at first launch.
    val askNotifications = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {}
    LaunchedEffect(Unit) {
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            askNotifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }

    // The keyboard's real height on screen (isImeVisible stays true on some phones once it has been opened).
    val keyboardOpen = rememberKeyboardOpen()
    val landscape = isLandscape()
    // The bottom bar steps aside while typing and while a book is open: the page gets the height. Sideways, the
    // reader also folds the mini-player away (a few lines are all the height there is).
    val showNav = !keyboardOpen && !AppChrome.reading
    val showMini = !(AppChrome.reading && landscape)
    // New look: the bar in the colours of the page on screen (its own when a sub-page says so); Classique: navy.
    val barStyles = if (com.akashicrecords.style.isNewLook()) AppChrome.barStyles ?: sectionBarStyles(section) else null
    val barSet = barStyles?.let { com.akashicrecords.style.rememberSectionStyle(it) }

    Scaffold(
        containerColor = Palette.AppBg,
        contentWindowInsets = WindowInsets.systemBars,
        topBar = { if (editingLook != null) com.akashicrecords.look.LookEditBadge(editingLook) },
        // While « Personnalisation » edits a section, its panel is docked here in place of the bar (nothing over the page).
        bottomBar = {
            if (editingLook != null) com.akashicrecords.look.LookEditorPanel(db, editingLook) else Column {
                // « Supprimé · Annuler » after a delete: docked here, never over the page; not in Lecture (nothing is
                // deleted there, and the page being read gets the whole screen).
                // The Archives reload themselves in place (BinUndo.restored): an open viewer stays open.
                if (section != "Lecture") com.akashicrecords.corbeille.BinUndoBar(db) { if (section != "Archives") dataVersion++ }
                // Musique switched off: no mini-player either (its tap would open a hidden section).
                // Folded (⌄), it is a slim strip docked here: nothing floats over the page being read.
                if (Modules.isEnabled(disabled, "Musique") && showMini) {
                    if (miniCollapsed) {
                        com.akashicrecords.music.MiniStrip(player) { miniCollapsed = false; config.saveMiniPlayerCollapsed(false) }
                    } else {
                        MiniPlayer(player, db, onCollapse = { miniCollapsed = true; config.saveMiniPlayerCollapsed(true) }) { fullPlayer = false }
                    }
                }
                // The sync in one small line, docked here (never over the page); hidden when not paired, and with the bar.
                if (showNav) com.akashicrecords.sync.SyncLineBar(barSet) { showSync = true }
                if (showNav) AkashicNavBar(containerColor = barSet?.let(::navBarColor) ?: Palette.Surface1) {
                    navItems.forEach { item ->
                        NavigationBarItem(
                            selected = section == item.section,
                            onClick = { go(item.section) },
                            icon = {
                                // « Personnalisation »: the icon the user chose for this section (LookElements.kt, SPEC §7.2).
                                val own = if (com.akashicrecords.style.isNewLook()) com.akashicrecords.style.LookTweaks.navIcon(item.section) else null
                                if (own != null) com.akashicrecords.style.LookIcon(own, androidx.compose.material3.LocalContentColor.current, 24.dp)
                                else if (item.iconRes != 0) Icon(androidx.compose.ui.res.painterResource(item.iconRes), contentDescription = item.label)
                                else Icon(item.icon!!, contentDescription = item.label)
                            },
                            label = { NavLabel(item.label) },
                            colors = navColors(barSet),
                        )
                    }
                    NavigationBarItem(
                        selected = section in moreItems,
                        onClick = { showMore = true },
                        icon = { Icon(Icons.Filled.Menu, contentDescription = "Plus") },
                        label = { NavLabel(if (section in moreItems) SECTION_LABELS[section] ?: section else "Plus") },
                        colors = navColors(barSet),
                    )
                }
                // A profile slot: a tiny dot in the bar's corner, nothing else.
                if (ProfileSlot.active) {
                    Box(
                        Modifier.align(Alignment.End).padding(end = 4.dp, bottom = 2.dp).size(3.dp)
                            .clip(androidx.compose.foundation.shape.CircleShape).background(Palette.TextFaint),
                    )
                }
            }
        },
    ) { padding ->
        // Something arrived from another device: no section is drawn again from scratch. The journal and the music
        // reload themselves; reading and games keep their place; the Archives' photos reload their lists in place;
        // Organisation, Calendrier and Collections read their rows again in place too (LocalShownSync, SyncedRows.kt),
        // so an open page, event editor, fiche or cover picker stays. Not while the keyboard is open: what is being
        // typed is never thrown away, their reload waits until it closes.
        val synced by com.akashicrecords.sync.SyncService.dataVersion.collectAsState()
        val typing = keyboardOpen
        var shownSync by remember { mutableStateOf(synced) }
        LaunchedEffect(synced, typing) { if (!typing) shownSync = synced }
        // A photo removed for good on another device: its file here goes too, once no row names it (ArchiveSweep).
        LaunchedEffect(synced) {
            if (synced == 0) return@LaunchedEffect
            kotlinx.coroutines.delay(3_000)
            com.akashicrecords.archives.ArchiveSweep.runSoon(context)
        }
        Box(Modifier.fillMaxSize().padding(padding).consumeWindowInsets(padding).imePadding()) {
            key(dataVersion) { CompositionLocalProvider(com.akashicrecords.LocalShownSync provides shownSync) {
                Column(Modifier.fillMaxSize().padding(top = 4.dp)) {
                    // Organisation's question of the week, above the page (never while reading or playing, never in a slot).
                    if (section != "Lecture" && section != "Jeux" && !ProfileSlot.active && Modules.isEnabled(disabled, "Organisation", "Transitions"))
                        com.akashicrecords.organisation.PalierCardRow(db) { config.saveOrganisationTab("Transitions"); section = "Organisation" }
                    when (section) {
                        "Organisation" -> OrganisationSection(db, config)
                        "Journaux" -> JournauxSection(db, config, openItem = journalItem, openDate = journalDate, onOpenItem = { kind, id, category -> openItem(kind, id, category) })
                        "Art" -> com.akashicrecords.journaux.ArtSection(db, config, openItem = journalItem, onOpenItem = { kind, id, category -> openItem(kind, id, category) })
                        "Musique" -> MusicSection(db, config, player, initialTab = musicTab, onOpenPlayer = { similar -> fullPlayer = similar })
                        "Calendrier" -> CalendarSection(db, openDate = calendarDate, onOpenLink = { openCalendarLink(it) }, onOpenTickets = { ticketsHub = false })
                        "Collections" -> CollectionsSection(db, config)
                        "Lecture" -> com.akashicrecords.reading.LectureSection(db, config)
                        "Archives" -> ArchivesSection(db, config)
                        "Jeux" -> com.akashicrecords.games.GamesSection(db, disabled, openGame = gameTab, openItem = gameItem)
                    }
                }
            } }
        }
    }

    ticketsHub?.let { current ->
        com.akashicrecords.tickets.TicketsHub(
            db, onClose = { ticketsHub = null; ticketFocus = null }, openCurrent = current, openId = ticketFocus.takeIf { current },
        )
    }

    fullPlayer?.let { similar ->
        com.akashicrecords.music.FullPlayer(db, player, startOnSimilar = similar) { fullPlayer = null }
    }

    if (showMore) {
        // Opens fully at once: the last rows (Appareils, Réglages) never sit below the screen.
        // Nouveau: in the paper of the section on screen, as the bar under it (light or dark); Classique: navy.
        val sheet = barSet
        ModalBottomSheet(onDismissRequest = { showMore = false }, sheetState = androidx.compose.material3.rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = sheet?.page ?: Palette.Surface1) {
          androidx.compose.runtime.CompositionLocalProvider(LocalMoreColors provides (sheet?.let { MoreColors(it.ink, it.inkMuted, it.divider) } ?: MoreColors())) {
            // Scrolls: with many sections in « Plus » the list is taller than the screen, and every row must stay reachable.
            Column(Modifier.verticalScroll(rememberScrollState()).padding(bottom = 24.dp)) {
                MoreRow("Rechercher", "Dans tout ce qui est sur le téléphone") { showMore = false; showSearch = true }
                HorizontalDivider(color = LocalMoreColors.current.divider, modifier = Modifier.padding(vertical = 6.dp))
                moreItems.forEach { s -> MoreRow(SECTION_LABELS[s] ?: s, MORE_SUBTITLES[s] ?: "") { showMore = false; go(s) } }
                HorizontalDivider(color = LocalMoreColors.current.divider, modifier = Modifier.padding(vertical = 6.dp))
                // In a profile slot the AI jobs (upscales, edits) are followed here; outside, « Agrandir » is a home icon (Réglages).
                if (com.akashicrecords.slot.ProfileSlot.active)
                    MoreRow("Agrandir et IA", "Agrandissements et modifications par IA : suivi, choix des versions") { showMore = false; showUpscale = true }
                // « Appareils »: the server (when paired) and this phone, with the phone's own trash (not in a profile slot).
                if (com.akashicrecords.sync.SyncService.credentials(context) != null || !com.akashicrecords.slot.ProfileSlot.active)
                    MoreRow("Appareils", "Serveur, stockage du téléphone, corbeille du téléphone") { showMore = false; showServer = true }
                MoreRow("Réglages", "Modules, icônes, widgets, synchro") { showMore = false; showSettings = true }
            }
          }
        }
    }

    if (showUpscale) com.akashicrecords.sync.UpscaleScreen(onClose = { showUpscale = false })
    if (showServer) com.akashicrecords.sync.ServerScreen(onClose = { showServer = false }, onPhoneTrash = if (com.akashicrecords.slot.ProfileSlot.active) null else ({ showTrash = true }))
    if (showSync) com.akashicrecords.sync.SyncScreen(onClose = { showSync = false })
    if (showTrash && !com.akashicrecords.slot.ProfileSlot.active) com.akashicrecords.archives.PhoneTrashScreen(onClose = { showTrash = false })
    if (showSearch) com.akashicrecords.search.SearchScreen(db, disabled, onClose = { showSearch = false }) { hit ->
        showSearch = false
        // Always somewhere: a kind the phone cannot open on the item opens its section.
        if (!openItem(hit.kind, hit.id, hit.category, hit.date, hit.observation)) handle(Launch(hit.section, null, null, null))
    }
    if (showBin) {
        var changed by remember { mutableStateOf(false) }
        com.akashicrecords.corbeille.AkashicBinScreen(db, onClose = { showBin = false; if (changed) dataVersion++ }, onChanged = { changed = true })
    }

    if (showSettings) {
        SettingsDialog(
            db, config, disabled,
            onModulesChanged = { disabled = it; dataVersion++ },
            bar = bar,
            onBarChanged = { bar = it; config.saveBarSections(it) },
            onDismiss = { showSettings = false },
            onImported = { dataVersion++ },
            onOpenBin = { showSettings = false; showBin = true },
            onEditLook = { name -> showSettings = false; openForLook(name) },
        )
    }
}

/**
 * The bottom bar: Material's NavigationBar without its 8 dp gaps between items, so each of the five items gets a
 * full fifth of the width (72 dp on a 360 dp phone) and « Organisation » or « Collections » fit at 12 sp.
 */
@Composable
private fun AkashicNavBar(containerColor: androidx.compose.ui.graphics.Color, content: @Composable RowScope.() -> Unit) {
    Surface(color = containerColor, tonalElevation = 0.dp) {
        Row(
            Modifier.fillMaxWidth().windowInsetsPadding(NavigationBarDefaults.windowInsets)
                .defaultMinSize(minHeight = 80.dp).selectableGroup(),
            verticalAlignment = Alignment.CenterVertically,
            content = content,
        )
    }
}

/**
 * A bottom-bar label: 12 sp, never smaller, never cut. No extra letter spacing; if a name is still too wide (large
 * font setting, narrow phone) it goes on two lines, hyphenated in French, instead of being clipped.
 */
@Composable
private fun NavLabel(text: String) {
    Text(
        text,
        fontSize = 12.sp,
        lineHeight = 14.sp,
        letterSpacing = 0.sp,
        maxLines = 2,
        textAlign = TextAlign.Center,
        style = LocalTextStyle.current.copy(
            hyphens = androidx.compose.ui.text.style.Hyphens.Auto,
            localeList = androidx.compose.ui.text.intl.LocaleList("fr-FR"),
        ),
    )
}

// Classique (set = null): the navy bar as always. New look: the page's bar colour, its ink, the open item on a chip.
@Composable
private fun navColors(set: com.akashicrecords.style.SectionStyle? = null) = if (set == null) NavigationBarItemDefaults.colors(
    selectedIconColor = Palette.Text,
    selectedTextColor = Palette.Text,
    indicatorColor = Palette.AccentSoft,
    unselectedIconColor = Palette.TextMuted,
    unselectedTextColor = Palette.TextMuted,
) else NavigationBarItemDefaults.colors(
    selectedIconColor = set.chipInk,
    selectedTextColor = set.ink,
    indicatorColor = set.chip,
    unselectedIconColor = set.inkMuted,
    unselectedTextColor = set.inkMuted,
)

/** The colours the bottom bar wears in the new look for [section] (sub-pages with their own say so: TintBottomBar). */
private fun sectionBarStyles(section: String): com.akashicrecords.style.SectionStyles? = when (section) {
    "Journaux" -> com.akashicrecords.style.JournalStyles
    "Art" -> com.akashicrecords.style.PoetryStyles
    "Musique" -> com.akashicrecords.style.MusicStyles
    "Calendrier" -> com.akashicrecords.style.CalendarStyles
    "Collections" -> com.akashicrecords.style.CollectionsStyles
    "Lecture" -> com.akashicrecords.style.LectureStyles
    "Archives" -> com.akashicrecords.style.PhotosStyles
    "Organisation" -> com.akashicrecords.style.OrganisationStyles
    // Jeux: the games' own paper (the menu, games/GamesSection.kt, and the crossword).
    "Jeux" -> com.akashicrecords.style.CrosswordStyles
    else -> null
}

// The « Plus » sheet's inks (Nouveau: the section's; Classique: the app's navy ones).
private class MoreColors(val ink: androidx.compose.ui.graphics.Color = Palette.Text, val muted: androidx.compose.ui.graphics.Color = Palette.TextMuted, val divider: androidx.compose.ui.graphics.Color = Palette.BorderStrong)
private val LocalMoreColors = androidx.compose.runtime.staticCompositionLocalOf { MoreColors() }

@Composable
private fun MoreRow(title: String, subtitle: String, onClick: () -> Unit) {
    val c = LocalMoreColors.current
    Column(Modifier.fillMaxWidth().clickable(onClick = onClick).padding(horizontal = 24.dp, vertical = 12.dp)) {
        Text(title, fontSize = 16.sp, color = c.ink)
        Text(subtitle, fontSize = 12.sp, color = c.muted)
    }
}

// ---- Shared building blocks ----

// Sub-section switcher (desktop sub-tabs), kept to one compact scrollable row.
@Composable
internal fun SubTabs(options: List<Pair<String, String>>, active: String, onSelect: (String) -> Unit) {
    val chipRow = com.akashicrecords.style.rememberChipRowState()
    Row(
        Modifier.fillMaxWidth()
            .chipRowScroll(chipRow)
            .padding(horizontal = 12.dp),
    ) {
        options.forEach { (label, tag) ->
            Spacer(Modifier.width(4.dp))
            FilterChip(
                selected = tag == active,
                onClick = { onSelect(tag) },
                label = { Text(label, maxLines = 1) },
                modifier = Modifier.keepInView(chipRow, tag == active),
            )
        }
    }
}

@Composable
internal fun CardBlock(content: @Composable ColumnScope.() -> Unit) {
    Column(
        Modifier.fillMaxWidth()
            .padding(horizontal = 12.dp, vertical = 4.dp)
            .clip(RoundedCornerShape(10.dp))
            .background(Palette.Surface1)
            .border(1.dp, Palette.BorderStrong, RoundedCornerShape(10.dp))
            .padding(12.dp),
        content = content,
    )
}

@Composable
private fun TierPill(tier: Int) {
    val label = listOf("S", "A", "B", "C", "D").getOrElse(tier) { "?" }
    val color = Palette.tierColors.getOrElse(tier) { Palette.Accent }
    Text(
        label,
        color = Palette.TierInk,
        fontWeight = FontWeight.Bold,
        fontSize = 12.sp,
        modifier = Modifier
            .clip(RoundedCornerShape(6.dp))
            .background(color)
            .padding(horizontal = 6.dp, vertical = 2.dp),
    )
}

// ---- Organisation ----

@Composable
private fun OrganisationSection(db: AkashicDatabase, config: ConfigStore) {
    val restored = remember { config.load().organisationActiveTab }
    val disabled = remember { config.disabledModules() }
    var tab by remember { mutableStateOf(Modules.pickTab(disabled, "Organisation", restored, "Projets")) }
    SubTabs(
        Modules.visibleTabs(disabled, "Organisation", listOf("Projets" to "Projets", "Transitions" to "Transitions")),
        tab,
    ) { tab = it; config.saveOrganisationTab(it) }

    // Each its own list of cards, opening a page to tick, add and edit (organisation/OrganisationScreen.kt).
    Box(Modifier.fillMaxSize()) {
        if (tab == "Projets") com.akashicrecords.organisation.ProjectsTab(db) else com.akashicrecords.organisation.TransitionsTab(db)
    }
}

// ---- Collections ----

// Ordinals match the desktop ArtworkCategory enum: Film, FilmAnimation, Anime, Livre, VideoGame, TvSeries.
private val COLLECTION_CATEGORIES = listOf(
    "Films" to 0,
    "Films d'animation" to 1,
    "Anime/manga" to 2,
    "Livres" to 3,
    "Jeux vidéo" to 4,
    "Séries" to 5,
)

@Composable
private fun CollectionsSection(db: AkashicDatabase, config: ConfigStore) {
    val restored = remember { config.load().collectionsActiveCategory }
    val disabled = remember { config.disabledModules() }
    // The categories by ordinal, then « À voir » (the watchlist, -1) as on the PC's last tab.
    val watch = com.akashicrecords.collections.WATCHLIST_TAB
    fun keyOf(ord: Int) = if (ord == watch) "Watchlist" else com.akashicrecords.collections.wishTabKey(ord) ?: Modules.COLLECTION_KEYS.getOrNull(ord)
    fun ordOf(key: String) = if (key == "Watchlist") watch else com.akashicrecords.collections.wishTabOfKey(key) ?: Modules.COLLECTION_KEYS.indexOf(key).coerceAtLeast(0)
    var cat by remember {
        val saved = restored?.toIntOrNull()?.let(::keyOf)
        mutableStateOf(ordOf(Modules.pickTab(disabled, "Collections", saved, "Film")))
    }
    val shown = (COLLECTION_CATEGORIES + ("À voir" to watch) + com.akashicrecords.collections.wishTabChips()).filter { (_, ord) -> Modules.isEnabled(disabled, "Collections", keyOf(ord)!!) }
    // « Style de l'app »: Nouveau = collections/CollectionsNew.kt (its own chips), Classique = the chips and grid below.
    if (com.akashicrecords.style.isNewLook()) {
        com.akashicrecords.collections.CollectionsNew(
            db,
            shown,
            cat,
        ) { cat = it; config.saveCollectionsCategory(it.toString()) }
        return
    }
    val chipRow = com.akashicrecords.style.rememberChipRowState()
    Row(
        Modifier.fillMaxWidth()
            .chipRowScroll(chipRow)
            .padding(horizontal = 12.dp),
    ) {
        shown.forEach { (label, ord) ->
            Spacer(Modifier.width(4.dp))
            FilterChip(
                selected = ord == cat,
                onClick = { cat = ord; config.saveCollectionsCategory(ord.toString()) },
                label = { Text(label, maxLines = 1) },
                modifier = Modifier.keepInView(chipRow, ord == cat),
            )
        }
    }
    // Covers grouped by tier, a fiche per work, + to add one (collections/CollectionsScreen.kt); « À voir »: its list.
    if (cat == watch) com.akashicrecords.collections.WatchlistScreen(db)
    else if (com.akashicrecords.collections.wishListOfTab(cat) != null) com.akashicrecords.collections.WishesScreen(db, com.akashicrecords.collections.wishListOfTab(cat)!!)
    else com.akashicrecords.collections.CollectionGrid(db, cat, COLLECTION_CATEGORIES.firstOrNull { it.second == cat }?.first ?: "Collections")
}

// ---- Archives ----

@Composable
private fun ArchivesSection(db: AkashicDatabase, config: ConfigStore) {
    val restored = remember { config.load().archivesActiveTab?.takeIf { it == "Photos" || it == "Documents" } } // « Familiale » (removed) → Photos
    val disabled = remember { config.disabledModules() }
    var tab by remember { mutableStateOf(Modules.pickTab(disabled, "Archives", restored, "Photos")) }
    SubTabs(
        Modules.visibleTabs(disabled, "Archives", listOf("Photos" to "Photos", "Documents" to "Documents")),
        tab,
    ) { tab = it; config.saveArchivesTab(if (it == "Documents") "Photos" else it) } // Documents always reopen locked

    if (tab == "Documents") {
        // Official papers, sealed and locked (papers/DocumentsScreen.kt).
        com.akashicrecords.papers.DocumentsScreen()
    } else {
        // Gallery, full-screen viewer, favourites, adding from the phone (archives/PhotosScreen.kt). Also for a tab
        // saved before « Archive familiale » was removed (2026-12-09).
        Box(Modifier.fillMaxSize()) { com.akashicrecords.archives.PhotosTab(db) }
    }
}
